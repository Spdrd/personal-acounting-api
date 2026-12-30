using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PersonalAcounting.Api.Data;
using PersonalAcounting.Api.Security;

namespace PersonalAcounting.Api.Endpoints;

/// <param name="Month">Cualquier día del mes; se guarda el primero.</param>
public record CreateBudgetRequest(
    [property: Range(1, int.MaxValue)] int Amount,
    [property: Required, StringLength(3, MinimumLength = 3)] string CurrencyCode,
    DateOnly Month);

public record UpdateBudgetRequest([property: Range(1, int.MaxValue)] int Amount);

public record BudgetResponse(Guid Id, int Amount, string CurrencyCode, DateOnly Month);

public static class BudgetEndpoints
{
    public static void MapBudgets(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/budgets").WithTags("Budgets");
        group.MapGet("", List);
        group.MapPost("", Create);
        group.MapPut("/{id:guid}", Update);
        group.MapDelete("/{id:guid}", Delete);
    }

    private static async Task<IResult> List(
        ClaimsPrincipal principal, AppDbContext db, CancellationToken ct, DateOnly? month = null)
    {
        var userId = principal.Id();
        var first = month?.FirstDay();
        return Results.Ok(await db.Budgets
            .Where(b => b.UserId == userId && (first == null || b.Month == first))
            .OrderByDescending(b => b.Month).ThenBy(b => b.CurrencyCode)
            .Select(b => new BudgetResponse(b.Id, b.Amount, b.CurrencyCode, b.Month)).ToListAsync(ct));
    }

    private static async Task<IResult> Create(
        CreateBudgetRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        if (!await db.CurrencyExists(request.CurrencyCode, ct))
            return Shared.Invalid("currencyCode", "La moneda no existe.");

        var budget = new Budget
        {
            Id = Guid.CreateVersion7(),
            UserId = principal.Id(),
            Amount = request.Amount,
            CurrencyCode = request.CurrencyCode,
            Month = request.Month.FirstDay()
        };
        db.Budgets.Add(budget);
        await db.SaveChangesAsync(ct);
        return Results.Json(new BudgetResponse(budget.Id, budget.Amount, budget.CurrencyCode, budget.Month),
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Update(
        Guid id, UpdateBudgetRequest request, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var budget = await db.Budgets.SingleOrDefaultAsync(b => b.Id == id && b.UserId == userId, ct);
        if (budget is null)
            return Results.NotFound();
        budget.Amount = request.Amount;
        await db.SaveChangesAsync(ct);
        return Results.Ok(new BudgetResponse(budget.Id, budget.Amount, budget.CurrencyCode, budget.Month));
    }

    private static async Task<IResult> Delete(Guid id, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var deleted = await db.Budgets.Where(b => b.Id == id && b.UserId == userId).ExecuteDeleteAsync(ct);
        return deleted == 0 ? Results.NotFound() : Results.NoContent();
    }
}
