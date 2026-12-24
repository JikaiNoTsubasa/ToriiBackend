using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Torii.Api.Data;
using Torii.Api.Data.Seeders;
using Torii.Api.Handlers;
using Torii.Api.Json;
using Torii.Api.Logging;
using Torii.Api.Managers;
using Torii.Api.Services;
using Torii.Api.Services.Auditing;
using Torii.Api.Services.InboundMail;
using Torii.Api.Services.Tenancy;

// Console logger until the host is built, so startup failures are logged too.
Log.Logger = LoggingExtensions.CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    const string CorsPolicy = "ToriiFrontend";

    // --- Logging (Serilog: console + rolling files) ---
    builder.AddToriiLogging();

    // --- Configuration ---
    builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));
    var jwt = builder.Configuration.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
    builder.Services.Configure<FileStorageOptions>(builder.Configuration.GetSection("Storage"));
    builder.Services.Configure<AuditOptions>(builder.Configuration.GetSection("Audit"));

    // --- Database (PostgreSQL through EF Core) ---
    builder.Services.AddDbContext<ToriiDbContext>(options =>
        options.UseNpgsql(builder.Configuration.GetConnectionString("ToriiDb")));

    // --- Application services ---
    builder.Services.AddScoped<ITokenService, TokenService>();
    builder.Services.AddScoped<IAuthService, AuthService>();
    builder.Services.AddScoped<AdminSeeder>();
    builder.Services.AddScoped<TicketManager>();
    builder.Services.AddScoped<PartyManager>();
    builder.Services.AddScoped<UserManager>();
    builder.Services.AddScoped<TicketEdgeManager>();
    builder.Services.AddScoped<ProfileManager>();
    builder.Services.AddScoped<NotificationManager>();
    builder.Services.AddScoped<AccountRequestManager>();
    builder.Services.AddScoped<ProjectCategoryManager>();
    builder.Services.AddScoped<ProjectManager>();
    builder.Services.AddScoped<TaskCategoryManager>();
    builder.Services.AddScoped<TaskFolderManager>();
    builder.Services.AddScoped<TaskManager>();

    // --- Tenancy: tenant context of the request (filled by TenantContextFilter), platform managers ---
    builder.Services.AddScoped<TenantContext>();
    builder.Services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
    builder.Services.AddScoped<TenantContextResolver>();
    builder.Services.AddScoped<TenantManager>();
    builder.Services.AddScoped<TenantMemberManager>();

    // --- Audit log (R43–R49): actor of the scope, event writer, platform reading, retention ---
    builder.Services.AddScoped<AuditContext>();
    builder.Services.AddScoped<IAuditContext>(sp => sp.GetRequiredService<AuditContext>());
    builder.Services.AddScoped<AuditWriter>();
    builder.Services.AddScoped<AuditLogManager>();
    builder.Services.AddHostedService<AuditRetentionWorker>();

    builder.Services.AddSingleton<IFileStorage, DiskFileStorage>();

    // --- Inbound emails (IMAP mailboxes → tickets), configured by administrators ---
    // Mailbox secrets are encrypted with Data Protection: its key ring is kept on disk, outside
    // the database (losing it means entering the secrets again).
    builder.Services.AddDataProtection()
        .SetApplicationName("Torii")
        .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(
            builder.Environment.ContentRootPath,
            builder.Configuration["DataProtection:KeysPath"] ?? "storage/keys")));
    builder.Services.AddSingleton<MailSecretProtector>();
    builder.Services.AddSingleton<InboundMailboxLocks>();
    builder.Services.AddHttpClient<MicrosoftTokenClient>(client => client.Timeout = TimeSpan.FromSeconds(15));
    builder.Services.AddScoped<ImapConnector>();
    builder.Services.AddScoped<InboundEmailProcessor>();
    builder.Services.AddScoped<InboundMailboxPoller>();
    builder.Services.AddScoped<InboundMailboxManager>();
    builder.Services.AddHostedService<InboundEmailWorker>();

    // --- JWT Bearer authentication ---
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = jwt.Issuer,
                ValidAudience = jwt.Audience,
                IssuerSigningKey = new SymmetricSecurityKey(
                    Encoding.UTF8.GetBytes(string.IsNullOrEmpty(jwt.Key)
                        ? new string('0', 32) // placeholder so the API can start without a configured key
                        : jwt.Key)),
                ClockSkew = TimeSpan.FromSeconds(30),
            };
        });
    builder.Services.AddAuthorization();

    // --- CORS for the Angular frontend in dev ---
    builder.Services.AddCors(options =>
        options.AddPolicy(CorsPolicy, policy => policy
            .WithOrigins("http://localhost:4200")
            .AllowAnyHeader()
            .AllowAnyMethod()));

    // --- Centralized error handling as ProblemDetails (RFC 9457) ---
    builder.Services.AddProblemDetails(options =>
        options.CustomizeProblemDetails = ctx =>
        {
            // Common context added to every error response.
            ctx.ProblemDetails.Instance ??=
                $"{ctx.HttpContext.Request.Method} {ctx.HttpContext.Request.Path}";
            ctx.ProblemDetails.Extensions.TryAdd("traceId",
                Activity.Current?.Id ?? ctx.HttpContext.TraceIdentifier);
        });
    builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

    // --- JSON: enums as UPPERCASE strings, as in the database ---
    // Controllers (MVC) and the rest of the pipeline (ProblemDetails, OpenAPI) share the same rule.
    builder.Services.AddControllers(options => options.Filters.Add<TenantContextFilter>())
        .AddJsonOptions(options => options.JsonSerializerOptions.UseUpperCaseEnumStrings());
    builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.UseUpperCaseEnumStrings());
    builder.Services.AddOpenApi();

    var app = builder.Build();

    // One line per request; placed first so it also times the error handling below.
    app.UseToriiRequestLogging();

    // Must come before the other middlewares to catch every exception.
    app.UseExceptionHandler();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
    }

    app.UseHttpsRedirection();
    app.UseCors(CorsPolicy);
    app.UseAuthentication();
    // Actor and request of the audit entries (after authentication: reads the JWT claims).
    app.UseMiddleware<AuditContextMiddleware>();
    app.UseAuthorization();
    app.MapControllers();

    // --- Initial data (first admin account) ---
    await app.SeedDatabaseAsync();

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException) // thrown on purpose by `dotnet ef`
{
    Log.Fatal(ex, "Torii API terminated unexpectedly.");
}
finally
{
    await Log.CloseAndFlushAsync();
}
