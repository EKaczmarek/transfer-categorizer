# Transfer Categorizer – progress

Update after every work session. Task details: `PLAN.md`.

## Stage status

| Stage | Description | Status | Start | End |
|---|---|---|---|---|
| 0 | Setup (repo, solution, docker-compose, CI) | ✅ done | | 2026-11-16 |
| 1 | API + database (EF Core, PostgreSQL) | ✅ done | 2026-11-17 | 2026-11-24 |
| 2 | Outbox + RabbitMQ + worker + rules | ✅ done  | 2026-11-24 | 2026-11-27 |
| 3 | Retry, DLQ, idempotency, tests, CI | 🟨 in progress | 2026-12-04 | |
| 4 | Service Bus, Serilog, health checks | ⬜ not started | | |
| 5 | SQL reports | ⬜ not started | | |
| 6 | Databricks (Bronze/Silver/Gold, Unity Catalog) | ⬜ not started | | |
| 7 | ML model + .NET integration | ⬜ not started | | |
| 8 | LLM categorizer, eval harness, MCP, analyst agent, batching, Claude Code (8a-8e) | ⬜ not started | | |
| 9 | README, CV, polishing | ⬜ not started | | |

Legend: ⬜ not started · 🟨 in progress · ✅ done

**MVP milestone:** stages 0-3 ✅ → ____ (date)

**Stage 8 sub-stages** (update when started; 8a-8b only need Stage 3, 8c-8e need Stage 5 and the Gold set):

| Sub-stage | Topic | Status |
|---|---|---|
| 8a | LLM categorizer (structured output, caching, error handling) | ⬜ |
| 8b | Eval harness (rules vs LLM vs ML) | ⬜ |
| 8c | MCP server + guardrails (injection, PII, read-only role) | ⬜ |
| 8d | Analyst agent (bounded loop, state, hooks) | ⬜ |
| 8e | Batch API, cost write-up, `CLAUDE.md`, headless CI | ⬜ |

## Open items

**Stage 2 is closed (2026-12-04).** All closing items verified:

- [x] Unit tests for `RuleBasedCategorizer` (`[Theory]` on keywords incl. Polish diacritics "Żabka"/"Zabka", case-insensitivity) – added `RuleBasedCategorizerTests.cs` (10 tests), testing the actual Infrastructure class instead of bypassing it through `MarkCategorized`
- [x] Unit tests for `Transfer.MarkCategorized` (status → `Categorized` on first call, `InvalidOperationException` on a second call) – added to `Transfers.cs`
- [x] MSB3277 warning – no longer reproducible: `dotnet clean` + `dotnet build -c Release` is 0 warnings / 0 errors (all `Microsoft.EntityFrameworkCore.*` already pinned to 10.0.11 across `Transfers.Infrastructure`/`Transfers.Api`); `Directory.Packages.props` still not introduced, left as a nice-to-have, not a blocker
- [x] Final check (manual, with containers running): `outbox_messages` has 0 unprocessed rows (`ProcessedAt` set on all), `transfers.categorizer` queue has 0 ready messages with 1 active consumer, `transfers.audit` holds `TransferCategorized` messages (no consumer, by design) – verified via `psql` and the RabbitMQ management API
- [x] End-to-end smoke test: `POST /transfers` → after ~1s `GET /transfers/{id}` returns `Categorized` / correct category
- [x] CI workflow (`.github/workflows/ci.yml`) runs `dotnet restore/build/test`; local `dotnet test -c Release` is green: 34/34 tests (ContractTests 1, IntegrationTests 1 stub, UnitTests 32)
- [ ] (optional, carried over, not blocking) `WebApplicationFactory` tests: `POST /transfers` invalid body → 400 `application/problem+json`, `GET /transfers/{id}` unknown id → 404 – nice to have, can be folded into Stage 3's integration test work instead of a separate task

Known limitations, now being addressed in Stage 3:

- A message that throws in the consumer is `Nack`-ed with `requeue: false` and is lost (no DLQ yet)
- Outbox gives at-least-once delivery; duplicates are guarded only by `if (Status == Categorized) return;` (no processed-`MessageId` table yet)
- No retry with backoff, no integration or contract tests beyond the current stub classes

