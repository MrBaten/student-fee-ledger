using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace StudentFeeLedger.Api.Infrastructure;

/// <summary>
/// Optional cache for branches/programs (60s TTL). If Redis is unreachable
/// or unset, the API continues WITHOUT cache -- Redis must never take the
/// API down. Env: REDIS_CONNECTION_STRING &gt; REDIS_URL.
/// </summary>
public sealed class RedisCache
{
    private readonly ILogger<RedisCache> _logger;
    private readonly Lazy<Task<ConnectionMultiplexer?>> _lazy;
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(60);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public RedisCache(IConfiguration config, ILogger<RedisCache> logger)
    {
        _logger = logger;
        string? conn = Environment.GetEnvironmentVariable("REDIS_CONNECTION_STRING")
            ?? Environment.GetEnvironmentVariable("REDIS_URL")
            ?? config["REDIS_CONNECTION_STRING"];
        _lazy = new Lazy<Task<ConnectionMultiplexer?>>(() => ConnectAsync(conn));
    }

    private async Task<ConnectionMultiplexer?> ConnectAsync(string? conn)
    {
        if (string.IsNullOrWhiteSpace(conn)) return null;
        try
        {
            var mux = await ConnectionMultiplexer.ConnectAsync(conn);
            _logger.LogInformation("Redis connected.");
            return mux;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redis unavailable, continuing without cache.");
            return null;
        }
    }

    public bool IsAvailable => _lazy.IsValueCreated && _lazy.Value.IsCompletedSuccessfully && _lazy.Value.Result is not null;

    public async Task<T?> GetAsync<T>(string key)
    {
        try
        {
            var mux = await _lazy.Value;
            if (mux is null) return default;
            RedisValue value = await mux.GetDatabase().StringGetAsync(key);
            if (value.IsNullOrEmpty) return default;
            return JsonSerializer.Deserialize<T>(value!, JsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redis GET failed for {Key}, falling back to DB.", key);
            return default;
        }
    }

    public async Task SetAsync<T>(string key, T value)
    {
        try
        {
            var mux = await _lazy.Value;
            if (mux is null) return;
            string json = JsonSerializer.Serialize(value, JsonOptions);
            await mux.GetDatabase().StringSetAsync(key, json, Ttl);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redis SET failed for {Key}.", key);
        }
    }

    public async Task InvalidateAsync(params string[] keys)
    {
        try
        {
            var mux = await _lazy.Value;
            if (mux is null) return;
            var db = mux.GetDatabase();
            foreach (string key in keys) await db.KeyDeleteAsync(key);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redis invalidate failed.");
        }
    }

    public async Task<string> PingAsync()
    {
        try
        {
            var mux = await _lazy.Value;
            if (mux is null) return "unavailable";
            await mux.GetDatabase().PingAsync();
            return "ok";
        }
        catch { return "unavailable"; }
    }
}
