# 🚀 Transfer Categorizer: podsumowanie sesji (Stage 3, krok 1)

> **Cel sesji:** zobaczyć, co się dzieje w systemie (observability) i uruchomić całość w kontenerach, tak jak zrobiłby to inżynier u klienta (Forward Deployed Engineer).
> **Data:** 2026-12-17

---

## 🗺️ 1. Co dziś zrobiłam (w jednym rzucie oka)

| # | Co | Po co | Status |
|---|----|-------|--------|
| 1 | 🟦 **Serilog** w Api i Worker | logi strukturalne (pola, nie tylko tekst) | ✅ |
| 2 | 🟩 **Correlation ID** (`TransferId`, `MessageId`) | prześledzić jeden przelew przez cały system | ✅ |
| 3 | 🟧 **Health checks** `/health/live` i `/health/ready` | orkiestrator wie, czy proces żyje i czy jest gotowy | ✅ |
| 4 | 🟪 **Worker: `Sdk.Worker` → `Sdk.Web`** | żeby Worker mógł wystawić endpointy zdrowia po HTTP | ✅ |
| 5 | 🟫 **Dockerfile** dla Api i Worker | obrazy do wdrożenia | ✅ |
| 6 | 🟨 **docker-compose**: api + worker | `podman compose up` stawia cały system | ✅ |
| 7 | 🟥 **Test awarii** (zatrzymanie RabbitMQ) | sprawdzić, że Api przyjmuje przelewy mimo awarii brokera | ✅ |

---

## 🏗️ 2. Architektura: kto jest kim

```mermaid
flowchart LR
    Client([👩 Klient HTTP])
    subgraph API["🟦 Transfers.Api (kontener, port 8081)"]
        EP[POST /transfers]
    end
    subgraph DB["🟩 PostgreSQL"]
        T[(transfers)]
        O[(outbox_messages)]
    end
    subgraph WRK["🟧 Transfers.Worker (kontener, port 8082)"]
        D[OutboxDispatcher<br/>producer]
        C[TransferCreatedConsumer<br/>consumer]
    end
    subgraph MQ["🟪 RabbitMQ"]
        X{{exchange: transfers<br/>typ topic}}
        Q1[[queue: transfers.categorizer]]
        Q2[[queue: transfers.audit]]
    end

    Client --> EP
    EP -- "1 transakcja" --> T
    EP -- "1 transakcja" --> O
    D -- "czyta co 1 s" --> O
    D -- "publikuje" --> X
    X -- "transfer.created" --> Q1
    X -- "transfer.categorized" --> Q2
    Q1 -- "push" --> C
    C -- "status + nowy outbox" --> T
    C --> O
```

**Role w jednym zdaniu:**

- 🟦 **Api**: przyjmuje przelew, zapisuje go **i** wiadomość do outboxa w jednej transakcji. Nie zna brokera.
- 🟩 **PostgreSQL**: źródło prawdy. Tabela `outbox_messages` to „skrzynka nadawcza".
- 🟧 **Dispatcher** (w Workerze): **producer**. Co sekundę zagląda do outboxa i wysyła wiadomości do brokera.
- 🟪 **RabbitMQ**: **broker**. Przyjmuje, trzyma i rozdaje wiadomości.
- 🟧 **Consumer** (w Workerze): **consumer**. Odbiera wiadomość, kategoryzuje przelew, zapisuje wynik.

---

## 🔄 3. Przepływ krok po kroku (najważniejsza część)

```mermaid
sequenceDiagram
    autonumber
    participant K as 👩 Klient
    participant A as 🟦 Api
    participant P as 🟩 PostgreSQL
    participant D as 🟧 Dispatcher (producer)
    participant R as 🟪 RabbitMQ (broker)
    participant C as 🟧 Consumer

    K->>A: POST /transfers
    A->>P: INSERT transfers + INSERT outbox_messages (jedna transakcja)
    A-->>K: 201 Created (status Pending)
    Note over A,P: Api kończy pracę. Nie czeka na broker.

    loop co 1 sekundę
        D->>P: SELECT ... WHERE ProcessedAt IS NULL FOR UPDATE SKIP LOCKED
    end
    D->>R: publish (routing key transfer.created) + publisher confirm
    R-->>D: potwierdzenie przyjęcia
    D->>P: UPDATE ProcessedAt = teraz

    R->>C: push wiadomości z kolejki transfers.categorizer
    C->>P: transfer.MarkCategorized(...) + INSERT outbox (TransferCategorized)
    C->>R: Ack (dopiero PO commicie)
    Note over D,R: Dispatcher wyśle TransferCategorized do kolejki transfers.audit

    K->>A: GET /transfers/{id}
    A-->>K: status Categorized ✅
```

