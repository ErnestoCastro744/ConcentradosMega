using System.Globalization;
using System.Security.Claims;
using ConcentradosMega.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ConcentradosMega.Services;

public sealed class BitacoraSolicitud
{
    public string? UsuarioId { get; private set; }
    public string? Referencia { get; private set; }
    public string? Resultado { get; private set; }

    public void IdentificarInicio(string usuarioId) => UsuarioId = usuarioId;

    public void MarcarRechazo() => Resultado = "Rechazada";
    public void MarcarParcial() => Resultado = "Parcial";

    public void RegistrarSincronizacion(bool exito, bool duplicado, int pedidoId)
    {
        Referencia = exito ? $"Pedido #{pedidoId}" : null;
        Resultado = duplicado ? "Ya registrado" : exito ? "Procesada" : "Rechazada";
    }
}

public sealed class BitacoraFiltro(
    IServiceScopeFactory scopes,
    BitacoraSolicitud solicitud,
    ILogger<BitacoraFiltro> logger) : IAsyncActionFilter
{
    private const string Procesada = "Procesada";
    private const string Rechazada = "Rechazada";
    private const string Error = "Error";

    private static readonly Dictionary<string, string> Modulos = new()
    {
        ["Account"] = "Sesión", ["Home"] = "Inicio", ["Usuarios"] = "Empleados",
        ["Facturas"] = "Ventas y facturas", ["SinConexion"] = "Sin conexión", ["Sync"] = "Sin conexión",
        ["Bitacora"] = "Bitácora"
    };

    private static readonly Dictionary<string, string> Acciones = new()
    {
        ["Account.Login.POST"] = "Iniciar sesión",
        ["Account.Logout.POST"] = "Cerrar sesión",
        ["Account.AccesoDenegado.GET"] = "Consultar acceso denegado",
        ["Home.Index.GET"] = "Consultar panel de inicio",
        ["Usuarios.Index.GET"] = "Consultar empleados",
        ["Usuarios.Create.GET"] = "Abrir formulario de empleado",
        ["Usuarios.Create.POST"] = "Crear empleado",
        ["Usuarios.CambiarEstado.POST"] = "Cambiar estado de empleado",
        ["Clientes.Index.GET"] = "Consultar clientes",
        ["Clientes.Create.GET"] = "Abrir formulario de cliente",
        ["Clientes.Create.POST"] = "Crear cliente",
        ["Clientes.Edit.GET"] = "Consultar cliente para editar",
        ["Clientes.Edit.POST"] = "Editar cliente",
        ["Clientes.CambiarEstado.POST"] = "Cambiar estado de cliente",
        ["Productos.Index.GET"] = "Consultar productos",
        ["Productos.Create.GET"] = "Abrir formulario de producto",
        ["Productos.Create.POST"] = "Crear producto",
        ["Productos.Edit.GET"] = "Consultar producto para editar",
        ["Productos.Edit.POST"] = "Editar producto",
        ["Productos.CambiarEstado.POST"] = "Cambiar estado de producto",
        ["Inventario.Index.GET"] = "Consultar existencias",
        ["Inventario.Compras.GET"] = "Consultar compras por producto",
        ["Inventario.Movimientos.GET"] = "Consultar movimientos de inventario",
        ["Inventario.Entrada.GET"] = "Abrir formulario de entrada",
        ["Inventario.Entrada.POST"] = "Registrar entrada de inventario",
        ["SinConexion.Index.GET"] = "Abrir pedidos sin conexión",
        ["Sync.Catalogo.GET"] = "Consultar catálogo para trabajar sin conexión",
        ["Sync.Recibir.POST"] = "Sincronizar pedido",
        ["Facturas.Index.GET"] = "Consultar ventas y facturas",
        ["Facturas.Generar.POST"] = "Generar factura",
        ["Facturas.Ver.GET"] = "Consultar factura",
        ["Pedidos.Index.GET"] = "Consultar pedidos",
        ["Pedidos.Detalle.GET"] = "Consultar seguimiento de pedido",
        ["Pagos.Index.GET"] = "Consultar pagos y saldos",
        ["Pagos.ConfirmarPedido.POST"] = "Confirmar pedido para cobro",
        ["Pagos.Venta.GET"] = "Consultar pagos de una venta",
        ["Pagos.Registrar.POST"] = "Registrar pago o abono",
        ["Pagos.Pendientes.GET"] = "Consultar pagos pendientes de confirmación",
        ["Pagos.Resolver.POST"] = "Resolver pago pendiente",
        ["Rutas.Index.GET"] = "Consultar rutas",
        ["Rutas.Crear.GET"] = "Abrir formulario de ruta",
        ["Rutas.Crear.POST"] = "Crear ruta",
        ["Rutas.Detalle.GET"] = "Consultar detalle de ruta",
        ["Rutas.Asignar.POST"] = "Asignar pedidos a una ruta",
        ["Rutas.Quitar.POST"] = "Quitar pedido de una ruta",
        ["Rutas.MisEntregas.GET"] = "Consultar entregas asignadas",
        ["Rutas.CambiarEstado.POST"] = "Cambiar estado de entrega",
        ["Bitacora.Index.GET"] = "Consultar bitácora"
    };

    public async Task OnActionExecutionAsync(ActionExecutingContext contexto, ActionExecutionDelegate siguiente)
    {
        var usuario = contexto.HttpContext.User;
        var usuarioId = usuario.FindFirstValue(ClaimTypes.NameIdentifier);
        var nombreAlternativo = usuario.Identity?.Name;
        var fecha = DateTimeOffset.UtcNow;
        var ejecutada = await siguiente();
        usuarioId = solicitud.UsuarioId ?? usuarioId;

        if (string.IsNullOrEmpty(usuarioId) || contexto.ActionDescriptor is not ControllerActionDescriptor accion)
            return;

        var metodo = contexto.HttpContext.Request.Method;
        var modulo = Modulos.GetValueOrDefault(accion.ControllerName, accion.ControllerName);
        var nombreAccion = NombreAccion(contexto, accion, metodo);
        var referencia = solicitud.Referencia ?? Referencia(contexto.ActionArguments);
        var resultado = Resultado(ejecutada);

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var empleado = await db.Users.AsNoTracking().Where(u => u.Id == usuarioId)
                .Select(u => u.NombreCompleto).SingleOrDefaultAsync();

            db.RegistrosBitacora.Add(new()
            {
                Fecha = fecha,
                UsuarioId = usuarioId,
                Empleado = string.IsNullOrWhiteSpace(empleado) ? nombreAlternativo ?? usuarioId : empleado,
                Modulo = modulo,
                Accion = nombreAccion,
                Referencia = referencia,
                Resultado = resultado
            });
            await db.SaveChangesAsync();
        }
        catch (Exception error)
        {
            // El registro usa una unidad de trabajo propia. Una falla aquí no debe repetir la operación original.
            logger.LogError(error, "No se pudo guardar la bitácora para {UsuarioId}: {Modulo}, {Accion} ({Resultado}).",
                usuarioId, modulo, nombreAccion, resultado);
        }
    }

    private static string NombreAccion(ActionExecutingContext contexto, ControllerActionDescriptor accion, string metodo)
    {
        if (accion.ControllerName == "Facturas" && accion.ActionName == "Ver" &&
            contexto.ActionArguments.TryGetValue("descargar", out var descargar) && descargar is true)
            return "Descargar factura";

        if (accion.ControllerName == "Pagos" && accion.ActionName == "Resolver" &&
            contexto.ActionArguments.TryGetValue("aprobar", out var aprobar) && aprobar is bool aprobado)
            return aprobado ? "Confirmar pago pendiente" : "Rechazar pago pendiente";

        return Acciones.GetValueOrDefault($"{accion.ControllerName}.{accion.ActionName}.{metodo}",
            $"{accion.ActionName} ({metodo})");
    }

    private string Resultado(ActionExecutedContext contexto)
    {
        if (contexto.Exception is not null) return Error;
        if (contexto.Result is IStatusCodeActionResult { StatusCode: >= 500 }) return Error;
        if (contexto.Result is IStatusCodeActionResult { StatusCode: >= 400 } or ForbidResult or ChallengeResult)
            return Rechazada;
        if (!contexto.ModelState.IsValid ||
            (HttpMethods.IsPost(contexto.HttpContext.Request.Method) && contexto.Result is ViewResult))
            return Rechazada;
        return solicitud.Resultado ?? Procesada;
    }

    private static string? Referencia(IDictionary<string, object?> argumentos)
    {
        foreach (var (clave, tipo) in new[] { ("ventaId", "Venta"), ("pedidoId", "Pedido"), ("rutaPedidoId", "Entrega") })
        {
            if (argumentos.TryGetValue(clave, out var valor) && valor is int id && id > 0)
                return $"{tipo} #{id}";
        }

        if (argumentos.TryGetValue("id", out var identificador))
        {
            if (identificador is int numero && numero > 0)
                return $"Registro #{numero.ToString(CultureInfo.InvariantCulture)}";
            if (identificador is string texto && Guid.TryParse(texto, out var guid))
                return $"Empleado {guid:D}";
        }

        return null;
    }
}
