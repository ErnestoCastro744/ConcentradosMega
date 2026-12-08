using System.Security.Claims;
using ConcentradosMega.Data;
using ConcentradosMega.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ConcentradosMega.Controllers;

// Endpoints que usa la pantalla "Sin conexión" (ECU-05)
[Authorize(Roles = "Administrador,Vendedor")]
public class SyncController : Controller
{
    private readonly AppDbContext _db;
    private readonly IAntiforgery _antiforgery;
    private readonly SincronizacionService _sync;

    public SyncController(AppDbContext db, IAntiforgery antiforgery, SincronizacionService sync)
    {
        _db = db;
        _antiforgery = antiforgery;
        _sync = sync;
    }

    // Catálogo que el dispositivo guarda para trabajar sin Internet, más el token antifalsificación
    [HttpGet("api/sync/catalogo")]
    public async Task<IActionResult> Catalogo()
    {
        var clientes = await _db.Clientes.AsNoTracking()
            .Where(c => c.Estado)
            .OrderBy(c => c.Nombre)
            .Select(c => new { id = c.Id, texto = c.Nombre + " (" + c.Cedula + ")" })
            .ToListAsync();

        var productos = await _db.Productos.AsNoTracking()
            .Where(p => p.Estado)
            .OrderBy(p => p.Nombre)
            .Select(p => new { id = p.Id, codigo = p.Codigo, nombre = p.Nombre, precio = p.Precio })
            .ToListAsync();

        var token = _antiforgery.GetAndStoreTokens(HttpContext).RequestToken;
        Response.Headers.CacheControl = "no-store";
        return Json(new { token, clientes, productos });
    }

    // Recibe un pedido creado sin conexión
    [HttpPost("api/sync/pedidos")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Recibir([FromBody] SyncPedidoDto dto, [FromServices] BitacoraSolicitud bitacora)
    {
        if (dto is null) return BadRequest();

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier)!;
        var r = await _sync.RecibirAsync(dto, userId);
        bitacora.RegistrarSincronizacion(r.Ok, r.Duplicado, r.PedidoId);
        return Json(new { ok = r.Ok, duplicado = r.Duplicado, pedidoId = r.PedidoId, mensaje = r.Mensaje });
    }
}
