using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using ConcentradosMega.Models;
using ConcentradosMega.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ConcentradosMega.Controllers;

public class UsuarioFilaVm
{
    public string Id { get; set; } = "";
    public string Nombre { get; set; } = "";
    public string Correo { get; set; } = "";
    public string Rol { get; set; } = "";
    public bool Activo { get; set; }
    public bool EsActual { get; set; }
}

public class UsuarioCrearVm
{
    [Required(ErrorMessage = "El nombre es obligatorio.")]
    [StringLength(100, ErrorMessage = "El nombre no puede superar los 100 caracteres.")]
    [Display(Name = "Nombre completo")]
    public string NombreCompleto { get; set; } = "";

    [Required(ErrorMessage = "El correo es obligatorio.")]
    [EmailAddress(ErrorMessage = "El correo no tiene un formato válido.")]
    [StringLength(256, ErrorMessage = "El correo es demasiado largo.")]
    [Display(Name = "Correo electrónico")]
    public string Correo { get; set; } = "";

    [Required(ErrorMessage = "Seleccione un rol.")]
    public string Rol { get; set; } = "";

    [Required(ErrorMessage = "La contraseña es obligatoria.")]
    [DataType(DataType.Password)]
    [Display(Name = "Contraseña")]
    public string Contrasena { get; set; } = "";

    [DataType(DataType.Password)]
    [Compare(nameof(Contrasena), ErrorMessage = "Las contraseñas no coinciden.")]
    [Display(Name = "Confirmar contraseña")]
    public string ConfirmarContrasena { get; set; } = "";
}

// Gestión de empleados: solo el Administrador crea usuarios y los activa o desactiva.
[Authorize(Roles = "Administrador")]
public class UsuariosController : Controller
{
    private readonly UserManager<Usuario> _userManager;

    public UsuariosController(UserManager<Usuario> userManager) => _userManager = userManager;

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index()
    {
        var usuarios = await _userManager.Users.AsNoTracking().OrderBy(u => u.NombreCompleto).ToListAsync();

        var filas = new List<UsuarioFilaVm>();
        foreach (var u in usuarios)
        {
            var roles = await _userManager.GetRolesAsync(u);
            filas.Add(new UsuarioFilaVm
            {
                Id = u.Id,
                Nombre = u.NombreCompleto,
                Correo = u.Email ?? u.UserName ?? "",
                Rol = string.Join(", ", roles),
                Activo = u.Activo,
                EsActual = u.Id == UserId
            });
        }

        return View(filas);
    }

    public IActionResult Create()
    {
        ViewBag.Roles = Roles.Todos;
        return View(new UsuarioCrearVm());
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(UsuarioCrearVm vm)
    {
        ViewBag.Roles = Roles.Todos;
        vm.Correo = (vm.Correo ?? "").Trim();

        if (!string.IsNullOrEmpty(vm.Rol) && !Roles.Todos.Contains(vm.Rol))
            ModelState.AddModelError(nameof(vm.Rol), "El rol seleccionado no es válido.");

        if (ModelState.IsValid && await _userManager.FindByEmailAsync(vm.Correo) is not null)
            ModelState.AddModelError(nameof(vm.Correo), "Ya existe un usuario con ese correo.");

        if (!ModelState.IsValid) return View(vm);

        var usuario = new Usuario
        {
            UserName = vm.Correo,
            Email = vm.Correo,
            EmailConfirmed = true,
            NombreCompleto = vm.NombreCompleto.Trim(),
            Activo = true
        };

        var creado = await _userManager.CreateAsync(usuario, vm.Contrasena);
        if (!creado.Succeeded)
        {
            foreach (var e in creado.Errors)
                ModelState.AddModelError(nameof(vm.Contrasena), Traducir(e));
            return View(vm);
        }

        var conRol = await _userManager.AddToRoleAsync(usuario, vm.Rol);
        if (!conRol.Succeeded)
        {
            // no se deja un usuario sin rol
            await _userManager.DeleteAsync(usuario);
            ModelState.AddModelError(nameof(vm.Rol), "No se pudo asignar el rol. Intente de nuevo.");
            return View(vm);
        }

        TempData["Ok"] = $"Empleado \"{usuario.NombreCompleto}\" creado con el rol {vm.Rol}.";
        return RedirectToAction(nameof(Index));
    }

    // Activar o desactivar. Un usuario desactivado no puede iniciar sesión.
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CambiarEstado(string id, [FromServices] BitacoraSolicitud bitacora)
    {
        var usuario = await _userManager.FindByIdAsync(id);
        if (usuario is null) return NotFound();

        if (usuario.Activo)
        {
            if (usuario.Id == UserId)
            {
                bitacora.MarcarRechazo();
                TempData["Error"] = "No puede desactivar su propia cuenta.";
                return RedirectToAction(nameof(Index));
            }

            // siempre debe quedar al menos un Administrador activo
            if (await _userManager.IsInRoleAsync(usuario, "Administrador"))
            {
                var admins = await _userManager.GetUsersInRoleAsync("Administrador");
                if (!admins.Any(a => a.Activo && a.Id != usuario.Id))
                {
                    bitacora.MarcarRechazo();
                    TempData["Error"] = "No se puede desactivar al único Administrador activo.";
                    return RedirectToAction(nameof(Index));
                }
            }

            usuario.Activo = false;
            // el bloqueo impide el inicio de sesión; el sello de seguridad cierra las sesiones abiertas
            await _userManager.SetLockoutEnabledAsync(usuario, true);
            await _userManager.SetLockoutEndDateAsync(usuario, DateTimeOffset.MaxValue);
            await _userManager.UpdateSecurityStampAsync(usuario);
            await _userManager.UpdateAsync(usuario);

            TempData["Ok"] = $"Usuario \"{usuario.NombreCompleto}\" desactivado: ya no puede iniciar sesión.";
        }
        else
        {
            usuario.Activo = true;
            await _userManager.SetLockoutEndDateAsync(usuario, null);
            await _userManager.ResetAccessFailedCountAsync(usuario);
            await _userManager.UpdateAsync(usuario);

            TempData["Ok"] = $"Usuario \"{usuario.NombreCompleto}\" activado.";
        }

        return RedirectToAction(nameof(Index));
    }

    private static string Traducir(IdentityError e) => e.Code switch
    {
        "PasswordTooShort" => "La contraseña es demasiado corta.",
        "PasswordRequiresDigit" => "La contraseña debe incluir al menos un número.",
        "PasswordRequiresLower" => "La contraseña debe incluir al menos una letra minúscula.",
        "PasswordRequiresUpper" => "La contraseña debe incluir al menos una letra mayúscula.",
        "PasswordRequiresNonAlphanumeric" => "La contraseña debe incluir al menos un símbolo, por ejemplo !",
        "DuplicateUserName" or "DuplicateEmail" => "Ya existe un usuario con ese correo.",
        "InvalidEmail" or "InvalidUserName" => "El correo no es válido.",
        _ => e.Description
    };
}
