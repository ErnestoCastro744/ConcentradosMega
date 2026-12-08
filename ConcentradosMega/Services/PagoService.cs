using System.Data;
using ConcentradosMega.Data;
using ConcentradosMega.Models;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ConcentradosMega.Services;

public class ResultadoPago
{
    public bool Exito { get; init; }
    public string Mensaje { get; init; } = "";
    public int? VentaId { get; init; }
    public static ResultadoPago Ok(string mensaje, int? ventaId = null) =>
        new() { Exito = true, Mensaje = mensaje, VentaId = ventaId };
    public static ResultadoPago Error(string mensaje) => new() { Exito = false, Mensaje = mensaje };
}

public class VentaSaldoVm
{
    public int VentaId { get; set; }
    public int PedidoId { get; set; }
    public DateTime Fecha { get; set; }
    public string Cliente { get; set; } = "";
    public decimal Total { get; set; }
    public decimal Pagado { get; set; }
    public decimal Saldo => Total - Pagado;
}

public class PagosIndexVm
{
    public bool SoloConSaldo { get; init; }
    public List<VentaSaldoVm> Ventas { get; init; } = new();
    public List<PedidoLocalPagoVm> PedidosSinConfirmar { get; init; } = new();
}

public class PedidoLocalPagoVm
{
    public int PedidoId { get; init; }
    public DateTime Fecha { get; init; }
    public string Cliente { get; init; } = "";
    public decimal Total { get; init; }
}

public class DetalleVentaVm
{
    public VentaSaldoVm Venta { get; set; } = new();
    public List<Pago> Pagos { get; set; } = new();
}

public class PagoPendienteVm
{
    public int PagoId { get; set; }
    public int VentaId { get; set; }
    public string Cliente { get; set; } = "";
    public decimal Monto { get; set; }
    public string Metodo { get; set; } = "";
    public string? Referencia { get; set; }
    public DateTime Fecha { get; set; }
}

// Pagos y abonos (ECU-03, RN-10, RN-11)
public class PagoService
{
    public const string Pendiente = "Pendiente";
    public const string Aprobado = "Aprobado";
    public const string Rechazado = "Rechazado";

    public static readonly string[] Metodos = { "Efectivo", "Transferencia", "SINPE" };

    // RN-10: estos medios quedan pendientes hasta que se confirma la recepción.
    private static readonly string[] RequierenAprobacion = { "Transferencia", "SINPE" };

    private readonly AppDbContext _db;

    public PagoService(AppDbContext db) => _db = db;

    // Saldo = total de la venta - pagos APROBADOS
    private async Task<decimal> PagadoAsync(int ventaId) =>
        await _db.Pagos
            .Where(p => p.VentaId == ventaId && p.Estado == Aprobado)
            .SumAsync(p => (decimal?)p.Monto) ?? 0m;

    // RN-02: el Vendedor solo ve las ventas de sus pedidos; el Administrador ve todas
    private IQueryable<VentaSaldoVm> ConsultaVentas(string userId, bool esAdmin) =>
        from v in _db.Ventas.AsNoTracking()
        join p in _db.Pedidos on v.PedidoId equals p.Id
        join c in _db.Clientes on p.ClienteId equals c.Id
        where esAdmin || p.VendedorId == userId
        select new VentaSaldoVm
        {
            VentaId = v.Id,
            PedidoId = p.Id,
            Fecha = v.Fecha,
            Cliente = c.Nombre,
            Total = v.Total,
            Pagado = _db.Pagos
                .Where(g => g.VentaId == v.Id && g.Estado == Aprobado)
                .Sum(g => (decimal?)g.Monto) ?? 0m
        };

    public async Task<List<VentaSaldoVm>> ListarVentasAsync(string userId, bool esAdmin) =>
        await ConsultaVentas(userId, esAdmin).OrderByDescending(v => v.VentaId).ToListAsync();

    private IQueryable<Pedido> PedidosLocales(string userId, bool esAdmin) =>
        _db.Pedidos.Where(p => p.OrigenLocal && (esAdmin || p.VendedorId == userId));

    public Task<bool> EsPedidoSincronizadoAsync(int id, string userId, bool esAdmin) =>
        PedidosLocales(userId, esAdmin).AnyAsync(p => p.Id == id);

    private IQueryable<VentaSaldoVm> VentasPorCobrar(string userId, bool esAdmin) =>
        ConsultaVentas(userId, esAdmin).Where(v => v.Total > v.Pagado);

