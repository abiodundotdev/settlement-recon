# settlement-recon

`settle-recon` is a **.NET global tool** that reconciles a payment provider's settlement file (mobile money, card acquirer, bank) against a lending ledger export, and lists every exception the finance team needs to chase. It can also publish the exceptions and a run summary to **Kafka**, so a nightly reconciliation job feeds the operations tooling and dashboards directly.

Every lender that collects repayments through M-Pesa, MTN MoMo, card processors or bank transfers has the same daily question: *did every shilling the provider says it settled reach the right loan, and did every repayment we booked really arrive?* This tool answers it from two CSV files.

```text
$ settle-recon --provider samples/provider.csv --ledger samples/ledger.csv
Provider rows: 7   total 7550.00
Ledger rows:   6   total 6650.00

  Matched                      3
  MatchedByAmountAndTime       1
  AmountMismatch               1
  MissingInLedger              1
  MissingInProvider            1
  DuplicateInProvider          1

Unreconciled amount: 1700.00
RESULT: exceptions found
```

## How it matches

```mermaid
flowchart TD
    A[Provider CSV] --> N[Normalise: reference, amount, currency, time, account]
    B[Ledger CSV] --> N
    N --> D{Duplicate references?}
    D -->|yes| DUP[DuplicateInProvider / DuplicateInLedger]
    D --> P1[Pass 1: match on reference]
    P1 -->|same amount| M[Matched]
    P1 -->|different amount| AM[AmountMismatch]
    P1 -->|different currency| CM[CurrencyMismatch]
    P1 -->|no reference match| P2[Pass 2: same account + amount within a time window]
    P2 -->|found| MT[MatchedByAmountAndTime]
    P2 -->|not found| ML[MissingInLedger]
    P1 -.->|ledger rows left over| MP[MissingInProvider]
```

| Finding | What it usually means |
|---|---|
| `Matched` | Settled and booked with the same reference and amount |
| `MatchedByAmountAndTime` | Same account and amount a few minutes apart, but the references differ (manual booking, mistyped reference) |
| `AmountMismatch` | Booked for a different amount than was settled (fees, partial booking, data entry) |
| `CurrencyMismatch` | Same reference, different currency: never treated as matched |
| `MissingInLedger` | The provider settled money that no loan received: the customer paid but their loan does not show it |
| `MissingInProvider` | A repayment was booked but never settled: possible reversal, failed callback or fraud |
| `DuplicateInProvider` / `DuplicateInLedger` | The same reference appears twice: money settled or booked twice |

## Design notes

- **Decimal money, rounded to 2 places.** No floating point anywhere.
- **Duplicates first.** A repeated reference is reported before matching, because silently matching the first copy would hide a double settlement.
- **Two passes.** Matching on reference first is exact. The second pass rescues rows whose reference was lost or mistyped, but only for the same account and currency, within a configurable time window, picking the closest in time.
- **Bad rows are reported, never dropped.** Unparseable amounts or timestamps are listed with their line numbers, and the run ends with exceptions.
- **A real CSV parser.** Quoted fields, escaped quotes, commas and line breaks inside fields, CRLF files, and thousands separators in amounts ("1,250.50").
- **Scriptable.** Exit code `0` means reconciled, `1` exceptions found, `2` bad input, so it can gate a scheduled job or a CI pipeline. `--json` prints the full result for another system, and `--out` writes the exceptions to CSV for the finance team.

## Install and use

```bash
dotnet pack src/SettlementRecon -c Release -o nupkg
dotnet tool install --global --add-source ./nupkg SettlementRecon

settle-recon --provider mpesa_2026-03-02.csv --ledger ledger_2026-03-02.csv \
  --provider-columns "Receipt No.,Paid In,Completion Time" \
  --tolerance 0.01 --window 15 --currency KES --out exceptions.csv
```

| Option | Default | Meaning |
|---|---|---|
| `--provider`, `--ledger` | required | the two CSV files (header row required) |
| `--provider-columns`, `--ledger-columns` | `reference,amount,timestamp` | column names, optionally followed by currency and account columns |
| `--tolerance` | `0` | amounts this close count as equal |
| `--window` | `10` | minutes allowed between the two sides in pass 2 |
| `--currency` | `KES` | currency when a file has no currency column |
| `--out` | | write exceptions to CSV |
| `--json` | | print the result as JSON |
| `--publish` | | publish exceptions and a summary to Kafka |
| `--bootstrap` | `$KAFKA_BOOTSTRAP_SERVERS` or `localhost:9094` | Kafka brokers |
| `--topic` | `recon.results` | Kafka topic |
| `--run-id` | provider file name and UTC time | id that groups one run's messages |

Accepted timestamp formats include ISO 8601 (`2026-03-02T08:15:22Z`), `yyyy-MM-dd HH:mm:ss`, `dd/MM/yyyy HH:mm` and plain dates.

## Kafka

```bash
docker compose up -d     # local single-node Kafka on localhost:9094, Kafka UI on localhost:8090
settle-recon --provider samples/provider.csv --ledger samples/ledger.csv --publish --run-id 2026-03-02
```

| Message | Key | When |
|---|---|---|
| `ReconciliationException` | transaction reference | one per exception: finding, both amounts, currency, account, note, run id |
| `ReconciliationCompleted` | run id | once per run: row counts, totals, unreconciled amount, exception count, clean flag |

Keying exceptions by reference keeps every message about one transaction in order on one partition. The producer is idempotent (`acks=all`), each message has `event-id` and `event-type` headers, and the run id lets consumers group a run's exceptions and ignore a re-published run. If Kafka cannot be reached the tool exits with code `3`, so a scheduler (cron, a Kubernetes CronJob, Azure Functions) can alert and retry.

**Exit codes:** `0` reconciled, `1` exceptions found, `2` bad input, `3` publishing failed.

## Tests

`dotnet test` covers the CSV parser, clean reconciliation, every finding type on the sample files, tolerance, the time window and account rule in pass 2, currency mismatches, rejected rows, missing columns, the CLI's exit codes and exceptions file, and Kafka publishing (exceptions keyed by reference, one summary per run, exit code 3 when the broker is down). CI also packs the tool, installs it and runs it on the samples.

## Layout

```
src/SettlementRecon          the tool: CSV reader, loader, reconciler, reports, CLI
tests/SettlementRecon.Tests  xUnit tests
samples/                     example provider and ledger files
```

## Licence

MIT