**Stage 3 started (2026-12-04)** – next up: retry with backoff + dead-letter queue (`RabbitMqTopology` dead-letter exchange/queue), idempotency via a `processed_messages` table, Testcontainers integration tests (replace the stub in `Transfers.IntegrationTests`), contract tests for `TransferCreated`/`TransferCategorized` shapes (replace the stub in `Transfers.ContractTests`), CI producing a Docker image.

## Work log

| Date | Stage | What I did | Time | Next step |
|---|---|---|---|---|
| 2026-11-16 | 0 | Repo, solution with 9 projects, project references, docker-compose (PostgreSQL + RabbitMQ) running on Podman, CI workflow, PR to `main` | | Stage 1: `Transfer` entity, EF Core + Npgsql, first migration |
| 2026-11-17 | 1 | `Transfer` entity, EF Core + Npgsql setup in `Transfers.Infrastructure`, first migration attempted (not yet verified in the database) | | Verify the migration and table in `psql`, then endpoints, validation + ProblemDetails, mock data |
| 2026-11-24 | 1 | Finished Stage 1: `POST /transfers` and `GET /transfers/{id}`, validation + ProblemDetails, mock data seeded with a console C# app (`TransfersSeed`, 20 Polish transfer descriptions, `foreach` + `PostAsJsonAsync`), domain unit tests (15 tests, all green). Tests found two real bugs in `Transfer.Create` (missing max-length check, `NullReferenceException` for a `null` description) – both fixed | | Stage 2: Outbox table + messaging |
| 2026-11-24 – 2026-11-27 | 2 | `outbox_messages` table (`jsonb` payload, partial index `ix_outbox_pending`) + migration; `POST /transfers` saves the transfer and the outbox row in one `SaveChangesAsync`; `IOutbox` (Application) / `EfOutbox` (Infrastructure); `IMessagePublisher` + RabbitMQ adapter (`RabbitMQ.Client` 7.x, publisher confirms, topology declared from code); `OutboxDispatcher` in `Transfers.Worker` (`PeriodicTimer`, `FOR UPDATE SKIP LOCKED`); `RuleBasedCategorizer` + `Transfer.MarkCategorized`; `TransferCreatedConsumer` (manual ack); `TransferCategorized` goes back through the outbox. End-to-end: POST → GET shows `Categorized` | | Stage 3: retry + DLQ, idempotency, Testcontainers tests |
| 2026-12-01 | planning | Added Stage 8 (LLM / Claude Developer Foundations topics) to `PLAN.md`; renumbered README/CV polishing to Stage 9; updated `PROGRESS.md` (stage table, sub-stages, interview questions, design decisions) | | Stage 3: finish open items first (MSB3277, categorizer tests, CI check) |
| 2026-12-04 | 2 (closing) | Closed remaining Stage 2 items: added `RuleBasedCategorizerTests` (tests the categorizer directly instead of through `MarkCategorized`), added `MarkCategorized` first-call/second-call tests; confirmed MSB3277 is gone (`dotnet clean` + `build -c Release` → 0 warnings); started Postgres/RabbitMQ containers, ran Api + Worker, posted a real transfer, confirmed via `psql` (`outbox_messages`: 0 unprocessed) and the RabbitMQ management API (`transfers.categorizer`: 0 ready / 1 consumer, `transfers.audit`: holds categorized messages) | | Stage 3: retry/backoff + DLQ, idempotency table, Testcontainers, contract tests, CI Docker image |

## What I learned / refreshed