    public Task<int> ContarVentasPorCobrarAsync(string userId, bool esAdmin) =>
        VentasPorCobrar(userId, esAdmin).CountAsync();

    public async Task<PagosIndexVm> ListarParaPagosAsync(string userId, bool esAdmin, bool soloConSaldo = false)
    {
        if (soloConSaldo)
        {
            return new PagosIndexVm
            {
                SoloConSaldo = true,
                Ventas = await VentasPorCobrar(userId, esAdmin).OrderByDescending(v => v.VentaId).ToListAsync()
            };
        }

        var pendientes = await PedidosLocales(userId, esAdmin).AsNoTracking()
            .Where(p => p.Estado == EstadosPedido.Pendiente && p.Venta == null)
            .OrderByDescending(p => p.Id)
            .Select(p => new PedidoLocalPagoVm
            {
                PedidoId = p.Id,
                Fecha = p.Fecha,
                Cliente = p.Cliente!.Nombre,
                Total = p.Total
            }).ToListAsync();

        return new PagosIndexVm
        {
            Ventas = await ListarVentasAsync(userId, esAdmin),
            PedidosSinConfirmar = pendientes
        };
    }

    public async Task<(int? VentaId, string? Error)> ConfirmarPedidoAsync(int pedidoId, string userId, bool esAdmin)
    {
        var pedidos = _db.Pedidos.Where(p => esAdmin || p.VendedorId == userId);
        try
        {
            await using var transaccion = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var pedido = await pedidos.Include(p => p.Venta).Include(p => p.Detalles)
                .SingleOrDefaultAsync(p => p.Id == pedidoId);
            if (pedido is null) return (null, null);
            if (pedido.Venta is not null) return (pedido.Venta.Id, null);
            if (pedido.Estado != EstadosPedido.Pendiente || pedido.Detalles.Count == 0)
                return (null, "Este pedido no se puede confirmar.");

            var cantidades = pedido.Detalles.GroupBy(d => d.ProductoId)
                .ToDictionary(g => g.Key, g => g.Sum(d => d.Cantidad));
            var ids = cantidades.Keys.ToList();
            var existencias = await InventarioService.ConsultaExistencias(_db)
                .Where(e => ids.Contains(e.ProductoId)).ToListAsync();
            if (existencias.Count != ids.Count)
                return (null, "El pedido contiene productos que ya no están activos.");

            foreach (var existencia in existencias)
            {
                if (existencia.Existencias < cantidades[existencia.ProductoId])
                    return (null, $"No hay existencias suficientes de «{existencia.Nombre}».");
            }

            pedido.Estado = EstadosPedido.Confirmado;
            var venta = new Venta { PedidoId = pedido.Id, Total = pedido.Total };
            _db.Ventas.Add(venta);
            foreach (var (productoId, cantidad) in cantidades)
            {
                _db.MovimientosInventario.Add(new MovimientoInventario
                {
                    ProductoId = productoId,
                    Cantidad = cantidad,
                    PedidoId = pedido.Id,
                    Tipo = TiposMovimiento.Salida,
                    Observacion = $"Salida por pedido #{pedido.Id}"
                });
            }

            await _db.SaveChangesAsync();
            await transaccion.CommitAsync();
            return (venta.Id, null);
        }
        catch (DbUpdateException)
        {
            // RN-09: si otra solicitud confirmó el pedido, reutiliza la misma venta.
            _db.ChangeTracker.Clear();
            var ventaId = await pedidos.Where(p => p.Id == pedidoId && p.Venta != null)
                .Select(p => (int?)p.Venta!.Id).SingleOrDefaultAsync();
            return ventaId.HasValue
                ? (ventaId, null)
                : (null, "No se pudo confirmar el pedido. Intente de nuevo.");
        }
    }

    public async Task<DetalleVentaVm?> ObtenerVentaAsync(int ventaId, string userId, bool esAdmin)
    {
        var venta = await ConsultaVentas(userId, esAdmin).FirstOrDefaultAsync(v => v.VentaId == ventaId);
        if (venta is null) return null;

        var pagos = await _db.Pagos.AsNoTracking()
            .Where(p => p.VentaId == ventaId)
            .OrderByDescending(p => p.Fecha)
            .ToListAsync();

        return new DetalleVentaVm { Venta = venta, Pagos = pagos };
    }

    private IQueryable<Pago> ConsultaPagosAccesibles(string userId, bool esAdmin) =>
        _db.Pagos.Where(p => esAdmin || p.Venta!.Pedido!.VendedorId == userId);

