using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using PersonalAcounting.Api;
using PersonalAcounting.Api.Data;
using PersonalAcounting.Api.Endpoints;
using PersonalAcounting.Api.Security;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

if (builder.Environment.IsDevelopment())
{
    // Secretos locales, fuera de git. Las variables de entorno tienen prioridad.
    configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
    configuration.AddEnvironmentVariables();
}

var connectionString = configuration.GetConnectionString("Default");
if (string.IsNullOrEmpty(connectionString))
    throw new InvalidOperationException("Configura ConnectionStrings:Default.");
builder.Services.AddDbContext<AppDbContext>(o => o.UseNpgsql(connectionString));

var jwt = configuration.GetSection("Jwt").Get<JwtSettings>() ?? new JwtSettings();
var signingKey = jwt.SigningKey();
builder.Services.AddSingleton(jwt);
builder.Services.AddScoped<TokenService>();
builder.Services.AddSingleton<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.Configure<PasswordHasherOptions>(o => o.IterationCount = 210_000);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidIssuer = jwt.Issuer,
        ValidAudience = jwt.Audience,
        IssuerSigningKey = signingKey,
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ClockSkew = TimeSpan.FromSeconds(30)
    };
});
// Todo endpoint exige usuario autenticado, salvo los marcados con AllowAnonymous.
builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

// Acepta una lista JSON o un texto separado por comas (variable de entorno).
var cors = configuration.GetSection("Cors:AllowedOrigins");
var origins = cors.GetChildren().Select(c => c.Value ?? "")
    .Concat((cors.Value ?? "").Split(','))
    .Select(o => o.Trim().TrimEnd('/')).Where(o => o != "").ToArray();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins(origins)
    .AllowAnyHeader()
    .AllowAnyMethod()));

var globalLimit = configuration.GetValue("RateLimiting:RequestsPerMinute", 120);
var authLimit = configuration.GetValue("RateLimiting:AuthRequestsPerMinute", 10);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(c => PerMinute(c, globalLimit));
    o.AddPolicy(AuthEndpoints.RateLimitPolicy, c => PerMinute(c, authLimit));

    static RateLimitPartition<string> PerMinute(HttpContext context, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(1) });
});

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.RespectNullableAnnotations = true;
    o.SerializerOptions.RespectRequiredConstructorParameters = true;
});
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DatabaseExceptionHandler>();
builder.Services.AddOpenApi();

var app = builder.Build();

app.UseExceptionHandler(new ExceptionHandlerOptions
{
    // Un cuerpo o parámetro mal formado es error del cliente (400), no del servidor.
    StatusCodeSelector = e => e is BadHttpRequestException bad
        ? bad.StatusCode
        : StatusCodes.Status500InternalServerError
});
app.UseStatusCodePages();
app.UseCors();
app.UseRateLimiter();
app.UseMiddleware<ApiKeyMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous().WithMetadata(new SkipApiKey());
if (app.Environment.IsDevelopment())
    app.MapOpenApi().AllowAnonymous().WithMetadata(new SkipApiKey());

var api = app.MapGroup("/api/v1");
api.MapAuth();
api.MapCatalogs();
api.MapTransactions();
api.MapPockets();
api.MapRecurrentPayments();
api.MapBudgets();
api.MapSummary();

app.Run();
