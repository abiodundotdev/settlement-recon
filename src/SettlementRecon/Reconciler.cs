namespace SettlementRecon;

/// <summary>
/// Two-pass reconciliation.
/// Pass 1 matches on the shared reference (the provider's transaction id stored by the ledger).
/// Pass 2 pairs what is left by account, amount and a time window, for rows whose reference was lost or mistyped.
/// Duplicated references on either side are reported before matching, because a duplicate settlement is money paid twice.
/// </summary>
public static class Reconciler
{
    public static (List<ReconLine> Lines, ReconSummary Summary) Run(IReadOnlyList<Txn> provider, IReadOnlyList<Txn> ledger, ReconOptions options)
    {
        var lines = new List<ReconLine>();
        var p = Dedupe(provider, Finding.DuplicateInProvider, lines);
        var l = Dedupe(ledger, Finding.DuplicateInLedger, lines);

        var ledgerByRef = l.Where(t => t.Reference.Length > 0).ToDictionary(t => t.Reference);
        var unmatchedP = new List<Txn>();
        var usedL = new HashSet<Txn>(ReferenceEqualityComparer.Instance);

        foreach (var pt in p)
        {
            if (pt.Reference.Length == 0 || !ledgerByRef.TryGetValue(pt.Reference, out var lt)) { unmatchedP.Add(pt); continue; }
            usedL.Add(lt);
            if (pt.Currency != lt.Currency) lines.Add(new(Finding.CurrencyMismatch, pt, lt, $"{pt.Currency} vs {lt.Currency}"));
            else if (Math.Abs(pt.Amount - lt.Amount) <= options.Tolerance) lines.Add(new(Finding.Matched, pt, lt, ""));
            else lines.Add(new(Finding.AmountMismatch, pt, lt, $"provider {Csv.Format(pt.Amount)}, ledger {Csv.Format(lt.Amount)}"));
        }

        // Pass 2: closest-in-time candidate with the same account, currency and amount.
        var remainingL = l.Where(t => !usedL.Contains(t)).ToList();
        foreach (var pt in unmatchedP.OrderBy(t => t.Timestamp))
        {
            var candidate = remainingL
                .Where(lt => lt.Currency == pt.Currency && Math.Abs(lt.Amount - pt.Amount) <= options.Tolerance
                             && string.Equals(lt.Account, pt.Account, StringComparison.OrdinalIgnoreCase) && pt.Account.Length > 0
                             && (lt.Timestamp - pt.Timestamp).Duration() <= options.FuzzyWindow)
                .OrderBy(lt => (lt.Timestamp - pt.Timestamp).Duration())
                .FirstOrDefault();
            if (candidate is null) { lines.Add(new(Finding.MissingInLedger, pt, null, "settled by provider, not booked")); continue; }
            remainingL.Remove(candidate);
            lines.Add(new(Finding.MatchedByAmountAndTime, pt, candidate, $"references differ: {pt.Reference} / {candidate.Reference}"));
        }
        lines.AddRange(remainingL.Select(lt => new ReconLine(Finding.MissingInProvider, null, lt, "booked, not in settlement")));

        var counts = Enum.GetValues<Finding>().ToDictionary(f => f, f => lines.Count(x => x.Finding == f));
        var unreconciled = lines.Where(x => x.Finding is not (Finding.Matched or Finding.MatchedByAmountAndTime)).Sum(x => Math.Abs(x.Difference));
        var summary = new ReconSummary(provider.Count, ledger.Count, counts, provider.Sum(t => t.Amount), ledger.Sum(t => t.Amount), unreconciled);
        return (lines, summary);
    }

    private static List<Txn> Dedupe(IReadOnlyList<Txn> rows, Finding finding, List<ReconLine> lines)
    {
        var kept = new List<Txn>();
        foreach (var g in rows.GroupBy(t => t.Reference.Length == 0 ? $"#line{t.Line}" : t.Reference))
        {
            kept.Add(g.First());
            foreach (var dup in g.Skip(1))
                lines.Add(finding == Finding.DuplicateInProvider
                    ? new(finding, dup, null, $"reference {dup.Reference} repeated (first on line {g.First().Line})")
                    : new(finding, null, dup, $"reference {dup.Reference} repeated (first on line {g.First().Line})"));
        }
        return kept;
    }
}
