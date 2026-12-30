using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using PersonalAcounting.Api.Data;
using PersonalAcounting.Api.Security;

namespace PersonalAcounting.Api.Endpoints;

/// <param name="Balance">Todos los ingresos menos todos los gastos, sin límite de fecha.</param>
/// <param name="InPockets">Parte del saldo apartada en bolsillos.</param>
/// <param name="Available">Saldo menos lo apartado.</param>
public record CurrencySummary(
    string CurrencyCode, long MonthIncome, long MonthExpense, int? Budget, long? BudgetRemaining,
    long Balance, long InPockets, long Available);

public record SummaryResponse(DateOnly Month, IReadOnlyList<CurrencySummary> Currencies);

public static class SummaryEndpoints
{
    public static void MapSummary(this IEndpointRouteBuilder api) =>
        api.MapGet("/summary", Get).WithTags("Summary");

    private static async Task<IResult> Get(DateOnly month, ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.Id();
        var from = month.FirstDay();
        var to = from.AddMonths(1);

        var totals = await db.Transactions.Where(t => t.UserId == userId)
            .GroupBy(t => t.CurrencyCode)
            .Select(g => new
            {
                Currency = g.Key,
                MonthIncome = g.Sum(t => t.Date >= from && t.Date < to && t.TransactionTypeId == TransactionType.Income ? (long)t.Amount : 0L),
                MonthExpense = g.Sum(t => t.Date >= from && t.Date < to && t.TransactionTypeId == TransactionType.Expense ? (long)t.Amount : 0L),
                Balance = g.Sum(t => t.TransactionTypeId == TransactionType.Income ? (long)t.Amount : -(long)t.Amount),
                InPockets = g.Sum(t => t.PocketId == null ? 0L : t.TransactionTypeId == TransactionType.Income ? (long)t.Amount : -(long)t.Amount)
            }).ToDictionaryAsync(x => x.Currency, ct);

        var moved = await (from m in db.PocketMovements
                           join p in db.Pockets on m.PocketId equals p.Id
                           where p.UserId == userId
                           group m by p.CurrencyCode into g
                           select new { Currency = g.Key, Amount = g.Sum(m => (long)m.Amount) })
            .ToDictionaryAsync(x => x.Currency, x => x.Amount, ct);

        var budgets = await db.Budgets.Where(b => b.UserId == userId && b.Month == from)
            .ToDictionaryAsync(b => b.CurrencyCode, b => b.Amount, ct);

        var currencies = totals.Keys.Union(moved.Keys).Union(budgets.Keys).Order().Select(code =>
        {
            var total = totals.GetValueOrDefault(code);
            var balance = total?.Balance ?? 0;
            var expense = total?.MonthExpense ?? 0;
            var inPockets = (total?.InPockets ?? 0) + moved.GetValueOrDefault(code);
            int? budget = budgets.TryGetValue(code, out var amount) ? amount : null;
            return new CurrencySummary(code, total?.MonthIncome ?? 0, expense, budget, budget - expense,
                balance, inPockets, balance - inPockets);
        }).ToList();
        return Results.Ok(new SummaryResponse(from, currencies));
    }
}
