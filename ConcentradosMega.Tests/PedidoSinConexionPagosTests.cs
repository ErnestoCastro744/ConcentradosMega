using ConcentradosMega.Data;
using ConcentradosMega.Models;
using ConcentradosMega.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ConcentradosMega.Tests;

public class PedidoSinConexionPagosTests
{
    [Fact]
    public async Task Pedido_sincronizado_puede_confirmarse_y_muestra_saldo_en_pagos()
    {
        using var conexion = new SqliteConnection("Data Source=:memory:");
        await using var db = await CrearBaseAsync(conexion);
        var pedidoId = await SincronizarAsync(db, 2);
        var pagos = new PagoService(db);

        var pendientes = await pagos.ListarParaPagosAsync("vendedor", false);
        Assert.Equal(pedidoId, Assert.Single(pendientes.PedidosSinConfirmar).PedidoId);
        Assert.Empty(pendientes.Ventas);
        Assert.Empty((await pagos.ListarParaPagosAsync("otro", false)).PedidosSinConfirmar);
        Assert.Null((await pagos.ConfirmarPedidoAsync(pedidoId, "otro", false)).VentaId);

        var (ventaId, error) = await pagos.ConfirmarPedidoAsync(pedidoId, "vendedor", false);
        Assert.Null(error);
        Assert.NotNull(ventaId);
        Assert.Equal(ventaId, (await pagos.ConfirmarPedidoAsync(pedidoId, "otro", true)).VentaId);
        Assert.Single(await db.Ventas.ToListAsync());
        Assert.Equal(2, (await db.MovimientosInventario.SingleAsync(m => m.Tipo == TiposMovimiento.Salida)).Cantidad);

        var lista = await pagos.ListarParaPagosAsync("vendedor", false);
        Assert.Empty(lista.PedidosSinConfirmar);
        Assert.Equal(2000m, Assert.Single(lista.Ventas).Saldo);
        Assert.True((await pagos.RegistrarAsync(ventaId.Value, 500m, "Efectivo", null)).Exito);
        Assert.Equal(1500m, Assert.Single(await pagos.ListarVentasAsync("vendedor", false)).Saldo);
    }

    [Fact]
    public async Task Pedido_sin_stock_sigue_pendiente_y_no_genera_venta_ni_salida()
    {
        using var conexion = new SqliteConnection("Data Source=:memory:");
        await using var db = await CrearBaseAsync(conexion);
        var pedidoId = await SincronizarAsync(db, 5);
        var pagos = new PagoService(db);

        var (ventaId, error) = await pagos.ConfirmarPedidoAsync(pedidoId, "vendedor", false);
        Assert.Null(ventaId);
        Assert.Contains("existencias", error);
        Assert.Equal(EstadosPedido.Pendiente, (await db.Pedidos.SingleAsync()).Estado);
        Assert.Empty(await db.Ventas.ToListAsync());
        Assert.False(await db.MovimientosInventario.AnyAsync(m => m.Tipo == TiposMovimiento.Salida));
    }

    [Fact]
    public async Task Vendedor_confirma_solo_pagos_propios_y_respeta_el_saldo()
    {
        using var conexion = new SqliteConnection("Data Source=:memory:");
        await using var db = await CrearBaseAsync(conexion);
        var pedidoId = await SincronizarAsync(db, 2);
        var pagos = new PagoService(db);
        var (ventaId, _) = await pagos.ConfirmarPedidoAsync(pedidoId, "vendedor", false);
        Assert.NotNull(ventaId);

        Assert.True((await pagos.RegistrarAsync(ventaId.Value, 1200m, "SINPE", "001")).Exito);
        Assert.True((await pagos.RegistrarAsync(ventaId.Value, 1500m, "Transferencia", "002")).Exito);
        var pendientes = await pagos.ListarPendientesAsync("vendedor", false);
        var primero = Assert.Single(pendientes, p => p.Referencia == "001");
        var segundo = Assert.Single(pendientes, p => p.Referencia == "002");
        Assert.Equal(2, (await pagos.ListarPendientesAsync("admin", true)).Count);
        Assert.Empty(await pagos.ListarPendientesAsync("otro", false));
        Assert.Null(await pagos.ResolverAsync(primero.PagoId, true, "otro", false));
        Assert.Null(await pagos.ResolverAsync(primero.PagoId, false, "vendedor", false));

        Assert.True((await pagos.ResolverAsync(primero.PagoId, true, "vendedor", false))?.Exito);
        Assert.False((await pagos.ResolverAsync(primero.PagoId, true, "vendedor", false))?.Exito);
        Assert.False((await pagos.ResolverAsync(segundo.PagoId, true, "vendedor", false))?.Exito);
        Assert.Equal(800m, (await pagos.ObtenerVentaAsync(ventaId.Value, "vendedor", false))!.Venta.Saldo);

        Assert.True((await pagos.ResolverAsync(segundo.PagoId, false, "admin", true))?.Exito);
        Assert.Empty(await pagos.ListarPendientesAsync("vendedor", false));
    }

