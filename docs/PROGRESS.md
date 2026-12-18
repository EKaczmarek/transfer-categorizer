# Transfer Categorizer – progress

Update after every work session. Task details: `PLAN.md`.

## Stage status

| Stage | Description | Status | Start | End |
|---|---|---|---|---|
| 0 | Setup (repo, solution, docker-compose, CI) | ✅ done | | 2026-11-16 |
| 1 | API + database (EF Core, PostgreSQL) | ✅ done | 2026-11-17 | 2026-11-24 |
| 2 | Outbox + RabbitMQ + worker + rules | ✅ done  | 2026-11-24 | 2026-11-27 |
| 3 | Retry, DLQ, idempotency, tests, CI | 🟨 in progress | 2026-12-04 | |
| 4 | Service Bus + broker selection (Serilog and health checks already done in Stage 3.1) | ⬜ not started | | |
| 5 | SQL reports | ⬜ not started | | |
| 6 | Databricks (Bronze/Silver/Gold, Unity Catalog) | ⬜ not started | | |
| 7 | ML model + .NET integration | ⬜ not started | | |
| 8 | LLM categorizer, eval harness, MCP, analyst agent, batching, Claude Code (8a-8e) | ⬜ not started | | |
| 9 | README, CV, polishing | ⬜ not started | | |

Legend: ⬜ not started · 🟨 in progress · ✅ done

**MVP milestone:** stages 0-3 ✅ → ____ (date)

**Stage 3 steps** (shaped for a Forward Deployed Engineer, see `PLAN.md`; each step answers a requirement from `docs/CUSTOMER-SCENARIO.md`):

| Step | Topic | Status |
|---|---|---|
| 3.0 | Customer scenario as a requirement -> proof table | 🟨 draft exists |
| 3.1 | Observability + deployability (Serilog, correlation ids, health checks, Dockerfiles, compose) | 🟨 built, failure drill and docs open |
| 3.2 | Retry with backoff + DLQ | ⬜ |
| 3.3 | Idempotency (`processed_messages`) | ⬜ |
| 3.4 | Contract tests | ⬜ |
| 3.5 | Integration tests (Testcontainers) | ⬜ |
| 3.6 | SQL: EXPLAIN before/after + operator queries | ⬜ |
| 3.7 | CI: tests + Docker images | ⬜ |
| 3.8 | Closing artifacts: postmortem, one-pager, demo | ⬜ |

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

**Stage 3 in progress (started 2026-12-04).** Re-ordered on 2026-12-17 for a Forward Deployed Engineer profile: observability and deployability first (3.1), then reliability (3.2-3.3), then proof (3.4-3.7), then the story (3.8). Details in `PLAN.md`.

**Done in 3.1 (2026-12-17):**

- [x] Serilog in Api and Worker (readable in Development, compact JSON otherwise)
- [x] Correlation ids (`TransferId`, `MessageId`) in logger scopes: endpoint, `OutboxDispatcher`, `TransferCreatedConsumer`
- [x] Health checks: Api `/health/live` + `/health/ready` (database); Worker `/health/live` + `/health/ready` (database + RabbitMQ)
- [x] Worker moved to `Microsoft.NET.Sdk.Web` / `WebApplication.CreateBuilder` (to serve the health endpoints)
- [x] `Dockerfile.api`, `Dockerfile.worker`, `.dockerignore`; `docker-compose.yml` with `api` and `worker`
- [x] `curl http://localhost:8081/health/ready` returns `Healthy` with the whole stack in containers; the Api accepts a POST after pointing the `.http` file at port 8081

**Open in 3.1 and Stage 3:**

- [ ] Record the full result of failure drill 1 (RabbitMQ stopped: POST accepted, status `Pending`, outbox row unprocessed; after start: `Categorized`) and turn it into `docs/postmortems/001-broker-outage.md`
- [ ] Confirm the end-to-end flow in containers (POST -> `Categorized`) and that `podman compose ps` shows all four services `healthy`
- [ ] Verify in the consumer code: deserialization sits inside the error handling (invalid JSON -> `Nack` without requeue, never left `Unacked`) and `HandleAsync` returns the category for the log line
- [ ] Verify that `RabbitMqHealthCheck` gets its options the way `AddMessaging` registers them (`IOptions<RabbitMqOptions>` vs a plain instance)
- [ ] Unify the connection string name: Api reads `Postgres`, Worker reads `Default`
- [ ] Decide how migrations run in a deployment (a fresh database is empty while `/health/ready` is still `Healthy`)
- [ ] README section "How to find out what happened to a transfer"; `docs/DEPLOYMENT.md`; `docs/RUNBOOK.md` (only the DLQ heading exists so far); flesh out `docs/CUSTOMER-SCENARIO.md` as a table
- [ ] 3.2-3.8 as in the table above

