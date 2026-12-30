using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PersonalAcounting.Api.Data;
using PersonalAcounting.Api.Security;

namespace PersonalAcounting.Api.Endpoints;

public record TransactionRequest(
    [property: Range(1, int.MaxValue)] int Amount,
    [property: Range(1, short.MaxValue)] short TransactionTypeId,
    DateOnly Date,
    [property: Required, StringLength(3, MinimumLength = 3)] string CurrencyCode,
    Guid? PocketId = null,
    Guid? RecurrentPaymentId = null,
    [property: StringLength(255)] string? Description = null,
    [property: StringLength(100, MinimumLength = 1)] string? ExternalId = null);

public record TransactionResponse(
    Guid Id, int Amount, short TransactionTypeId, DateOnly Date, string CurrencyCode, Guid? PocketId,
    Guid? RecurrentPaymentId, string? Description, string? ExternalId, DateTime CreatedAt)
{
    public static TransactionResponse From(Transaction t) => new(
        t.Id, t.Amount, t.TransactionTypeId, t.Date, t.CurrencyCode, t.PocketId,
        t.RecurrentPaymentId, t.Description, t.ExternalId, t.CreatedAt);
}

public record PageResponse<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public static class TransactionEndpoints
{
    public static void MapTransactions(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/transactions").WithTags("Transactions");
        group.MapGet("", List);
        group.MapGet("/{id:guid}", Get);
        group.MapPost("", Create);
        group.MapPut("/{id:guid}", Update);
        group.MapDelete("/{id:guid}", Delete);
    }

    private static async Task<IResult> List(
        ClaimsPrincipal principal, AppDbContext db, CancellationToken ct,
        DateOnly? from = null, DateOnly? to = null, short? transactionTypeId = null, Guid? pocketId = null,
        string? currencyCode = null,
        [Range(1, 1_000_000)] int page = 1, [Range(1, 100)] int pageSize = 50)
    {
        var userId = principal.Id();
        var query = db.Transactions.AsNoTracking().Where(t => t.UserId == userId);
        if (from is not null) query = query.Where(t => t.Date >= from);
        if (to is not null) query = query.Where(t => t.Date <= to);
        if (transactionTypeId is not null) query = query.Where(t => t.TransactionTypeId == transactionTypeId);
        if (pocketId is not null) query = query.Where(t => t.PocketId == pocketId);
        if (currencyCode is not null) query = query.Where(t => t.CurrencyCode == currencyCode);

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAt).ThenBy(t => t.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return Results.Ok(new PageResponse<TransactionResponse>(
            items.Select(TransactionResponse.From).ToList(), page, pageSize, total));
    }

    private static async Task<IResult> Get(Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var found = await db.Transactions.AsNoTracking().SingleOrDefaultAsync(t => t.Id == id && t.UserId == userId, ct);
        return found is null ? Results.NotFound() : Results.Ok(TransactionResponse.From(found));
    }

    private static async Task<IResult> Create(
        TransactionRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        if (request.ExternalId is not null)
        {
            // Reintento del mismo origen (por ejemplo, n8n): se devuelve lo ya registrado.
            var existing = await db.Transactions.AsNoTracking()
                .SingleOrDefaultAsync(t => t.ExternalId == request.ExternalId && t.UserId == userId, ct);
            if (existing is not null)
                return Results.Ok(TransactionResponse.From(existing));
        }
        if (await Validate(request, null, userId, db, ct) is { } error)
            return error;

        var created = new Transaction
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            CurrencyCode = request.CurrencyCode,
            CreatedAt = DateTime.UtcNow
        };
        Apply(request, created);
        db.Transactions.Add(created);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/transactions/{created.Id}", TransactionResponse.From(created));
    }

    private static async Task<IResult> Update(
        Guid id, TransactionRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var found = await db.Transactions.SingleOrDefaultAsync(t => t.Id == id && t.UserId == userId, ct);
        if (found is null)
            return Results.NotFound();
        if (await Validate(request, found.PocketId, userId, db, ct) is { } error)
            return error;

        Apply(request, found);
        await db.SaveChangesAsync(ct);
        return Results.Ok(TransactionResponse.From(found));
    }

    private static async Task<IResult> Delete(Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var deleted = await db.Transactions.Where(t => t.Id == id && t.UserId == userId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? Results.NotFound() : Results.NoContent();
    }

    private static void Apply(TransactionRequest request, Transaction target)
    {
        target.Amount = request.Amount;
        target.TransactionTypeId = request.TransactionTypeId;
        target.Date = request.Date;
        target.CurrencyCode = request.CurrencyCode;
        target.PocketId = request.PocketId;
        target.RecurrentPaymentId = request.RecurrentPaymentId;
        target.Description = request.Description;
        target.ExternalId = request.ExternalId;
    }

    private static async Task<IResult?> Validate(
        TransactionRequest request, Guid? currentPocketId, Guid userId, AppDbContext db, CancellationToken ct)
    {
        if (!await db.TransactionTypes.AnyAsync(t => t.Id == request.TransactionTypeId, ct))
            return Shared.Invalid("transactionTypeId", "El tipo de transacción no existe.");
        if (!await db.CurrencyExists(request.CurrencyCode, ct))
            return Shared.Invalid("currencyCode", "La moneda no existe.");
        if (request.PocketId is { } pocketId
            && await PocketError(pocketId, pocketId != currentPocketId, request.CurrencyCode, userId, db, ct) is { } error)
            return error;
        if (request.RecurrentPaymentId is { } paymentId && !await db.RecurrentPayments.AnyAsync(
                p => p.Id == paymentId && p.UserId == userId && p.CurrencyCode == request.CurrencyCode, ct))
            return Shared.Invalid("recurrentPaymentId", "El pago recurrente no existe o usa otra moneda.");
        return null;
    }

    public static async Task<IResult?> PocketError(
        Guid pocketId, bool mustBeActive, string currencyCode, Guid userId, AppDbContext db, CancellationToken ct)
    {
        var pocket = await db.Pockets.AsNoTracking().SingleOrDefaultAsync(p => p.Id == pocketId && p.UserId == userId, ct);
        if (pocket is null || pocket.CurrencyCode != currencyCode)
            return Shared.Invalid("pocketId", "El bolsillo no existe o usa otra moneda.");
        return mustBeActive && !pocket.IsActive ? Shared.Invalid("pocketId", "El bolsillo está inactivo.") : null;
    }
}
