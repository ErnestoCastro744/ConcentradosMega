using ConcentradosMega.Data;
using ConcentradosMega.Models;
using Microsoft.EntityFrameworkCore;

namespace ConcentradosMega.Services;

public class SyncLineaDto
{
    public int ProductoId { get; set; }
    public int Cantidad { get; set; }
}

public class SyncPedidoDto
{
    public Guid Guid { get; set; }
    public int ClienteId { get; set; }
    public List<SyncLineaDto> Lineas { get; set; } = new();
}

public class ResultadoSync
{
    public bool Ok { get; init; }
    public bool Duplicado { get; init; }
    public int PedidoId { get; init; }
    public string Mensaje { get; init; } = "";

    public static ResultadoSync Registrado(int id) =>
        new() { Ok = true, PedidoId = id, Mensaje = $"Registrado como pedido #{id}." };
    public static ResultadoSync YaExistia(int id) =>
        new() { Ok = true, Duplicado = true, PedidoId = id, Mensaje = $"Ya estaba registrado como pedido #{id}." };
    public static ResultadoSync Error(string mensaje) => new() { Ok = false, Mensaje = mensaje };
}

// Recibe los pedidos creados sin conexión (ECU-05, RN-07, RN-14, RN-15)
public class SincronizacionService
{
    private const int CantidadMaxima = 10000;

    private readonly AppDbContext _db;

    public SincronizacionService(AppDbContext db) => _db = db;

    public async Task<ResultadoSync> RecibirAsync(SyncPedidoDto dto, string userId)
    {
        if (dto.Guid == Guid.Empty)
            return ResultadoSync.Error("El pedido no tiene un identificador válido.");

        // RN-15: un identificador ya recibido no se vuelve a guardar
        var existente = await _db.Pedidos.AsNoTracking()
            .Where(p => p.Guid == dto.Guid).Select(p => (int?)p.Id).FirstOrDefaultAsync();
        if (existente is not null) return ResultadoSync.YaExistia(existente.Value);

        var lineas = dto.Lineas
            .Where(l => l.Cantidad > 0)
            .GroupBy(l => l.ProductoId)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Cantidad));

        if (lineas.Count == 0)
            return ResultadoSync.Error("El pedido no tiene productos con cantidad mayor a cero.");
        if (lineas.Values.Any(v => v > CantidadMaxima))
            return ResultadoSync.Error($"La cantidad máxima por producto es {CantidadMaxima:N0}.");
        if (!await _db.Clientes.AnyAsync(c => c.Id == dto.ClienteId && c.Estado))
            return ResultadoSync.Error("El cliente ya no existe o fue desactivado.");

        var ids = lineas.Keys.ToList();
        var productos = await _db.Productos.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        if (productos.Count != ids.Count || productos.Values.Any(p => !p.Estado))
            return ResultadoSync.Error("Hay productos que ya no existen o fueron desactivados.");

        // RN-14: entra como Pendiente y marcado como creado sin conexión; no se confirma aquí
        var pedido = new Pedido
        {
            ClienteId = dto.ClienteId,
            VendedorId = userId,
            Estado = EstadosPedido.Pendiente,
            OrigenLocal = true,
            Guid = dto.Guid
        };

        // RN-07: los precios se toman del servidor, no del dispositivo
        foreach (var (productoId, cantidad) in lineas)
        {
            var precio = productos[productoId].Precio;
            pedido.Detalles.Add(new DetallePedido
            {
                ProductoId = productoId,
                Cantidad = cantidad,
                PrecioUnitario = precio,
                Subtotal = precio * cantidad
            });
        }
        pedido.Total = pedido.Detalles.Sum(d => d.Subtotal);

        _db.Pedidos.Add(pedido);
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // El índice UNIQUE de Guid rechazó un reenvío simultáneo (RN-15)
            _db.ChangeTracker.Clear();
            var id = await _db.Pedidos.AsNoTracking()
                .Where(p => p.Guid == dto.Guid).Select(p => (int?)p.Id).FirstOrDefaultAsync();
            return id is not null
                ? ResultadoSync.YaExistia(id.Value)
                : ResultadoSync.Error("No se pudo guardar el pedido. Intente de nuevo.");
        }

        return ResultadoSync.Registrado(pedido.Id);
    }
}