## Work log

| Date | Stage | What I did | Time | Next step |
|---|---|---|---|---|
| 2026-11-16 | 0 | Repo, solution with 9 projects, project references, docker-compose (PostgreSQL + RabbitMQ) running on Podman, CI workflow, PR to `main` | | Stage 1: `Transfer` entity, EF Core + Npgsql, first migration |
| 2026-11-17 | 1 | `Transfer` entity, EF Core + Npgsql setup in `Transfers.Infrastructure`, first migration attempted (not yet verified in the database) | | Verify the migration and table in `psql`, then endpoints, validation + ProblemDetails, mock data |
| 2026-11-24 | 1 | Finished Stage 1: `POST /transfers` and `GET /transfers/{id}`, validation + ProblemDetails, mock data seeded with a console C# app (`TransfersSeed`, 20 Polish transfer descriptions, `foreach` + `PostAsJsonAsync`), domain unit tests (15 tests, all green). Tests found two real bugs in `Transfer.Create` (missing max-length check, `NullReferenceException` for a `null` description) – both fixed | | Stage 2: Outbox table + messaging |
| 2026-11-24 – 2026-11-27 | 2 | `outbox_messages` table (`jsonb` payload, partial index `ix_outbox_pending`) + migration; `POST /transfers` saves the transfer and the outbox row in one `SaveChangesAsync`; `IOutbox` (Application) / `EfOutbox` (Infrastructure); `IMessagePublisher` + RabbitMQ adapter (`RabbitMQ.Client` 7.x, publisher confirms, topology declared from code); `OutboxDispatcher` in `Transfers.Worker` (`PeriodicTimer`, `FOR UPDATE SKIP LOCKED`); `RuleBasedCategorizer` + `Transfer.MarkCategorized`; `TransferCreatedConsumer` (manual ack); `TransferCategorized` goes back through the outbox. End-to-end: POST → GET shows `Categorized` | | Stage 3: retry + DLQ, idempotency, Testcontainers tests |
| 2026-12-01 | planning | Added Stage 8 (LLM / Claude Developer Foundations topics) to `PLAN.md`; renumbered README/CV polishing to Stage 9; updated `PROGRESS.md` (stage table, sub-stages, interview questions, design decisions) | | Stage 3: finish open items first (MSB3277, categorizer tests, CI check) |
| 2026-12-04 | 2 (closing) | Closed remaining Stage 2 items: added `RuleBasedCategorizerTests` (tests the categorizer directly instead of through `MarkCategorized`), added `MarkCategorized` first-call/second-call tests; confirmed MSB3277 is gone (`dotnet clean` + `build -c Release` → 0 warnings); started Postgres/RabbitMQ containers, ran Api + Worker, posted a real transfer, confirmed via `psql` (`outbox_messages`: 0 unprocessed) and the RabbitMQ management API (`transfers.categorizer`: 0 ready / 1 consumer, `transfers.audit`: holds categorized messages) | | Stage 3: retry/backoff + DLQ, idempotency table, Testcontainers, contract tests, CI Docker image |
| 2026-12-17 | 3.1 | Re-planned Stage 3 for a Forward Deployed Engineer profile (observability and deployability first, an artifact per step, `docs/CUSTOMER-SCENARIO.md`). Added Serilog to Api and Worker, `TransferId`/`MessageId` correlation scopes (endpoint, dispatcher, consumer), health checks (Api: database; Worker: database + RabbitMQ), Worker switched to `Sdk.Web`, `Dockerfile.api` / `Dockerfile.worker` / `.dockerignore`, `api` + `worker` services in `docker-compose.yml`. Fixed on the way: stale queue with a TTL argument (`PRECONDITION_FAILED`), missing Dockerfiles, `ConnectionStrings__Postgres` vs `Default`, `.http` pointing at the old port | | 3.1 open items (failure drill result, README section, `DEPLOYMENT.md`), then 3.2 retry + DLQ |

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

