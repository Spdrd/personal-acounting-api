using System.Security.Cryptography;
using System.Text;

namespace PersonalAcounting.Api.Security;

/// <summary>
/// Exige el encabezado X-Api-Key con la clave de un cliente configurado (Frontend, N8n...).
/// Identifica a la aplicación, no al usuario: la clave de un frontend se puede extraer.
/// Los datos de cada usuario los protege el token JWT.
/// </summary>
public class ApiKeyMiddleware
{
    public const string Header = "X-Api-Key";
    private const int MinimumLength = 32;

    private readonly RequestDelegate _next;
    private readonly ILogger<ApiKeyMiddleware> _logger;
    private readonly byte[][] _hashes;

    public ApiKeyMiddleware(RequestDelegate next, IConfiguration configuration, ILogger<ApiKeyMiddleware> logger)
    {
        _next = next;
        _logger = logger;

        var clients = configuration.GetSection("ApiKeys").GetChildren()
            .Where(c => !string.IsNullOrEmpty(c.Value)).ToList();
        if (clients.Count == 0)
            throw new InvalidOperationException("Configura al menos una clave en ApiKeys.");
        if (clients.Find(c => c.Value!.Length < MinimumLength) is { } weak)
            throw new InvalidOperationException($"ApiKeys:{weak.Key} debe tener al menos {MinimumLength} caracteres.");

        _hashes = clients.Select(c => Hash(c.Value!)).ToArray();
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<SkipApiKey>() is null && !IsValid(context.Request))
        {
            _logger.LogWarning("API key ausente o inválida desde {Ip}", context.Connection.RemoteIpAddress);
            await Results.Problem("API key ausente o inválida.", statusCode: StatusCodes.Status401Unauthorized)
                .ExecuteAsync(context);
            return;
        }

        await _next(context);
    }

    private bool IsValid(HttpRequest request)
    {
        var received = Hash(request.Headers[Header].ToString());
        var valid = false;
        foreach (var expected in _hashes)
            valid |= CryptographicOperations.FixedTimeEquals(received, expected);
        return valid;
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}

/// <summary>Marca un endpoint que no necesita API key.</summary>
public sealed class SkipApiKey;
