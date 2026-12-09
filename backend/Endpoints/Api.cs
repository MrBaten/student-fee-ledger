using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Npgsql;
using NpgsqlTypes;
using StudentFeeLedger.Api.Infrastructure;
using StudentFeeLedger.Api.Services;

namespace StudentFeeLedger.Api.Endpoints;

/// <summary>
/// All 12 endpoints (Minimal APIs). Every money / receipt mutation runs in a
/// single DB transaction with DB locks (never in-memory locks), so multiple
/// app instances are safe:
///  - concurrent payments/reversals on one student: SELECT ... FOR UPDATE on the student row
///  - gapless receipts: SELECT ... FOR UPDATE on branch_receipt_counters, allocate
///    seq = lastSeq + 1, INSERT payment, UPDATE counter, COMMIT in one tx.
///    A rollback rolls the counter back too, so no gap and no reuse.
///  - branch codes: pg_advisory_xact_lock inside the tx serialises allocation.
/// Error shape everywhere: { error, message } with Bengali-friendly English.
/// 400 validation, 404 not found, 409 already reversed / duplicate idempotency,
/// 422 over-due / future date / invalid business rule.
/// </summary>
public static class ApiEndpoints
{
    private const string DhakaTz = "Asia/Dhaka";
    private const string CacheBranches = "branches:all";
    private const string CachePrograms = "programs:all";

    public static WebApplication MapApi(this WebApplication app)
    {
        // ---------- 1. POST /branches ----------
        app.MapPost("/branches", async (CreateBranchRequest req, NpgsqlDataSource ds, RedisCache cache) =>
        {
            if (string.IsNullOrWhiteSpace(req?.Name))
                return Err(400, "validation_error", "Branch name is required. Please enter a branch name.");
            await using var conn = await ds.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                // Serialise branch-code allocation across ALL instances.
                await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(987654321)", conn, tx))
                    await lockCmd.ExecuteNonQueryAsync();

                long maxCode = 0;
                await using (var cmd = new NpgsqlCommand("SELECT COALESCE(MAX(CAST(receipt_branch_code AS INTEGER)), 0) FROM branches", conn, tx))
                {
                    object? v = await cmd.ExecuteScalarAsync();
                    maxCode = v is null or DBNull ? 0 : Convert.ToInt64(v);
                }
                long next = maxCode + 1;
                if (next > 99) return Err(422, "business_rule", "Maximum 99 branches reached.");
                string code = Receipt.FormatBranchCode(next);
                Guid id = Guid.NewGuid();
                DateTimeOffset created;
                await using (var cmd = new NpgsqlCommand(
                    "INSERT INTO branches (id, name, receipt_branch_code) VALUES (@id, @name, @code) RETURNING created_at", conn, tx))
                {
                    P(cmd, "id", id); P(cmd, "name", req.Name.Trim()); P(cmd, "code", code);
                    created = ToDTO(await cmd.ExecuteScalarAsync());
                }
                await using (var cmd = new NpgsqlCommand(
                    "INSERT INTO branch_receipt_counters (branch_id, last_seq) VALUES (@id, 0)", conn, tx))
                {
                    P(cmd, "id", id);
                    await cmd.ExecuteNonQueryAsync();
                }
                await tx.CommitAsync();
                await cache.InvalidateAsync(CacheBranches);
                return Results.Created($"/branches/{id}",
                    new BranchResponse(id, req.Name.Trim(), code, created));
            }
            catch { await TryRollback(tx); throw; }
        });