- `Microsoft.NET.Sdk.Worker` has hosting and `BackgroundService` but no HTTP server; `Microsoft.NET.Sdk.Web` adds ASP.NET Core (Kestrel, endpoints). Switching the Worker to `Sdk.Web` and `WebApplication.CreateBuilder` lets it serve health endpoints; the hosted services run exactly as before. `DOTNET_ENVIRONMENT` becomes `ASPNETCORE_ENVIRONMENT`, and the Docker base image is `aspnet`, not `runtime`
- Primary-constructor parameters (`ILogger<T> logger`) are used by that name in the whole class (`logger`, not `_logger`); `_logger` only exists with an explicit field
- Minimal API: a `static` class cannot be `ILogger<T>`; take `ILogger<SomeMarker>` as a parameter of the handler (injected by DI) with an empty marker class for the category, or pass a logger into the `MapX` method (closure)
- `ILogger.BeginScope(new Dictionary<string, object> {...})` puts the properties on every log line written inside the scope; open it right after the data is known (after deserialization) and before `try`, so error logs carry it too. Two scopes in one method need different variable names (CS0136)
- Environment variables use `__` for `:` (`ConnectionStrings__Default` = `ConnectionStrings:Default`); the key name must match the name the code reads
- A variable from one method (`category` in `HandleAsync`) is not visible in another; return it
- A parameter that is "not found" on the options class (CS1061) means I guessed the name: F12 on the class and copy from `RabbitMqConnection`, which already builds a working `ConnectionFactory`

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
  - `podman compose up -d --build` – zbuduj obrazy i uruchom (potrzebne po zmianie kodu Api/Worker)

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
  - `unable to prepare context ... Dockerfile` → plik nie istnieje w korzeniu repo (`dir Dockerfile*`, uwaga na rozszerzenie `.txt`)
  - Kontener w pętli `restarting` → `podman logs <nazwa>`; zwykle brak konfiguracji (zła nazwa connection stringa) albo `PRECONDITION_FAILED` ze starej kolejki
  - W sieci compose hostem jest **nazwa serwisu** (`postgres`, `rabbitmq`), nie `localhost`; port hosta (8081/8082) ≠ port w kontenerze (8080)
  - Usunięcie starej kolejki: `podman exec transfers-rabbitmq rabbitmqctl delete_queue transfers.categorizer`
  - Nazwa kontenera do `podman exec` / `podman logs` = kolumna NAMES w `podman ps`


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
- **Whole flow (producer -> broker -> consumer):** `POST /transfers` writes the transfer and an outbox row in one transaction -> the dispatcher (producer) polls the outbox every second (`FOR UPDATE SKIP LOCKED`) and publishes with publisher confirms -> exchange `transfers` (topic) routes by routing key into a queue -> the broker pushes the message to the consumer -> the consumer updates the transfer and writes the next outbox row in one transaction -> `Ack` after the commit -> the dispatcher publishes `TransferCategorized` to `transfers.audit`
- The consumer must `Ack` or `Nack` every message: a deserialization failure outside the `try` leaves the message `Unacked`; invalid JSON is a permanent error and goes to the DLQ path without retries
- Changing the arguments of an existing queue (`x-message-ttl`, dead-letter settings) is rejected with `PRECONDITION_FAILED`: delete the queue first
- `MessageId` can travel in `BasicProperties.MessageId` and in the payload; needed for correlation now and for idempotency in 3.3

