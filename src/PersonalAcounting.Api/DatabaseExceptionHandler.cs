using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace PersonalAcounting.Api;

/// <summary>Convierte los conflictos con restricciones de la base de datos en respuestas 409.</summary>
public class DatabaseExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var sqlState = (exception as PostgresException ?? (exception as DbUpdateException)?.InnerException as PostgresException)?.SqlState;
        var detail = sqlState switch
        {
            PostgresErrorCodes.UniqueViolation => "Ya existe un registro con esos datos.",
            PostgresErrorCodes.ForeignKeyViolation => "El registro está relacionado con otros datos.",
            _ => null
        };
        if (detail is null)
            return false;

        await Results.Problem(detail, statusCode: StatusCodes.Status409Conflict).ExecuteAsync(context);
        return true;
    }
}