### 🔍 Każdy krok po ludzku

1. **Klient wysyła przelew.** Api sprawdza dane (walidacja w `Transfer.Create`).
2. **Jedna transakcja, dwa zapisy.** Przelew i wiadomość o nim lądują w bazie razem. Albo oba, albo żaden.
3. **Api odpowiada od razu** (201). Przelew ma status `Pending`. Kategoryzacja dzieje się „w tle".
4. **Dispatcher pyta bazę** co sekundę: „czy jest coś do wysłania?" (`polling`).
5. **`FOR UPDATE SKIP LOCKED`**: jeśli działa kilka dispatcherów, każdy bierze inne wiersze i nie przeszkadzają sobie.
6. **Publikacja do RabbitMQ** z potwierdzeniem (*publisher confirm*): broker mówi „mam, zapisałem".
7. **Dispatcher oznacza wiersz jako wysłany** (`ProcessedAt`).
8. **RabbitMQ sam wypycha** wiadomość do konsumenta (`push`). Konsument się nie dopytuje.
9. **Konsument kategoryzuje**, zapisuje status i dodaje do outboxa kolejny event (`TransferCategorized`).
10. **`Ack` po commicie.** Dopiero gdy baza ma wynik, mówimy brokerowi „możesz skasować wiadomość".
11. **Klient pyta o wynik** i widzi `Categorized`.

---

## 🧠 4. Dlaczego to tak działa (pytania rekrutacyjne)

### 🟥 Problem „dual write"
Baza i broker **nie mogą** być w jednej transakcji. Gdybyśmy robili „zapisz do bazy, potem wyślij do brokera", to:

| Scenariusz | Efekt |
|------------|-------|
| 💥 Padamy po zapisie, przed wysyłką | przelew jest w bazie, **event przepadł** |
| 💥 Wysłaliśmy, ale zapis do bazy się nie udał | **event o przelewie, którego nie ma** |

### 🟩 Rozwiązanie: Transactional Outbox
Wiadomość najpierw trafia do **tej samej bazy** w **tej samej transakcji**. Wysyła ją osobny proces (dispatcher), a jeśli padnie, po restarcie po prostu wysyła dalej.

### 🟨 At-least-once, czyli „co najmniej raz"
Dispatcher może wysłać wiadomość, ale paść **zanim** zapisze `ProcessedAt`. Po restarcie wyśle ją **drugi raz**. Dlatego odbiorca musi być **idempotentny** (duplikat nie może zmienić wyniku). Teraz chroni nas tylko `if (Status == Categorized) return;`. Docelowo tabela `processed_messages` (kolejny krok Stage 3).

### 🟦 Polling vs push

| | Kto pyta | Jak |
|---|---|---|
| 🟧 Dispatcher | **sam pyta bazę** co 1 s | polling |
| 🟧 Consumer | **broker go woła** | push po jednej subskrypcji |

### 🟪 Dlaczego `Ack` po commicie?
Gdyby `Ack` poszedł przed zapisem do bazy, a proces padłby w środku, wiadomość byłaby **skasowana, a wynik niezapisany**. Zła kolejność oznacza utratę danych.

---

## 🩺 5. Health checks: live vs ready

| | 🟢 `/health/live` | 🔵 `/health/ready` |
|---|---|---|
| **Pytanie** | „Czy proces żyje?" | „Czy mogę przyjmować pracę?" |
| **Sprawdza** | tylko siebie | bazę (+ RabbitMQ w Workerze) |
| **Gdy nie działa** | orkiestrator **restartuje** | orkiestrator **przestaje kierować ruch**, ale nie restartuje |
| **Dlaczego tak** | restart procesu nie naprawi cudzej awarii | czekamy, aż zależność wróci |

> 💡 **Ważna decyzja:** `ready` w **Api** **nie sprawdza** RabbitMQ. Dzięki temu Api przyjmuje przelewy nawet przy awarii brokera (outbox się kumuluje). Gdyby `ready` zależało od brokera, tej odporności by nie było.
> `ready` w **Workerze** sprawdza bazę **i** broker, bo bez nich Worker nie ma co robić.

---

## 🔧 6. Dlaczego `Sdk.Worker` → `Sdk.Web`? (Twoje pytanie)

### 🧩 Czym w ogóle jest SDK w `.csproj`?

