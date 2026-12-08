using System;
using System.Collections.Generic;

namespace StudentFeeLedger.Api;

// ---------------------------------------------------------------------------
// Entities (DB rows). All money is whole taka (long). All timestamps are
// timestamptz (DateTimeOffset, stored as UTC). "Day" for reports is always
// Asia/Dhaka, applied in SQL, never in C# local time.
// ---------------------------------------------------------------------------

public record Branch(
    Guid Id,
    string Name,
    string ReceiptBranchCode,
    DateTimeOffset CreatedAt);

public record Program(
    Guid Id,
    string Name,
    DateTimeOffset CreatedAt);

public record Course(
    Guid Id,
    Guid ProgramId,
    string Name,
    long CurrentFee,
    DateTimeOffset CreatedAt);

public record Student(
    Guid Id,
    Guid BranchId,
    Guid ProgramId,
    string Name,
    string Mobile,
    decimal DiscountPercent,
    long TotalFee,
    long TotalDiscount,
    long TotalPayable,
    DateTimeOffset CreatedAt);

public record StudentCourse(
    Guid Id,
    Guid StudentId,
    Guid CourseId,
    string CourseName,
    long FeeSnapshot,
    DateTimeOffset CreatedAt);

public record Payment(
    Guid Id,
    Guid StudentId,
    Guid BranchId,
    long Amount,
    string ReceiptNumber,
    DateTimeOffset ReceivedAt,
    string CashierName,
    string Status, // ACTIVE | REVERSED
    DateTimeOffset? ReversedAt,
    string? ReversalReason,
    string? IdempotencyKey,
    DateTimeOffset CreatedAt);

// ---------------------------------------------------------------------------
// Request DTOs
// ---------------------------------------------------------------------------

public record CreateBranchRequest(string? Name);

public record CreateCourseDto(string? Name, long Fee);

public record CreateProgramRequest(string? Name, List<CreateCourseDto>? Courses);

public record UpdateCourseRequest(long Fee);

public record CreateStudentRequest(
    Guid? BranchId,
    Guid? ProgramId,
    string? Name,
    string? Mobile,
    decimal? DiscountPercent,
    List<Guid>? CourseIds,
    // Optional: enrollment-time payment, created in the SAME transaction as
    // the student (same gapless receipt rules). If absent / 0, no payment.
    long? InitialPaymentAmount,
    string? InitialPaymentCashierName,
    string? InitialPaymentIdempotencyKey);

public record CreatePaymentRequest(
    long Amount,
    string? CashierName,
    string? IdempotencyKey,
    // Optional back-date. If absent, server now (TimeProvider UTC) is used.
    // Never allowed in the future (beyond 60s clock skew) -> 422.
    DateTimeOffset? ReceivedAt);

public record ReversalRequest(string? Reason);

// ---------------------------------------------------------------------------
// Response DTOs (camelCase via JSON options in Program.cs)
// ---------------------------------------------------------------------------

public record CourseResponse(Guid Id, Guid ProgramId, string Name, long CurrentFee, DateTimeOffset CreatedAt);

public record ProgramResponse(Guid Id, string Name, DateTimeOffset CreatedAt, List<CourseResponse> Courses);

public record StudentCourseResponse(Guid Id, Guid CourseId, string CourseName, long FeeSnapshot);

public record PaymentResponse(
    Guid Id, Guid StudentId, Guid BranchId, long Amount, string ReceiptNumber,
    DateTimeOffset ReceivedAt, string CashierName, string Status,
    DateTimeOffset? ReversedAt, string? ReversalReason, string? IdempotencyKey);

public record StudentListItem(
    Guid Id, Guid BranchId, Guid ProgramId, string Name, string Mobile,
    decimal DiscountPercent, long TotalFee, long TotalDiscount, long TotalPayable,
    long TotalPaid, long Due, DateTimeOffset CreatedAt);

public record StudentDetailResponse(
    Guid Id, Guid BranchId, Guid ProgramId, string Name, string Mobile,
    decimal DiscountPercent, long TotalFee, long TotalDiscount, long TotalPayable,
    long TotalPaid, long Due, DateTimeOffset CreatedAt,
    List<StudentCourseResponse> Courses, List<PaymentResponse> Payments);

public record BranchResponse(Guid Id, string Name, string ReceiptBranchCode, DateTimeOffset CreatedAt);

public record CollectionsResponse(
    string Date, Guid BranchId, long TotalReceived, long TotalReversed, long Net,
    int ReceivedCount, int ReversedCount,
    List<PaymentResponse> PaymentsReceived, List<PaymentResponse> Reversals);

public record DueReportRow(
    Guid ProgramId, string ProgramName, int StudentCount,
    long TotalPayable, long TotalPaid, long TotalDue);
