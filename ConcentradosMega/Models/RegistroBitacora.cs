using System.ComponentModel.DataAnnotations;

namespace ConcentradosMega.Models;

public class RegistroBitacora
{
    public long Id { get; set; }

    public DateTimeOffset Fecha { get; set; }

    [MaxLength(450)]
    public string UsuarioId { get; set; } = "";

    [MaxLength(256)]
    public string Empleado { get; set; } = "";

    [MaxLength(80)]
    public string Modulo { get; set; } = "";

    [MaxLength(120)]
    public string Accion { get; set; } = "";

    [MaxLength(200)]
    public string? Referencia { get; set; }

    [MaxLength(24)]
    public string Resultado { get; set; } = "";
}
