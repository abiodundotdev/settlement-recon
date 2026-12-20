namespace SettlementRecon;

public enum Side { Provider, Ledger }

/// <summary>One money movement, normalised from either file.</summary>
public sealed record Txn(Side Side, int Line, string Reference, decimal Amount, string Currency, DateTimeOffset Timestamp, string Account);

public enum Finding
{
    Matched,
    MatchedByAmountAndTime,
    AmountMismatch,
    MissingInLedger,
    MissingInProvider,
    DuplicateInProvider,
    DuplicateInLedger,
    CurrencyMismatch,
}

public sealed record ReconLine(Finding Finding, Txn? Provider, Txn? Ledger, string Note)
{
    public decimal Difference => (Provider?.Amount ?? 0m) - (Ledger?.Amount ?? 0m);
}

public sealed record ColumnMap(string Reference, string Amount, string Timestamp, string Currency = "currency", string Account = "account");

public sealed record ReconOptions
{
    /// <summary>Amounts within this tolerance count as equal (e.g. provider fees rounded differently).</summary>
    public decimal Tolerance { get; init; } = 0m;
    /// <summary>Second pass: pair unmatched rows with the same amount and account within this window.</summary>
    public TimeSpan FuzzyWindow { get; init; } = TimeSpan.FromMinutes(10);
    public string DefaultCurrency { get; init; } = "KES";
}

public sealed record ReconSummary(int ProviderRows, int LedgerRows, IReadOnlyDictionary<Finding, int> Counts, decimal ProviderTotal, decimal LedgerTotal, decimal UnreconciledAmount)
{
    public bool Clean => Counts.Where(k => k.Key is not (Finding.Matched or Finding.MatchedByAmountAndTime)).All(k => k.Value == 0);
}
