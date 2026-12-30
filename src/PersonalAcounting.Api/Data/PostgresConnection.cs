using Npgsql;

namespace PersonalAcounting.Api.Data;

public static class PostgresConnection
{
    /// <summary>Acepta "Host=...;Database=..." o una URL postgresql://. Falla si el formato no es válido.</summary>
    public static string Parse(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value))
            throw new InvalidOperationException("Configura ConnectionStrings:Default.");

        try
        {
            var isUrl = value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
                || value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase);
            var result = isUrl ? FromUrl(new Uri(value)) : new NpgsqlConnectionStringBuilder(value);
            if (!string.IsNullOrEmpty(result.Host))
                return result.ConnectionString;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidCastException or OverflowException)
        {
            // No se adjunta el error original: puede contener parte de la contraseña.
        }

        throw new InvalidOperationException(
            "ConnectionStrings:Default no es válida. Usa Host=...;Port=5432;Database=...;Username=...;Password=... "
            + "o postgresql://usuario:clave@host:5432/base. Revisa también que sus parámetros los admita Npgsql.");
    }

    private static NpgsqlConnectionStringBuilder FromUrl(Uri url)
    {
        var user = url.UserInfo.Split(':', 2);
        var result = new NpgsqlConnectionStringBuilder { Host = url.Host };
        if (url.Port > 0)
            result.Port = url.Port;
        if (url.AbsolutePath.Length > 1)
            result.Database = Uri.UnescapeDataString(url.AbsolutePath[1..]);
        if (user[0] != "")
            result.Username = Uri.UnescapeDataString(user[0]);
        if (user.Length > 1)
            result.Password = Uri.UnescapeDataString(user[1]);

        foreach (var parameter in url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = parameter.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0]).Replace('_', ' ');
            var text = pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : "";
            // libpq escribe "verify-full"; Npgsql, "VerifyFull".
            result[key] = key.Equals("sslmode", StringComparison.OrdinalIgnoreCase) ? text.Replace("-", "") : text;
        }
        return result;
    }
}
