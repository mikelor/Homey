using Homey.Domain;

namespace Homey.Domain.Tests;

public class ScoreCalculatorTests
{
    [Fact]
    public void The_worked_example_from_the_data_model_gives_80()
    {
        // weights Location 2, Kitchen 1, Bathrooms 1, Outside 1; ratings Location High, Kitchen Med, Bathrooms High, Outside Low
        var score = ScoreCalculator.Score([(2m, 3), (1m, 2), (1m, 3), (1m, 1)], totalCategories: 4);
        Assert.Equal(80m, score!.Value);
    }

    [Fact]
    public void All_high_is_100_and_all_low_is_one_third()
    {
        Assert.Equal(100m, ScoreCalculator.Score([(1m, 3), (2m, 3)], 2)!.Value);
        Assert.Equal(33.3m, Math.Round(ScoreCalculator.Score([(1m, 1), (2m, 1)], 2)!.Value, 1));
    }

    [Fact]
    public void Unrated_categories_are_left_out_not_counted_as_zero()
    {
        var half = ScoreCalculator.Score([(1m, 3)], totalCategories: 4);
        Assert.Equal(100m, half!.Value);
    }

    [Fact]
    public void Nothing_rated_means_no_score()
    {
        Assert.Null(ScoreCalculator.Score([], 4));
    }

    [Fact]
    public void Zero_weights_are_ignored_and_all_zero_weights_mean_no_score()
    {
        Assert.Equal(100m, ScoreCalculator.Score([(0m, 1), (1m, 3)], 2)!.Value);
        Assert.Null(ScoreCalculator.Score([(0m, 3)], 1));
    }

    [Fact]
    public void Coverage_tells_a_half_rated_home_from_a_fully_rated_one()
    {
        Assert.Equal((1, 4), ScoreCalculator.Coverage([(1m, 3)], 4));
    }

    [Fact]
    public void Household_score_is_the_mean_of_the_members_who_rated()
    {
        Assert.Equal(75m, ScoreCalculator.HouseholdScore([100m, 50m, null]));
        Assert.Null(ScoreCalculator.HouseholdScore([null, null]));
    }
}

public class MonthlyCostTests
{
    private static CostAssumptions Assumptions(decimal rate = 0.06m, decimal down = 0.20m, decimal? taxRate = 0.006m, decimal insurance = 1200m, decimal pmi = 0m) =>
        new() { InterestRate = rate, TermYears = 30, DownPaymentPct = down, PropertyTaxRate = taxRate, InsuranceAnnual = insurance, PmiAnnualRate = pmi };

    [Fact]
    public void Principal_and_interest_matches_the_standard_formula()
    {
        // $400,000 loan at 6% over 30 years is $2,398.20 a month.
        var pi = MonthlyCost.PrincipalAndInterest(400000m, 0.06m, 30);
        Assert.Equal(2398.20m, Math.Round(pi, 2));
    }

    [Fact]
    public void A_zero_rate_divides_the_loan_evenly()
    {
        Assert.Equal(1000m, MonthlyCost.PrincipalAndInterest(360000m, 0m, 30));
    }

    [Fact]
    public void Total_adds_interest_tax_insurance_and_hoa()
    {
        var c = MonthlyCost.Calculate(500000m, Assumptions(), taxAnnualFromListing: 3000m, taxAnnualOverride: null, hoaMonthly: 100m)!;
        Assert.Equal(2398.20m, Math.Round(c.PrincipalAndInterest, 2));
        Assert.Equal(250m, c.Tax);
        Assert.Equal(100m, c.Insurance);
        Assert.Equal(100m, c.Hoa);
        Assert.Equal(0m, c.Pmi);
        Assert.Equal(2848.20m, Math.Round(c.Total, 2));
        Assert.Equal(TaxSource.Listing, c.TaxSource);
        Assert.Empty(c.Warnings);
    }

