using System.Security.Claims;
using ConcentradosMega.Models;
using ConcentradosMega.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ConcentradosMega.Controllers;

[Authorize(Roles = "Administrador,Vendedor")]
public class PedidosController : Controller
{
    private readonly PedidoService _pedidos;

    public PedidosController(PedidoService pedidos) => _pedidos = pedidos;

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;
    private bool EsAdmin => User.IsInRole("Administrador");

    public async Task<IActionResult> Index(string? estado)
    {
        ViewBag.Estado = estado;
        return View(await _pedidos.ListarAsync(UserId, EsAdmin, estado));
    }

    public async Task<IActionResult> Detalle(int id)
    {
        var vm = await _pedidos.ObtenerAsync(id, UserId, EsAdmin);
        return vm is null ? NotFound() : View(vm);
    }

    public async Task<IActionResult> Create() =>
        View("Formulario", await _pedidos.FormularioAsync(null, null, null));

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(int clienteId, Dictionary<int, int> cantidades)
    {
        var r = await _pedidos.CrearAsync(clienteId, cantidades, UserId);
        if (!r.Exito)
        {
            ViewData["Error"] = r.Mensaje;
            return View("Formulario", await _pedidos.FormularioAsync(null, clienteId, cantidades));
        }

        TempData["Ok"] = r.Mensaje;
        return RedirectToAction(nameof(Detalle), new { id = r.Id });
    }

    public async Task<IActionResult> Edit(int id)
    {
        var vm = await _pedidos.ObtenerAsync(id, UserId, EsAdmin);
        if (vm is null) return NotFound();

        if (vm.Estado != EstadosPedido.Pendiente)
        {
            TempData["Error"] = "Solo se pueden editar pedidos en estado Pendiente.";
            return RedirectToAction(nameof(Detalle), new { id });
        }

        return View("Formulario", await _pedidos.FormularioAsync(id, vm.ClienteId, null));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(int id, int clienteId, Dictionary<int, int> cantidades)
    {
        var r = await _pedidos.EditarAsync(id, clienteId, cantidades, UserId, EsAdmin);
        if (!r.Exito)
        {
            ViewData["Error"] = r.Mensaje;
            return View("Formulario", await _pedidos.FormularioAsync(id, clienteId, cantidades));
        }

        TempData["Ok"] = r.Mensaje;
        return RedirectToAction(nameof(Detalle), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirmar(int id)
    {
        var r = await _pedidos.ConfirmarAsync(id, UserId, EsAdmin);
        TempData[r.Exito ? "Ok" : "Error"] = r.Mensaje;
        return RedirectToAction(nameof(Detalle), new { id });
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Anular(int id, string? motivo)
    {
        var r = await _pedidos.AnularAsync(id, motivo, UserId, EsAdmin);
        TempData[r.Exito ? "Ok" : "Error"] = r.Mensaje;
        return RedirectToAction(nameof(Detalle), new { id });
    }
}
