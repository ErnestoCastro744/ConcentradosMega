using System.Data;
using ConcentradosMega.Data;
using ConcentradosMega.Models;
using Microsoft.EntityFrameworkCore;

namespace ConcentradosMega.Services;

public class ResultadoPedido
{
    public bool Exito { get; init; }
    public string Mensaje { get; init; } = "";
    public int Id { get; init; }
    public static ResultadoPedido Ok(string mensaje, int id = 0) => new() { Exito = true, Mensaje = mensaje, Id = id };
    public static ResultadoPedido Error(string mensaje) => new() { Exito = false, Mensaje = mensaje };
}

public class PedidoListaVm
{
    public int Id { get; set; }
    public DateTime Fecha { get; set; }
    public string Cliente { get; set; } = "";
    public string Estado { get; set; } = "";
    public decimal Total { get; set; }
    public bool OrigenLocal { get; set; }
}

public class LineaPedidoVm
{
    public string Codigo { get; set; } = "";
    public string Producto { get; set; } = "";
    public int Cantidad { get; set; }
    public decimal PrecioUnitario { get; set; }
    public decimal Subtotal { get; set; }
}

public class PedidoDetalleVm
{
    public int Id { get; set; }
    public DateTime Fecha { get; set; }
    public int ClienteId { get; set; }
    public string Cliente { get; set; } = "";
    public string Estado { get; set; } = "";
    public decimal Total { get; set; }
    public string? MotivoAnulacion { get; set; }
    public bool OrigenLocal { get; set; }
    public int? VentaId { get; set; }
    public List<LineaPedidoVm> Lineas { get; set; } = new();
}

public class ClienteOpcionVm
{
    public int Id { get; set; }
    public string Texto { get; set; } = "";
}

public class LineaFormVm
{
    public int ProductoId { get; set; }
    public string Codigo { get; set; } = "";
    public string Nombre { get; set; } = "";
    public decimal Precio { get; set; }
    public int Existencias { get; set; }
    public int Cantidad { get; set; }
}

public class PedidoFormVm
{
    public int? PedidoId { get; set; }
    public int ClienteId { get; set; }
    public List<ClienteOpcionVm> Clientes { get; set; } = new();
    public List<LineaFormVm> Lineas { get; set; } = new();
}

// Pedidos y ventas (ECU-01). RN-02, RN-04, RN-05, RN-06, RN-07, RN-08, RN-09
public class PedidoService
{
    private const string Anulado = "Anulado";
    private const int CantidadMaxima = 10000;

    private readonly AppDbContext _db;

    public PedidoService(AppDbContext db) => _db = db;

    // RN-02: el Vendedor solo accede a sus pedidos; el Administrador, a todos
    private IQueryable<Pedido> Acceso(string userId, bool esAdmin) =>
        _db.Pedidos.Where(p => esAdmin || p.VendedorId == userId);

    // Existencias = entradas - salidas
    private async Task<Dictionary<int, int>> ExistenciasAsync(List<int>? ids)
    {
        var q = _db.MovimientosInventario.AsQueryable();
        if (ids is not null) q = q.Where(m => ids.Contains(m.ProductoId));

        return await q.GroupBy(m => m.ProductoId)
            .Select(g => new
            {
                Id = g.Key,
                Saldo = g.Sum(m => m.Tipo == TiposMovimiento.Entrada ? m.Cantidad : -m.Cantidad)
            })
            .ToDictionaryAsync(x => x.Id, x => x.Saldo);
    }

    public async Task<List<PedidoListaVm>> ListarAsync(string userId, bool esAdmin, string? estado)
    {
        var q = Acceso(userId, esAdmin).AsNoTracking();
        if (!string.IsNullOrEmpty(estado)) q = q.Where(p => p.Estado == estado);

        return await (from p in q
                      join c in _db.Clientes on p.ClienteId equals c.Id
                      orderby p.Fecha descending
                      select new PedidoListaVm
                      {
                          Id = p.Id,
                          Fecha = p.Fecha,
                          Cliente = c.Nombre,
                          Estado = p.Estado,
                          Total = p.Total,
                          OrigenLocal = p.OrigenLocal
                      }).ToListAsync();
    }

    public async Task<PedidoDetalleVm?> ObtenerAsync(int id, string userId, bool esAdmin)
    {
        var vm = await (from p in Acceso(userId, esAdmin).AsNoTracking()
                        where p.Id == id
                        join c in _db.Clientes on p.ClienteId equals c.Id
                        select new PedidoDetalleVm
                        {
                            Id = p.Id,
                            Fecha = p.Fecha,
                            ClienteId = c.Id,
                            Cliente = c.Nombre,
                            Estado = p.Estado,
                            Total = p.Total,
                            MotivoAnulacion = p.MotivoAnulacion,
                            OrigenLocal = p.OrigenLocal
                        }).FirstOrDefaultAsync();
        if (vm is null) return null;

        vm.Lineas = await (from d in _db.Set<DetallePedido>().AsNoTracking()
                           where d.PedidoId == id
                           join pr in _db.Productos on d.ProductoId equals pr.Id
                           orderby pr.Nombre
                           select new LineaPedidoVm
                           {
                               Codigo = pr.Codigo,
                               Producto = pr.Nombre,
                               Cantidad = d.Cantidad,
                               PrecioUnitario = d.PrecioUnitario,
                               Subtotal = d.Subtotal
                           }).ToListAsync();

        vm.VentaId = await _db.Ventas.Where(v => v.PedidoId == id).Select(v => (int?)v.Id).FirstOrDefaultAsync();
        return vm;
    }

