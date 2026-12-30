using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace PersonalAcounting.Api.Data;

/// <summary>Mapea el esquema definido en los scripts SQL. EF no crea ni modifica tablas.</summary>
public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<TransactionType> TransactionTypes => Set<TransactionType>();
    public DbSet<PaymentFrecuency> PaymentFrecuencies => Set<PaymentFrecuency>();
    public DbSet<Currency> Currencies => Set<Currency>();
    public DbSet<AppUser> AppUsers => Set<AppUser>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Pocket> Pockets => Set<Pocket>();
    public DbSet<PocketMovement> PocketMovements => Set<PocketMovement>();
    public DbSet<RecurrentPayment> RecurrentPayments => Set<RecurrentPayment>();
    public DbSet<Transaction> Transactions => Set<Transaction>();
    public DbSet<Budget> Budgets => Set<Budget>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Currency>().HasKey(c => c.Code);

        foreach (var entity in model.Model.GetEntityTypes())
        {
            entity.SetTableName(SnakeCase(entity.GetTableName()!));
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(SnakeCase(property.Name));
                if (property.Name == nameof(Pocket.CurrencyCode)
                    || (entity.ClrType == typeof(Currency) && property.Name == nameof(Currency.Code)))
                    property.SetColumnType("char(3)");
            }
        }
    }

    private static string SnakeCase(string name) => JsonNamingPolicy.SnakeCaseLower.ConvertName(name);
}
