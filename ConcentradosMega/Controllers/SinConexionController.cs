using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ConcentradosMega.Controllers;

// Pantalla para registrar pedidos aunque no haya Internet (ECU-05)
[Authorize(Roles = "Administrador,Vendedor")]
public class SinConexionController : Controller
{
    public IActionResult Index() => View();
}
