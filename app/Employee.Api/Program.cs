using System.Text.Json;
using Amazon;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Employee.Api.Data;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
var isMigration = args.Contains("--migrate", StringComparer.Ordinal);
var appSecretArn = isMigration ? builder.Configuration["DB_APP_SECRET_ARN"] : null;
RdsCredentials? appCredentials = null;
var connectionString = builder.Configuration.GetConnectionString("Default");

if (string.IsNullOrWhiteSpace(connectionString))
{
    var secretArn = isMigration
        ? builder.Configuration["DB_ADMIN_SECRET_ARN"] ?? builder.Configuration["DB_SECRET_ARN"]
        : builder.Configuration["DB_SECRET_ARN"];
    if (string.IsNullOrWhiteSpace(secretArn))
        throw new InvalidOperationException("Set ConnectionStrings:Default or the appropriate database secret ARN.");

    var region = builder.Configuration["AWS_REGION"]
        ?? throw new InvalidOperationException("AWS_REGION is required when using Secrets Manager.");
    var credentials = await LoadCredentialsAsync(
        secretArn,
        region,
        isMigration ? builder.Configuration["DB_NAME"] : null);
    if (isMigration && !string.IsNullOrWhiteSpace(appSecretArn))
    {
        appCredentials = await LoadCredentialsAsync(
            appSecretArn,
            region,
            builder.Configuration["DB_NAME"]);
        credentials = credentials with
        {
            Host = string.IsNullOrWhiteSpace(credentials.Host) ? appCredentials.Host : credentials.Host,
            Port = credentials.Port ?? appCredentials.Port,
            Dbname = string.IsNullOrWhiteSpace(credentials.Dbname) ? appCredentials.Dbname : credentials.Dbname
        };
    }
    connectionString = BuildConnectionString(credentials);
}

builder.Services.AddDbContext<EmployeeDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHealthChecks().AddDbContextCheck<EmployeeDbContext>("database");

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("employee-api"))
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddConsoleExporter())
    .WithMetrics(metrics => metrics
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddRuntimeInstrumentation()
        .AddConsoleExporter());

var app = builder.Build();

app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
        if (exception is not null)
            app.Logger.LogError(
                exception,
                "Unhandled exception processing {Method} {Path}",
                context.Request.Method,
                context.Request.Path);

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new
        {
            title = "An unexpected error occurred.",
            status = StatusCodes.Status500InternalServerError
        });
    });
});

if (isMigration)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<EmployeeDbContext>();
    await db.Database.MigrateAsync();
    if (!string.IsNullOrWhiteSpace(appSecretArn))
    {
        appCredentials ??= await LoadCredentialsAsync(
            appSecretArn,
            builder.Configuration["AWS_REGION"]
                ?? throw new InvalidOperationException("AWS_REGION is required when using Secrets Manager."),
            builder.Configuration["DB_NAME"]);
        await ConfigureApplicationRoleAsync(connectionString!, appCredentials);
    }
    return;
}

app.UseSwagger();
app.UseSwaggerUI();

app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false
});
app.MapHealthChecks("/health/ready");
app.MapControllers();
app.Run();

static async Task<RdsCredentials> LoadCredentialsAsync(string secretArn, string region, string? databaseName = null)
{
    using var secretsManager = new AmazonSecretsManagerClient(RegionEndpoint.GetBySystemName(region));
    var secret = await secretsManager.GetSecretValueAsync(new GetSecretValueRequest { SecretId = secretArn });
    var secretString = secret.SecretString
        ?? throw new InvalidOperationException("The database credentials secret has no string value.");
    var credentials = JsonSerializer.Deserialize<RdsCredentials>(
                          secretString,
                          new JsonSerializerOptions(JsonSerializerDefaults.Web))
                      ?? throw new InvalidOperationException("The database credentials secret has invalid JSON.");
    return string.IsNullOrWhiteSpace(databaseName)
        ? credentials
        : credentials with { Dbname = databaseName };
}

static string BuildConnectionString(RdsCredentials credentials)
{
    var port = credentials.Port ?? 5432;
    if (port is < 1 or > 65535)
        throw new InvalidOperationException("The database credentials secret specifies an invalid port.");

    return new NpgsqlConnectionStringBuilder
    {
        Host = string.IsNullOrWhiteSpace(credentials.Host)
            ? throw new InvalidOperationException("The database credentials do not specify a host.")
            : credentials.Host,
        Port = port,
        Database = string.IsNullOrWhiteSpace(credentials.Dbname)
            ? throw new InvalidOperationException("The database credentials do not specify a database.")
            : credentials.Dbname,
        Username = credentials.Username,
        Password = credentials.Password,
        SslMode = SslMode.VerifyFull
    }.ConnectionString;
}

static async Task ConfigureApplicationRoleAsync(string adminConnectionString, RdsCredentials appCredentials)
{
    await using var connection = new NpgsqlConnection(adminConnectionString);
    await connection.OpenAsync();
    await using (var exists = new NpgsqlCommand("SELECT 1 FROM pg_roles WHERE rolname = @role", connection))
    {
        exists.Parameters.AddWithValue("role", appCredentials.Username);
        var roleExists = await exists.ExecuteScalarAsync() is not null;
        await using var quote = new NpgsqlCommand("SELECT quote_literal(@password)", connection);
        quote.Parameters.AddWithValue("password", appCredentials.Password);
        var quotedPassword = (string)(await quote.ExecuteScalarAsync()
            ?? throw new InvalidOperationException("Could not safely quote the application password."));
        var sql = roleExists
            ? $"ALTER ROLE employee_app WITH LOGIN PASSWORD {quotedPassword}"
            : $"CREATE ROLE employee_app WITH LOGIN PASSWORD {quotedPassword}";
        await using var role = new NpgsqlCommand(sql, connection);
        await role.ExecuteNonQueryAsync();
    }

    var databaseName = appCredentials.Dbname
        ?? throw new InvalidOperationException("The application database secret does not specify a database.");
    var quotedDatabaseName = "\"" + databaseName.Replace("\"", "\"\"") + "\"";
    await using var grants = new NpgsqlCommand(
        $"""
        GRANT CONNECT ON DATABASE {quotedDatabaseName} TO employee_app;
        GRANT USAGE ON SCHEMA public TO employee_app;
        GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO employee_app;
        GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO employee_app;
        ALTER DEFAULT PRIVILEGES FOR ROLE employee_admin IN SCHEMA public
          GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO employee_app;
        ALTER DEFAULT PRIVILEGES FOR ROLE employee_admin IN SCHEMA public
          GRANT USAGE, SELECT ON SEQUENCES TO employee_app;
        """,
        connection);
    await grants.ExecuteNonQueryAsync();
}

internal sealed record RdsCredentials(string? Host, int? Port, string? Dbname, string Username, string Password);
