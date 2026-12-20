using System.Globalization;

namespace SettlementRecon;

public sealed class LoadException(string message) : Exception(message);

public static class Loader
{
    private static readonly string[] DateFormats =
        ["yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFK", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", "dd/MM/yyyy HH:mm:ss", "dd/MM/yyyy HH:mm", "yyyy-MM-dd"];

    /// <summary>Reads a CSV with a header row into normalised transactions. Bad rows are reported, not skipped silently.</summary>
    public static (List<Txn> Rows, List<string> Errors) Load(TextReader reader, Side side, ColumnMap map, string defaultCurrency)
    {
        var rows = new List<Txn>();
        var errors = new List<string>();
        using var e = Csv.Read(reader).GetEnumerator();
        if (!e.MoveNext()) return (rows, errors);
        var header = e.Current.Select((h, i) => (h: h.Trim().ToLowerInvariant(), i)).ToDictionary(x => x.h, x => x.i);
        int Col(string name, bool required = true) =>
            header.TryGetValue(name.ToLowerInvariant(), out var i) ? i : required ? throw new LoadException($"{side} file has no '{name}' column.") : -1;
        var (refCol, amtCol, tsCol) = (Col(map.Reference), Col(map.Amount), Col(map.Timestamp));
        var (curCol, accCol) = (Col(map.Currency, false), Col(map.Account, false));

        var line = 1;
        while (e.MoveNext())
        {
            line++;
            var r = e.Current;
            string Get(int i) => i >= 0 && i < r.Length ? r[i].Trim() : "";
            var amountText = Get(amtCol).Replace(",", "");
            if (!decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount))
            { errors.Add($"{side} line {line}: amount '{Get(amtCol)}' is not a number"); continue; }
            if (!DateTimeOffset.TryParseExact(Get(tsCol), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var ts))
            { errors.Add($"{side} line {line}: timestamp '{Get(tsCol)}' not recognised"); continue; }
            var currency = curCol >= 0 && Get(curCol).Length > 0 ? Get(curCol).ToUpperInvariant() : defaultCurrency;
            rows.Add(new Txn(side, line, Get(refCol).ToUpperInvariant(), decimal.Round(amount, 2), currency, ts, Get(accCol)));
        }
        return (rows, errors);
    }
}