### Observability and operations (FDE)
- Structured logs: properties (`TransferId`, `MessageId`, `Service`) instead of text; correlation ids let one transfer be followed across Api -> outbox -> broker -> worker; never log descriptions or amounts (customer data)
- `/health/live` = the process is alive (an orchestrator restarts it); `/health/ready` = it can take work (an orchestrator stops sending traffic, no restart). Liveness must not depend on other services, because restarting does not fix them
- The Api's readiness does not check the broker on purpose: the Api keeps accepting transfers while the broker is down and the outbox accumulates. The Worker's readiness checks both database and broker, because without them it has nothing to do
- `depends_on: condition: service_healthy` uses the container healthchecks; the Api image needs `curl` for them (the `aspnet` image has none)
- `/health/ready` only proves the database answers, not that the schema exists: migrations in a deployment need their own step
- Failure drill = stop a dependency on purpose, watch health endpoints and logs, write down what happened (the seed of a postmortem)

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
| `PRECONDITION_FAILED - inequivalent arg 'x-message-ttl'` for `transfers.categorizer` (Worker crashed at start) | The queue in the broker had a TTL argument that the code no longer declared; queue arguments cannot be changed. Deleted the queue (`rabbitmqctl delete_queue` / management UI) and let the code redeclare it | 2026-12-17 |
| `unable to prepare context ... Dockerfile.api` in `podman compose up --build` | The Dockerfiles did not exist in the repo root. Created `Dockerfile.api`, `Dockerfile.worker`, `.dockerignore` (check the names with `dir Dockerfile*`) | 2026-12-17 |
| Api container restarting: `Connection string 'Postgres' is not configured` | Compose set `ConnectionStrings__Default` (the Worker's key), the Api reads `Postgres`. Set `ConnectionStrings__Postgres` for the Api. To do: unify the names | 2026-12-17 |
| `The connection was rejected` from the VS Code `.http` file during the broker drill | The file still pointed at the port of `dotnet run`; the Api now runs in a container on 8081. Changed the base URL | 2026-12-17 |
| CS1061: `RabbitMqOptions` has no `VirtualHost` / `UserName` | I used guessed property names in `RabbitMqHealthCheck`. Opened the class (F12) and copied the assignments from `RabbitMqConnection` | 2026-12-17 |
| CS0103: `category` does not exist in the consumer's handler | The category was a local variable of `HandleAsync`. Made `HandleAsync` return it (`null` for a duplicate) | 2026-12-17 |
| CS0136 / `_logger` not found in `OutboxDispatcher` | Two `scope` variables in one method; the class uses a primary constructor, so the parameter is `logger`. Renamed to `msgScope`, used `logger` | 2026-12-17 |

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
- [ ] Draw the flow producer -> broker -> consumer for this project, and say what is guaranteed at each step
- [ ] Why did the Worker move from `Sdk.Worker` to `Sdk.Web`, and what did not change?
- [ ] Liveness vs readiness: what does each check, what does an orchestrator do on failure, and why does the Api's readiness not include the broker?
- [ ] How would an operator find out what happened to transfer X without a developer (logs, SQL, health)?
- [ ] What happens to incoming transfers when the broker is down, and how did I prove it?
- [ ] Why is a failed deserialization a permanent error, and what happens to a message that is neither acked nor nacked?
- [ ] How do you deploy this system at a customer's site without their source code (images, configuration through environment variables, migrations)?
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
| 2026-12-17 | Stage 3 re-ordered for a Forward Deployed Engineer profile: observability and deployability first, an artifact (test, runbook, postmortem) per step, `docs/CUSTOMER-SCENARIO.md` as the spine | the skills that matter when running a system at a customer's site are diagnosis, resilience, deployment and explaining decisions, not only code |
| 2026-12-17 | Serilog and health checks pulled forward from Stage 4 into Stage 3 | you cannot diagnose retries, DLQ or duplicates that you cannot see; Stage 4 keeps the Service Bus adapter and broker selection |
| 2026-12-17 | Correlation ids via `ILogger.BeginScope` (`TransferId`, `MessageId`); no descriptions or amounts in logs | `Application` does not depend on Serilog; customer data stays out of logs (banking context) |
| 2026-12-17 | Api `/health/ready` checks only the database, not the broker | the Api must keep accepting transfers when the broker is down (outbox accumulates); broker readiness is checked in the Worker |
| 2026-12-17 | Worker moved to `Microsoft.NET.Sdk.Web` to expose `/health/live` and `/health/ready` | container and orchestrator probes use HTTP; hosted services are unaffected |
| 2026-12-17 | `RabbitMqHealthCheck` opens a short-lived connection (3 s timeout) per probe | tests that the broker is reachable independently of the consumer's own connection; custom check instead of a package whose RabbitMQ.Client 7.x compatibility is unverified |
| 2026-12-17 | Configuration of containers through environment variables (`__` separator), hosts = compose service names, host ports 8081 (Api) / 8082 (Worker) | same image runs anywhere; no User Secrets inside containers |
| 2026-12-17 | Consumer deserializes the message inside its own error handling (to confirm in code); invalid JSON is `Nack`-ed without requeue (permanent error) | a message that is never acked or nacked stays `Unacked`; retries cannot fix a malformed body |
