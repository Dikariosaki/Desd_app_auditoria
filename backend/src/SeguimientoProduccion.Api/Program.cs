using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using Microsoft.IdentityModel.Tokens;
using SeguimientoProduccion.Api.Services;
using SeguimientoProduccion.Application.Abstractions;
using SeguimientoProduccion.Application.Services;
using SeguimientoProduccion.Infrastructure.Persistence;
using SeguimientoProduccion.Infrastructure.Security;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = ProductionSpreadsheetReader.MaximumFileBytes + 1024 * 1024);
builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "Seguimiento de producción API", Version = "v1" });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Token JWT obtenido en /api/auth/login."
    });
    options.OperationFilter<SwaggerAuthorizeOperationFilter>();
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProductionSpreadsheetReader>();
builder.Services.AddScoped<IProductionRepository, EfProductionRepository>();
builder.Services.AddScoped<IPasswordHasher, BCryptPasswordHasher>();
builder.Services.AddScoped<AuthenticationService>();
builder.Services.AddScoped<ProductionService>();

var connectionString = builder.Configuration.GetConnectionString("Production")
    ?? throw new InvalidOperationException("Configura ConnectionStrings:Production para SQL Server.");
var sqlConnection = new SqlConnectionStringBuilder(connectionString);
if (string.IsNullOrWhiteSpace(sqlConnection.DataSource))
{
    var server = builder.Configuration["Database:Server"];
    if (string.IsNullOrWhiteSpace(server))
        throw new InvalidOperationException("Configura Database:Server para SQL Server.");
    var port = builder.Configuration.GetValue<int?>("Database:Port");
    if (port is < 1 or > 65535)
        throw new InvalidOperationException("Database:Port debe estar entre 1 y 65535.");
    sqlConnection.DataSource = port is null ? server : $"{server},{port}";
}
if (string.IsNullOrWhiteSpace(sqlConnection.InitialCatalog))
    sqlConnection.InitialCatalog = builder.Configuration["Database:Name"] ?? "Desd_app";
builder.Services.AddDbContext<ProductionDbContext>(options => options.UseSqlServer(sqlConnection.ConnectionString));

var issuer = builder.Configuration["Auth:Issuer"] ?? "DESD.Production";
var audience = builder.Configuration["Auth:Audience"] ?? "DESD.Production.Web";
var secret = Environment.GetEnvironmentVariable("AUTH_SIGNING_KEY");
byte[] signingKey;
if (!string.IsNullOrWhiteSpace(secret) && Encoding.UTF8.GetByteCount(secret) >= 32)
    signingKey = Encoding.UTF8.GetBytes(secret);
else if (builder.Environment.IsDevelopment())
    signingKey = RandomNumberGenerator.GetBytes(64);
else
    throw new InvalidOperationException("Define AUTH_SIGNING_KEY con al menos 32 caracteres en producción.");

builder.Services.AddSingleton(new JwtTokenIssuer(signingKey, issuer, audience, TimeProvider.System));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.MapInboundClaims = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = issuer,
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(signingKey),
        ValidateLifetime = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = ClaimTypes.Name,
        RoleClaimType = ClaimTypes.Role
    };
    options.Events = new JwtBearerEvents
    {
        OnTokenValidated = async context =>
        {
            var idValue = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(idValue, out var id)) { context.Fail("Token sin identidad válida."); return; }
            var repository = context.HttpContext.RequestServices.GetRequiredService<IProductionRepository>();
            var user = await repository.FindUserByIdAsync(id, context.HttpContext.RequestAborted);
            if (user is null || !user.IsActive) { context.Fail("La cuenta está inactiva."); return; }
            if (context.Principal?.Identity is not ClaimsIdentity identity) { context.Fail("Identidad no válida."); return; }
            foreach (var claim in identity.FindAll(ClaimTypes.Role).ToArray()) identity.RemoveClaim(claim);
            foreach (var claim in identity.FindAll("is_admin").ToArray()) identity.RemoveClaim(claim);
            identity.AddClaim(new Claim(ClaimTypes.Role, user.HasAdministratorAccess ? "admin" : user.Role));
            identity.AddClaim(new Claim("is_admin", user.IsAdmin ? "true" : "false"));
            identity.AddClaim(new Claim(ClaimTypes.Name, user.Username));
        }
    };
});
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options => options.AddPolicy("login", context =>
    RateLimitPartition.GetFixedWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
    {
        PermitLimit = 8,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
        AutoReplenishment = true
    })));

var app = builder.Build();
app.UseExceptionHandler();
app.UseRateLimiter();
if (builder.Configuration.GetValue("Security:UseHttpsRedirection", !app.Environment.IsDevelopment()))
    app.UseHttpsRedirection();
if (builder.Configuration.GetValue("Swagger:Enabled", app.Environment.IsDevelopment()))
{
    app.UseSwagger();
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/swagger/v1/swagger.json", "Seguimiento de producción API v1"));
}
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ProductionDbContext>();
    if (builder.Configuration.GetValue("Database:InitializeSchema", false))
        await DatabaseInitializer.InitializeAsync(db);
    var bootstrapUsername = Environment.GetEnvironmentVariable("AUTH_BOOTSTRAP_ADMIN_USERNAME");
    var bootstrapPassword = Environment.GetEnvironmentVariable("AUTH_BOOTSTRAP_ADMIN_PASSWORD");
    if (!string.IsNullOrWhiteSpace(bootstrapUsername) || !string.IsNullOrWhiteSpace(bootstrapPassword))
    {
        if (string.IsNullOrWhiteSpace(bootstrapUsername) || string.IsNullOrWhiteSpace(bootstrapPassword) || bootstrapPassword.Length < 12)
            throw new InvalidOperationException("Configura ambos valores AUTH_BOOTSTRAP_ADMIN_USERNAME y AUTH_BOOTSTRAP_ADMIN_PASSWORD; la contraseña debe tener al menos 12 caracteres.");
        await scope.ServiceProvider.GetRequiredService<AuthenticationService>()
            .CreateOrUpdateBootstrapAdminAsync(bootstrapUsername, bootstrapPassword, CancellationToken.None);
    }
}

app.Run();

public partial class Program { }