        // ---------- 2. GET /branches (cached 60s) ----------
        app.MapGet("/branches", async (NpgsqlDataSource ds, RedisCache cache) =>
        {
            var cached = await cache.GetAsync<List<BranchResponse>>(CacheBranches);
            if (cached is not null) return Results.Ok(cached);
            var list = new List<BranchResponse>();
            await using var conn = await ds.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                "SELECT id, name, receipt_branch_code, created_at FROM branches ORDER BY created_at ASC", conn);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                list.Add(new BranchResponse(G(r, "id"), S(r, "name"), S(r, "receipt_branch_code"), DT(r, "created_at")));
            await cache.SetAsync(CacheBranches, list);
            return Results.Ok(list);
        });

        // ---------- 3. POST /programs ----------
        app.MapPost("/programs", async (CreateProgramRequest req, NpgsqlDataSource ds, RedisCache cache) =>
        {
            if (string.IsNullOrWhiteSpace(req?.Name))
                return Err(400, "validation_error", "Program name is required. Please enter a program name.");
            if (req.Courses is null || req.Courses.Count == 0)
                return Err(400, "validation_error", "At least one course is required for a program.");
            foreach (var c in req.Courses)
            {
                if (string.IsNullOrWhiteSpace(c?.Name))
                    return Err(400, "validation_error", "Every course needs a name.");
                if (c.Fee < 0)
                    return Err(400, "validation_error", "Course fee cannot be negative. Fee must be whole taka (0 or more).");
            }
            await using var conn = await ds.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                Guid programId = Guid.NewGuid();
                DateTimeOffset programCreated;
                await using (var cmd = new NpgsqlCommand(
                    "INSERT INTO programs (id, name) VALUES (@id, @name) RETURNING created_at", conn, tx))
                {
                    P(cmd, "id", programId); P(cmd, "name", req.Name.Trim());
                    programCreated = ToDTO(await cmd.ExecuteScalarAsync());
                }
                var courses = new List<CourseResponse>();
                foreach (var c in req.Courses)
                {
                    Guid courseId = Guid.NewGuid();
                    DateTimeOffset courseCreated;
                    await using (var cmd = new NpgsqlCommand(
                        "INSERT INTO courses (id, program_id, name, current_fee) VALUES (@id, @pid, @name, @fee) RETURNING created_at", conn, tx))
                    {
                        P(cmd, "id", courseId); P(cmd, "pid", programId); P(cmd, "name", c.Name!.Trim()); P(cmd, "fee", c.Fee);
                        courseCreated = ToDTO(await cmd.ExecuteScalarAsync());
                    }
                    courses.Add(new CourseResponse(courseId, programId, c.Name.Trim(), c.Fee, courseCreated));
                }
                await tx.CommitAsync();
                await cache.InvalidateAsync(CachePrograms);
                return Results.Created($"/programs/{programId}",
                    new ProgramResponse(programId, req.Name.Trim(), programCreated, courses));
            }
            catch { await TryRollback(tx); throw; }
        });

        // ---------- 4. GET /programs (with courses + current fee, cached 60s) ----------
        app.MapGet("/programs", async (NpgsqlDataSource ds, RedisCache cache) =>
        {
            var cached = await cache.GetAsync<List<ProgramResponse>>(CachePrograms);
            if (cached is not null) return Results.Ok(cached);
            var programs = new List<ProgramResponse>();
            var byId = new Dictionary<Guid, List<CourseResponse>>();
            await using var conn = await ds.OpenConnectionAsync();
            await using (var cmd = new NpgsqlCommand("SELECT id, name, created_at FROM programs ORDER BY created_at ASC", conn))
            await using (var r = await cmd.ExecuteReaderAsync())
            {
                while (await r.ReadAsync())
                {
                    var p = new ProgramResponse(G(r, "id"), S(r, "name"), DT(r, "created_at"), new List<CourseResponse>());
                    programs.Add(p); byId[p.Id] = p.Courses;
                }
            }
            if (programs.Count > 0)
            {
                await using var cmd = new NpgsqlCommand(
                    "SELECT id, program_id, name, current_fee, created_at FROM courses ORDER BY created_at ASC", conn);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var pid = G(r, "program_id");
                    if (byId.TryGetValue(pid, out var list))
                        list.Add(new CourseResponse(G(r, "id"), pid, S(r, "name"), L(r, "current_fee"), DT(r, "created_at")));
                }
            }
            await cache.SetAsync(CachePrograms, programs);
            return Results.Ok(programs);
        });

        // ---------- 5. PATCH /courses/{courseId} ----------
        app.MapPatch("/courses/{courseId:guid}", async (Guid courseId, UpdateCourseRequest req, NpgsqlDataSource ds, RedisCache cache) =>
        {
            if (req is null || req.Fee < 0)
                return Err(400, "validation_error", "Course fee cannot be negative. Fee must be whole taka (0 or more).");
            await using var conn = await ds.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                "UPDATE courses SET current_fee = @fee WHERE id = @id RETURNING id, program_id, name, current_fee, created_at", conn);
            P(cmd, "fee", req.Fee); P(cmd, "id", courseId);
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync())
                return Err(404, "not_found", "Course not found. Please check the course and try again.");
            var course = new CourseResponse(G(r, "id"), G(r, "program_id"), S(r, "name"), L(r, "current_fee"), DT(r, "created_at"));
            await cache.InvalidateAsync(CachePrograms);
            // NOTE: changing currentFee does NOT change already-enrolled students:
            // they keep the fee snapshot stored in student_courses.
            return Results.Ok(course);
        });

        // ---------- 6. POST /students ----------
        // Optional initialPaymentAmount: same tx as enrollment, same receipt rules.
        app.MapPost("/students", async (CreateStudentRequest req, NpgsqlDataSource ds, TimeProvider time) =>
        {
            if (req is null || req.BranchId is null || req.BranchId.Value == Guid.Empty || req.ProgramId is null || req.ProgramId.Value == Guid.Empty)
                return Err(400, "validation_error", "Branch and program are required.");
            if (string.IsNullOrWhiteSpace(req.Name))
                return Err(400, "validation_error", "Student name is required.");
            string mobile = NormalizeMobile(req.Mobile);
            if (!IsValidMobile(mobile))
                return Err(400, "validation_error", "Mobile must be 10-15 digits, e.g. +8801712345678.");
            if (req.DiscountPercent is null || !Pricing.IsValidDiscount(req.DiscountPercent.Value))
                return Err(400, "validation_error", "Discount must be 0-100 with at most 2 decimal places.");
            var courseIds = (req.CourseIds ?? new List<Guid>()).Distinct().ToList();
            if (courseIds.Count == 0)
                return Err(400, "validation_error", "Select at least one course.");
            if (req.InitialPaymentAmount is < 0)
                return Err(400, "validation_error", "Initial payment cannot be negative.");

            await using var conn = await ds.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                string branchCode;
                await using (var cmd = new NpgsqlCommand("SELECT receipt_branch_code FROM branches WHERE id = @id", conn, tx))
                {
                    P(cmd, "id", req.BranchId.Value);
                    object? v = await cmd.ExecuteScalarAsync();
                    if (v is null or DBNull) return Err(404, "not_found", "Branch not found.");
                    branchCode = (string)v;
                }
                await using (var cmd = new NpgsqlCommand("SELECT id FROM programs WHERE id = @id", conn, tx))
                {
                    P(cmd, "id", req.ProgramId.Value);
                    if (await cmd.ExecuteScalarAsync() is null or DBNull)
                        return Err(404, "not_found", "Program not found.");
                }
                var courses = new List<(Guid Id, string Name, long Fee)>();
                await using (var cmd = new NpgsqlCommand(
                    "SELECT id, name, current_fee FROM courses WHERE program_id = @pid AND id = ANY(@ids)", conn, tx))
                {
                    P(cmd, "pid", req.ProgramId.Value);
                    cmd.Parameters.Add(new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = courseIds.ToArray() });
                    await using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync()) courses.Add((G(r, "id"), S(r, "name"), L(r, "current_fee")));
                }
                if (courses.Count != courseIds.Count)
                    return Err(400, "validation_error", "One or more courses do not belong to this program.");

                long totalFee = courses.Sum(c => c.Fee);
                long discount = Pricing.CalcDiscount(totalFee, req.DiscountPercent.Value);
                long payable = totalFee - discount;
                if (req.InitialPaymentAmount is > 0 && req.InitialPaymentAmount.Value > payable)
                    return Err(422, "business_rule", "Initial payment cannot be more than the payable amount.");

                Guid studentId = Guid.NewGuid();
                DateTimeOffset created;
                await using (var cmd = new NpgsqlCommand(
                    @"INSERT INTO students (id, branch_id, program_id, name, mobile, discount_percent, total_fee, total_discount, total_payable)
                      VALUES (@id, @bid, @pid, @name, @mobile, @disc, @fee, @discount, @payable) RETURNING created_at", conn, tx))
                {
                    P(cmd, "id", studentId); P(cmd, "bid", req.BranchId.Value); P(cmd, "pid", req.ProgramId.Value);
                    P(cmd, "name", req.Name.Trim()); P(cmd, "mobile", mobile); P(cmd, "disc", req.DiscountPercent.Value);
                    P(cmd, "fee", totalFee); P(cmd, "discount", discount); P(cmd, "payable", payable);
                    created = ToDTO(await cmd.ExecuteScalarAsync());
                }
                // Snapshot: later course-fee changes never affect this student.
                var studentCourses = new List<StudentCourseResponse>();
                foreach (var c in courses)
                {
                    Guid studentCourseId = Guid.NewGuid();
                    await using var cmd = new NpgsqlCommand(
                        "INSERT INTO student_courses (id, student_id, course_id, course_name, fee_snapshot) VALUES (@id, @sid, @cid, @name, @fee)", conn, tx);
                    P(cmd, "id", studentCourseId); P(cmd, "sid", studentId); P(cmd, "cid", c.Id);
                    P(cmd, "name", c.Name); P(cmd, "fee", c.Fee);
                    await cmd.ExecuteNonQueryAsync();
                    studentCourses.Add(new StudentCourseResponse(studentCourseId, c.Id, c.Name, c.Fee));
                }
                var payments = new List<PaymentResponse>();
                long totalPaid = 0;
                if (req.InitialPaymentAmount is > 0)
                {
                    var p = await InsertPaymentInTx(conn, tx, studentId, req.BranchId.Value, branchCode,
                        req.InitialPaymentAmount.Value, time.GetUtcNow(),
                        req.InitialPaymentCashierName ?? "", req.InitialPaymentIdempotencyKey);
                    payments.Add(p); totalPaid = p.Amount;
                }
                await tx.CommitAsync();
                return Results.Created($"/students/{studentId}", new StudentDetailResponse(
                    studentId, req.BranchId.Value, req.ProgramId.Value, req.Name.Trim(), mobile,
                    req.DiscountPercent.Value, totalFee, discount, payable, totalPaid, payable - totalPaid, created,
                    studentCourses, payments));
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                await TryRollback(tx);
                return Err(409, "conflict", "This payment was already recorded. Please refresh and check.");
            }
            catch { await TryRollback(tx); throw; }
        });

        // ---------- 7. GET /students ----------
        app.MapGet("/students", async (NpgsqlDataSource ds, string? search, Guid? branchId, Guid? programId, int limit = 100, int offset = 0) =>
        {
            if (limit is < 1 or > 500) return Err(400, "validation_error", "limit must be 1-500.");
            if (offset < 0) return Err(400, "validation_error", "offset cannot be negative.");
            var sql = @"SELECT s.id, s.branch_id, s.program_id, s.name, s.mobile, s.discount_percent,
                s.total_fee, s.total_discount, s.total_payable, s.created_at,
                COALESCE((SELECT SUM(amount) FROM payments WHERE student_id = s.id AND status = 'ACTIVE'), 0) AS total_paid
                FROM students s WHERE (@search::text IS NULL OR s.name ILIKE @pattern OR s.mobile ILIKE @pattern)
                AND (@branchId::uuid IS NULL OR s.branch_id = @branchId)
                AND (@programId::uuid IS NULL OR s.program_id = @programId)
                ORDER BY s.created_at DESC LIMIT @limit OFFSET @offset";
            var list = new List<StudentListItem>();
            await using var conn = await ds.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand(sql, conn);
            P(cmd, "search", string.IsNullOrWhiteSpace(search) ? null : search);
            P(cmd, "pattern", string.IsNullOrWhiteSpace(search) ? null : "%" + search!.Trim() + "%");
            P(cmd, "branchId", branchId); P(cmd, "programId", programId);
            P(cmd, "limit", limit); P(cmd, "offset", offset);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                long paid = L(r, "total_paid"), payable = L(r, "total_payable");
                list.Add(new StudentListItem(G(r, "id"), G(r, "branch_id"), G(r, "program_id"), S(r, "name"), S(r, "mobile"),
                    Dec(r, "discount_percent"), L(r, "total_fee"), L(r, "total_discount"), payable, paid, payable - paid, DT(r, "created_at")));
            }
            return Results.Ok(list);
        });

        // ---------- 8. GET /students/{studentId} ----------
        app.MapGet("/students/{studentId:guid}", async (Guid studentId, NpgsqlDataSource ds) =>
        {
            await using var conn = await ds.OpenConnectionAsync();
            StudentDetailResponse? detail;
            await using (var cmd = new NpgsqlCommand(
                @"SELECT s.*, COALESCE((SELECT SUM(amount) FROM payments WHERE student_id = s.id AND status = 'ACTIVE'), 0) AS total_paid
                  FROM students s WHERE s.id = @id", conn))
            {
                P(cmd, "id", studentId);
                await using var r = await cmd.ExecuteReaderAsync();
                if (!await r.ReadAsync()) return Err(404, "not_found", "Student not found.");
                long paid = L(r, "total_paid"), payable = L(r, "total_payable");
                detail = new StudentDetailResponse(G(r, "id"), G(r, "branch_id"), G(r, "program_id"), S(r, "name"), S(r, "mobile"),
                    Dec(r, "discount_percent"), L(r, "total_fee"), L(r, "total_discount"), payable, paid, payable - paid,
                    DT(r, "created_at"), new List<StudentCourseResponse>(), new List<PaymentResponse>());
            }
            await using (var cmd = new NpgsqlCommand(
                "SELECT id, course_id, course_name, fee_snapshot FROM student_courses WHERE student_id = @id ORDER BY course_name", conn))
            {
                P(cmd, "id", studentId);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    detail.Courses.Add(new StudentCourseResponse(G(r, "id"), G(r, "course_id"), S(r, "course_name"), L(r, "fee_snapshot")));
            }
            await using (var cmd = new NpgsqlCommand(
                "SELECT * FROM payments WHERE student_id = @id ORDER BY received_at DESC", conn))
            {
                P(cmd, "id", studentId);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) detail.Payments.Add(MapPayment(r));
            }
            return Results.Ok(detail);
        });

        // ---------- 9. POST /students/{studentId}/payments ----------
        app.MapPost("/students/{studentId:guid}/payments", async (Guid studentId, CreatePaymentRequest req, HttpRequest http, NpgsqlDataSource ds, TimeProvider time) =>
        {
            if (req is null || req.Amount <= 0)
                return Err(400, "validation_error", "Amount must be more than 0 taka.");
            // Idempotency key: Idempotency-Key header wins, body idempotencyKey is the fallback.
            string? key = http.Headers.TryGetValue("Idempotency-Key", out var hv) && !string.IsNullOrWhiteSpace(hv.ToString())
                ? hv.ToString() : req.IdempotencyKey;
            DateTimeOffset now = time.GetUtcNow();
            DateTimeOffset receivedAt = req.ReceivedAt ?? now;
            if (receivedAt > now.AddSeconds(60))
                return Err(422, "business_rule", "Payment date cannot be in the future.");

            await using var conn = await ds.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                // Idempotency: replay returns the original payment, no duplicate.
                if (!string.IsNullOrWhiteSpace(key))
                {
                    await using var cmd = new NpgsqlCommand("SELECT * FROM payments WHERE idempotency_key = @key", conn, tx);
                    P(cmd, "key", key!.Trim());
                    await using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync()) return Results.Ok(MapPayment(r));
                }
                // Serialize concurrent payments/reversals on this student.
                Guid branchId; long payable; string branchCode;
                await using (var cmd = new NpgsqlCommand(
                    "SELECT branch_id, total_payable FROM students WHERE id = @id FOR UPDATE", conn, tx))
                {
                    P(cmd, "id", studentId);
                    await using var r = await cmd.ExecuteReaderAsync();
                    if (!await r.ReadAsync()) return Err(404, "not_found", "Student not found.");
                    branchId = G(r, "branch_id"); payable = L(r, "total_payable");
                }
                long paid;
                await using (var cmd = new NpgsqlCommand(
                    "SELECT COALESCE(SUM(amount), 0) FROM payments WHERE student_id = @id AND status = 'ACTIVE'", conn, tx))
                {
                    P(cmd, "id", studentId);
                    paid = Convert.ToInt64(await cmd.ExecuteScalarAsync());
                }
                if (req.Amount > payable - paid)
                    return Err(422, "business_rule", "Amount is more than the due amount. Please check the due and try again.");
                await using (var cmd = new NpgsqlCommand("SELECT receipt_branch_code FROM branches WHERE id = @id", conn, tx))
                {
                    P(cmd, "id", branchId);
                    branchCode = (string)(await cmd.ExecuteScalarAsync())!;
                }
                var payment = await InsertPaymentInTx(conn, tx, studentId, branchId, branchCode,
                    req.Amount, receivedAt, req.CashierName ?? "", key);
                await tx.CommitAsync();
                return Results.Created($"/payments/{payment.Id}", payment);
            }
            catch (PostgresException ex) when (ex.SqlState == "23505")
            {
                await TryRollback(tx);
                if (!string.IsNullOrWhiteSpace(key))
                {
                    await using var conn2 = await ds.OpenConnectionAsync();
                    await using var cmd = new NpgsqlCommand("SELECT * FROM payments WHERE idempotency_key = @key", conn2);
                    P(cmd, "key", key!.Trim());
                    await using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync()) return Results.Ok(MapPayment(r));
                }
                return Err(409, "conflict", "This payment was already recorded. Please refresh and check.");
            }
            catch { await TryRollback(tx); throw; }
        });

        // ---------- 10. POST /payments/{paymentId}/reversal ----------
        app.MapPost("/payments/{paymentId:guid}/reversal", async (Guid paymentId, ReversalRequest req, NpgsqlDataSource ds, TimeProvider time) =>
        {
            if (string.IsNullOrWhiteSpace(req?.Reason))
                return Err(400, "validation_error", "Reversal reason is required. Please write why this payment is reversed.");
            await using var conn = await ds.OpenConnectionAsync();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                Guid studentId;
                await using (var cmd = new NpgsqlCommand(
                    "SELECT student_id, status FROM payments WHERE id = @id FOR UPDATE", conn, tx))
                {
                    P(cmd, "id", paymentId);
                    await using var r = await cmd.ExecuteReaderAsync();
                    if (!await r.ReadAsync()) return Err(404, "not_found", "Payment not found.");
                    if (S(r, "status") == "REVERSED")
                        return Err(409, "conflict", "This payment is already reversed.");
                    studentId = G(r, "student_id");
                }
                // Lock the student too, so a payment and a reversal cannot race.
                await using (var cmd = new NpgsqlCommand("SELECT id FROM students WHERE id = @id FOR UPDATE", conn, tx))
                {
                    P(cmd, "id", studentId);
                    await cmd.ExecuteScalarAsync();
                }
                PaymentResponse payment;
                await using (var cmd = new NpgsqlCommand(
                    @"UPDATE payments SET status = 'REVERSED', reversed_at = @now, reversal_reason = @reason
                      WHERE id = @id RETURNING *", conn, tx))
                {
                    P(cmd, "now", time.GetUtcNow()); P(cmd, "reason", req.Reason.Trim()); P(cmd, "id", paymentId);
                    await using var r = await cmd.ExecuteReaderAsync();
                    await r.ReadAsync();
                    payment = MapPayment(r);
                }
                await tx.CommitAsync();
                return Results.Ok(payment);
            }
            catch { await TryRollback(tx); throw; }
        });

        // ---------- 11. GET /branches/{branchId}/collections?date=YYYY-MM-DD ----------
        app.MapGet("/branches/{branchId:guid}/collections", async (Guid branchId, string? date, NpgsqlDataSource ds) =>
        {
            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
                return Err(400, "validation_error", "date must be YYYY-MM-DD, e.g. 2026-12-01.");
            await using var conn = await ds.OpenConnectionAsync();
            await using (var cmd = new NpgsqlCommand("SELECT id FROM branches WHERE id = @id", conn))
            {
                P(cmd, "id", branchId);
                if (await cmd.ExecuteScalarAsync() is null or DBNull)
                    return Err(404, "not_found", "Branch not found.");
            }
            // Day = Asia/Dhaka. Payment counts on receivedAt day, reversal on reversedAt day.
            async Task<(long Total, int Count)> Sum(string where)
            {
                await using var cmd = new NpgsqlCommand(
                    $"SELECT COALESCE(SUM(amount), 0), COUNT(*) FROM payments WHERE branch_id = @bid AND {where}", conn);
                P(cmd, "bid", branchId);
                cmd.Parameters.Add(new NpgsqlParameter("day", NpgsqlDbType.Date) { Value = day });
                await using var r = await cmd.ExecuteReaderAsync();
                await r.ReadAsync();
                return (r.GetInt64(0), (int)r.GetInt64(1));
            }
            var (received, receivedCount) = await Sum("(received_at AT TIME ZONE 'Asia/Dhaka')::date = @day");
            var (reversed, reversedCount) = await Sum("reversed_at IS NOT NULL AND (reversed_at AT TIME ZONE 'Asia/Dhaka')::date = @day");
            var receivedList = new List<PaymentResponse>();
            var reversalList = new List<PaymentResponse>();
            await using (var cmd = new NpgsqlCommand(
                "SELECT * FROM payments WHERE branch_id = @bid AND (received_at AT TIME ZONE 'Asia/Dhaka')::date = @day ORDER BY received_at", conn))
            {
                P(cmd, "bid", branchId);
                cmd.Parameters.Add(new NpgsqlParameter("day", NpgsqlDbType.Date) { Value = day });
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) receivedList.Add(MapPayment(r));
            }
            await using (var cmd = new NpgsqlCommand(
                "SELECT * FROM payments WHERE branch_id = @bid AND reversed_at IS NOT NULL AND (reversed_at AT TIME ZONE 'Asia/Dhaka')::date = @day ORDER BY reversed_at", conn))
            {
                P(cmd, "bid", branchId);
                cmd.Parameters.Add(new NpgsqlParameter("day", NpgsqlDbType.Date) { Value = day });
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) reversalList.Add(MapPayment(r));
            }
            return Results.Ok(new CollectionsResponse(day.ToString("yyyy-MM-dd"), branchId,
                received, reversed, received - reversed, receivedCount, reversedCount, receivedList, reversalList));
        });

        // ---------- 12 (bonus). GET /branches/{branchId}/due-report ----------
        app.MapGet("/branches/{branchId:guid}/due-report", async (Guid branchId, NpgsqlDataSource ds) =>
        {
            await using var conn = await ds.OpenConnectionAsync();
            await using (var chk = new NpgsqlCommand("SELECT id FROM branches WHERE id = @id", conn))
            {
                P(chk, "id", branchId);
                if (await chk.ExecuteScalarAsync() is null or DBNull)
                    return Err(404, "not_found", "Branch not found.");
            }
            var rows = new List<DueReportRow>();
            await using var cmd = new NpgsqlCommand(
                @"SELECT pr.id, pr.name, COUNT(s.id) AS student_count,
                    COALESCE(SUM(s.total_payable), 0) AS total_payable,
                    COALESCE(SUM(COALESCE(paid.total_paid, 0)), 0) AS total_paid,
                    COALESCE(SUM(s.total_payable - COALESCE(paid.total_paid, 0)), 0) AS total_due
                  FROM programs pr
                  JOIN students s ON s.program_id = pr.id AND s.branch_id = @bid
                  LEFT JOIN (SELECT student_id, SUM(amount) AS total_paid FROM payments WHERE status = 'ACTIVE' GROUP BY student_id) paid
                    ON paid.student_id = s.id
                  GROUP BY pr.id, pr.name ORDER BY pr.name", conn);
            P(cmd, "bid", branchId);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                rows.Add(new DueReportRow(G(r, "id"), S(r, "name"), (int)r.GetInt64(2), L(r, "total_payable"), L(r, "total_paid"), L(r, "total_due")));
            return Results.Ok(rows);
        });

        return app;
    }

    // ================= helpers =================

    private static IResult Err(int status, string error, string message)
        => Results.Json(new { error, message }, statusCode: status);

    private static async Task TryRollback(NpgsqlTransaction tx)
    {
        try { await tx.RollbackAsync(); } catch { /* already rolled back */ }
    }

    private static void P(NpgsqlCommand cmd, string name, object? value)
        => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static Guid G(NpgsqlDataReader r, string name) => r.GetGuid(r.GetOrdinal(name));
    private static string S(NpgsqlDataReader r, string name) => r.GetString(r.GetOrdinal(name));
    private static long L(NpgsqlDataReader r, string name) => r.GetInt64(r.GetOrdinal(name));
    private static decimal Dec(NpgsqlDataReader r, string name) => r.GetDecimal(r.GetOrdinal(name));
    // Npgsql returns timestamptz as DateTime (Utc), not DateTimeOffset — convert explicitly.
    private static DateTimeOffset ToDTO(object? v) => v switch
    {
        DateTimeOffset dto => dto,
        DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)),
        _ => throw new InvalidCastException($"Cannot convert {(v?.GetType().Name ?? "null")} to DateTimeOffset."),
    };
    private static DateTimeOffset DT(NpgsqlDataReader r, string name) => ToDTO(r.GetValue(r.GetOrdinal(name)));
    private static DateTimeOffset? DTN(NpgsqlDataReader r, string name)
    {
        int i = r.GetOrdinal(name);
        return r.IsDBNull(i) ? null : ToDTO(r.GetValue(i));
    }
    private static string? SN(NpgsqlDataReader r, string name)
    {
        int i = r.GetOrdinal(name);
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    private static PaymentResponse MapPayment(NpgsqlDataReader r) => new(
        G(r, "id"), G(r, "student_id"), G(r, "branch_id"), L(r, "amount"),
        S(r, "receipt_number"), DT(r, "received_at"), S(r, "cashier_name"),
        S(r, "status"), DTN(r, "reversed_at"), SN(r, "reversal_reason"), SN(r, "idempotency_key"));

    private static string NormalizeMobile(string? mobile)
        => (mobile ?? "").Replace(" ", "").Replace("\t", "").Trim();

    private static bool IsValidMobile(string normalized)
        => Regex.IsMatch(normalized, @"^\+?\d{10,15}$");

    /// <summary>
    /// Allocate a receipt + insert a payment inside the caller's transaction.
    /// Caller MUST already hold the student lock / have validated due.
    /// Locks the branch counter row FOR UPDATE, so concurrent payments on the
    /// same branch serialise and sequences stay gapless.
    /// </summary>
    private static async Task<PaymentResponse> InsertPaymentInTx(
        NpgsqlConnection conn, NpgsqlTransaction tx,
        Guid studentId, Guid branchId, string branchCode,
        long amount, DateTimeOffset receivedAt, string cashierName, string? idempotencyKey)
    {
        long lastSeq;
        await using (var cmd = new NpgsqlCommand(
            "SELECT last_seq FROM branch_receipt_counters WHERE branch_id = @bid FOR UPDATE", conn, tx))
        {
            P(cmd, "bid", branchId);
            object? v = await cmd.ExecuteScalarAsync();
            if (v is null or DBNull)
            {
                // Defensive: counter should always exist (created with branch).
                await using var ins = new NpgsqlCommand(
                    "INSERT INTO branch_receipt_counters (branch_id, last_seq) VALUES (@bid, 0) ON CONFLICT DO NOTHING", conn, tx);
                P(ins, "bid", branchId);
                await ins.ExecuteNonQueryAsync();
                lastSeq = 0;
            }
            else lastSeq = Convert.ToInt64(v);
        }
        long seq = lastSeq + 1;
        string receipt = Receipt.FormatReceipt(branchCode, seq);
        Guid paymentId = Guid.NewGuid();
        await using (var cmd = new NpgsqlCommand(
            @"INSERT INTO payments (id, student_id, branch_id, amount, receipt_number, received_at, cashier_name, status, idempotency_key)
              VALUES (@id, @sid, @bid, @amount, @receipt, @received, @cashier, 'ACTIVE', @idem)", conn, tx))
        {
            P(cmd, "id", paymentId); P(cmd, "sid", studentId); P(cmd, "bid", branchId);
            P(cmd, "amount", amount); P(cmd, "receipt", receipt); P(cmd, "received", receivedAt);
            P(cmd, "cashier", cashierName);
            P(cmd, "idem", string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim());
            await cmd.ExecuteNonQueryAsync();
        }
        await using (var cmd = new NpgsqlCommand(
            "UPDATE branch_receipt_counters SET last_seq = @seq WHERE branch_id = @bid", conn, tx))
        {
            P(cmd, "seq", seq); P(cmd, "bid", branchId);
            await cmd.ExecuteNonQueryAsync();
        }
        return new PaymentResponse(paymentId, studentId, branchId, amount, receipt,
            receivedAt, cashierName, "ACTIVE", null, null,
            string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim());
    }
}
