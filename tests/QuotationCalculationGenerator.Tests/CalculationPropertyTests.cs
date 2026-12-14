using QuotationCalculationGenerator.Models;
using QuotationCalculationGenerator.Services;

namespace QuotationCalculationGenerator.Tests;

/// <summary>
/// Invariants that must hold for any quotation, checked on thousands of generated inputs.
/// The seed is fixed so a failure always reproduces; the failing case is printed in the assertion message.
/// </summary>
public class CalculationPropertyTests
{
    private const int Cases = 5000;
    private static readonly decimal[] Rates = { 0m, 5m, 6m, 8m, 10m };

    private readonly CalculationService _calc = new();

    private sealed record Case(TaxedAmount[] Lines, DiscountType DiscountType, decimal DiscountValue,
        decimal Shipping, decimal Fees, decimal ChargesRate)
    {
        public override string ToString() =>
            $"lines=[{string.Join(", ", Lines.Select(l => $"{l.Amount}@{l.TaxRate}%"))}] " +
            $"discount={DiscountValue}{(DiscountType == DiscountType.Percentage ? "%" : "")} " +
            $"shipping={Shipping} fees={Fees} chargesRate={ChargesRate}%";
    }

    private static IEnumerable<Case> Generate(int seed, bool singleRate = false)
    {
        var rnd = new Random(seed);
        decimal Money(int maxRinggit) => rnd.Next(0, maxRinggit * 100 + 1) / 100m;
        decimal Rate() => Rates[rnd.Next(Rates.Length)];

        for (var i = 0; i < Cases; i++)
        {
            var oneRate = Rate();
            var lines = Enumerable.Range(0, rnd.Next(0, 8))
                .Select(_ => new TaxedAmount(rnd.Next(4) == 0 ? Money(5) : Money(20_000), singleRate ? oneRate : Rate()))
                .ToArray();
            var type = rnd.Next(2) == 0 ? DiscountType.Percentage : DiscountType.Fixed;
            var value = type == DiscountType.Percentage ? rnd.Next(0, 121) : Money(30_000);
            var shipping = rnd.Next(3) == 0 ? 0m : Money(500);
            var fees = rnd.Next(3) == 0 ? 0m : Money(300);
            var chargesRate = singleRate ? 0m : Rate();
            yield return new Case(lines, type, value, shipping, fees, chargesRate);
        }
    }

    private QuotationTotals Run(Case c) =>
        _calc.CalculateTotals(c.Lines, c.DiscountType, c.DiscountValue, c.Shipping, c.Fees, c.ChargesRate);

    private static void Check(bool condition, string what, Case c, QuotationTotals t) =>
        Assert.True(condition, $"{what}\n  input:  {c}\n  totals: subtotal={t.Subtotal} discount={t.DiscountAmount} tax={t.TaxAmount} grand={t.GrandTotal} " +
                               $"breakdown=[{string.Join(", ", t.TaxBreakdown)}]");

    [Fact]
    public void Totals_AreInternallyConsistent()
    {
        foreach (var c in Generate(seed: 20261214))
        {
            var t = Run(c);
            var charges = c.Shipping + c.Fees;

            Check(t.Subtotal == c.Lines.Sum(l => l.Amount), "subtotal = sum of lines", c, t);
            Check(t.DiscountAmount >= 0 && t.DiscountAmount <= t.Subtotal, "0 <= discount <= subtotal", c, t);
            Check(t.TaxableAmount == t.Subtotal - t.DiscountAmount, "net = subtotal - discount", c, t);
            Check(t.TaxAmount == t.TaxBreakdown.Sum(x => x.TaxAmount), "tax = sum of tax per rate", c, t);
            Check(t.GrandTotal == t.TaxableAmount + t.TaxAmount + t.ShippingFee + t.OtherFees,
                "grand = net + tax + shipping + fees", c, t);

            foreach (var line in t.TaxBreakdown)
            {
                Check(line.Rate > 0, "only taxed rates are listed", c, t);
                Check(line.TaxableAmount > 0, "taxable amount per rate is positive", c, t);
                Check(line.TaxAmount == Math.Round(line.TaxableAmount * line.Rate / 100m, 2, MidpointRounding.AwayFromZero),
                    "tax per rate = rate x its taxable amount, rounded to the sen", c, t);
            }
            Check(t.TaxBreakdown.Select(x => x.Rate).Distinct().Count() == t.TaxBreakdown.Count, "one entry per rate", c, t);

            // The discount is shared out completely: what is taxed adds up to the net amount of the taxed lines
            // (plus the charges when they are taxed), never more than the lines themselves.
            var taxedLines = c.Lines.Where(l => l.TaxRate > 0).Sum(l => l.Amount);
            var taxedCharges = c.ChargesRate > 0 ? charges : 0m;
            var taxedBase = t.TaxBreakdown.Sum(x => x.TaxableAmount);
            Check(taxedBase <= taxedLines + taxedCharges, "taxed base never exceeds the taxed lines + charges", c, t);
            if (c.Lines.All(l => l.TaxRate > 0) && c.Lines.Length > 0)
                Check(taxedBase == t.TaxableAmount + taxedCharges, "all lines taxed: taxed base = net (+ charges)", c, t);
        }
    }

    [Fact]
    public void SingleRate_MatchesTheOriginalFormula()
    {
        // Before per-line tax: Tax = (Subtotal - Discount) x rate. Same-rate quotations must not change.
        foreach (var c in Generate(seed: 7, singleRate: true))
        {
            var t = Run(c);
            var rate = c.Lines.FirstOrDefault().TaxRate;
            var expectedTax = rate > 0 ? Math.Round(t.TaxableAmount * rate / 100m, 2, MidpointRounding.AwayFromZero) : 0m;
            Check(t.TaxAmount == expectedTax, "single-rate tax = net x rate", c, t);

            var legacy = _calc.CalculateTotals(c.Lines.Select(l => l.Amount), c.DiscountType, c.DiscountValue, rate, c.Shipping, c.Fees);
            Check(legacy.GrandTotal == t.GrandTotal && legacy.TaxAmount == t.TaxAmount, "single-rate overload agrees", c, t);
        }
    }

    [Fact]
    public void LineOrder_DoesNotChangeTheTotals()
    {
        var rnd = new Random(99);
        foreach (var c in Generate(seed: 42))
        {
            var t = Run(c);
            var shuffled = c with { Lines = c.Lines.OrderBy(_ => rnd.Next()).ToArray() };
            var s = Run(shuffled);
            Check(t.GrandTotal == s.GrandTotal && t.TaxBreakdown.SequenceEqual(s.TaxBreakdown), "order-independent", c, t);
        }
    }

    [Fact]
    public void SplittingALine_AtTheSameRate_GivesTheSameTax()
    {
        // Two lines of 60 + 40 at 8% must tax like one line of 100 at 8% (tax is per rate, not per line).
        foreach (var c in Generate(seed: 5).Where(c => c.Lines.Length > 0))
        {
            var first = c.Lines[0];
            var half = Math.Round(first.Amount / 2m, 2);
            var split = c with { Lines = c.Lines.Skip(1).Append(first with { Amount = half }).Append(first with { Amount = first.Amount - half }).ToArray() };
            var t = Run(c);
            var s = Run(split);
            Check(t.TaxBreakdown.SequenceEqual(s.TaxBreakdown) && t.GrandTotal == s.GrandTotal, "split line taxes the same", c, t);
        }
    }
}
