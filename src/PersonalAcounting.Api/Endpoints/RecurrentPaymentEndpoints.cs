using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PersonalAcounting.Api.Data;
using PersonalAcounting.Api.Security;

namespace PersonalAcounting.Api.Endpoints;

public record CreateRecurrentPaymentRequest(
    [property: Required, StringLength(100)] string Name,
    [property: Range(1, int.MaxValue)] int Amount,
    [property: Range(1, short.MaxValue)] short PaymentFrecuencyId,
    [property: Required, StringLength(3, MinimumLength = 3)] string CurrencyCode,
    DateOnly NextPaymentDate);

public record UpdateRecurrentPaymentRequest(
    [property: Required, StringLength(100)] string Name,
    [property: Range(1, int.MaxValue)] int Amount,
    [property: Range(1, short.MaxValue)] short PaymentFrecuencyId,
    DateOnly NextPaymentDate);

/// <param name="DueDate">Vencimiento que se paga. Debe coincidir con el próximo, para no pagar dos veces.</param>
public record PayRequest(DateOnly DueDate, DateOnly Date, Guid? PocketId = null);

public record RecurrentPaymentResponse(
    Guid Id, string Name, int Amount, short PaymentFrecuencyId, string CurrencyCode, DateOnly NextPaymentDate)
{
    public static RecurrentPaymentResponse From(RecurrentPayment p) =>
        new(p.Id, p.Name, p.Amount, p.PaymentFrecuencyId, p.CurrencyCode, p.NextPaymentDate);
}

public record PayResponse(TransactionResponse Transaction, DateOnly NextPaymentDate);

public static class RecurrentPaymentEndpoints
{
    public static void MapRecurrentPayments(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/recurrent-payments").WithTags("Recurrent payments");
        group.MapGet("", List);
        group.MapGet("/{id:guid}", Get);
        group.MapPost("", Create);
        group.MapPut("/{id:guid}", Update);
        group.MapDelete("/{id:guid}", Delete);
        group.MapPost("/{id:guid}/pay", Pay);
    }

    private static async Task<IResult> List(
        ClaimsPrincipal principal, AppDbContext db, CancellationToken ct, DateOnly? dueUntil = null)
    {
        var userId = principal.Id();
        var items = await db.RecurrentPayments.AsNoTracking()
            .Where(p => p.UserId == userId && (dueUntil == null || p.NextPaymentDate <= dueUntil))
            .OrderBy(p => p.NextPaymentDate).ThenBy(p => p.Name).ToListAsync(ct);
        return Results.Ok(items.Select(RecurrentPaymentResponse.From));
    }

    private static async Task<IResult> Get(Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct) =>
        await Find(id, principal, db, ct) is { } found
            ? Results.Ok(RecurrentPaymentResponse.From(found))
            : Results.NotFound();

    private static async Task<IResult> Create(
        CreateRecurrentPaymentRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        if (!await db.PaymentFrecuencies.AnyAsync(f => f.Id == request.PaymentFrecuencyId, ct))
            return Shared.Invalid("paymentFrecuencyId", "La frecuencia no existe.");
        if (!await db.CurrencyExists(request.CurrencyCode, ct))
            return Shared.Invalid("currencyCode", "La moneda no existe.");

        var payment = new RecurrentPayment
        {
            Id = Guid.CreateVersion7(),
            UserId = principal.Id(),
            Name = request.Name.Trim(),
            Amount = request.Amount,
            PaymentFrecuencyId = request.PaymentFrecuencyId,
            CurrencyCode = request.CurrencyCode,
            NextPaymentDate = request.NextPaymentDate
        };
        db.RecurrentPayments.Add(payment);
        await db.SaveChangesAsync(ct);
        return Results.Created($"/api/v1/recurrent-payments/{payment.Id}", RecurrentPaymentResponse.From(payment));
    }

    private static async Task<IResult> Update(
        Guid id, UpdateRecurrentPaymentRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var payment = await Find(id, principal, db, ct);
        if (payment is null)
            return Results.NotFound();
        if (!await db.PaymentFrecuencies.AnyAsync(f => f.Id == request.PaymentFrecuencyId, ct))
            return Shared.Invalid("paymentFrecuencyId", "La frecuencia no existe.");

        payment.Name = request.Name.Trim();
        payment.Amount = request.Amount;
        payment.PaymentFrecuencyId = request.PaymentFrecuencyId;
        payment.NextPaymentDate = request.NextPaymentDate;
        await db.SaveChangesAsync(ct);
        return Results.Ok(RecurrentPaymentResponse.From(payment));
    }

    private static async Task<IResult> Delete(Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var deleted = await db.RecurrentPayments.Where(p => p.Id == id && p.UserId == userId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? Results.NotFound() : Results.NoContent();
    }

    /// <summary>Registra el gasto y avanza la fecha del próximo pago, todo o nada.</summary>
    private static async Task<IResult> Pay(
        Guid id, PayRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var payment = await Find(id, principal, db, ct);
        if (payment is null)
            return Results.NotFound();
        if (request.PocketId is { } pocketId
            && await TransactionEndpoints.PocketError(pocketId, true, payment.CurrencyCode, userId, db, ct) is { } error)
            return error;

        var frecuency = await db.PaymentFrecuencies.SingleAsync(f => f.Id == payment.PaymentFrecuencyId, ct);
        var next = frecuency.Next(request.DueDate);

        await using var dbTransaction = await db.Database.BeginTransactionAsync(ct);
        var advanced = await db.RecurrentPayments
            .Where(p => p.Id == id && p.UserId == userId && p.NextPaymentDate == request.DueDate)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.NextPaymentDate, next), ct);
        if (advanced == 0)
            return Results.Problem("Ese vencimiento ya se pagó o no es el próximo.", statusCode: StatusCodes.Status409Conflict);

        var created = new Transaction
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Amount = payment.Amount,
            TransactionTypeId = TransactionType.Expense,
            Date = request.Date,
            CurrencyCode = payment.CurrencyCode,
            PocketId = request.PocketId,
            RecurrentPaymentId = payment.Id,
            Description = payment.Name,
            CreatedAt = DateTime.UtcNow
        };
        db.Transactions.Add(created);
        await db.SaveChangesAsync(ct);
        await dbTransaction.CommitAsync(ct);
        return Results.Ok(new PayResponse(TransactionResponse.From(created), next));
    }

    private static Task<RecurrentPayment?> Find(Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        return db.RecurrentPayments.SingleOrDefaultAsync(p => p.Id == id && p.UserId == userId, ct);
    }
}