```xml
<Project Sdk="Microsoft.NET.Sdk.Worker">
```

To **zestaw domyślnych ustawień i referencji** dla projektu. Mówi budowaniu: „ten projekt jest takiego typu, dołącz odpowiednie biblioteki".

| SDK | Do czego | Co dostajesz | HTTP? |
|---|---|---|:---:|
| `Microsoft.NET.Sdk` | biblioteka, konsolówka | podstawy .NET | ❌ |
| 🟧 `Microsoft.NET.Sdk.Worker` | usługa w tle | hosting + `BackgroundService` | ❌ |
| 🟦 `Microsoft.NET.Sdk.Web` | aplikacja webowa | **to samo + ASP.NET Core (Kestrel, endpointy)** | ✅ |

### 🤔 Problem, który mieliśmy

Worker **nie ma serwera HTTP**, więc nie ma jak odpowiedzieć na:

```
GET http://worker:8080/health/ready
```

A to właśnie tak działa healthcheck w compose (i w Kubernetes): wysyła zapytanie HTTP i patrzy na kod odpowiedzi.

### ✅ Rozwiązanie

Zmieniamy SDK na `Web`. Dostajemy **Kestrel** (serwer HTTP) i `MapHealthChecks`. Nasze `BackgroundService` (dispatcher i consumer) **działają dokładnie tak samo** jak przedtem, bo hosted services są częścią wspólnego hostingu. Doszła tylko możliwość nasłuchiwania na porcie.

```mermaid
flowchart TB
    subgraph PRZED["❌ Przed: Sdk.Worker"]
        W1[Worker]
        W1 --> BG1[OutboxDispatcher]
        W1 --> BG2[TransferCreatedConsumer]
        X1[🚫 brak portu HTTP]
    end
    subgraph PO["✅ Po: Sdk.Web"]
        W2[Worker]
        W2 --> BG3[OutboxDispatcher]
        W2 --> BG4[TransferCreatedConsumer]
        W2 --> K[Kestrel :8080]
        K --> H1["/health/live"]
        K --> H2["/health/ready"]
    end
```

### 🔁 Co jeszcze się zmieniło razem z SDK

| Było | Jest | Dlaczego |
|---|---|---|
| `Host.CreateApplicationBuilder(args)` | `WebApplication.CreateBuilder(args)` | builder, który umie też HTTP |
| `await builder.Build().RunAsync()` | `var app = builder.Build(); app.MapHealthChecks(...); await app.RunAsync();` | trzeba zmapować endpointy przed startem |
| `DOTNET_ENVIRONMENT` | `ASPNETCORE_ENVIRONMENT` | standard dla aplikacji webowych (stare też zadziała) |
| obraz `runtime` | obraz `aspnet` w Dockerfile | potrzebne biblioteki ASP.NET |
| brak portu | `ASPNETCORE_URLS=http://+:8080` | Kestrel musi wiedzieć, gdzie słuchać |

### 🛟 A gdyby nie chcieć HTTP w Workerze?
Można zostać przy `Sdk.Worker` i logować „heartbeat" co minutę. To prostsze, ale operator widzi życie tylko w logach, a `depends_on: service_healthy` i healthcheck kontenera nie mają się o co zaczepić. Wybraliśmy HTTP, bo to realne wdrożeniowo.

---

## 🧯 7. Błędy, które napotkałam (i czego uczą)

| 🐞 Objaw | 🔎 Przyczyna | 🛠️ Naprawa | 🎓 Lekcja |
|---|---|---|---|
| `PRECONDITION_FAILED – inequivalent arg 'x-message-ttl'` | kolejka w brokerze ma inne argumenty niż deklaruje kod | usunąć kolejkę (`rabbitmqctl delete_queue`) | argumentów istniejącej kolejki **nie da się zmienić**, trzeba ją skasować |
| `unable to prepare context … Dockerfile.api` | pliki Dockerfile nie istniały w korzeniu repo | utworzyć `Dockerfile.api`, `Dockerfile.worker`, `.dockerignore` | `context` i `dockerfile` w compose to ścieżki względem repo |
| `Connection string 'Postgres' is not configured` | Api czyta `Postgres`, a w compose ustawiłam `Default` | `ConnectionStrings__Postgres` dla Api | **nazwy kluczy konfiguracji muszą się zgadzać z kodem**; `__` to `:` w zmiennych środowiskowych |
| `The connection was rejected` (VS Code, plik `.http`) | `.http` celował w stary port z `dotnet run` | zmienić na `localhost:8081` | port **hosta** to `8081`, a w kontenerze `8080` |
| `'RabbitMqOptions' does not contain 'VirtualHost'` | zgadywałam nazwy właściwości | F12 na klasie, nazwy z własnego kodu | nie zgaduj nazw, czytaj definicję |
| `category does not exist` | zmienna lokalna z innej metody | `HandleAsync` zwraca kategorię | zakres zmiennych (scope) |

