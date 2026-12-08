using ConcentradosMega.Data;
using ConcentradosMega.Models;
using Microsoft.EntityFrameworkCore;

namespace ConcentradosMega.Services;

public class ExistenciaVm
{
    public int ProductoId { get; set; }
    public string Codigo { get; set; } = "";
    public string Nombre { get; set; } = "";
    public int Existencias { get; set; }
    public int StockMinimo { get; set; }

    public string Nivel => Existencias <= 0 ? "Agotado" : Existencias < StockMinimo ? "Bajo el mínimo" : "Normal";
}

public sealed record CompraProductoVm(string Codigo, string Nombre, long Unidades);

public class MovimientoVm
{
    public DateTime Fecha { get; set; }
    public string Tipo { get; set; } = "";
    public int Cantidad { get; set; }
    public int? PedidoId { get; set; }
    public string? Observacion { get; set; }
}

public class ResultadoInventario
{
    public bool Exito { get; init; }
    public string Mensaje { get; init; } = "";
    public static ResultadoInventario Ok(string mensaje) => new() { Exito = true, Mensaje = mensaje };
    public static ResultadoInventario Error(string mensaje) => new() { Exito = false, Mensaje = mensaje };
}

// Inventario: existencias = entradas - salidas (RN-05, RN-06)
public class InventarioService
{
    private const int EntradaMaxima = 100000;

    private readonly AppDbContext _db;

    public InventarioService(AppDbContext db) => _db = db;

    internal static IQueryable<ExistenciaVm> ConsultaExistencias(AppDbContext db) =>
        from p in db.Productos.AsNoTracking()
        where p.Estado
        select new ExistenciaVm
        {
            ProductoId = p.Id,
            Codigo = p.Codigo,
            Nombre = p.Nombre,
            StockMinimo = p.StockMinimo,
            Existencias = db.MovimientosInventario
                .Where(m => m.ProductoId == p.Id)
                .Sum(m => (int?)(m.Tipo == TiposMovimiento.Entrada ? m.Cantidad : -m.Cantidad)) ?? 0
        };

    public async Task<List<ExistenciaVm>> ListarAsync(string? q, bool soloAlertas)
    {
        var query = ConsultaExistencias(_db);
        if (!string.IsNullOrWhiteSpace(q))
        {
            q = q.Trim();
            query = query.Where(e => e.Nombre.Contains(q) || e.Codigo.Contains(q));
        }

        var lista = await query.OrderBy(e => e.Nombre).ToListAsync();

        // Alerta: existencias por debajo del stock mínimo
        if (soloAlertas) lista = lista.Where(e => e.Existencias < e.StockMinimo).ToList();
        return lista;
    }

    public async Task<List<CompraProductoVm>> ListarComprasPorProductoAsync(
        string usuarioId, bool esAdmin, bool menos, CancellationToken cancelacion = default)
    {
        var unidadesPorProducto = _db.DetallesPedido
            .Where(d => d.Pedido!.Estado == EstadosPedido.Confirmado && d.Pedido.Venta != null &&
                (esAdmin || d.Pedido.VendedorId == usuarioId))
            .GroupBy(d => d.ProductoId)
            .Select(g => new { ProductoId = g.Key, Unidades = g.Sum(d => (long?)d.Cantidad) });

        var compras = from producto in _db.Productos.AsNoTracking()
                      where producto.Estado
                      join venta in unidadesPorProducto on producto.Id equals venta.ProductoId into ventas
                      from venta in ventas.DefaultIfEmpty()
                      select new { producto.Codigo, producto.Nombre, Unidades = venta!.Unidades ?? 0L };

        var ordenadas = menos
            ? compras.OrderBy(p => p.Unidades)
            : compras.OrderByDescending(p => p.Unidades);

        return await ordenadas.ThenBy(p => p.Nombre).ThenBy(p => p.Codigo)
            .Select(p => new CompraProductoVm(p.Codigo, p.Nombre, p.Unidades))
            .ToListAsync(cancelacion);
    }

    public async Task<ExistenciaVm?> ObtenerAsync(int productoId) =>
        await ConsultaExistencias(_db).FirstOrDefaultAsync(e => e.ProductoId == productoId);

    public async Task<List<MovimientoVm>> MovimientosAsync(int productoId) =>
        await _db.MovimientosInventario.AsNoTracking()
            .Where(m => m.ProductoId == productoId)
            .OrderByDescending(m => m.Fecha).ThenByDescending(m => m.Id)
            .Take(200)
            .Select(m => new MovimientoVm
            {
                Fecha = m.Fecha,
                Tipo = m.Tipo,
                Cantidad = m.Cantidad,
                PedidoId = m.PedidoId,
                Observacion = m.Observacion
            })
            .ToListAsync();

    // Entrada manual de mercadería
    public async Task<ResultadoInventario> RegistrarEntradaAsync(int productoId, int cantidad, string? observacion)
    {
        var producto = await _db.Productos.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productoId);
        if (producto is null || !producto.Estado)
            return ResultadoInventario.Error("El producto no existe o está desactivado.");
        if (cantidad <= 0)
            return ResultadoInventario.Error("La cantidad debe ser mayor a cero.");
        if (cantidad > EntradaMaxima)
            return ResultadoInventario.Error($"La cantidad máxima por entrada es {EntradaMaxima:N0}.");

        observacion = observacion?.Trim();
        if (observacion is { Length: > 250 })
            return ResultadoInventario.Error("La observación no puede superar los 250 caracteres.");

        _db.MovimientosInventario.Add(new MovimientoInventario
        {
            ProductoId = productoId,
            Tipo = TiposMovimiento.Entrada,
            Cantidad = cantidad,
            Observacion = string.IsNullOrEmpty(observacion) ? "Entrada manual" : observacion
        });
        await _db.SaveChangesAsync();

        return ResultadoInventario.Ok($"Se registró la entrada de {cantidad:N0} unidades de \"{producto.Nombre}\".");
    }
}
