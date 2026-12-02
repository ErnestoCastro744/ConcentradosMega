using System.Security.Claims;
using ConcentradosMega.Models;
using ConcentradosMega.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ConcentradosMega.Controllers;

[Authorize(Roles = "Administrador,Vendedor")]
public class PagosController : Controller
{
    private readonly PagoService _pagos;

    public PagosController(PagoService pagos) => _pagos = pagos;

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private bool EsAdmin => User.IsInRole("Administrador");

    public async Task<IActionResult> Index(int? pedidoSincronizado, bool soloConSaldo)
    {
        var pagos = await _pagos.ListarParaPagosAsync(UserId, EsAdmin, soloConSaldo);
        if (pedidoSincronizado is int id && await _pagos.EsPedidoSincronizadoAsync(id, UserId, EsAdmin))
            ViewData["PedidoSincronizado"] = id;
        return View(pagos);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmarPedido(int pedidoId, bool desdePedido, [FromServices] BitacoraSolicitud bitacora)
    {
        var (ventaId, error) = await _pagos.ConfirmarPedidoAsync(pedidoId, UserId, EsAdmin);
        if (ventaId is int id)
        {
            if (!desdePedido) return RedirectToAction(nameof(Venta), new { id });
            TempData["PagoOk"] = $"Pedido confirmado. Venta #{id} disponible para registrar abonos.";
            return RedirectToAction("Detalle", "Pedidos", new { id = pedidoId });
        }
        if (error is null) return NotFound();

        bitacora.MarcarRechazo();
        TempData["PagoError"] = error;
        return desdePedido
            ? RedirectToAction("Detalle", "Pedidos", new { id = pedidoId })
            : RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Venta(int id)
    {
        var vm = await _pagos.ObtenerVentaAsync(id, UserId, EsAdmin);
        if (vm is null) return NotFound();
        return View(vm);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Registrar(int ventaId, decimal monto, string metodo, string? referencia, [FromServices] BitacoraSolicitud bitacora)
    {
        // RN-02: solo se registra sobre ventas a las que el usuario tiene acceso
        if (await _pagos.ObtenerVentaAsync(ventaId, UserId, EsAdmin) is null) return NotFound();

        var r = await _pagos.RegistrarAsync(ventaId, monto, metodo, referencia);
        if (!r.Exito) bitacora.MarcarRechazo();
        if (r.Exito && metodo == MetodosPago.Efectivo) TempData["SaldoActualizado"] = true;
        TempData[r.Exito ? "PagoOk" : "PagoError"] = r.Mensaje;
        return RedirectToAction(nameof(Venta), new { id = ventaId });
    }

    [HttpGet]
    public async Task<IActionResult> Pendientes(int? ventaId)
    {
        if (ventaId is int id && await _pagos.ObtenerVentaAsync(id, UserId, EsAdmin) is null)
            return NotFound();

        ViewData["VentaId"] = ventaId;
        return View(await _pagos.ListarPendientesAsync(UserId, EsAdmin, ventaId));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Resolver(int id, bool? aprobar, int? ventaId, [FromServices] BitacoraSolicitud bitacora)
    {
        if (!ModelState.IsValid || aprobar is null) return BadRequest();
        if (!aprobar.Value && !EsAdmin) return Forbid();

        var r = await _pagos.ResolverAsync(id, aprobar.Value, UserId, EsAdmin);
        if (r is null) return NotFound();
        if (!r.Exito) bitacora.MarcarRechazo();
        TempData[r.Exito ? "PagoOk" : "PagoError"] = r.Mensaje;
        if (r.Exito && aprobar.Value)
        {
            TempData["SaldoActualizado"] = true;
            if (ventaId is not null) return RedirectToAction(nameof(Venta), new { id = r.VentaId });
        }

        return RedirectToAction(nameof(Pendientes), new { ventaId });
    }
}
