using System;

namespace StudentFeeLedger.Api.Services;

/// <summary>
/// Money rules (spec): all money is whole taka (integers).
/// discount = round(totalFee * discountPercent / 100) with .5 up,
/// i.e. MidpointRounding.AwayFromZero. Example: 8.5 -&gt; 9.
/// </summary>
public static class Pricing
{
    public static long CalcDiscount(long totalFee, decimal discountPercent)
    {
        if (totalFee < 0) throw new ArgumentOutOfRangeException(nameof(totalFee));
        ValidateDiscount(discountPercent);
        decimal raw = (decimal)totalFee * discountPercent / 100m;
        return (long)Math.Round(raw, 0, MidpointRounding.AwayFromZero);
    }
    public static long CalcPayable(long totalFee, decimal discountPercent)
        => totalFee - CalcDiscount(totalFee, discountPercent);
    public static bool IsValidDiscount(decimal discountPercent)
    {
        if (discountPercent < 0m || discountPercent > 100m) return false;
        return discountPercent == Math.Round(discountPercent, 2, MidpointRounding.AwayFromZero);
    }
    public static void ValidateDiscount(decimal discountPercent)
    {
        if (!IsValidDiscount(discountPercent))
            throw new ArgumentOutOfRangeException(nameof(discountPercent), "discountPercent must be between 0 and 100 with at most 2 decimal places.");
    }
}
