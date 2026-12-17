## Repository

https://github.com/facundozambuto/ridgeline-quote-approvals

A service that prices Ridgeline's draft quotes, checks stock, flags what a specialist must look at, and routes each quote to the right approver. Built with .NET 8 Minimal API, SQLite, CsvHelper, Polly and xUnit.

| Path | Contents |
|---|---|
| `src/RidgelineQuotes.Api` | The API and the `process` command |
| `tests/RidgelineQuotes.Tests` | xUnit tests |
| `rules/approval_rules.json` | The approval policy: limits, tiers and roles |
| `outputs/routing_results.json` | Results for the 10 sample drafts |
| `data/` | The data pack, never modified |
| `.chat-history/log.md` | Log of the AI-assisted development |

## How to Run

You need the .NET 8 SDK and Python 3.9+ (only for the mock stock API). Run everything from the repository root.

**1. Start the mock stock API** and leave it running:

```
python data/mock_stock_api.py
```

**2. Process the sample drafts.** This writes `outputs/routing_results.json`, with the clock fixed at 2026-10-12 09:30 Central:

```
dotnet run --project src/RidgelineQuotes.Api -- process
```

**3. Start the API** on http://localhost:5000. Copy `.env.example` to `.env` first: it fixes the clock for the sample data. Without it the API uses today's date and flags the sample export as too old.

```
cp .env.example .env
dotnet run --project src/RidgelineQuotes.Api
```

**4. Run the tests.** They don't need the mock:

```
dotnet test
```

| Endpoint | Purpose |
|---|---|
| `POST /quotes` | Submit a draft, in the format of one entry of `draft_quotes.json` |
| `GET /quotes?status=pending_approver` | List quotes, optionally by status |
| `GET /quotes/{id}` | One quote, with its flags and approvals |
| `GET /quotes/{id}/audit` | Its audit log |
| `POST /quotes/{id}/approve` | Approve the current stage |
| `POST /quotes/{id}/reject` | Reject the quote |
| `GET /health` | Health check |

Approving and rejecting need the `X-User-Id` header, with an id from `approvers.csv`. A `{"comment": "..."}` body is optional:

```
curl -X POST http://localhost:5000/quotes/DQ-24102/approve -H "X-User-Id: U01"
```

The service answers 401 without the header, 403 if that person cannot decide at this stage, and 409 if the quote is already closed or cannot move on.

All settings are environment variables, described in `.env.example`. None of them is a secret.

## Approach

Each draft goes through the same steps, whether it comes from the API or the `process` command:

1. **Duplicate check.** Same `rfq_id` and same lines (part, quantity, unit) within 24 hours. A duplicate points to the original and gets no stock call and no approval request.
2. **Pricing.** Contract price if valid today, otherwise list price, with the proposed discount on top. Only the totals are rounded, and tiers are decided on the exact values.
3. **Stock check.** One batch call per quote.
4. **Flags.** Low extraction confidence, stock problems, expired contracts, old data, and anything that cannot be priced safely.
5. **Routing.** The tiers come from `rules/approval_rules.json`. If the approver is out of office, the backups are followed until someone is available.

The quote then moves through the workflow, and every step needs a person:

`needs_specialist_review` (if flagged) → `pending_approver` (if required) → `pending_final_approver` → `approved`

It can be rejected at any of these stages. Only the routed approver can decide at `pending_approver`. The final approval must come from a different specialist than the one who prepared the quote.

**Main decisions**

- **Flag, don't guess.** When a price or an approver cannot be determined, the quote gets a flag and a person decides.
- **Policy is configuration.** Limits, tiers and roles are in one JSON file. The service refuses to start if that file is invalid or contradictory.
- **The clock is injected,** so the samples and the tests always give the same result.
- **Additions to the policy.** The service also flags discontinued parts, units that don't match the product, and duplicates whose discount or customer differs from the original.

**Known limits**

- Quotes cannot be edited yet. A specialist can accept the flags or reject the quote, but not change a line.
- `X-User-Id` identifies a user but does not prove who they are. `POST /quotes` and the `GET` endpoints have no access check.
- The reporting export is read at startup, so a new export needs a restart.

## Reliability

- **Stock API failures.** Each attempt has a 5-second timeout, with up to 4 retries and exponential backoff. Waits are never shorter than `retry_after_seconds`. The whole check is limited to about 5 minutes per quote.
- **No blocked quotes.** If stock is still unavailable, the quote is stored with the flag "stock unavailable after retries" and a specialist takes over.
- **Safe to resend.** The same draft sent twice returns the existing quote. The same `draft_id` with different content gets a 409, so a correction is never lost silently.
- **Simultaneous requests.** Duplicates are checked again under the database write lock, so two copies arriving together create only one approval request. Two people cannot decide the same stage.
- **Append-only audit log.** Each row records who, what, when, and the before and after values, and is saved in the same transaction as the change. Refused attempts are recorded too. Database triggers block updates and deletes.
- **Bad input stops early.** A malformed row in the export stops the service at startup, with the file, row and column in the message.
- **Read-only sources.** The service never writes to SAP or to the reporting data.

The tests cover every tier at its exact limits, backups, duplicates, stock failures, simultaneous requests and the full workflow over HTTP.

## Production

This is the proposed production setup. It is not part of this repository.

```mermaid
flowchart LR
    extraction["Extraction service"] -->|draft quotes| queue["Message queue"]
    queue --> worker["Quote worker<br/>pricing, stock, routing"]
    queue -.->|repeated failures| dlq["Dead-letter queue"]
    stock["Stock API"] -->|stock levels| worker
    sap["SAP"] -->|nightly export| reporting["Reporting database"]
    reporting -->|read only| worker
    worker --> db[("PostgreSQL<br/>quotes, approvals, audit")]
    worker --> notify["Email or Teams<br/>notifications"]
    notify --> people["Specialists and approvers"]
    people --> sso["Company SSO"]
    sso --> api["Quote API<br/>2 or more instances"]
    api --> db
    worker --> monitoring["Logs, metrics and alerts"]
    api --> monitoring
```

What would change, in order of importance:

1. **Real sign-in.** Company SSO replaces `X-User-Id`, and every endpoint checks access.
2. **A queue in front of the processing.** Today `POST /quotes` waits for the stock check. With a queue, a slow stock API does not hold up the extraction service, and failed drafts are kept for review.
3. **PostgreSQL instead of SQLite,** to run several instances, with backups and a database user that cannot change the audit log.
4. **Automatic export refresh.** Load each nightly export when it arrives, and alert when it is late.
5. **Monitoring and alerts** for stock API failures, quotes waiting too long at a stage, and quotes nobody can approve.
6. **Quote editing,** with the quote priced and routed again after each change.
7. **Delivery.** A container image, with the tests run on every change and secrets kept in a vault.
