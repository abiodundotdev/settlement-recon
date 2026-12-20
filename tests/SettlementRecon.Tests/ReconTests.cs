namespace SettlementRecon.Tests;

public class ReconTests
{
    private static readonly ColumnMap Map = new("reference", "amount", "timestamp");

    private static List<Txn> Load(string csv, Side side)
    {
        var (rows, errors) = Loader.Load(new StringReader(csv), side, Map, "KES");
        Assert.Empty(errors);
        return rows;
    }

    private const string Header = "reference,amount,timestamp,currency,account\n";

    [Fact]
    public void Csv_reader_handles_quotes_commas_and_newlines()
    {
        var rows = Csv.Read(new StringReader("a,b\n\"x, y\",\"he said \"\"hi\"\"\"\r\n\"multi\nline\",3")).ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal("x, y", rows[1][0]);
        Assert.Equal("he said \"hi\"", rows[1][1]);
        Assert.Equal("multi\nline", rows[2][0]);
    }

    [Fact]
    public void Matching_references_and_amounts_reconcile_cleanly()
    {
        var p = Load(Header + "R1,100.00,2026-03-01 10:00:00,KES,a\nR2,\"1,250.50\",2026-03-01 10:05:00,KES,b", Side.Provider);
        var l = Load(Header + "r1,100,2026-03-01 10:00:09,KES,a\nR2,1250.5,2026-03-01 10:05:01,KES,b", Side.Ledger);
        var (_, s) = Reconciler.Run(p, l, new ReconOptions());
        Assert.True(s.Clean);
        Assert.Equal(2, s.Counts[Finding.Matched]);
        Assert.Equal(0m, s.UnreconciledAmount);
    }

    [Fact]
    public void Sample_files_show_every_kind_of_exception()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples");
        var p = Loader.Load(new StreamReader(Path.Combine(root, "provider.csv")), Side.Provider, Map, "KES").Rows;
        var l = Loader.Load(new StreamReader(Path.Combine(root, "ledger.csv")), Side.Ledger, Map, "KES").Rows;
        var (lines, s) = Reconciler.Run(p, l, new ReconOptions());

