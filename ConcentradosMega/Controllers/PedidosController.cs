using System.Security.Claims;
using ConcentradosMega.Data;
using ConcentradosMega.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ConcentradosMega.Controllers;

public sealed record PedidoFilaVm(int Id, string Cliente, string Vendedor, DateTime Fecha, string Estado, decimal Total);
public sealed record LineaPedidoVm(string Producto, int Cantidad, decimal Precio, decimal Subtotal);
public sealed record AbonoPedidoVm(DateTime Fecha, decimal Monto, string Metodo, string Estado);

public sealed class PedidosIndexVm
{
    public IReadOnlyList<PedidoFilaVm> Pedidos { get; init; } = [];
    public string? Buscar { get; init; }
    public string? Estado { get; init; }
    public int? AntesDe { get; init; }
    public int? Siguiente { get; init; }
}

public sealed class PedidoDetalleVm
{
    public required PedidoFilaVm Pedido { get; init; }
    public bool OrigenLocal { get; init; }
    public string? MotivoAnulacion { get; init; }
    public int? VentaId { get; init; }
    public DateTime? FechaVenta { get; init; }
    public decimal? TotalVenta { get; init; }
    public int? FacturaId { get; init; }
    public int? ConsecutivoFactura { get; init; }
    public DateTime? FechaFactura { get; init; }
    public int? RutaId { get; init; }
    public string? Ruta { get; init; }
    public DateTime? FechaRuta { get; init; }
    public string? EstadoEntrega { get; init; }
    public DateTime? FechaEntrega { get; init; }
    public string? ObservacionEntrega { get; init; }
    public List<LineaPedidoVm> Lineas { get; init; } = [];
    public List<AbonoPedidoVm> Abonos { get; init; } = [];
    public decimal Pagado => Abonos.Where(p => p.Estado == EstadosPago.Aprobado).Sum(p => p.Monto);
    public decimal? Saldo => TotalVenta - Pagado;
    public bool PagoPorConfirmar => Abonos.Any(p => p.Estado == EstadosPago.Pendiente);
}

[Authorize(Roles = Roles.Administrador + "," + Roles.Vendedor)]
public sealed class PedidosController(AppDbContext db) : Controller
{
    private const int TamanoPagina = 30;

    private IQueryable<Pedido> ConsultarPedidos()
    {
        var usuarioId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return db.Pedidos.AsNoTracking()
            .Where(p => User.IsInRole(Roles.Administrador) || p.VendedorId == usuarioId);
    }

    [HttpGet]
    public async Task<IActionResult> Index(string? buscar, string? estado, int? antesDe, CancellationToken cancelacion)
    {
        buscar = string.IsNullOrWhiteSpace(buscar) ? null : buscar.Trim();
        estado = estado is EstadosPedido.Pendiente or EstadosPedido.Confirmado or EstadosPedido.Anulado ? estado : null;
        antesDe = antesDe > 0 ? antesDe : null;
        var consulta = ConsultarPedidos();
        if (buscar is not null)
        {
            if (int.TryParse(buscar.TrimStart('#'), out var numero) && numero > 0)
                consulta = consulta.Where(p => p.Id == numero || p.Cliente!.Cedula.Contains(buscar));
            else
                consulta = consulta.Where(p => p.Cliente!.Nombre.Contains(buscar) || p.Cliente.Cedula.Contains(buscar));
        }

        if (estado is not null) consulta = consulta.Where(p => p.Estado == estado);
        if (antesDe is int limite) consulta = consulta.Where(p => p.Id < limite);

        var pedidos = await consulta.OrderByDescending(p => p.Id).Take(TamanoPagina + 1)
            .Select(p => new PedidoFilaVm(p.Id, p.Cliente!.Nombre, p.Vendedor!.NombreCompleto, p.Fecha, p.Estado, p.Total))
            .ToListAsync(cancelacion);
        var hayMas = pedidos.Count > TamanoPagina;
        if (hayMas) pedidos.RemoveAt(TamanoPagina);

        return View(new PedidosIndexVm
        {
            Buscar = buscar, Estado = estado, AntesDe = antesDe,
            Pedidos = pedidos, Siguiente = hayMas ? pedidos[^1].Id : null
        });
    }

    [HttpGet]
    public async Task<IActionResult> Detalle(int id, CancellationToken cancelacion)
    {
        var detalle = await ConsultarPedidos().Where(p => p.Id == id)
            .Select(p => new PedidoDetalleVm
            {
                Pedido = new PedidoFilaVm(p.Id, p.Cliente!.Nombre, p.Vendedor!.NombreCompleto, p.Fecha, p.Estado, p.Total),
                OrigenLocal = p.OrigenLocal,
                MotivoAnulacion = p.MotivoAnulacion,
                VentaId = (int?)p.Venta!.Id,
                FechaVenta = (DateTime?)p.Venta.Fecha,
                TotalVenta = (decimal?)p.Venta.Total,
                FacturaId = (int?)p.Venta.Factura!.Id,
                ConsecutivoFactura = (int?)p.Venta.Factura.Consecutivo,
                FechaFactura = (DateTime?)p.Venta.Factura.FechaEmision,
                RutaId = (int?)p.RutaPedido!.RutaId,
                Ruta = p.RutaPedido.Ruta!.Nombre,
                FechaRuta = (DateTime?)p.RutaPedido.Ruta.Fecha,
                EstadoEntrega = p.RutaPedido.EstadoEntrega,
                FechaEntrega = p.RutaPedido.FechaEntrega,
                ObservacionEntrega = p.RutaPedido.Observacion,
                Lineas = p.Detalles.OrderBy(d => d.Id)
                    .Select(d => new LineaPedidoVm(d.Producto!.Nombre, d.Cantidad, d.PrecioUnitario, d.Subtotal)).ToList(),
                Abonos = p.Venta.Pagos.OrderBy(g => g.Fecha).ThenBy(g => g.Id)
                    .Select(g => new AbonoPedidoVm(g.Fecha, g.Monto, g.Metodo, g.Estado)).ToList()
            }).AsSplitQuery().SingleOrDefaultAsync(cancelacion);

        return detalle is null ? NotFound() : View(detalle);
    }
}
