using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Confluent.Kafka;

namespace SettlementRecon;

/// <summary>Where reconciliation results go when --publish is set.</summary>
public interface IResultPublisher : IDisposable
{
    Task PublishAsync(string topic, string key, string type, string payload, CancellationToken ct);
}

/// <summary>Idempotent Kafka producer (acks=all). Every message carries event-id and event-type headers.</summary>
public sealed class KafkaResultPublisher(string bootstrap) : IResultPublisher
{
    private readonly IProducer<string, string> _producer = new ProducerBuilder<string, string>(new ProducerConfig
    {
        BootstrapServers = bootstrap, ClientId = "settle-recon", EnableIdempotence = true, Acks = Acks.All, MessageTimeoutMs = 15_000,
    }).Build();

    public async Task PublishAsync(string topic, string key, string type, string payload, CancellationToken ct) =>
        await _producer.ProduceAsync(topic, new Message<string, string>
        {
            Key = key, Value = payload,
            Headers = new Headers { { "event-id", Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()) }, { "event-type", Encoding.UTF8.GetBytes(type) } },
        }, ct);

    public void Dispose()
    {
        _producer.Flush(TimeSpan.FromSeconds(10));
        _producer.Dispose();
    }
}

/// <summary>
/// Publishes one event per exception (keyed by reference, so the ops tooling that works the exceptions sees every
/// event about one transaction in order) and a summary event keyed by run id. The run id lets consumers group a
/// run's exceptions and ignore a re-published run.
/// </summary>
public static class ResultPublishing
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static async Task<int> PublishAsync(IResultPublisher publisher, string topic, string runId, ReconSummary summary, IEnumerable<ReconLine> lines, CancellationToken ct)
    {
        var count = 0;
        foreach (var l in lines.Where(l => l.Finding is not (Finding.Matched or Finding.MatchedByAmountAndTime)))
        {
            var reference = l.Provider?.Reference ?? l.Ledger?.Reference ?? "unknown";
            await publisher.PublishAsync(topic, reference, "ReconciliationException", JsonSerializer.Serialize(new
            {
                runId, finding = l.Finding, reference, providerAmount = l.Provider?.Amount, ledgerAmount = l.Ledger?.Amount,
                currency = l.Provider?.Currency ?? l.Ledger?.Currency, account = l.Provider?.Account ?? l.Ledger?.Account, note = l.Note,
            }, Json), ct);
            count++;
        }
        await publisher.PublishAsync(topic, runId, "ReconciliationCompleted", JsonSerializer.Serialize(new
        {
            runId, summary.ProviderRows, summary.LedgerRows, summary.ProviderTotal, summary.LedgerTotal, summary.UnreconciledAmount,
            exceptions = count, clean = summary.Clean,
        }, Json), ct);
        return count + 1;
    }
}
