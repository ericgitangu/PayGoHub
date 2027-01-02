using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using PayGoHub.Application.Interfaces;
using PayGoHub.Infrastructure.Data;
using PayGoHub.Infrastructure.Seed;
using PayGoHub.Infrastructure.Services;
using PayGoHub.Web.Middleware;

var builder = WebApplication.CreateBuilder(args);

// Configure forwarded headers for Fly.io proxy (MUST be before other middleware)
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// Load environment variables from .env file
var envPath = Path.Combine(builder.Environment.ContentRootPath, ".env");
if (File.Exists(envPath))
{
    foreach (var line in File.ReadAllLines(envPath))
    {
        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
        var parts = line.Split('=', 2);
        if (parts.Length == 2)
        {
            Environment.SetEnvironmentVariable(parts[0].Trim(), parts[1].Trim());
        }
    }
}

// Add DbContext
builder.Services.AddDbContext<PayGoHubDbContext>(options =>
    options.UseNpgsql(
        PostgresConnectionString.Normalize(builder.Configuration.GetConnectionString("DefaultConnection")),
        // Neon suspends when idle, so the first query after a pause can hit a dead pooled connection.
        // The limits keep startup inside Cloud Run's probe window when the database is down.
        npgsql => npgsql.EnableRetryOnFailure(3, TimeSpan.FromSeconds(5), null)));

// Add Google OAuth Authentication
var googleClientId = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID")
    ?? builder.Configuration["Authentication:Google:ClientId"]
    ?? "";
var googleClientSecret = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_SECRET")
    ?? builder.Configuration["Authentication:Google:ClientSecret"]
    ?? "";

// Persist Data Protection keys in DB so OAuth correlation survives container restarts
builder.Services.AddDataProtection()
    .PersistKeysToDbContext<PayGoHubDbContext>()
    .SetApplicationName("PayGoHub");

var hasGoogleOAuth = !string.IsNullOrEmpty(googleClientId) && !string.IsNullOrEmpty(googleClientSecret);

var authBuilder = builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = hasGoogleOAuth
        ? GoogleDefaults.AuthenticationScheme
        : CookieAuthenticationDefaults.AuthenticationScheme;
})
.AddCookie(options =>
{
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.LoginPath = "/Account/Landing";
    options.AccessDeniedPath = "/Account/Landing";
});

if (hasGoogleOAuth)
{
    authBuilder.AddGoogle(options =>
    {
        options.ClientId = googleClientId;
        options.ClientSecret = googleClientSecret;
        options.CallbackPath = "/signin-google";
        options.SaveTokens = true;
        options.Scope.Add("profile");
        options.Scope.Add("email");
        options.Events.OnCreatingTicket = async context =>
        {
            var picture = context.User.GetProperty("picture").GetString();
            if (!string.IsNullOrEmpty(picture))
            {
                context.Identity?.AddClaim(new System.Security.Claims.Claim("picture", picture));
            }
        };
    });
}

// Add existing services
builder.Services.AddScoped<IDashboardService, DashboardService>();
builder.Services.AddScoped<ICustomerService, CustomerService>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddScoped<ILoanService, LoanService>();
builder.Services.AddScoped<IInstallationService, InstallationService>();
builder.Services.AddScoped<IDeviceService, DeviceService>();

// Add M-services
builder.Services.AddScoped<IMomoPaymentService, MomoPaymentService>();
builder.Services.AddScoped<IM2MCommandService, M2MCommandService>();
builder.Services.AddScoped<ITokenGenerationService, TokenGenerationService>();
builder.Services.AddScoped<IMegaSmsService, MegaSmsService>();

// Add Activity logging
builder.Services.AddScoped<IActivityLogService, ActivityLogService>();

// Add HTTP client for M2M callbacks
builder.Services.AddHttpClient("M2MCallback", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);
});

// Add MVC and API controllers
builder.Services.AddControllersWithViews();

// Add Swagger/OpenAPI
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "PayGoHub API",
        Version = "v1",
        Description = "PayGoHub - M-Services Integration Backend for Solarium\n\n" +
                      "Provides endpoints for MoMo payments, M2M device commands, and token generation.",
        Contact = new OpenApiContact
        {
            Name = "PayGoHub Team",
            Email = "dev@plugintheworld.com"
        }
    });

    options.AddSecurityDefinition("ApiKey", new OpenApiSecurityScheme
    {
        Description = "API Key for authentication. Use 'API-KEY' or 'X-API-Key' header.",
        Name = "X-API-Key",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey,
        Scheme = "ApiKeyScheme"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "ApiKey"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// Apply migrations and seed data
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var logger = services.GetRequiredService<ILogger<Program>>();
    var context = services.GetRequiredService<PayGoHubDbContext>();

    // Try to apply migrations, but continue even if they fail (for already-applied schemas)
    try
    {
        await context.Database.MigrateAsync();
        logger.LogInformation("Database migrations applied successfully.");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "An error occurred while migrating the database. Continuing startup.");
    }

    // Always try to seed data
    try
    {
        // The demo API keys are written in this public repository, so they are opt-in outside Development.
        var seedDemoApiClients = app.Environment.IsDevelopment()
            || app.Configuration.GetValue<bool>("Seed:DemoApiClients");
        await DbSeeder.SeedAsync(context, seedDemoApiClients);
        logger.LogInformation("Database seeding completed.");
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "An error occurred while seeding the database.");
    }
}

// Configure the HTTP request pipeline.
// MUST be first - handle forwarded headers from Fly.io proxy
app.UseForwardedHeaders();

// Enable Swagger in all environments for API documentation
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "PayGoHub API v1");
    options.RoutePrefix = "api-docs";
    options.DocumentTitle = "PayGoHub API Documentation";
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

// Add authentication middleware
app.UseAuthentication();

// API key authentication for the machine-facing routes
app.UseWhen(context => ApiKeyAuthenticationMiddleware.RequiresApiKey(context.Request.Path), appBuilder =>
{
    appBuilder.UseMiddleware<ApiKeyAuthenticationMiddleware>();
});

app.UseAuthorization();

app.MapStaticAssets();

// Readiness: fails when the database is unreachable or its schema is behind.
// Keep uptime monitors and Cloud Run liveness probes off this path, or Neon never scales to zero.
app.MapGet("/health", async (PayGoHubDbContext db, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeout.CancelAfter(TimeSpan.FromSeconds(10));
    try
    {
        var pending = (await db.Database.GetPendingMigrationsAsync(timeout.Token)).ToList();
        if (pending.Count == 0)
        {
            return Results.Ok(new { status = "healthy" });
        }

        logger.LogError("Health check failed: {Count} pending migrations", pending.Count);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Health check failed: database unreachable");
    }

    return Results.Json(new { status = "unhealthy" }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

// Liveness: the process is up. Does not touch the database.
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" }));

// Map API controllers
app.MapControllers();

// Dashboard route
app.MapControllerRoute(
    name: "dashboard",
    pattern: "dashboard",
    defaults: new { controller = "Home", action = "Index" });

// Standard MVC routes for all controllers
app.MapControllerRoute(
    name: "default",
    pattern: "{controller}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();

// Exposes the entry point to WebApplicationFactory in tests.
public partial class Program { }