---

## 🐳 8. Sieć w compose (częsta pułapka)

```mermaid
flowchart LR
    subgraph HOST["💻 Twój Windows"]
        H1["localhost:8081"]
        H2["localhost:8082"]
        H3["localhost:5432"]
        H4["localhost:15672"]
    end
    subgraph NET["🐳 Sieć compose"]
        A["api :8080"]
        W["worker :8080"]
        P["postgres :5432"]
        R["rabbitmq :5672"]
    end
    H1 --> A
    H2 --> W
    H3 --> P
    H4 --> R
    A -- "Host=postgres" --> P
    W -- "Host=postgres" --> P
    W -- "RabbitMq__Host=rabbitmq" --> R
```

> 📌 **Zasada:** wewnątrz sieci compose hostem jest **nazwa serwisu** (`postgres`, `rabbitmq`), a nie `localhost`. `localhost` w kontenerze to ten sam kontener.

---

## 🧪 9. Test awarii: co udowodnił

```mermaid
sequenceDiagram
    participant K as 👩 Klient
    participant A as 🟦 Api
    participant P as 🟩 Postgres
    participant R as 🟪 RabbitMQ
    participant W as 🟧 Worker

    Note over R: 🛑 podman stop transfers-rabbitmq
    K->>A: POST /transfers
    A->>P: transfer + outbox (ProcessedAt = NULL)
    A-->>K: 201 ✅ (Api działa bez brokera)
    W--xR: dispatcher nie może opublikować
    Note over W: /health/ready = 503, /health/live = 200
    Note over R: ▶️ podman start transfers-rabbitmq
    W->>R: dispatcher wysyła zaległe wiadomości
    R->>W: consumer kategoryzuje
    K->>A: GET /transfers/{id}
    A-->>K: Categorized ✅
```

**Wniosek do postmortemu:** żaden przelew nie zginął, a system sam wrócił do normy po powrocie brokera. To jest dokładnie zdanie, które mówi się klientowi.

---

## ✅ 10. Checklista weryfikacji (do powtórzenia)

- [ ] `podman compose ps` → wszystkie 4 serwisy `healthy`
- [ ] `curl http://localhost:8081/health/ready` → `Healthy` (Api)
- [ ] `curl http://localhost:8082/health/ready` → `Healthy` (Worker, sprawdza też RabbitMQ)
- [ ] `POST` na `:8081/transfers` → po chwili `GET` pokazuje `Categorized`
- [ ] w logach Api i Workera ten sam `MessageId`
- [ ] zatrzymany RabbitMQ: Worker `ready` = 503, Api nadal `Healthy`, `POST` działa, status `Pending`
- [ ] po starcie RabbitMQ status przechodzi na `Categorized`

---

## ➡️ 11. Co dalej

| Krok | Temat | Efekt |
|---|---|---|
| 2 | 🟥 **Retry + DLQ** | wiadomość, która zawsze się wywala, nie ginie, tylko ląduje w kolejce martwych listów po N próbach |
| 3 | 🟨 **Idempotencja** (`processed_messages`) | duplikat nie zmienia wyniku (zastępuje prosty `if`) |
| 4 | 🟦 **Testy kontraktowe i integracyjne** | automatyczny dowód, że to wszystko działa |
| 5 | 🟩 **EXPLAIN przed/po** | indeks potwierdzony liczbami |
| 6 | 🟪 **CI + obraz Dockera** | to samo na GitHub Actions |

---

## 🎤 12. Szybki test z pamięci (powiedz na głos)

1. Dlaczego Api zapisuje przelew i wiadomość w **jednej transakcji**?
2. Kto jest producerem, kto brokerem, a kto konsumentem w tym projekcie?
3. Czym różni się polling od push i gdzie je mamy?
4. Dlaczego `Ack` dopiero po commicie?
5. Dlaczego outbox daje *at-least-once*, a nie *exactly-once*?
6. Czym się różni `live` od `ready` i czemu Api nie sprawdza brokera?
7. Po co zmieniliśmy `Sdk.Worker` na `Sdk.Web`, skoro Worker nie jest API?
8. Dlaczego w compose `Host=postgres`, a nie `localhost`?
