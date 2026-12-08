using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using StudentFeeLedger.Api.Endpoints;
using StudentFeeLedger.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// --- Port / URLs: PORT or ASPNETCORE_URLS, default http://localhost:8080 -------
string port = Environment.GetEnvironmentVariable("PORT") ?? "";
string urls = Environment.GetEnvironmentVariable("ASPNETCORE_URLS") ?? "";
if (!string.IsNullOrWhiteSpace(port) && string.IsNullOrWhiteSpace(urls))
    urls = "http://localhost:" + port;
if (string.IsNullOrWhiteSpace(urls))
    urls = "http://localhost:8080";
builder.WebHost.UseUrls(urls);

// --- JSON: camelCase, as the frontend expects --------------------------------
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
});

// --- CORS: allow all (no login; branch is chosen in the UI) ------------------
builder.Services.AddCors(o => o.AddPolicy("AllowAll", p => p
    .AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader()));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "Student Fee & Due Ledger API",
        Version = "v1",
        Description = "Onnorokom Projukti Limited - Student Fee & Due Ledger. All money in whole taka. Days are Asia/Dhaka."
    });
});

// --- Time: injectable TimeProvider (spec) ------------------------------------
builder.Services.AddSingleton(TimeProvider.System);

// --- Postgres + Redis ----------------------------------------------------------
string connectionString = Db.ResolveConnectionString(builder.Configuration);
builder.Services.AddSingleton(Db.CreateDataSource(connectionString));
builder.Services.AddSingleton<RedisCache>();

var app = builder.Build();

// --- Schema (no seed data) ----------------------------------------------------
try
{
    var ds = app.Services.GetRequiredService<NpgsqlDataSource>();
    await Db.EnsureSchemaAsync(ds, app.Lifetime.ApplicationStopping);
    app.Logger.LogInformation("Database schema ensured.");
}
catch (Exception ex)
{
    // Fail fast: without Postgres the ledger cannot guarantee gapless receipts.
    app.Logger.LogError(ex, "Failed to ensure database schema.");
    throw;
}

app.UseCors("AllowAll");
app.UseSwagger();
app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Student Fee & Due Ledger API v1"));

// --- Health -------------------------------------------------------------------
app.MapGet("/health", async (NpgsqlDataSource ds, RedisCache cache) =>
{
    string dbStatus;
    try
    {
        await using var conn = await ds.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("SELECT 1", conn);
        await cmd.ExecuteScalarAsync();
        dbStatus = "ok";
    }
    catch { dbStatus = "error"; }
    string redis = await cache.PingAsync();
    string status = dbStatus == "ok" ? "ok" : "degraded";
    return Results.Json(new { status, db = dbStatus, redis });
});

// --- All 12 API endpoints ------------------------------------------------------
app.MapApi();

app.Run();
