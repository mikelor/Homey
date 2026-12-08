using System.Text.Json;

namespace Homey.Domain;

/// <summary>The weighted score from docs/data-model.md 3.2. Low=1, Med=2, High=3; unrated categories are left out.</summary>
public static class ScoreCalculator
{
    private const decimal MaxValue = 3m;

    /// <summary>100 * sum(weight * value) / (sum(weight) * 3), over the categories this person rated. Null when nothing is rated.</summary>
    public static decimal? Score(IEnumerable<(decimal Weight, int Value)> rated, int totalCategories)
    {
        var used = rated.Where(r => r.Weight > 0).ToList();
        var weightSum = used.Sum(r => r.Weight);
        if (used.Count == 0 || weightSum == 0) return null;
        return 100m * used.Sum(r => r.Weight * r.Value) / (weightSum * MaxValue);
    }

    /// <summary>How many of the categories were rated, so a half-rated home is not mistaken for a fully rated one.</summary>
    public static (int Rated, int Total) Coverage(IEnumerable<(decimal Weight, int Value)> rated, int totalCategories) =>
        (rated.Count(), totalCategories);

    /// <summary>The household score is the mean across the members who rated the home.</summary>
    public static decimal? HouseholdScore(IEnumerable<decimal?> memberScores)
    {
        var scores = memberScores.Where(s => s is not null).Select(s => s!.Value).ToList();
        return scores.Count == 0 ? null : scores.Average();
    }
}

public enum HoaFrequency { Monthly, Quarterly, Semiannual, Annual, OneTime }

public static class HoaMath
{
    public static decimal MonthlyEquivalent(decimal amount, HoaFrequency f) => f switch
    {
        HoaFrequency.Monthly => amount,
        HoaFrequency.Quarterly => amount / 3m,
        HoaFrequency.Semiannual => amount / 6m,
        HoaFrequency.Annual => amount / 12m,
        _ => 0m, // one-time fees are cash to close, not a monthly cost
    };

    public static decimal MonthlyTotal(IEnumerable<(decimal Amount, HoaFrequency Frequency)> fees) =>
        fees.Sum(f => MonthlyEquivalent(f.Amount, f.Frequency));

    public static decimal OneTimeTotal(IEnumerable<(decimal Amount, HoaFrequency Frequency)> fees) =>
        fees.Where(f => f.Frequency == HoaFrequency.OneTime).Sum(f => f.Amount);
}

/// <summary>The owner's numbers. Nothing here has a real-looking default: unset stays unset (D-11).</summary>
public sealed class CostAssumptions
{
    public decimal? InterestRate { get; set; }
    public int TermYears { get; set; } = 30;
    public decimal? DownPaymentPct { get; set; }
    /// <summary>Used only when a listing states no tax and there is no override.</summary>
    public decimal? PropertyTaxRate { get; set; }
    public decimal? InsuranceAnnual { get; set; }
    /// <summary>Annual PMI as a fraction of the loan, applied only when the down payment is under 20%.</summary>
    public decimal PmiAnnualRate { get; set; }

    public bool IsComplete => InterestRate is not null && DownPaymentPct is not null && InsuranceAnnual is not null && TermYears > 0;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string ToJson(CostAssumptions a) => JsonSerializer.Serialize(a, Json);

    public static CostAssumptions FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new CostAssumptions();
        try { return JsonSerializer.Deserialize<CostAssumptions>(json, Json) ?? new CostAssumptions(); }
        catch (JsonException) { return new CostAssumptions(); }
    }
}

public enum TaxSource { Override, Listing, Estimated, Unknown }

public sealed record MonthlyCostResult(
    decimal PrincipalAndInterest, decimal Tax, decimal Insurance, decimal Hoa, decimal Pmi, TaxSource TaxSource, IReadOnlyList<string> Warnings)
{
    public decimal Total => PrincipalAndInterest + Tax + Insurance + Hoa + Pmi;
}

/// <summary>Total monthly cost (docs/data-model.md 3.1): principal and interest, tax, insurance, all HOA fees, PMI if it applies.</summary>
public static class MonthlyCost
{
    public static decimal PrincipalAndInterest(decimal loan, decimal annualRate, int years)
    {
        var n = years * 12;
        if (loan <= 0 || n <= 0) return 0m;
        if (annualRate == 0m) return loan / n;
        var r = (double)annualRate / 12.0;
        var payment = (double)loan * r / (1.0 - Math.Pow(1.0 + r, -n));
        return (decimal)payment;
    }

    /// <summary>Null when the owner has not supplied their assumptions or there is no price. Never invents a number.</summary>
    public static MonthlyCostResult? Calculate(decimal? price, CostAssumptions a, decimal? taxAnnualFromListing, decimal? taxAnnualOverride, decimal hoaMonthly)
    {
        if (price is not { } p || p <= 0 || !a.IsComplete) return null;

        var warnings = new List<string>();
        var loan = p * (1m - a.DownPaymentPct!.Value);
        var pi = PrincipalAndInterest(loan, a.InterestRate!.Value, a.TermYears);

        decimal taxAnnual;
        TaxSource source;
        if (taxAnnualOverride is { } o) (taxAnnual, source) = (o, TaxSource.Override);
        else if (taxAnnualFromListing is { } l && l > 0) (taxAnnual, source) = (l, TaxSource.Listing);
        else if (a.PropertyTaxRate is { } rate) (taxAnnual, source) = (p * rate, TaxSource.Estimated);
        else
        {
            (taxAnnual, source) = (0m, TaxSource.Unknown);
            warnings.Add("Property tax is unknown: the listing has none and no tax rate is set.");
        }

        var pmi = a.DownPaymentPct < 0.20m ? loan * a.PmiAnnualRate / 12m : 0m;
        return new MonthlyCostResult(pi, taxAnnual / 12m, a.InsuranceAnnual!.Value / 12m, hoaMonthly, pmi, source, warnings);
    }

    /// <summary>Positive when <paramref name="other"/> is cheaper per month than <paramref name="home"/>.</summary>
    public static decimal Difference(MonthlyCostResult home, MonthlyCostResult other) => home.Total - other.Total;
}
