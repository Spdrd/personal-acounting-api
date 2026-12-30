using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PersonalAcounting.Api.Data;
using PersonalAcounting.Api.Security;

namespace PersonalAcounting.Api.Endpoints;

public record CreatePocketRequest(
    [property: Required, StringLength(100)] string Name,
    [property: Required, StringLength(3, MinimumLength = 3)] string CurrencyCode,
    [property: Range(1, int.MaxValue)] int? TargetAmount = null);

// La moneda no se puede cambiar: dejaría inconsistentes los movimientos existentes.
public record UpdatePocketRequest(
    [property: Required, StringLength(100)] string Name,
    bool IsActive,
    [property: Range(1, int.MaxValue)] int? TargetAmount = null);

public record PocketResponse(
    Guid Id, string Name, string CurrencyCode, int? TargetAmount, bool IsActive, long Balance, DateTime CreatedAt);

public record PocketMovementRequest(
    [property: Range(-int.MaxValue, int.MaxValue)] int Amount,
    DateOnly Date,
    [property: StringLength(255)] string? Description = null);

public record PocketMovementResponse(Guid Id, int Amount, DateOnly Date, string? Description, DateTime CreatedAt);

public static class PocketEndpoints
{
    public static void MapPockets(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/pockets").WithTags("Pockets");
        group.MapGet("", List);
        group.MapGet("/{id:guid}", Get);
        group.MapPost("", Create);
        group.MapPut("/{id:guid}", Update);
        group.MapDelete("/{id:guid}", Delete);
        group.MapGet("/{id:guid}/movements", ListMovements);
        group.MapPost("/{id:guid}/movements", CreateMovement);
        group.MapDelete("/{id:guid}/movements/{movementId:guid}", DeleteMovement);
    }

    /// <summary>Saldo = movimientos + ingresos - gastos asociados al bolsillo.</summary>
    private static IQueryable<PocketResponse> WithBalance(AppDbContext db, IQueryable<Pocket> pockets) =>
        pockets.Select(p => new PocketResponse(
            p.Id, p.Name, p.CurrencyCode, p.TargetAmount, p.IsActive,
            db.PocketMovements.Where(m => m.PocketId == p.Id).Sum(m => (long)m.Amount)
            + db.Transactions.Where(t => t.PocketId == p.Id)
                .Sum(t => t.TransactionTypeId == TransactionType.Income ? (long)t.Amount : -(long)t.Amount),
            p.CreatedAt));

    private static async Task<IResult> List(
        ClaimsPrincipal principal, AppDbContext db, CancellationToken ct, bool includeInactive = false)
    {
        var userId = principal.Id();
        var pockets = db.Pockets.Where(p => p.UserId == userId && (includeInactive || p.IsActive)).OrderBy(p => p.Name);
        return Results.Ok(await WithBalance(db, pockets).ToListAsync(ct));
    }

    private static async Task<IResult> Get(Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var found = await WithBalance(db, db.Pockets.Where(p => p.Id == id && p.UserId == userId)).SingleOrDefaultAsync(ct);
        return found is null ? Results.NotFound() : Results.Ok(found);
    }

    private static async Task<IResult> Create(
        CreatePocketRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        if (!await db.CurrencyExists(request.CurrencyCode, ct))
            return Shared.Invalid("currencyCode", "La moneda no existe.");

        var pocket = new Pocket
        {
            Id = Guid.CreateVersion7(),
            UserId = principal.Id(),
            Name = request.Name.Trim(),
            CurrencyCode = request.CurrencyCode,
            TargetAmount = request.TargetAmount,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        db.Pockets.Add(pocket);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/pockets/{pocket.Id}", new PocketResponse(
            pocket.Id, pocket.Name, pocket.CurrencyCode, pocket.TargetAmount, pocket.IsActive, 0, pocket.CreatedAt));
    }

    private static async Task<IResult> Update(
        Guid id, UpdatePocketRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var pocket = await Find(id, principal, db, ct);
        if (pocket is null)
            return Results.NotFound();

        pocket.Name = request.Name.Trim();
        pocket.TargetAmount = request.TargetAmount;
        pocket.IsActive = request.IsActive;
        await db.SaveChangesAsync(ct);
        return await Get(id, principal, db, ct);
    }

    /// <summary>Solo borra bolsillos sin uso. Los que tienen historial se desactivan con PUT.</summary>
    private static async Task<IResult> Delete(Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var deleted = await db.Pockets.Where(p => p.Id == id && p.UserId == userId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? Results.NotFound() : Results.NoContent();
    }

    private static async Task<IResult> ListMovements(
        Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct,
        [Range(1, 1_000_000)] int page = 1, [Range(1, 100)] int pageSize = 50)
    {
        if (await Find(id, principal, db, ct) is null)
            return Results.NotFound();

        var query = db.PocketMovements.AsNoTracking().Where(m => m.PocketId == id);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(m => m.Date).ThenByDescending(m => m.CreatedAt).ThenBy(m => m.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(m => new PocketMovementResponse(m.Id, m.Amount, m.Date, m.Description, m.CreatedAt)).ToListAsync(ct);
        return Results.Ok(new PageResponse<PocketMovementResponse>(items, page, pageSize, total));
    }

    /// <summary>Monto positivo: aparta dinero. Negativo: lo libera.</summary>
    private static async Task<IResult> CreateMovement(
        Guid id, PocketMovementRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        if (request.Amount == 0)
            return Shared.Invalid("amount", "El monto no puede ser cero.");
        var pocket = await Find(id, principal, db, ct);
        if (pocket is null)
            return Results.NotFound();
        if (!pocket.IsActive)
            return Results.Problem("El bolsillo está inactivo.", statusCode: StatusCodes.Status409Conflict);

        var movement = new PocketMovement
        {
            Id = Guid.CreateVersion7(),
            PocketId = id,
            Amount = request.Amount,
            Date = request.Date,
            Description = request.Description,
            CreatedAt = DateTime.UtcNow
        };
        db.PocketMovements.Add(movement);
        await db.SaveChangesAsync(ct);
        return Results.Json(
            new PocketMovementResponse(movement.Id, movement.Amount, movement.Date, movement.Description, movement.CreatedAt),
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> DeleteMovement(
        Guid id, Guid movementId, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        if (await Find(id, principal, db, ct) is null)
            return Results.NotFound();
        var deleted = await db.PocketMovements.Where(m => m.Id == movementId && m.PocketId == id).ExecuteDeleteAsync(ct);
        return deleted == 0 ? Results.NotFound() : Results.NoContent();
    }

    private static Task<Pocket?> Find(Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        return db.Pockets.SingleOrDefaultAsync(p => p.Id == id && p.UserId == userId, ct);
    }
}