    // Datos del formulario de nuevo pedido o edición
    public async Task<PedidoFormVm> FormularioAsync(int? pedidoId, int? clienteId, Dictionary<int, int>? cantidades)
    {
        if (cantidades is null && pedidoId is not null)
        {
            cantidades = await _db.Set<DetallePedido>()
                .Where(d => d.PedidoId == pedidoId)
                .ToDictionaryAsync(d => d.ProductoId, d => d.Cantidad);
        }
        cantidades ??= new Dictionary<int, int>();

        var existencias = await ExistenciasAsync(null);

        var clientes = await _db.Clientes.AsNoTracking()
            .Where(c => c.Estado)
            .OrderBy(c => c.Nombre)
            .Select(c => new ClienteOpcionVm { Id = c.Id, Texto = c.Nombre + " (" + c.Cedula + ")" })
            .ToListAsync();

        var productos = await _db.Productos.AsNoTracking()
            .Where(p => p.Estado)
            .OrderBy(p => p.Nombre)
            .ToListAsync();

        return new PedidoFormVm
        {
            PedidoId = pedidoId,
            ClienteId = clienteId ?? 0,
            Clientes = clientes,
            Lineas = productos.Select(p => new LineaFormVm
            {
                ProductoId = p.Id,
                Codigo = p.Codigo,
                Nombre = p.Nombre,
                Precio = p.Precio,
                Existencias = existencias.GetValueOrDefault(p.Id),
                Cantidad = cantidades.GetValueOrDefault(p.Id)
            }).ToList()
        };
    }

    private async Task<(string? Error, Dictionary<int, Producto> Productos, Dictionary<int, int> Lineas)>
        ValidarEntradaAsync(int clienteId, Dictionary<int, int>? cantidades)
    {
        var vacio = new Dictionary<int, Producto>();
        var lineas = (cantidades ?? new Dictionary<int, int>())
            .Where(kv => kv.Value > 0)
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        if (!await _db.Clientes.AnyAsync(c => c.Id == clienteId && c.Estado))
            return ("Seleccione un cliente activo.", vacio, lineas);

        if (lineas.Count == 0)
            return ("Agregue al menos un producto con cantidad mayor a cero.", vacio, lineas);

        if (lineas.Values.Any(v => v > CantidadMaxima))
            return ($"La cantidad máxima por producto es {CantidadMaxima:N0}.", vacio, lineas);

        var ids = lineas.Keys.ToList();
        var productos = await _db.Productos.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);

        // RN-04: solo productos activos
        if (productos.Count != ids.Count || productos.Values.Any(p => !p.Estado))
            return ("Hay productos que no existen o están desactivados.", vacio, lineas);

