using System.Security.Claims;
using ConcentradosMega.Models;
using ConcentradosMega.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ConcentradosMega.Controllers;

// Consulta de existencias para Administrador y Vendedor.
// Solo el Administrador registra entradas manuales.
[Authorize(Roles = "Administrador,Vendedor")]
public class InventarioController : Controller
{
    private readonly InventarioService _inventario;

    public InventarioController(InventarioService inventario) => _inventario = inventario;

    public async Task<IActionResult> Index(string? q, bool soloAlertas = false)
    {
        ViewBag.Q = q;
        ViewBag.SoloAlertas = soloAlertas;
        ViewBag.EsAdmin = User.IsInRole("Administrador");
        ViewBag.Alertas = (await _inventario.ListarAsync(null, true)).Count;
        return View(await _inventario.ListarAsync(q, soloAlertas));
    }

    [HttpGet]
    public async Task<IActionResult> Compras(bool menos, CancellationToken cancelacion)
    {
        var esAdmin = User.IsInRole(Roles.Administrador);
        ViewData["Menos"] = menos;
        ViewData["EsAdmin"] = esAdmin;
        return View(await _inventario.ListarComprasPorProductoAsync(
            User.FindFirstValue(ClaimTypes.NameIdentifier)!, esAdmin, menos, cancelacion));
    }

    public async Task<IActionResult> Movimientos(int id)
    {
        var producto = await _inventario.ObtenerAsync(id);
        if (producto is null) return NotFound();

        ViewBag.Producto = producto;
        return View(await _inventario.MovimientosAsync(id));
    }

    [Authorize(Roles = "Administrador")]
    public async Task<IActionResult> Entrada(int id)
    {
        var producto = await _inventario.ObtenerAsync(id);
        return producto is null ? NotFound() : View(producto);
    }

    [Authorize(Roles = "Administrador")]
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Entrada(int id, int cantidad, string? observacion)
    {
        var r = await _inventario.RegistrarEntradaAsync(id, cantidad, observacion);
        if (!r.Exito)
        {
            ViewData["Error"] = r.Mensaje;
            var producto = await _inventario.ObtenerAsync(id);
            return producto is null ? NotFound() : View(producto);
        }

        TempData["Ok"] = r.Mensaje;
        return RedirectToAction(nameof(Index));
    }
}
