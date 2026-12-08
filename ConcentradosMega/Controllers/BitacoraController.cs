using ConcentradosMega.Data;
using ConcentradosMega.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace ConcentradosMega.Controllers;

public sealed class BitacoraVm
{
    public string? UsuarioId { get; init; }
    public long? AntesDe { get; init; }
    public long? Siguiente { get; init; }
    public List<SelectListItem> Empleados { get; init; } = new();
    public List<RegistroBitacora> Registros { get; init; } = new();
}

[Authorize(Roles = Roles.Administrador)]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class BitacoraController(AppDbContext db) : Controller
{
    private const int TamanoPagina = 50;

    [HttpGet]
    public async Task<IActionResult> Index(string? usuarioId, long? antesDe, CancellationToken cancelacion)
    {
        usuarioId = string.IsNullOrWhiteSpace(usuarioId) ? null : usuarioId;
        antesDe = antesDe > 0 ? antesDe : null;
        var consulta = db.RegistrosBitacora.AsNoTracking();
        if (usuarioId is not null) consulta = consulta.Where(r => r.UsuarioId == usuarioId);
        if (antesDe is long limite) consulta = consulta.Where(r => r.Id < limite);

        var registros = await consulta.OrderByDescending(r => r.Id)
            .Take(TamanoPagina + 1).ToListAsync(cancelacion);
        var hayMas = registros.Count > TamanoPagina;
        if (hayMas) registros.RemoveAt(TamanoPagina);

        var empleados = await db.Users.AsNoTracking()
            .OrderBy(u => u.NombreCompleto).ThenBy(u => u.UserName)
            .Select(u => new SelectListItem
            {
                Text = u.NombreCompleto + " (" + u.UserName + ")",
                Value = u.Id
            }).ToListAsync(cancelacion);

        return View(new BitacoraVm
        {
            UsuarioId = usuarioId,
            AntesDe = antesDe,
            Siguiente = hayMas ? registros[^1].Id : null,
            Empleados = empleados,
            Registros = registros
        });
    }
}
