namespace PersonalAcounting.Api.Data;

public class TransactionType
{
    public const short Income = 1;
    public const short Expense = 2;

    public short Id { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
}

public class PaymentFrecuency
{
    public short Id { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string IntervalUnit { get; set; }
    public short IntervalCount { get; set; }

    public DateOnly Next(DateOnly from) => IntervalUnit switch
    {
        "day" => from.AddDays(IntervalCount),
        "week" => from.AddDays(7 * IntervalCount),
        "month" => from.AddMonths(IntervalCount),
        "year" => from.AddYears(IntervalCount),
        _ => throw new InvalidOperationException($"Unidad de intervalo desconocida: {IntervalUnit}")
    };
}

public class Currency
{
    public required string Code { get; set; }
    public required string Name { get; set; }
    public short DecimalPlaces { get; set; }
}

public class AppUser
{
    public Guid Id { get; set; }
    public required string Email { get; set; }
    public required string PasswordHash { get; set; }
    public required string Name { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class RefreshToken
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid FamilyId { get; set; }
    public required string TokenHash { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class Pocket
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string CurrencyCode { get; set; }
    public required string Name { get; set; }
    public int? TargetAmount { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class PocketMovement
{
    public Guid Id { get; set; }
    public Guid PocketId { get; set; }
    public int Amount { get; set; }
    public DateOnly Date { get; set; }
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class RecurrentPayment
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public int Amount { get; set; }
    public short PaymentFrecuencyId { get; set; }
    public required string Name { get; set; }
    public required string CurrencyCode { get; set; }
    public DateOnly NextPaymentDate { get; set; }
}

public class Transaction
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public int Amount { get; set; }
    public short TransactionTypeId { get; set; }
    public DateOnly Date { get; set; }
    public Guid? PocketId { get; set; }
    public required string CurrencyCode { get; set; }
    public Guid? RecurrentPaymentId { get; set; }
    public string? Description { get; set; }
    public string? ExternalId { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class Budget
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public required string CurrencyCode { get; set; }
    public int Amount { get; set; }
    public DateOnly Month { get; set; }
}