    public async Task<List<PagoPendienteVm>> ListarPendientesAsync(string userId, bool esAdmin, int? ventaId = null) =>
        await (from g in ConsultaPagosAccesibles(userId, esAdmin).AsNoTracking()
               where g.Estado == Pendiente && (ventaId == null || g.VentaId == ventaId)
               join v in _db.Ventas on g.VentaId equals v.Id
               join p in _db.Pedidos on v.PedidoId equals p.Id
               join c in _db.Clientes on p.ClienteId equals c.Id
               orderby g.Fecha
               select new PagoPendienteVm
               {
                   PagoId = g.Id,
                   VentaId = v.Id,
                   Cliente = c.Nombre,
                   Monto = g.Monto,
                   Metodo = g.Metodo,
                   Referencia = g.Referencia,
                   Fecha = g.Fecha
               }).ToListAsync();

    public async Task<ResultadoPago> RegistrarAsync(int ventaId, decimal monto, string metodo, string? referencia)
    {
        var venta = await _db.Ventas.AsNoTracking().FirstOrDefaultAsync(v => v.Id == ventaId);
        if (venta is null) return ResultadoPago.Error("La venta no existe.");

        // RN-11
        if (monto <= 0) return ResultadoPago.Error("El monto debe ser mayor a cero.");
        if (!Metodos.Contains(metodo)) return ResultadoPago.Error("Método de pago no válido.");

        referencia = referencia?.Trim();
        var requiereAprobacion = RequierenAprobacion.Contains(metodo);
        if (requiereAprobacion && string.IsNullOrEmpty(referencia))
            return ResultadoPago.Error($"El pago por {metodo} requiere número de referencia.");

        await using var transaccion = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var saldo = venta.Total - await PagadoAsync(ventaId);
        if (saldo <= 0) return ResultadoPago.Error("La venta ya está pagada por completo.");
        if (monto > saldo) return ResultadoPago.Error($"El monto supera el saldo pendiente (₡{saldo:N2}).");

        var pago = new Pago
        {
            VentaId = ventaId,
            Monto = monto,
            Metodo = metodo,
            Referencia = string.IsNullOrEmpty(referencia) ? null : referencia,
            Estado = requiereAprobacion ? Pendiente : Aprobado,
            Fecha = DateTime.Now
        };
        _db.Pagos.Add(pago);
        if (!await GuardarPagoAsync(transaccion))
            return ResultadoPago.Error("Otro cambio afectó el saldo. Revise la venta e intente de nuevo.");

        return ResultadoPago.Ok(requiereAprobacion
            ? "Pago registrado. Queda pendiente de aprobación y aún no reduce el saldo."
            : "Pago registrado y aplicado al saldo.");
    }

    // El vendedor confirma pagos de sus ventas. El rechazo está reservado al administrador.
    public async Task<ResultadoPago?> ResolverAsync(int pagoId, bool aprobar, string userId, bool esAdmin)
    {
        if (!aprobar && !esAdmin) return null;

        await using var transaccion = await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var pago = await ConsultaPagosAccesibles(userId, esAdmin).FirstOrDefaultAsync(p => p.Id == pagoId);
        if (pago is null) return null;
        if (pago.Estado != Pendiente) return ResultadoPago.Error("El pago ya fue resuelto.");

        decimal saldoActualizado = 0;
        if (aprobar)
        {
            var venta = await _db.Ventas.AsNoTracking().FirstAsync(v => v.Id == pago.VentaId);
            var saldo = venta.Total - await PagadoAsync(pago.VentaId);
            if (pago.Monto > saldo)
                return ResultadoPago.Error($"No se puede aprobar: el monto supera el saldo actual (₡{saldo:N2}).");
            saldoActualizado = saldo - pago.Monto;
        }

        pago.Estado = aprobar ? Aprobado : Rechazado;
        if (!await GuardarPagoAsync(transaccion))
            return ResultadoPago.Error("Otro cambio afectó el saldo. Revise la venta e intente de nuevo.");

        return ResultadoPago.Ok(aprobar
            ? $"Pago confirmado. Saldo actualizado: ₡{saldoActualizado:N2}."
            : "Pago rechazado.", pago.VentaId);
    }

    private async Task<bool> GuardarPagoAsync(IDbContextTransaction transaccion)
    {
        try
        {
            await _db.SaveChangesAsync();
            await transaccion.CommitAsync();
            return true;
        }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 1205 })
        {
            // SQL Server canceló la transacción por un bloqueo entre operaciones simultáneas.
            _db.ChangeTracker.Clear();
            return false;
        }
    }
}
