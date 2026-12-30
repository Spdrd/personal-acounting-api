using Microsoft.EntityFrameworkCore;
using PersonalAcounting.Api.Data;

namespace PersonalAcounting.Api.Endpoints;

public static class CatalogEndpoints
{
    public static void MapCatalogs(this IEndpointRouteBuilder api)
    {
        var group = api.MapGroup("/catalogs").WithTags("Catalogs");
        group.MapGet("/transaction-types", (AppDbContext db, CancellationToken ct) =>
            db.TransactionTypes.AsNoTracking().OrderBy(t => t.Id).ToListAsync(ct));
        group.MapGet("/payment-frecuencies", (AppDbContext db, CancellationToken ct) =>
            db.PaymentFrecuencies.AsNoTracking().OrderBy(f => f.Id).ToListAsync(ct));
        group.MapGet("/currencies", (AppDbContext db, CancellationToken ct) =>
            db.Currencies.AsNoTracking().OrderBy(c => c.Code).ToListAsync(ct));
    }
}