    [Fact]
    public void An_override_beats_the_listing_which_beats_the_rate()
    {
        var a = Assumptions();
        Assert.Equal(TaxSource.Override, MonthlyCost.Calculate(500000m, a, 3000m, 4800m, 0m)!.TaxSource);
        Assert.Equal(400m, MonthlyCost.Calculate(500000m, a, 3000m, 4800m, 0m)!.Tax);
        Assert.Equal(TaxSource.Estimated, MonthlyCost.Calculate(500000m, a, null, null, 0m)!.TaxSource);
        Assert.Equal(250m, MonthlyCost.Calculate(500000m, a, null, null, 0m)!.Tax);
    }

    [Fact]
    public void Missing_tax_with_no_rate_still_gives_a_total_and_a_warning()
    {
        var c = MonthlyCost.Calculate(500000m, Assumptions(taxRate: null), null, null, 0m)!;
        Assert.Equal(0m, c.Tax);
        Assert.Contains(c.Warnings, w => w.Contains("tax", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Pmi_applies_only_when_the_down_payment_is_under_twenty_percent()
    {
        var withPmi = MonthlyCost.Calculate(500000m, Assumptions(down: 0.10m, pmi: 0.006m), 3000m, null, 0m)!;
        // loan 450,000 * 0.6% / 12 = 225
        Assert.Equal(225m, withPmi.Pmi);
        var none = MonthlyCost.Calculate(500000m, Assumptions(down: 0.20m, pmi: 0.006m), 3000m, null, 0m)!;
        Assert.Equal(0m, none.Pmi);
    }

    [Theory]
    [InlineData(null, 0.2, 1200.0)]
    [InlineData(0.06, null, 1200.0)]
    [InlineData(0.06, 0.2, null)]
    public void Without_the_owners_assumptions_there_is_no_total_and_no_made_up_number(double? rate, double? down, double? insurance)
    {
        var a = new CostAssumptions { InterestRate = (decimal?)rate, DownPaymentPct = (decimal?)down, InsuranceAnnual = (decimal?)insurance };
        Assert.False(a.IsComplete);
        Assert.Null(MonthlyCost.Calculate(500000m, a, 3000m, null, 0m));
    }

    [Fact]
    public void No_price_means_no_total()
    {
        Assert.Null(MonthlyCost.Calculate(null, Assumptions(), 3000m, null, 0m));
    }

    [Fact]
    public void A_cheaper_home_shows_the_difference_per_month()
    {
        var a = Assumptions();
        var x = MonthlyCost.Calculate(500000m, a, 3000m, null, 100m)!;
        var y = MonthlyCost.Calculate(450000m, a, 2700m, null, 100m)!;
        Assert.True(MonthlyCost.Difference(x, y) > 0);
    }

    [Fact]
    public void Assumptions_round_trip_through_json_and_missing_json_is_incomplete()
    {
        var json = CostAssumptions.ToJson(Assumptions());
        var back = CostAssumptions.FromJson(json);
        Assert.Equal(0.06m, back.InterestRate);
        Assert.True(back.IsComplete);
        Assert.False(CostAssumptions.FromJson(null).IsComplete);
        Assert.False(CostAssumptions.FromJson("not json").IsComplete);
    }
}

public class HoaMathTests
{
    [Theory]
    [InlineData(HoaFrequency.Monthly, 120, 120)]
    [InlineData(HoaFrequency.Quarterly, 120, 40)]
    [InlineData(HoaFrequency.Semiannual, 120, 20)]
    [InlineData(HoaFrequency.Annual, 120, 10)]
    [InlineData(HoaFrequency.OneTime, 500, 0)]
    public void Monthly_equivalent_by_frequency(HoaFrequency f, double amount, double expected) =>
        Assert.Equal((decimal)expected, HoaMath.MonthlyEquivalent((decimal)amount, f));

    [Fact]
    public void Mixed_fees_sum_to_a_monthly_total_and_one_time_fees_are_listed_separately()
    {
        var fees = new[] { (76m, HoaFrequency.Monthly), (118m, HoaFrequency.Quarterly), (160m, HoaFrequency.Quarterly), (500m, HoaFrequency.OneTime) };
        Assert.Equal(168.67m, Math.Round(HoaMath.MonthlyTotal(fees), 2));
        Assert.Equal(500m, HoaMath.OneTimeTotal(fees));
    }
}