        return (null, productos, lineas);
    }

    public async Task<ResultadoPedido> CrearAsync(int clienteId, Dictionary<int, int>? cantidades, string userId)
    {
        var (error, productos, lineas) = await ValidarEntradaAsync(clienteId, cantidades);
        if (error is not null) return ResultadoPedido.Error(error);

        var pedido = new Pedido
        {
            ClienteId = clienteId,
            VendedorId = userId,
            Estado = EstadosPedido.Pendiente,
            Guid = System.Guid.NewGuid()
        };

        // RN-07: el precio se congela al registrar el pedido
        foreach (var (productoId, cantidad) in lineas)
        {
            var precio = productos[productoId].Precio;
            pedido.Detalles.Add(new DetallePedido
            {
                ProductoId = productoId,
                Cantidad = cantidad,
                PrecioUnitario = precio,
                Subtotal = precio * cantidad
            });
        }
        pedido.Total = pedido.Detalles.Sum(d => d.Subtotal);

        _db.Pedidos.Add(pedido);
        await _db.SaveChangesAsync();
        return ResultadoPedido.Ok($"Pedido #{pedido.Id} registrado como Pendiente.", pedido.Id);
    }

    // RN-08: solo se edita en estado Pendiente
    public async Task<ResultadoPedido> EditarAsync(int id, int clienteId, Dictionary<int, int>? cantidades,
        string userId, bool esAdmin)
    {
        var pedido = await Acceso(userId, esAdmin).Include(p => p.Detalles).FirstOrDefaultAsync(p => p.Id == id);
        if (pedido is null) return ResultadoPedido.Error("El pedido no existe.");
        if (pedido.Estado != EstadosPedido.Pendiente)
            return ResultadoPedido.Error("Solo se pueden editar pedidos en estado Pendiente.");

        var (error, productos, lineas) = await ValidarEntradaAsync(clienteId, cantidades);
        if (error is not null) return ResultadoPedido.Error(error);

        pedido.ClienteId = clienteId;
        var existentes = pedido.Detalles.ToList();

        foreach (var d in existentes.Where(d => !lineas.ContainsKey(d.ProductoId)))
        {
            pedido.Detalles.Remove(d);
            _db.Set<DetallePedido>().Remove(d);
        }

        foreach (var (productoId, cantidad) in lineas)
        {
            var detalle = existentes.FirstOrDefault(d => d.ProductoId == productoId);
            if (detalle is null)
            {
                var precio = productos[productoId].Precio;
                pedido.Detalles.Add(new DetallePedido
                {
                    ProductoId = productoId,
                    Cantidad = cantidad,
                    PrecioUnitario = precio,
                    Subtotal = precio * cantidad
                });
            }
            else
            {
                // las líneas que ya estaban conservan su precio congelado (RN-07)
                detalle.Cantidad = cantidad;
                detalle.Subtotal = detalle.PrecioUnitario * cantidad;
            }
        }

        pedido.Total = pedido.Detalles.Sum(d => d.Subtotal);
        await _db.SaveChangesAsync();
        return ResultadoPedido.Ok($"Pedido #{pedido.Id} actualizado.", pedido.Id);
    }

    // Confirmar: valida existencias (RN-05), crea una sola venta (RN-09)
    // y registra una sola salida de inventario por producto (RN-06), todo en una transacción.
    public async Task<ResultadoPedido> ConfirmarAsync(int id, string userId, bool esAdmin)
    {
        try
        {
            await using var tx = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);

            var pedido = await Acceso(userId, esAdmin).Include(p => p.Detalles).FirstOrDefaultAsync(p => p.Id == id);
            if (pedido is null) return ResultadoPedido.Error("El pedido no existe.");
            if (pedido.Estado != EstadosPedido.Pendiente)
                return ResultadoPedido.Error($"El pedido está {pedido.Estado} y no se puede confirmar.");
            if (!pedido.Detalles.Any())
                return ResultadoPedido.Error("El pedido no tiene productos.");

            var ids = pedido.Detalles.Select(d => d.ProductoId).ToList();
            var productos = await _db.Productos.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
            var existencias = await ExistenciasAsync(ids);

            var problemas = new List<string>();
            foreach (var d in pedido.Detalles)
            {
                if (!productos.TryGetValue(d.ProductoId, out var producto) || !producto.Estado)
                {
                    problemas.Add($"{(producto?.Nombre ?? "Producto " + d.ProductoId)} está desactivado");
                    continue;
                }
                var disponible = existencias.GetValueOrDefault(d.ProductoId);
                if (disponible < d.Cantidad)
                    problemas.Add($"{producto.Nombre} (disponible {disponible}, solicitado {d.Cantidad})");
            }
            if (problemas.Count > 0)
                return ResultadoPedido.Error("No se puede confirmar. Existencias insuficientes o productos no disponibles: "
                    + string.Join("; ", problemas) + ".");

            pedido.Estado = EstadosPedido.Confirmado;

            var venta = new Venta { PedidoId = pedido.Id, Total = pedido.Total };
            _db.Ventas.Add(venta);

            foreach (var d in pedido.Detalles)
            {
                _db.MovimientosInventario.Add(new MovimientoInventario
                {
                    ProductoId = d.ProductoId,
                    Tipo = TiposMovimiento.Salida,
                    Cantidad = d.Cantidad,
                    PedidoId = pedido.Id,
                    Observacion = $"Salida por pedido #{pedido.Id}"
                });
            }

            await _db.SaveChangesAsync();
            await tx.CommitAsync();
            return ResultadoPedido.Ok($"Pedido #{pedido.Id} confirmado. Se creó la venta #{venta.Id}.", venta.Id);
        }
        catch (DbUpdateException)
        {
            // Los índices UNIQUE de Venta.PedidoId (RN-09) y de la salida de inventario (RN-06)
            // rechazan una segunda confirmación simultánea.
            return ResultadoPedido.Error("El pedido ya fue confirmado por otro usuario. Actualice la página.");
        }
    }

    // RN-08: anular exige motivo y solo aplica a pedidos Pendientes
    public async Task<ResultadoPedido> AnularAsync(int id, string? motivo, string userId, bool esAdmin)
    {
        motivo = motivo?.Trim();
        if (string.IsNullOrEmpty(motivo)) return ResultadoPedido.Error("El motivo de anulación es obligatorio.");
        if (motivo.Length > 250) return ResultadoPedido.Error("El motivo no puede superar los 250 caracteres.");

        var pedido = await Acceso(userId, esAdmin).FirstOrDefaultAsync(p => p.Id == id);
        if (pedido is null) return ResultadoPedido.Error("El pedido no existe.");
        if (pedido.Estado != EstadosPedido.Pendiente)
            return ResultadoPedido.Error("Solo se pueden anular pedidos en estado Pendiente.");

        pedido.Estado = Anulado;
        pedido.MotivoAnulacion = motivo;
        await _db.SaveChangesAsync();
        return ResultadoPedido.Ok($"Pedido #{pedido.Id} anulado.", pedido.Id);
    }
}
