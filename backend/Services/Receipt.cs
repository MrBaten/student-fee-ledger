using System;

namespace StudentFeeLedger.Api.Services;

/// <summary>
/// Receipt format: 10 digits = 2-digit branchCode + 8-digit per-branch sequence, zero-padded.
/// Example: branchCode "01", seq 1 =&gt; "0100000001".
/// Gapless-ness is NOT achieved here alone: callers must allocate the sequence
/// inside the SAME database transaction as the payment INSERT, holding
/// SELECT ... FOR UPDATE on the branch_receipt_counters row, so a rollback
/// rolls the counter back too (see Endpoints/Api.cs). This method is pure formatting.
/// </summary>
public static class Receipt
{
    public static string FormatReceipt(string branchCode, long seq)
    {
        if (string.IsNullOrWhiteSpace(branchCode) || branchCode.Length != 2)
            throw new ArgumentException("branchCode must be exactly 2 digits.", nameof(branchCode));
        foreach (char c in branchCode)
            if (c < '0' || c > '9') throw new ArgumentException("branchCode must be digits only.", nameof(branchCode));
        if (seq < 1 || seq > 99_999_999L)
            throw new ArgumentOutOfRangeException(nameof(seq), "Per-branch sequence must be 1..99999999.");
        return string.Concat(branchCode, seq.ToString("D8"));
    }
    public static string FormatBranchCode(long number)
    {
        if (number < 1 || number > 99)
            throw new ArgumentOutOfRangeException(nameof(number), "Branch code supports 01..99 branches.");
        return number.ToString("D2");
    }
}
