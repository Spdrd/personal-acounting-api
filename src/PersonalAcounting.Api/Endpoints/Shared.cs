using Microsoft.EntityFrameworkCore;
using PersonalAcounting.Api.Data;

namespace PersonalAcounting.Api.Endpoints;

public static class Shared
{
    public static IResult Invalid(string field, string message) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [message] });

    public static Task<bool> CurrencyExists(this AppDbContext db, string code, CancellationToken ct) =>
        db.Currencies.AnyAsync(c => c.Code == code, ct);

    public static DateOnly FirstDay(this DateOnly date) => new(date.Year, date.Month, 1);
}