        Assert.Equal(3, s.Counts[Finding.Matched]);
        Assert.Equal(1, s.Counts[Finding.AmountMismatch]);          // 800 settled, 750 booked
        Assert.Equal(1, s.Counts[Finding.DuplicateInProvider]);     // QK7H2LMC twice
        Assert.Equal(1, s.Counts[Finding.MatchedByAmountAndTime]);  // manual booking with its own reference
        Assert.Equal(1, s.Counts[Finding.MissingInLedger]);         // QK7H2LME
        Assert.Equal(1, s.Counts[Finding.MissingInProvider]);       // QK7H2LMF
        Assert.False(s.Clean);
        Assert.Equal(50m + 300m + 950m + 400m, s.UnreconciledAmount);
        Assert.Contains(lines, x => x.Finding == Finding.AmountMismatch && x.Difference == 50m);
    }

    [Fact]
    public void Tolerance_absorbs_small_rounding_differences()
    {
        var p = Load(Header + "R1,100.00,2026-03-01 10:00:00,KES,a", Side.Provider);
        var l = Load(Header + "R1,99.99,2026-03-01 10:00:00,KES,a", Side.Ledger);
        Assert.Equal(1, Reconciler.Run(p, l, new ReconOptions()).Summary.Counts[Finding.AmountMismatch]);
        Assert.True(Reconciler.Run(p, l, new ReconOptions { Tolerance = 0.01m }).Summary.Clean);
    }

    [Fact]
    public void Fuzzy_pass_respects_the_window_and_the_account()
    {
        var p = Load(Header + "X1,500,2026-03-01 10:00:00,KES,acc-1", Side.Provider);
        var lFar = Load(Header + "Y1,500,2026-03-01 10:30:00,KES,acc-1", Side.Ledger);
        var lOther = Load(Header + "Y1,500,2026-03-01 10:01:00,KES,acc-2", Side.Ledger);
        Assert.Equal(1, Reconciler.Run(p, lFar, new ReconOptions()).Summary.Counts[Finding.MissingInLedger]);
        Assert.Equal(1, Reconciler.Run(p, lOther, new ReconOptions()).Summary.Counts[Finding.MissingInLedger]);
        Assert.Equal(1, Reconciler.Run(p, lFar, new ReconOptions { FuzzyWindow = TimeSpan.FromHours(1) }).Summary.Counts[Finding.MatchedByAmountAndTime]);
    }

    [Fact]
    public void Currency_mismatch_is_never_treated_as_a_match()
    {
        var p = Load(Header + "R1,100,2026-03-01 10:00:00,KES,a", Side.Provider);
        var l = Load(Header + "R1,100,2026-03-01 10:00:00,UGX,a", Side.Ledger);
        Assert.Equal(1, Reconciler.Run(p, l, new ReconOptions()).Summary.Counts[Finding.CurrencyMismatch]);
    }

    [Fact]
    public void Bad_rows_are_reported_and_missing_columns_fail_fast()
    {
        var (rows, errors) = Loader.Load(new StringReader(Header + "R1,abc,2026-03-01 10:00:00,KES,a\nR2,10,not-a-date,KES,a\nR3,10,2026-03-01,KES,a"), Side.Provider, Map, "KES");
        Assert.Single(rows);
        Assert.Equal(2, errors.Count);
        Assert.Throws<LoadException>(() => Loader.Load(new StringReader("ref,amt\nR1,1"), Side.Ledger, Map, "KES"));
    }

    [Fact]
    public void Cli_returns_exit_codes_and_writes_the_exceptions_file()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        File.WriteAllText(Path.Combine(dir, "p.csv"), Header + "R1,100,2026-03-01 10:00:00,KES,a\nR2,5,2026-03-01 11:00:00,KES,b");
        File.WriteAllText(Path.Combine(dir, "l.csv"), Header + "R1,100,2026-03-01 10:00:00,KES,a");
        var outFile = Path.Combine(dir, "ex.csv");
        var o = new StringWriter();

        Assert.Equal(1, Cli.Run(["--provider", Path.Combine(dir, "p.csv"), "--ledger", Path.Combine(dir, "l.csv"), "--out", outFile], o, TextWriter.Null));
        Assert.Contains("MissingInLedger", o.ToString());
        Assert.Contains("R2", File.ReadAllText(outFile));

        Assert.Equal(0, Cli.Run(["--provider", Path.Combine(dir, "l.csv"), "--ledger", Path.Combine(dir, "l.csv")], TextWriter.Null, TextWriter.Null));
        Assert.Equal(2, Cli.Run(["--provider", Path.Combine(dir, "missing.csv"), "--ledger", Path.Combine(dir, "l.csv")], TextWriter.Null, TextWriter.Null));
        Assert.Equal(2, Cli.Run(["--provider"], TextWriter.Null, TextWriter.Null));
    }

    private sealed class MemoryPublisher : IResultPublisher
    {
        public List<(string Topic, string Key, string Type, string Payload)> Sent { get; } = [];
        public bool Fail { get; init; }
        public Task PublishAsync(string topic, string key, string type, string payload, CancellationToken ct)
        {
            if (Fail) throw new InvalidOperationException("broker down");
            Sent.Add((topic, key, type, payload));
            return Task.CompletedTask;
        }
        public void Dispose() { }
    }

    [Fact]
    public void Publish_sends_each_exception_keyed_by_reference_and_a_summary()
    {
        var samples = Path.Combine(AppContext.BaseDirectory, "../../../../../samples");
        var memory = new MemoryPublisher();
        Cli.PublisherFactory = _ => memory;
        var o = new StringWriter();
        var code = Cli.Run(["--provider", Path.Combine(samples, "provider.csv"), "--ledger", Path.Combine(samples, "ledger.csv"), "--publish", "--run-id", "run-1"], o, TextWriter.Null);
        Assert.Equal(1, code);
        Assert.Contains("Published", o.ToString());
        Assert.All(memory.Sent, m => Assert.Equal("recon.results", m.Topic));
        var summary = Assert.Single(memory.Sent, m => m.Type == "ReconciliationCompleted");
        Assert.Equal("run-1", summary.Key);
        Assert.Contains(memory.Sent, m => m.Type == "ReconciliationException" && m.Payload.Contains("\"runId\":\"run-1\""));

        Cli.PublisherFactory = _ => new MemoryPublisher { Fail = true };
        Assert.Equal(3, Cli.Run(["--provider", Path.Combine(samples, "provider.csv"), "--ledger", Path.Combine(samples, "ledger.csv"), "--publish"], TextWriter.Null, TextWriter.Null));
    }
}
