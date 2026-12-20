using System.Globalization;
using Confluent.Kafka;
using SettlementRecon;

return Cli.Run(args, Console.Out, Console.Error);

public static class Cli
{
    public const string Usage = """
        settle-recon: reconcile a settlement file against a ledger export

        Usage:
          settle-recon --provider <file.csv> --ledger <file.csv> [options]

        Options:
          --provider-columns ref,amount,timestamp   column names in the provider file (default: reference,amount,timestamp)
          --ledger-columns ref,amount,timestamp     column names in the ledger file   (default: reference,amount,timestamp)
          --tolerance <amount>                      amounts this close count as equal (default 0)
          --window <minutes>                        time window for the amount-and-time pass (default 10)
          --currency <code>                         currency when a file has no currency column (default KES)
          --out <file.csv>                          write the exceptions to a CSV file
          --json                                    print the full result as JSON
          --publish                                 publish exceptions and a summary to Kafka
          --bootstrap <servers>                     Kafka brokers (default $KAFKA_BOOTSTRAP_SERVERS or localhost:9094)
          --topic <name>                            Kafka topic (default recon.results)
          --run-id <id>                             id for this run (default: provider file name and UTC time)

        Exit codes: 0 reconciled, 1 exceptions found, 2 bad input, 3 publishing to Kafka failed.
        """;

    /// <summary>Creates the Kafka publisher; tests replace it with an in-memory one.</summary>
    public static Func<string, IResultPublisher> PublisherFactory { get; set; } = bootstrap => new KafkaResultPublisher(bootstrap);

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            var a = Parse(args);
            if (a.ContainsKey("help") || !a.ContainsKey("provider") || !a.ContainsKey("ledger")) { stdout.WriteLine(Usage); return a.ContainsKey("help") ? 0 : 2; }

            var options = new ReconOptions
            {
                Tolerance = a.TryGetValue("tolerance", out var tol) ? decimal.Parse(tol, CultureInfo.InvariantCulture) : 0m,
                FuzzyWindow = TimeSpan.FromMinutes(a.TryGetValue("window", out var w) ? double.Parse(w, CultureInfo.InvariantCulture) : 10),
                DefaultCurrency = a.GetValueOrDefault("currency", "KES").ToUpperInvariant(),
            };
            var (provider, pErr) = LoadFile(a["provider"], Side.Provider, Columns(a.GetValueOrDefault("provider-columns")), options.DefaultCurrency);
            var (ledger, lErr) = LoadFile(a["ledger"], Side.Ledger, Columns(a.GetValueOrDefault("ledger-columns")), options.DefaultCurrency);
            var errors = pErr.Concat(lErr).ToList();

            var (lines, summary) = Reconciler.Run(provider, ledger, options);
            stdout.Write(a.ContainsKey("json") ? Report.Json(summary, lines, errors) : Report.Text(summary, errors));
            if (a.TryGetValue("out", out var outFile)) File.WriteAllText(outFile, Report.ExceptionsCsv(lines));
            if (a.ContainsKey("publish"))
            {
                var bootstrap = a.GetValueOrDefault("bootstrap") ?? Environment.GetEnvironmentVariable("KAFKA_BOOTSTRAP_SERVERS") ?? "localhost:9094";
                var topic = a.GetValueOrDefault("topic", "recon.results");
                var runId = a.GetValueOrDefault("run-id") ?? $"{Path.GetFileNameWithoutExtension(a["provider"])}-{DateTime.UtcNow:yyyyMMddTHHmmssZ}";
                try
                {
                    using var publisher = PublisherFactory(bootstrap);
                    var sent = ResultPublishing.PublishAsync(publisher, topic, runId, summary, lines, CancellationToken.None).GetAwaiter().GetResult();
                    stdout.WriteLine($"Published {sent} message(s) to {topic} (run {runId})");
                }
                catch (Exception ex) when (ex is KafkaException or InvalidOperationException)
                {
                    stderr.WriteLine($"error: publishing to Kafka failed: {ex.Message}");
                    return 3;
                }
            }
            return summary.Clean && errors.Count == 0 ? 0 : 1;
        }
        catch (Exception ex) when (ex is LoadException or FileNotFoundException or FormatException or ArgumentException)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private static (List<Txn>, List<string>) LoadFile(string path, Side side, ColumnMap map, string currency)
    {
        using var reader = new StreamReader(path);
        return Loader.Load(reader, side, map, currency);
    }

    private static ColumnMap Columns(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) return new ColumnMap("reference", "amount", "timestamp");
        var p = spec.Split(',', StringSplitOptions.TrimEntries);
        if (p.Length < 3) throw new ArgumentException("column list needs ref,amount,timestamp");
        return new ColumnMap(p[0], p[1], p[2], p.ElementAtOrDefault(3) ?? "currency", p.ElementAtOrDefault(4) ?? "account");
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        var d = new Dictionary<string, string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--")) throw new ArgumentException($"unexpected argument '{args[i]}'");
            var key = args[i][2..];
            d[key] = key is "json" or "help" or "publish" ? "true" : i + 1 < args.Length ? args[++i] : throw new ArgumentException($"--{key} needs a value");
        }
        return d;
    }
}
