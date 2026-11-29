# Transfer Categorizer – project plan

## Goal
A portfolio project that at the same time:
- refreshes **.NET / C#** (ASP.NET Core, EF Core, async, DI, testing),
- strengthens **SQL** (PostgreSQL: indexes, CTEs, window functions, EXPLAIN),
- uses my **Databricks** knowledge (medallion, Auto Loader, Delta, Unity Catalog),
- shows the requirements from job postings: messaging, event-driven design, unit/integration/contract tests, CI/CD, logging.

## Assumptions
- Database: **PostgreSQL 16**. Initial broker: **RabbitMQ**, then Azure Service Bus as a second implementation behind the same interface.
- Categorizer behind the `ITransferCategorizer` interface: rules first, ML model later.
- Rule: **a narrow MVP first (stages 0-3)**, the rest only once the core works and is tested.

## Flow
1. `POST /transfers` saves the transfer and a row in the Outbox table in a single transaction.
2. The dispatcher reads the Outbox and publishes `TransferCreated` to the broker.
3. The worker receives the event, categorizes the description, saves the category and publishes `TransferCategorized`.
4. Processing failure: a few retries, then the dead-letter queue.
5. `GET /transfers/{id}` shows the status (Pending → Categorized).

## Repository structure
```
transfer-categorizer/
├─ src/
│  ├─ Transfers.Contracts/        # events
│  ├─ Transfers.Domain/           # entities, rules
│  ├─ Transfers.Application/      # use cases, interfaces
│  ├─ Transfers.Infrastructure/   # EF Core, Outbox, broker adapters
│  ├─ Transfers.Api/              # ASP.NET Core
│  └─ Transfers.Worker/           # BackgroundService
├─ tests/
│  ├─ Transfers.UnitTests/
│  ├─ Transfers.IntegrationTests/
│  └─ Transfers.ContractTests/
├─ docs/
│  ├─ PLAN.md
│  └─ PROGRESS.md
├─ docker-compose.yml
├─ .github/workflows/ci.yml
└─ README.md
```

---

## Stage 0 – Setup (0.5 day) ✅
- [x] GitHub repo, `.gitignore`, `.editorconfig`
- [x] Solution + 6 src projects + 3 test projects, references following the dependency direction (Domain with no dependencies)
- [x] `docker-compose.yml`: PostgreSQL 16 + RabbitMQ (management)
- [x] Empty CI workflow: build + test

**Done when:** `dotnet build` and `docker compose up` work from scratch.

## Stage 1 – API + database (day 1-2) ✅
- [X] `Transfer` entity (Id, Amount, Currency, Description, CreatedAt, Status, Category)
- [x] EF Core + Npgsql, first migration
  - `DbContext` and entity configuration in `Transfers.Infrastructure`, with explicit column types, `NOT NULL`, max lengths, and indexes on `Status` and `CreatedAt`
  - create the first migration and apply it to the Podman PostgreSQL
  - look at the generated SQL and the actual table in `psql` (`\d transfers`, `__EFMigrationsHistory`) – this is the stage's SQL exercise
- [x] `POST /transfers`, `GET /transfers/{id}`
- [x] Input validation, ProblemDetails for errors
- [x] Mock data: a small `.http` file or a seed script with 10-20 realistic Polish transfer descriptions (e.g. "Biedronka zakupy", "Netflix", "Czynsz listopad"); reused to test the categorizer in Stage 2 (the few-thousand-record dataset is only needed in Stage 6) - used console C# application with TransfersSeed project on this computer 
- [x] Domain unit tests

**SQL:** design the table deliberately (types, constraints, `NOT NULL`, index on `Status` and `CreatedAt`).

## Stage 2 – Outbox + messaging (week 1) ✅
- [x] Outbox table, saving the transfer and the message in one transaction
- [x] `IMessagePublisher` interface, RabbitMQ adapter
- [x] Dispatcher in `Transfers.Worker` (BackgroundService, `CancellationToken`)
- [x] `TransferCreated` consumer
- [x] `RuleBasedCategorizer` (keywords) behind `ITransferCategorizer`
- [x] Publish `TransferCategorized`, status → Categorized

