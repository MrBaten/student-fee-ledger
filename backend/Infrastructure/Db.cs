using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Npgsql;

namespace StudentFeeLedger.Api.Infrastructure;

/// <summary>
/// NpgsqlDataSource factory + schema creation. No seed data (spec).
/// Env precedence: DATABASE_URL &gt; ConnectionStrings__Default &gt;
/// POSTGRES_CONNECTION_STRING &gt; appsettings ConnectionStrings:Default.
/// DATABASE_URL may be postgres://user:pass@host:port/db?sslmode=...
/// </summary>
public static class Db
{
    public static string ResolveConnectionString(IConfiguration config)
    {
        string? url = Environment.GetEnvironmentVariable("DATABASE_URL");
        if (!string.IsNullOrWhiteSpace(url)) return FromDatabaseUrl(url);

        string? fromEnv = Environment.GetEnvironmentVariable("POSTGRES_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv;

        string? fromConfig = config.GetConnectionString("Default");
        if (!string.IsNullOrWhiteSpace(fromConfig)) return fromConfig;

        // Local dev default (override with env vars in production / compose).
        return "Host=localhost;Port=5432;Database=student_fee_ledger;Username=postgres;Password=postgres";
    }

    public static string FromDatabaseUrl(string url)
    {
        var uri = new Uri(url);
        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 5432,
            Username = userInfo.Length > 0 ? Uri.UnescapeDataString(userInfo[0]) : "postgres",
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "",
            Database = uri.AbsolutePath.TrimStart('/'),
            SslMode = SslMode.Prefer,
        };
        // Preserve query params such as sslmode / pool settings.
        if (!string.IsNullOrEmpty(uri.Query))
        {
            var query = uri.Query.TrimStart('?');
            foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] kv = pair.Split('=', 2);
                if (kv.Length == 2 && kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase))
                    builder.SslMode = Enum.Parse<SslMode>(kv[1], ignoreCase: true);
            }
        }
        return builder.ToString();
    }

    public static NpgsqlDataSource CreateDataSource(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        return builder.Build();
    }

    /// <summary>Full schema. Idempotent: safe to run on every startup.</summary>
    public static async Task EnsureSchemaAsync(NpgsqlDataSource dataSource, CancellationToken ct = default)
    {
        const string sql = @"
CREATE TABLE IF NOT EXISTS branches (
    id UUID PRIMARY KEY,
    name TEXT NOT NULL,
    receipt_branch_code TEXT NOT NULL UNIQUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS branch_receipt_counters (
    branch_id UUID PRIMARY KEY REFERENCES branches(id) ON DELETE CASCADE,
    last_seq BIGINT NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS programs (
    id UUID PRIMARY KEY,
    name TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS courses (
    id UUID PRIMARY KEY,
    program_id UUID NOT NULL REFERENCES programs(id) ON DELETE CASCADE,
    name TEXT NOT NULL,
    current_fee BIGINT NOT NULL DEFAULT 0 CHECK (current_fee >= 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS idx_courses_program ON courses(program_id);
CREATE TABLE IF NOT EXISTS students (
    id UUID PRIMARY KEY,
    branch_id UUID NOT NULL REFERENCES branches(id) ON DELETE RESTRICT,
    program_id UUID NOT NULL REFERENCES programs(id) ON DELETE RESTRICT,
    name TEXT NOT NULL,
    mobile TEXT NOT NULL,
    discount_percent NUMERIC(5,2) NOT NULL DEFAULT 0 CHECK (discount_percent >= 0 AND discount_percent <= 100),
    total_fee BIGINT NOT NULL DEFAULT 0 CHECK (total_fee >= 0),
    total_discount BIGINT NOT NULL DEFAULT 0 CHECK (total_discount >= 0),
    total_payable BIGINT NOT NULL DEFAULT 0 CHECK (total_payable >= 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS idx_students_branch ON students(branch_id);
CREATE INDEX IF NOT EXISTS idx_students_program ON students(program_id);
CREATE INDEX IF NOT EXISTS idx_students_created ON students(created_at DESC);
CREATE TABLE IF NOT EXISTS student_courses (
    id UUID PRIMARY KEY,
    student_id UUID NOT NULL REFERENCES students(id) ON DELETE CASCADE,
    course_id UUID NOT NULL REFERENCES courses(id) ON DELETE RESTRICT,
    course_name TEXT NOT NULL,
    fee_snapshot BIGINT NOT NULL CHECK (fee_snapshot >= 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (student_id, course_id)
);
CREATE INDEX IF NOT EXISTS idx_student_courses_student ON student_courses(student_id);
CREATE TABLE IF NOT EXISTS payments (
    id UUID PRIMARY KEY,
    student_id UUID NOT NULL REFERENCES students(id) ON DELETE RESTRICT,
    branch_id UUID NOT NULL REFERENCES branches(id) ON DELETE RESTRICT,
    amount BIGINT NOT NULL CHECK (amount > 0),
    receipt_number TEXT NOT NULL UNIQUE,
    received_at TIMESTAMPTZ NOT NULL,
    cashier_name TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE','REVERSED')),
    reversed_at TIMESTAMPTZ NULL,
    reversal_reason TEXT NULL,
    idempotency_key TEXT NULL UNIQUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS idx_payments_student ON payments(student_id);
CREATE INDEX IF NOT EXISTS idx_payments_branch_received ON payments(branch_id, received_at);
CREATE INDEX IF NOT EXISTS idx_payments_branch_reversed ON payments(branch_id, reversed_at);
";
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