    [Fact]
    public async Task Ranking_de_inventario_cuenta_ventas_confirmadas_y_respeta_el_alcance_del_vendedor()
    {
        using var conexion = new SqliteConnection("Data Source=:memory:");
        await using var db = await CrearBaseAsync(conexion);
        var pedidoId = await SincronizarAsync(db, 2);
        await SincronizarAsync(db, 1);
        var (ventaId, error) = await new PagoService(db).ConfirmarPedidoAsync(pedidoId, "vendedor", false);
        Assert.Null(error);
        Assert.NotNull(ventaId);

        var cliente = await db.Clientes.SingleAsync();
        var otroVendedor = new Usuario { Id = "otro", UserName = "otro", NombreCompleto = "Otro vendedor" };
        var masVendido = new Producto { Codigo = "P2", Nombre = "Otro producto" };
        var otroPedido = new Pedido
        {
            Cliente = cliente,
            Vendedor = otroVendedor,
            Estado = EstadosPedido.Confirmado,
            Venta = new Venta(),
            Detalles = [new DetallePedido { Producto = masVendido, Cantidad = 5 }]
        };
        db.AddRange(otroPedido, new Producto { Codigo = "P3", Nombre = "Producto desactivado", Estado = false });
        await db.SaveChangesAsync();

        var inventario = new InventarioService(db);
        var mas = await inventario.ListarComprasPorProductoAsync("vendedor", false, menos: false);
        Assert.Equal([("P1", 2L), ("P2", 0L)], mas.Select(p => (p.Codigo, p.Unidades)));
        var menos = await inventario.ListarComprasPorProductoAsync("vendedor", false, menos: true);
        Assert.Equal(["P2", "P1"], menos.Select(p => p.Codigo));
        var admin = await inventario.ListarComprasPorProductoAsync("admin", true, menos: false);
        Assert.Equal([("P2", 5L), ("P1", 2L)], admin.Select(p => (p.Codigo, p.Unidades)));
    }

    private static async Task<AppDbContext> CrearBaseAsync(SqliteConnection conexion)
    {
        await conexion.OpenAsync();
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conexion).Options);
        await db.Database.EnsureCreatedAsync();
        var producto = new Producto { Codigo = "P1", Nombre = "Concentrado", Precio = 1000 };
        db.AddRange(
            new Usuario { Id = "vendedor", UserName = "vendedor", NombreCompleto = "Vendedor" },
            new Cliente { Cedula = "1", Nombre = "Finca", Direccion = "Alajuela" },
            new MovimientoInventario { Producto = producto, Cantidad = 4, Tipo = TiposMovimiento.Entrada });
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task<int> SincronizarAsync(AppDbContext db, int cantidad)
    {
        var dto = new SyncPedidoDto
        {
            Guid = Guid.NewGuid(),
            ClienteId = (await db.Clientes.SingleAsync()).Id,
            Lineas = [new SyncLineaDto { ProductoId = (await db.Productos.SingleAsync()).Id, Cantidad = cantidad }]
        };
        var resultado = await new SincronizacionService(db).RecibirAsync(dto, "vendedor");
        Assert.True(resultado.Ok);
        return resultado.PedidoId;
    }
}