### C# / .NET
- Solution layout: dependencies point inwards (Domain and Contracts have no references; Api and Worker are the composition root)
- `dotnet new <template> -o <path>` creates a project in a given folder; `dotnet sln add` accepts multiple projects at once
- `.editorconfig` keeps code style consistent across editors and can be enforced in CI with `dotnet format --verify-no-changes`
- init ci workflow in github -> .github/workflows/ci.yml
- Domain validation lives in `Transfer.Create` (single source of truth); the endpoint only catches `ArgumentException` and returns 400 `ProblemDetails`
- Limits (e.g. `Transfer.MaxDescriptionLength`) are one `const` shared by the domain, the EF config (`HasMaxLength`) and the tests, so they cannot drift apart
- Text validation order: `string.IsNullOrWhiteSpace` → `Trim()` → length check
- xUnit: `Assert.Throws<T>` needs the exact exception type; `Assert.ThrowsAny<T>` also accepts derived types (e.g. `ArgumentNullException`)
- Inject `TimeProvider` instead of calling `DateTime.UtcNow`, so tests are deterministic
- `dotnet test` is run from the repo root (where the `.sln`/`.slnx` is), not from `tests/`; a single project: `dotnet test tests/Transfers.UnitTests`
- A `.http` file has no loops (requests are separated by `###`); bulk seeding is done with a script (PowerShell / C# console app)
- `BackgroundService.ExecuteAsync` is called **once**, when the host starts; the repeating work is a `while` loop inside it (`PeriodicTimer` + `await timer.WaitForNextTickAsync(ct)`), and `CancellationToken` (Ctrl+C) ends the loop
- A `BackgroundService` is a singleton, so scoped services (`DbContext`) are resolved from a new scope per iteration with `IServiceScopeFactory`; a scoped service may depend on a singleton, not the other way round
- One `DbContext` = one `AddDbContext` registration, however many `DbSet`s it has; `ApplyConfigurationsFromAssembly` picks up all `IEntityTypeConfiguration<T>`
- `AddInfrastructure` (database + outbox) and `AddMessaging` (broker) are separate, so the Api works even when RabbitMQ is down
- Each runnable project (Api, Worker) has its own configuration (appsettings, User Secrets); `Host.CreateApplicationBuilder` defaults to `Production` – set `DOTNET_ENVIRONMENT=Development` to load `appsettings.Development.json` and User Secrets
- Abstraction placement: `IOutbox` / `IMessagePublisher` live in `Application`, implementations (`EfOutbox`, `RabbitMqPublisher`) in `Infrastructure` (dependency inversion); `OutboxMessage` is a technical mechanism, so it stays in `Infrastructure`, not `Domain`
- `dotnet ef migrations add` needs `--project` (where the `DbContext` lives) and `--startup-project` (with `Microsoft.EntityFrameworkCore.Design`); `add` only generates a file, `database update` changes the database
- `RabbitMQ.Client` 7.x has a fully async API (`CreateConnectionAsync`, `CreateChannelAsync`, `BasicPublishAsync`); publisher confirms are enabled in `CreateChannelOptions`; the async connection is created lazily behind a `SemaphoreSlim`
- Keep all `Microsoft.EntityFrameworkCore.*` packages on the same version (MSB3277 warning otherwise)

### SQL / PostgreSQL
- `jsonb` and `timestamptz` are PostgreSQL column types, not C# types: `string` + `HasColumnType("jsonb")`, `DateTimeOffset` → `timestamptz` (Npgsql, UTC values)
- `jsonb` validates JSON and allows queries/GIN indexes, but normalizes the text (key order, whitespace)
- Partial index: `HasIndex(...).HasFilter("\"ProcessedAt\" IS NULL")` indexes only the pending rows, so it stays tiny however many rows were already sent
- `SELECT ... FOR UPDATE SKIP LOCKED` lets several workers take different rows without double processing or waiting
- Raw SQL (`FromSqlRaw`) uses the real column names, not the C# property names; identifiers with capital letters need double quotes (`"ProcessedAt"`, `"__EFMigrationsHistory"`) – check with `\d outbox_messages`
- `psql` basics: `\dt`, `\d <table>`, `\conninfo`; `SELECT system_identifier FROM pg_control_system();` tells whether two clients (psql, DBeaver) talk to the same server
- Type of `Type` column: `varchar(100)` + constants rather than a native PostgreSQL enum (adding a value needs `ALTER TYPE`)

### Podman

- **Maszyna (Windows)**
  - `podman machine list` – czy maszyna istnieje
  - `podman machine init` – jednorazowo
  - `podman machine start`
  - `podman machine stop`

- **Compose**
  - `podman compose up -d` – start w tle
  - `podman compose ps` – status usług
  - `podman compose logs -f` – logi na żywo
  - `podman compose stop` – zatrzymaj, dane zostają
  - `podman compose start` – wznów
  - `podman compose down` – usuń kontenery (wolumeny zostają)
  - `podman compose down -v` – usuń też wolumeny (kasuje dane bazy!)

- **Kontenery**
  - `podman ps` – działające
  - `podman ps -a` – wszystkie, także zatrzymane
  - `podman start <nazwa>`
  - `podman stop <nazwa>`
  - `podman restart <nazwa>`
  - `podman rm <nazwa>` – usuń kontener
  - `podman logs --tail 50 <nazwa>`
  - `podman logs -f <nazwa>`
  - `podman exec -it <nazwa> sh` – shell w kontenerze
  
  - `podman exec -it transfers-postgres psql -U transfers -d transfers` – psql


- **Zdrowie kontenerów**
  - `podman healthcheck run <nazwa>` – kod wyjścia 0 = zdrowy
  - `podman inspect --format '{{.State.Health.Status}}' <nazwa>` – healthy / unhealthy / starting
  - `podman exec <postgres> pg_isready -U <user> -d <baza>`
  - `podman exec <rabbit> rabbitmq-diagnostics -q ping`
  - RabbitMQ Management UI: http://localhost:15672

- **Obrazy i wolumeny**
  - `podman images`
  - `podman pull postgres:16`
  - `podman volume ls`
  - `podman volume rm <nazwa>`
  - `podman system prune` – sprzątanie nieużywanych zasobów

- **Typowe problemy**
  - `Cannot connect to Podman` → `podman machine start`
  - Kontener od razu `Exited` → `podman logs <nazwa>`
  - Port zajęty (5432, 5672, 15672) → zmień mapowanie portów albo zatrzymaj to, co go zajmuje
  - Status `starting` w healthchecku → sprawdź ręcznie `podman healthcheck run <nazwa>`


### Messaging / architecture
- Healthchecks in docker-compose will matter later for `depends_on: condition: service_healthy`
- **Dual write problem:** a database and a broker cannot share one transaction, so "save, then publish" can lose or invent events. **Transactional Outbox** writes the message to the same database in the same transaction; a dispatcher publishes it later
- Outbox gives **at-least-once** delivery: a duplicate appears when the dispatcher publishes but crashes before saving `ProcessedAt`; the cure is an idempotent consumer (Stage 3)
- The dispatcher **polls** the database every second (`ProcessedAt IS NULL` = waiting to be sent); the consumer is **pushed** messages by the broker after a single `BasicConsumeAsync` subscription
- RabbitMQ vocabulary: exchange (`topic`) → binding (routing key) → queue → consumer; message states `Ready` / `Unacked`; `Ack` removes it, `Nack` with `requeue: false` drops it (or dead-letters it once a DLQ is configured)
- `Ack` only **after** the database commit; otherwise a crash loses the message
- Persistent messages + durable queues survive a broker restart; publisher confirms tell the publisher that the broker really accepted the message
- Topology (exchange, queues, bindings) is declared idempotently from code by both publisher and consumer; the routing key string (`transfer.created`) must match in the outbox row, the publish call and the binding (shared constants in `OutboxMessageTypes`)
- The response event (`TransferCategorized`) also goes through the outbox, so the consumer has the same dual-write protection
- Message types: `TransferCreated` → queue `transfers.categorizer`; `TransferCategorized` → queue `transfers.audit` (no consumer, only for inspection in the UI)

### Databricks / data
-

### Claude API / LLM (Stage 8)
-

## Problems and solutions

| Problem | Solution | Date |
|---|---|---|
| `podman` not recognized in the terminal | Installed the Podman engine (Desktop is only the GUI) and opened a new terminal so PATH refreshed | 2026-11-16 |
| `podman compose`: compose provider not found | Installed a compose provider (`docker-compose` or `podman-compose`) and added it to PATH | 2026-11-16 |
| Only the PostgreSQL container was running | Checked `podman ps -a` and logs, fixed the cause, restarted with `podman compose up -d` | 2026-11-16 |
| PowerShell commands failing in cmd.exe (`$env:TEMP`, `Remove-Item`, `(ls ...)`) | Stick to one shell; cmd equivalents: `%TEMP%`, `rmdir /s /q` | 2026-11-16 |
| Seeding with a JSON array failed | `POST /transfers` accepts a single object, not an array. Sent one request per record (`###` in `.http`) and then used a `foreach` loop in a console C# app (`TransfersSeed`) | 2026-11-24 |
| `The name 'MaxDescriptionLength' does not exist` (CS0103) | The constant was only an example; defined `public const int MaxDescriptionLength` in `Transfer` and used it in the EF config and tests | 2026-11-24 |
| `Create_WithEmptyDescription_Throws` failed for `"   nnn gvv"` | Test data typo: after `Trim()` it is a valid description. Changed to `"   "` | 2026-11-24 |
| `Create_WithTooLongDescription_Throws` failed (no exception) | `Transfer.Create` had no length check. Added it after `Trim()`, using `MaxDescriptionLength` (same value as `HasMaxLength`, so no new migration) | 2026-11-24 |
| `NullReferenceException` for `description == null` | `.Trim()` was called before the null check. Fixed the order: `IsNullOrWhiteSpace` → `Trim()` → length | 2026-11-24 |
| `Assert.Throws` failed on `ArgumentNullException` (exact type match) | Switched to `Assert.ThrowsAny<ArgumentException>` | 2026-11-24 |
| `The type or namespace name 'AppDbContext' could not be found` (CS0246) | Example code used a made-up name; the real class is `TransfersDbContext`. Adapt names from examples to your own code | 2026-11 (Stage 2) |
| `outbox_messages` visible in `psql` but not in DBeaver | Refresh the navigator (F5 / reconnect), check the database name and port; compare `pg_control_system().system_identifier` in both tools to be sure it is the same server | 2026-11 (Stage 2) |
| Endpoint saved the transfer but nothing reached the outbox | `messageId` was created after `SaveChangesAsync` and never used. Order: `db.Transfers.Add` → `outbox.Add(..., messageId)` → one `SaveChangesAsync` (needs `Id` generated in code, not by the database) | 2026-11 (Stage 2) |
| Worker: `InvalidOperationException: Missing connection string 'Default'` | The Worker has its own configuration. Set `ConnectionStrings:Default` and the `RabbitMq` section via User Secrets / `appsettings.Development.json` / env var in the Worker project, and run with `DOTNET_ENVIRONMENT=Development` | 2026-11 (Stage 2) |
| MSB3277 warning: `Microsoft.EntityFrameworkCore` 10.0.4 vs 10.0.11 | Different projects reference different versions. Align all `Microsoft.EntityFrameworkCore.*` to one version (check with `dotnet nuget why`), optionally `Directory.Packages.props`. **To verify:** warning gone after clean + rebuild | 2026-11-29 |

## Questions to review / for job interviews
- [ ] Why Outbox instead of publishing directly after a database write?
- [ ] How do I ensure consumer idempotency?
- [ ] Why put the broker adapter behind an interface?
- [ ] How did I decide on indexes and how did I verify it (EXPLAIN)?
- [ ] How does the Bronze → Silver → Gold pipeline work in my project?
- [ ] Why keep validation rules in the domain (`Transfer.Create`) and not only in the endpoint?
- [ ] Why not use the EF Core InMemory provider for tests that touch the database (Testcontainers instead, Stage 3)?
- [ ] What exactly is the dual write problem, and in which two scenarios does "save, then publish" fail?
- [ ] Why does the outbox give at-least-once and not exactly-once? Where can a duplicate appear?
- [ ] Why does the consumer `Ack` after the database commit and not before?
- [ ] What does `FOR UPDATE SKIP LOCKED` give with several dispatcher instances?
- [ ] Why polling in the dispatcher and push in the consumer? What would `LISTEN/NOTIFY` change?
- [ ] Why is `ExecuteAsync` called once, and what repeats every second?
- [ ] Why does the Api not know the broker, and what do I gain from it?
- [ ] Why a partial index on pending outbox rows?
- [ ] (Stage 8) Why force a tool call / JSON schema instead of asking for JSON in prose? What do I do when the output is still invalid?
- [ ] (Stage 8) Which LLM errors are transient and which permanent, and how does that map to retry queue vs DLQ?
- [ ] (Stage 8) How does prompt caching work, why must the static part come first, and how did I verify hits?
- [ ] (Stage 8) How do I protect against prompt injection in transfer descriptions, and what is the blast radius if it succeeds?
- [ ] (Stage 8) Why a bounded agent loop, and which decisions stay deterministic?
- [ ] (Stage 8) How did I measure rules vs LLM vs ML, and what did a prompt change do to the score?
- [ ] (Stage 8) When is the Batch API the right choice, and when is it not?

## Design decisions
| Date | Decision | Reason |
|---|---|---|
| | PostgreSQL as the database | lightweight in Docker, simple JDBC from Databricks |
| | RabbitMQ as the first broker | simple local setup, Service Bus as the second adapter |
| 2026-11-16 | Podman instead of Docker for local containers | already installed; CI on GitHub Actions still uses Docker |
| 2026-11-24 | Validation in `Transfer.Create`; endpoint maps `ArgumentException` to 400 `ProblemDetails` | one source of truth for the rules, endpoint stays thin |
| 2026-11-24 | One shared constant for limits (`Transfer.MaxDescriptionLength`) used by domain, EF config and tests | domain and database limits cannot drift apart |
| 2026-11-24 | Mock data seeded with a separate console app (`TransfersSeed`) | reusable for Stage 2 categorizer tests; the few-thousand-record dataset is only needed in Stage 6 |
| 2026-11 (Stage 2) | `OutboxMessage` in `Transfers.Infrastructure`, `IOutbox` interface in `Application` | outbox is a technical mechanism, not a business concept; keeps `Domain` free of dependencies |
| 2026-11 (Stage 2) | Outbox `Type` as `varchar(100)` + constants (`OutboxMessageTypes`) used as routing keys | new event types without a migration, no typos; native PostgreSQL enum is awkward to change |
| 2026-11 (Stage 2) | Outbox `Payload` as `jsonb` | JSON validation and queryability; exercise for the SQL goal |
| 2026-11 (Stage 2) | Partial index `ix_outbox_pending` on `OccurredAt WHERE "ProcessedAt" IS NULL` | dispatcher only reads pending rows; index stays small |
| 2026-11 (Stage 2) | Dispatcher polls every 1 s, batches of 50, `FOR UPDATE SKIP LOCKED` | simple and reliable for the MVP; allows several instances; max ~1 s latency |
| 2026-11 (Stage 2) | `TransferCategorized` also goes through the outbox | same dual-write protection and one consistent pattern |
| 2026-11 (Stage 2) | `IMessagePublisher` takes a ready JSON string | dispatcher does not know event types; the Service Bus adapter (Stage 4) is a drop-in |
| 2026-11 (Stage 2) | `AddInfrastructure` (Api + Worker) separate from `AddMessaging` (Worker only) | the Api works when the broker is down |
| 2026-11 (Stage 2) | Publisher confirms, persistent messages, durable queues, manual ack after commit | no message is lost silently |
| 2026-11 (Stage 2) | Topology declared from code, idempotently (publisher and consumer) | no manual setup in the RabbitMQ UI; both sides can start in any order |
| 2026-11 (Stage 2) | `Nack` with `requeue: false`, no retry/DLQ/idempotency table yet | deliberately left for Stage 3 (narrow MVP rule) |
| 2026-12-01 | New Stage 8 (LLM categorizer, evals, MCP, agent, batching, Claude Code); README/CV polishing moves to Stage 9 | practice the Claude Certified Developer – Foundations topics on this project instead of a separate toy project |
| 2026-12-01 | LLM is another `ITransferCategorizer` implementation, behind rules and with a fallback | reuses the existing seam; deterministic code decides, the model only suggests |
| 2026-12-01 | Stage 8 starts only after Stage 3 is green; 8a-8b may come before Stage 6, 8c-8e after Stage 5 | narrow MVP rule; the agent needs real reports to call |
| 2026-12-01 | Unit tests never call the real API; key only in User Secrets / env | CI stays free, fast and deterministic; no leaked secrets |
| 2026-12-04 | `RuleBasedCategorizerTests` added as a separate test class calling `Categorize(...)` directly | the existing `Categorize_WithKnownDescriptions_ReturnsCorrectCategory` test only called `MarkCategorized(expectedCategory)` with the expected value, so it never actually exercised the keyword-matching rules; `Transfers.UnitTests` now references `Transfers.Infrastructure` to reach the class |