**Done when:** POST → after a moment GET shows the category.

**As built (notes):**
- `OutboxMessage` and its EF configuration live in `Transfers.Infrastructure`; use cases reach the outbox through `IOutbox` (interface in `Transfers.Application`)
- `POST /transfers`: `db.Transfers.Add` + `outbox.Add` + a single `SaveChangesAsync`
- RabbitMQ: `RabbitMQ.Client` 7.x, exchange `transfers` (topic), queues `transfers.categorizer` (`transfer.created`) and `transfers.audit` (`transfer.categorized`), publisher confirms, manual ack
- Worker runs `OutboxDispatcher` (polling every 1 s, `FOR UPDATE SKIP LOCKED`) and `TransferCreatedConsumer`; `TransferCategorized` is published through the same outbox
- Known limitations (Stage 3): failed messages are dropped (`Nack`, `requeue: false`), duplicates guarded only by a status check

## Stage 3 – Reliability and tests (week 2)
- [ ] Unit tests for `RuleBasedCategorizer` and `Transfer.MarkCategorized` (if not finished in Stage 2)
- [ ] Retry with backoff, dead-letter queue
  - dead-letter exchange + queue declared in `RabbitMqTopology` (queue arguments `x-dead-letter-exchange`, `x-dead-letter-routing-key`)
  - changing the arguments of an existing queue fails with `PRECONDITION_FAILED`: delete `transfers.categorizer` in the management UI first (or use a new queue name)
  - after the last attempt `Nack` with `requeue: false` sends the message to the DLQ; delayed retries (e.g. a retry queue with TTL) instead of an immediate requeue loop
- [ ] Idempotency: table of processed `MessageId`s
  - e.g. `processed_messages` with a unique key on `MessageId`; the insert and the category update in one transaction
  - replaces the simple `if (Status == Categorized) return;` guard from Stage 2
- [ ] Integration tests with Testcontainers (real PostgreSQL and RabbitMQ)
- [ ] Contract tests for event shapes
- [ ] CI: build, tests, Docker image

**SQL:** a query with `EXPLAIN` before and after adding an index.

**Done when:** a message that always fails lands in the DLQ after N attempts; a duplicate `MessageId` does not change the result; integration tests are green locally and in CI.

> After stage 3 you have a complete MVP. Later stages are extensions.

## Stage 4 – Second broker implementation and observability (week 3)
- [ ] Azure Service Bus adapter (per the official emulator instructions: aka.ms/servicebusemulator)
- [ ] Broker selection from configuration (DI)
- [ ] Serilog (structured logs), health checks
- [ ] Optional: OpenTelemetry, Kafka as a third adapter

## Stage 5 – SQL reports (week 3-4)
Hand-written queries, exposed as report endpoints or scripts in `docs/sql/`:
- [ ] Spending per category and month (`GROUP BY`, `date_trunc`)
- [ ] Top 10 merchants (CTE)
- [ ] Category share of the total (window functions: `SUM() OVER`)
- [ ] Month-over-month change (`LAG`)
- [ ] Description of each query and its execution plan in the README

## Stage 6 – Databricks (week 4-5)
Goal: a data pipeline based on the project's transfers.
- [ ] Generate or anonymize a set of transfers (a few thousand records)
- [ ] Export from PostgreSQL to files (CSV/JSON/Parquet) or read via JDBC
- [ ] **Bronze:** raw data, ingestion with Auto Loader
- [ ] **Silver:** cleaning descriptions, deduplication, normalizing merchant names
- [ ] **Gold:** spending aggregates + training set (description → category)
- [ ] Organization in Unity Catalog (catalog / schema / permissions)
- [ ] Notebooks and architecture description in `docs/databricks/`

Check product names and available options (including the free environment) in the official documentation: docs.databricks.com.

## Stage 7 – ML model (week 5-6)
- [ ] Train a text classifier (scikit-learn, optionally Keras later) on the Gold