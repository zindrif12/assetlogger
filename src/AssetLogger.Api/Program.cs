using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using AssetLogger.Api.Endpoints;
using AssetLogger.Api.Services;
using AssetLogger.Domain.Common;
using AssetLogger.Infrastructure.Persistence;
using AssetLogger.Infrastructure.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Formatting.Compact;

// ---- one-off utility: dotnet run -- hash "secret"  → prints a PBKDF2 hash for seed files ----
if (args.Length == 2 && args[0] == "hash") { Console.WriteLine(new Pbkdf2Hasher().Hash(args[1])); return; }

var builder = WebApplication.CreateBuilder(args);

Log.Logger = new LoggerConfiguration().ReadFrom.Configuration(builder.Configuration).Enrich.FromLogContext().WriteTo.Console(new CompactJsonFormatter()).CreateLogger();
builder.Host.UseSerilog();

var cfg = builder.Configuration;
builder.Services.AddDbContext<AssetLoggerDbContext>(o => o
    .UseNpgsql(cfg.GetConnectionString("Postgres"), n => n.EnableRetryOnFailure(3))
    .UseSnakeCaseNamingConvention());

builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton<IPasswordHasher, Pbkdf2Hasher>();
builder.Services.Configure<R2Options>(cfg.GetSection("R2"));
if (string.IsNullOrWhiteSpace(cfg["R2:AccountId"]))
    builder.Services.AddSingleton<IObjectStore>(sp => new LocalObjectStore(cfg["LocalStore:Root"] ?? "/tmp/assetlogger-blobs", cfg["PublicBaseUrl"] ?? "http://localhost:8080"));
else
    builder.Services.AddSingleton<IObjectStore, R2ObjectStore>();
builder.Services.AddScoped<ComplianceService>();
builder.Services.AddScoped<CaptureService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<ScheduleService>();
builder.Services.AddSingleton<TokenService>();

// ---- auth: JWT for API routes; public scan routes are anonymous ----
var jwtKey = cfg["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is required (32+ chars).");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
{
    // Keep claims exactly as TokenService issues them; the default map would rename "tid" (and "sub"), and tenant resolution reads "tid".
    o.MapInboundClaims = false;
    o.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true, ValidIssuer = cfg["Jwt:Issuer"] ?? "assetlogger",
        ValidateAudience = false, ValidateLifetime = true, ClockSkew = TimeSpan.FromSeconds(30),
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey))
    };
});
builder.Services.AddAuthorizationBuilder()
    .AddPolicy("capture", p => p.RequireRole("Admin", "OpsManager", "Supervisor", "Technician", "Contractor"))
    .AddPolicy("manage", p => p.RequireRole("Admin", "OpsManager"))
    // Walk-around registration: supervisors tag and register machines on site; technicians capture only (KI-02).
    .AddPolicy("register", p => p.RequireRole("Admin", "OpsManager", "Supervisor"))
    .AddPolicy("configure", p => p.RequireRole("Admin"))
    .AddPolicy("read", p => p.RequireAuthenticatedUser());

// ---- rate limiting: the public scan route is the only unauthenticated surface ----
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("scan", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "anon",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks().AddDbContextCheck<AssetLoggerDbContext>("postgres");
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(cfg.GetSection("Cors:Origins").Get<string[]>() ?? new[] { "http://localhost:5173" }).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

// Outermost, so the request log records the status the exception handler actually sends (422 for a domain rule,
// 500 otherwise). Inside the handler it saw the exception in flight and logged every domain rule violation as a 500.
app.UseSerilogRequestLogging();

// ---- domain exceptions → problem+json with a stable code ----
app.UseExceptionHandler(h => h.Run(async ctx =>
{
    var ex = ctx.Features.Get<IExceptionHandlerFeature>()?.Error;
    if (ex is DomainException de)
    {
        ctx.Response.StatusCode = 422;
        await ctx.Response.WriteAsJsonAsync(new { type = "about:blank", title = "Domain rule violated", status = 422, detail = de.Message, code = de.Code, correlationId = ctx.TraceIdentifier });
        return;
    }
    ctx.Response.StatusCode = 500;
    await ctx.Response.WriteAsJsonAsync(new { type = "about:blank", title = "Unexpected error", status = 500, correlationId = ctx.TraceIdentifier });
}));

app.Use(async (ctx, next) =>
{
    // Correlation id: minted by the PWA per capture and replayed on sync; otherwise the trace id.
    if (ctx.Request.Headers.TryGetValue("X-Correlation-Id", out var cid) && cid.Count > 0 && cid[0]!.Length <= 64) ctx.TraceIdentifier = cid[0]!;
    ctx.Response.Headers["X-Correlation-Id"] = ctx.TraceIdentifier;
    await next();
});

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();

// ---- tenant resolution from the authenticated principal (public routes resolve from the tag themselves) ----
app.Use(async (ctx, next) =>
{
    var tid = ctx.User.FindFirstValue("tid");
    if (tid is not null && Guid.TryParse(tid, out var g)) ctx.RequestServices.GetRequiredService<TenantContext>().Resolve(g);
    await next();
});
app.UseAuthorization();

if (app.Environment.IsDevelopment()) { app.UseSwagger(); app.UseSwaggerUI(); }

app.MapHealthChecks("/healthz").AllowAnonymous();
app.MapGet("/readyz", async (AssetLoggerDbContext db) => await db.Database.CanConnectAsync() ? Results.Ok(new { ok = true }) : Results.StatusCode(503)).AllowAnonymous();

ScanEndpoints.Map(app);
AuthEndpoints.Map(app);
CaptureEndpoints.Map(app);
AssetEndpoints.Map(app);
TagEndpoints.Map(app);
TemplateEndpoints.Map(app);
DashboardEndpoints.Map(app);
ReportEndpoints.Map(app);
ScheduleEndpoints.Map(app);
DevBlobEndpoints.Map(app);

// ---- serve the built React client (clients/app/dist copied to wwwroot in the Dockerfile) ----
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapFallbackToFile("index.html");

app.Run();
