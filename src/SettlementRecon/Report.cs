using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SettlementRecon;

public static class Report
{
    public static string Text(ReconSummary s, IReadOnlyList<string> errors)
    {
        var b = new StringBuilder();
        b.AppendLine($"Provider rows: {s.ProviderRows}   total {Csv.Format(s.ProviderTotal)}");
        b.AppendLine($"Ledger rows:   {s.LedgerRows}   total {Csv.Format(s.LedgerTotal)}");
        b.AppendLine();
        foreach (var (finding, count) in s.Counts.Where(k => k.Value > 0)) b.AppendLine($"  {finding,-24}{count,6}");
        b.AppendLine();
        b.AppendLine($"Unreconciled amount: {Csv.Format(s.UnreconciledAmount)}");
        if (errors.Count > 0) { b.AppendLine($"Rows rejected: {errors.Count}"); foreach (var e in errors.Take(20)) b.AppendLine($"  {e}"); }
        b.AppendLine(s.Clean && errors.Count == 0 ? "RESULT: reconciled" : "RESULT: exceptions found");
        return b.ToString();
    }

    /// <summary>Exceptions only (matched rows are noise for the finance team), one row per finding.</summary>
    public static string ExceptionsCsv(IEnumerable<ReconLine> lines)
    {
        var b = new StringBuilder("finding,reference,provider_amount,ledger_amount,difference,account,provider_line,ledger_line,note\n");
        foreach (var x in lines.Where(x => x.Finding != Finding.Matched).OrderBy(x => x.Finding))
        {
            var t = x.Provider ?? x.Ledger!;
            b.AppendLine(string.Join(',', x.Finding, Csv.Escape(t.Reference),
                x.Provider is null ? "" : Csv.Format(x.Provider.Amount), x.Ledger is null ? "" : Csv.Format(x.Ledger.Amount),
                Csv.Format(x.Difference), Csv.Escape(t.Account), x.Provider?.Line.ToString() ?? "", x.Ledger?.Line.ToString() ?? "", Csv.Escape(x.Note)));
        }
        return b.ToString();
    }

    public static string Json(ReconSummary s, IEnumerable<ReconLine> lines, IReadOnlyList<string> errors) =>
        JsonSerializer.Serialize(new { summary = s, errors, exceptions = lines.Where(x => x.Finding != Finding.Matched) },
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } });
}
