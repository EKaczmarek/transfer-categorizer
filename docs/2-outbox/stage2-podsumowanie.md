# Stage 2 – Outbox + messaging: podsumowanie i "dlaczego tak"

Dokument do spokojnego przeczytania po pracy. Najpierw architektura i uzasadnienie (część 1-4), potem problemy, które wystąpiły w sesji (część 5), pytania do przemyślenia (część 6) i stan prac (część 7).

---

## 1. Problem, który rozwiązujemy

Chcemy, żeby po `POST /transfers` przelew został **zapisany**, a potem **skategoryzowany** (Biedronka → Groceries). Kategoryzacja ma się dziać **osobno i asynchronicznie**, a nie w trakcie obsługi żądania HTTP.

Dlaczego asynchronicznie?

- API odpowiada szybko (201 Created), niezależnie od tego, jak długo trwa kategoryzacja (dziś słownik słów, w Stage 7 model ML).
- Jeśli kategoryzator się zepsuje, przelewy nadal da się przyjmować.
- Każdą część można skalować i wdrażać osobno.
- To dokładnie wzorzec z ogłoszeń o pracę: event-driven, messaging, niezawodność.

---

## 2. Architektura w pigułce

```
 klient
   │  POST /transfers
   ▼
┌─────────────┐   jedna transakcja    ┌──────────────────────────┐
│ Transfers   │ ────────────────────► │ PostgreSQL               │
│ .Api        │  transfers + outbox   │  • transfers             │
└─────────────┘                       │  • outbox_messages       │
                                      └───────────┬──────────────┘
                                                  │ co 1 s: "daj niewysłane"
                                      ┌───────────▼──────────────┐
                                      │ Transfers.Worker         │
                                      │  1) OutboxDispatcher     │
                                      └───────────┬──────────────┘
                                                  │ publish (z potwierdzeniem)
                                      ┌───────────▼──────────────┐
                                      │ RabbitMQ                 │
                                      │ exchange "transfers"     │
                                      │  ├─ kolejka categorizer  │
                                      │  └─ kolejka audit        │
                                      └───────────┬──────────────┘
                                                  │ dostarcza
                                      ┌───────────▼──────────────┐
                                      │ Transfers.Worker         │
                                      │  2) TransferCreated-     │
                                      │     Consumer             │
                                      │  → kategoryzuje          │
                                      │  → zapisuje status       │
                                      │  → dodaje do outboxa     │
                                      │    "TransferCategorized" │
                                      └──────────────────────────┘
```

Zwróć uwagę: **API nigdy nie rozmawia z RabbitMQ.** Rozmawia tylko z bazą. To jest kluczowa decyzja, wyjaśniona w części 4.

---

## 3. Czym jest RabbitMQ

RabbitMQ to **broker wiadomości**: osobny serwer, który przyjmuje wiadomości od jednych programów i dostarcza je innym. Pomyśl o nim jak o poczcie: nadawca nie musi wiedzieć, kto i kiedy odbierze list, a odbiorca nie musi być włączony w momencie nadania. Poczta przechowuje list, aż ktoś go odbierze.

### Pojęcia, które pojawiły się w kodzie

| Pojęcie | Znaczenie | Analogia |
|---|---|---|
| **Producer / Publisher** | program, który wysyła wiadomość | nadawca listu |
| **Consumer** | program, który odbiera wiadomości | odbiorca |
| **Exchange** (`transfers`) | punkt wejścia; decyduje, do której kolejki trafi wiadomość | sortownia na poczcie |
| **Routing key** (`transfer.created`) | "adres" na wiadomości | kod pocztowy |
| **Binding** | reguła: "wiadomości z kluczem X idą do kolejki Y" | tabela sortownicza |
| **Queue** (kolejka) | miejsce, gdzie wiadomości czekają na odbiór | skrytka pocztowa |
| **Ack** | odbiorca potwierdza: "przetworzyłem, możesz usunąć" | pokwitowanie odbioru |
| **Nack** | "nie udało się" | odesłanie listu |
| **Durable + Persistent** | kolejka i wiadomość przeżywają restart brokera (zapis na dysk) | list nie ginie, gdy poczta ma awarię prądu |
| **Publisher confirm** | broker potwierdza nadawcy: "przyjąłem i zapisałem" | pokwitowanie nadania |

### Dlaczego typ `topic`?

Exchange typu `topic` kieruje wiadomości po wzorcu routing key. Dzięki temu `transfer.created` trafia do kolejki kategoryzatora, a `transfer.categorized` do kolejki audit. Nowych odbiorców można dodawać (np. powiadomienia), **nie zmieniając nadawcy**. To luźne powiązanie (loose coupling).

### Dlaczego nie po prostu wywołać kategoryzatora w kodzie?

Bo wtedy API musiałoby znać kategoryzator, czekać na niego i padać razem z nim. Broker rozdziela te światy. Poza tym na tym samym interfejsie `IMessagePublisher` w Stage 4 podmienisz RabbitMQ na Azure Service Bus bez zmian w logice biznesowej.

---

## 4. Dlaczego Worker i dlaczego tabela `outbox_messages`

### 4.1. Po co Worker (`Transfers.Worker`)

Worker to **osobna aplikacja bez interfejsu HTTP**, która działa w tle (`BackgroundService`). Robi dwie rzeczy:

1. **OutboxDispatcher**: co sekundę zagląda do `outbox_messages`, wysyła niewysłane wiadomości do RabbitMQ.
2. **TransferCreatedConsumer**: odbiera `TransferCreated`, kategoryzuje, zapisuje wynik.

Dlaczego nie w API?

- **Inny cykl życia.** API żyje "od żądania do żądania". Praca w tle ma trwać ciągle.
- **Niezależne skalowanie.** Przy dużym ruchu możesz mieć 2 instancje API i 10 workerów.
- **Izolacja awarii.** Jeśli RabbitMQ padnie, API dalej przyjmuje przelewy (zapisuje do bazy i outboxa). Worker nadrobi później. To bezpośrednia korzyść z tego, że API nie zna brokera.
- **Czytelność.** Kod "obsługa HTTP" i kod "przetwarzanie zdarzeń" nie mieszają się.

### 4.2. Problem "podwójnego zapisu" (dual write)

To jest sedno całego wzorca. Wyobraź sobie naiwną wersję endpointu:

```csharp
db.Transfers.Add(transfer);
await db.SaveChangesAsync();        // (1) zapis do bazy
await broker.PublishAsync(event);   // (2) wysłanie do brokera
```

Są **dwa różne systemy** (baza i broker) i **nie da się** objąć ich jedną transakcją. Co może pójść nie tak:

| Scenariusz | Skutek |
|---|---|
| Aplikacja pada **między (1) a (2)** | przelew jest w bazie, ale nikt się o nim nie dowie. **Zdarzenie zgubione**, przelew na zawsze `Pending` |
| Odwrócona kolejność: najpierw (2), potem (1), a (1) się nie uda | zdarzenie poszło, ale przelewu nie ma w bazie. **Zdarzenie o czymś, co nie istnieje** |
| Broker chwilowo niedostępny | albo błąd dla użytkownika, mimo że przelew zapisano, albo zgubione zdarzenie |

### 4.3. Rozwiązanie: Transactional Outbox

Zamiast wysyłać do brokera w trakcie żądania, **zapisujemy zamiar wysłania do bazy, w tej samej transakcji co przelew**:

```csharp
db.Transfers.Add(transfer);
outbox.Add("transfer.created", event, messageId);   // tylko dodaje wiersz do tego samego DbContext
await db.SaveChangesAsync();                        // JEDNA transakcja: oba wiersze albo żaden
```

Teraz baza gwarantuje atomowość: **albo są oba wiersze (przelew + wiadomość do wysłania), albo żaden.** Nie ma stanu "przelew bez zdarzenia".

Wysyłką do brokera zajmuje się potem dispatcher, **bez pośpiechu i z ponawianiem**. Jeśli RabbitMQ jest wyłączony, wiersze po prostu czekają w tabeli z `ProcessedAt = NULL`. Gdy broker wróci, zostaną wysłane.

Analogia: szuflada "DO WYSŁANIA" na biurku. Kartkę wkładasz do szuflady **razem** z odłożeniem przelewu do teczki (jeden ruch). Goniec zanosi je na pocztę kiedy może. Kartka nie ginie, bo cały czas leży w szufladzie, dopóki goniec nie odnotuje wysyłki.

### 4.4. Co daje outbox, a czego nie

**Daje:** gwarancję, że każde zdarzenie, którego przelew dotyczy, **zostanie wysłane co najmniej raz** (*at-least-once delivery*).

**Nie daje:** gwarancji, że **dokładnie raz**. Przykład: dispatcher wysłał wiadomość, broker ją przyjął, ale proces padł **zanim** zapisał `ProcessedAt`. Po restarcie wyśle ją drugi raz. Odbiorca dostanie duplikat.

Dlatego:
- w consumerze jest prosta osłona `if (transfer.Status == Categorized) return;`,
- w Stage 3 dojdzie tabela przetworzonych `MessageId` (idempotencja): "tę wiadomość już widziałem, pomijam".

To ważne zdanie na rozmowę rekrutacyjną: *"Outbox zamienia problem zgubionych wiadomości w problem duplikatów, a duplikaty rozwiązuje się idempotentnym konsumentem."*

### 4.5. Szczegóły techniczne dispatchera, które mają uzasadnienie

| Element | Po co |
|---|---|
| `FOR UPDATE SKIP LOCKED` | kilka instancji workera może działać naraz; każda bierze **inne** wiersze, bo zablokowane są pomijane (brak podwójnej wysyłki i brak czekania na blokadę) |
| `LIMIT 50` | wysyłka w paczkach, bez ładowania całej tabeli |
| `ORDER BY "OccurredAt"` | zachowanie kolejności zdarzeń (w przybliżeniu) |
| Indeks częściowy `WHERE "ProcessedAt" IS NULL` | dispatcher pyta tylko o niewysłane; indeks zawiera wyłącznie je, więc jest mały i szybki nawet przy milionach wysłanych wierszy |
| `PeriodicTimer` + `try/catch` w pętli | chwilowy błąd brokera nie zabija serwisu, następny tick ponawia |
| Publisher confirms | bez nich nie wiesz, czy broker faktycznie przyjął wiadomość, a wtedy oznaczenie `ProcessedAt` byłoby kłamstwem i outbox traciłby sens |
| Ręczny ack w consumerze | potwierdzamy dopiero **po** zapisie do bazy; gdy proces padnie wcześniej, broker dostarczy wiadomość ponownie |

### 4.6. Kiedy i jak działa `OutboxDispatcher` (`ExecuteAsync` vs "co 1 sekundę")

To miejsce łatwo pomylić, bo w kodzie są **dwie różne rzeczy**, które łatwo wrzucić do jednego worka: *uruchomienie* `ExecuteAsync` i *powtarzanie pracy co sekundę*.

#### Najważniejsze zdanie

> **`ExecuteAsync` jest uruchamiane tylko RAZ, przy starcie Workera. Co sekundę powtarza się nie `ExecuteAsync`, tylko pętla `while` WEWNĄTRZ niego.**

Metoda `ExecuteAsync` nie kończy się, dopóki Worker nie zostanie zamknięty. Można o niej myśleć jak o pracowniku, który rano przychodzi do biura (jedno wejście) i potem cały dzień co sekundę zagląda do szuflady (wiele sprawdzeń), aż wieczorem go zwolnią do domu (Ctrl+C).

#### Kto uruchamia `ExecuteAsync`

W `Program.cs` Workera są dwie linie, które to powodują:

```csharp
builder.Services.AddHostedService<OutboxDispatcher>();   // (1) "zarejestruj mnie jako usługę w tle"
...
await builder.Build().RunAsync();                        // (2) "uruchom hosta"
```

Co się dzieje po `dotnet run --project src/Transfers.Worker`:

1. `RunAsync()` startuje **hosta** (obiekt z `Host.CreateApplicationBuilder`).
2. Host bierze wszystkie zarejestrowane `IHostedService` (u nas `OutboxDispatcher`, później też `TransferCreatedConsumer`) i dla każdego woła `StartAsync`.
3. `BackgroundService.StartAsync` (kod z biblioteki .NET, nie nasz) woła **nasze `ExecuteAsync` jeden raz** i nie czeka, aż się skończy, tylko idzie dalej.
4. Od tej chwili `ExecuteAsync` "żyje własnym życiem" w tle, a Worker działa.
5. Gdy naciskasz **Ctrl+C**, host ustawia `CancellationToken` (`ct`) w stan "anulowano". To właśnie `ct` przerywa pętlę (patrz niżej) i `ExecuteAsync` się kończy.

Nikt nie woła `ExecuteAsync` ponownie co sekundę. Gdyby tak było, mielibyśmy tysiące nakładających się pętli.

#### Co jest uruchamiane co 1 sekundę

Dopiero w środku `ExecuteAsync` jest pętla:

```csharp
protected override async Task ExecuteAsync(CancellationToken ct)
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));   // zegar, który "tyka" co 1 s
    while (await timer.WaitForNextTickAsync(ct))                    // czekaj na następne tyknięcie
    {
        await DispatchBatchAsync(ct);                               // PRACA: jedno sprawdzenie outboxa
    }
}
```

- `PeriodicTimer` to zegar: tyka co 1 sekundę.
- `await timer.WaitForNextTickAsync(ct)` **usypia** pętlę aż do następnego tyknięcia. W tym czasie wątek nie jest zablokowany ani nie obciąża procesora, bo to `await`, a nie `Thread.Sleep`.
- Po tyknięciu wykonuje się ciało pętli, czyli `DispatchBatchAsync`: **jedno** sprawdzenie outboxa.
- Potem pętla wraca na początek i znów czeka na tyknięcie.
- Gdy `ct` zostanie anulowany (Ctrl+C), `WaitForNextTickAsync` kończy czekanie (rzuca `OperationCanceledException` albo zwraca `false`), pętla się kończy, a razem z nią `ExecuteAsync`.

Gdyby jedno sprawdzenie trwało dłużej niż sekundę (np. wolny broker), `PeriodicTimer` **nie nakłada** zaległych tyknięć jedno na drugie: pętla wykona kolejną iterację dopiero po zakończeniu poprzedniej. Nie ma więc ryzyka, że dwie iteracje dispatchera w jednej instancji pracują równolegle.

#### Co robi jedno sprawdzenie (`DispatchBatchAsync`)

```
tick ─► nowy scope DI ─► otwórz transakcję ─► SELECT ... WHERE "ProcessedAt" IS NULL
                                                        │
                      ┌─────────────────────────────────┴──────────────┐
                      │ brak wierszy                                    │ są wiersze (max 50)
                      ▼                                                 ▼
              return (nic do roboty)                  dla każdego wiersza:
                                                        1. publisher.PublishAsync(...)  → do RabbitMQ
                                                        2. m.ProcessedAt = teraz
                                                      SaveChangesAsync + Commit
```

Krok po kroku:

1. **Nowy scope DI.** `BackgroundService` jest singletonem, a `TransfersDbContext` jest *scoped*. Dlatego **w każdym tyknięciu** tworzymy świeży scope (`scopeFactory.CreateScope()`), bierzemy z niego `DbContext`, a po iteracji wszystko jest zwalniane. Każda iteracja ma więc czysty `DbContext`.
2. **Transakcja.** Potrzebna, bo `FOR UPDATE SKIP LOCKED` blokuje wybrane wiersze, dopóki transakcja trwa.
3. **Zapytanie o niewysłane wiersze.** To jest właśnie "czytanie co 1 s z `outbox_messages` tam, gdzie `ProcessedAt` jest `NULL`":
   ```sql
   SELECT * FROM outbox_messages
   WHERE "ProcessedAt" IS NULL      -- tylko te, które jeszcze NIE zostały wysłane
   ORDER BY "OccurredAt"            -- od najstarszych
   LIMIT 50
   FOR UPDATE SKIP LOCKED;
   ```
   Kolumna `ProcessedAt` działa jak **flaga "wysłano"**: `NULL` = czeka w szufladzie, data = już wysłane.
4. **Brak wierszy** (najczęstszy przypadek, gdy nikt nic nie wysyła): metoda od razu kończy się, transakcja jest wycofywana bez żadnych zmian, a następne sprawdzenie nastąpi za sekundę. Takie "puste" zapytanie jest tanie, bo **indeks częściowy** `ix_outbox_pending` zawiera wyłącznie niewysłane wiersze, więc jest praktycznie pusty.
5. **Są wiersze:** dla każdego `PublishAsync` do RabbitMQ (z potwierdzeniem od brokera), a potem w pamięci `ProcessedAt = DateTimeOffset.UtcNow`.
6. **`SaveChangesAsync` + `Commit`:** dopiero teraz w bazie pojawiają się daty w `ProcessedAt`. Na następnym tyknięciu te wiersze nie spełniają już warunku `IS NULL`, więc **nie zostaną wysłane ponownie**. Na tym polega cały mechanizm "nie wysyłaj dwa razy".

#### Przykładowa oś czasu

| Czas | Co się dzieje |
|---|---|
| 12:00:00.0 | Uruchamiasz Workera. Host woła `ExecuteAsync` **(jedyny raz)**. Powstaje timer. |
| 12:00:01 | Tyk 1: zapytanie → 0 wierszy → nic do roboty. |
| 12:00:02 | Tyk 2: zapytanie → 0 wierszy. |
| 12:00:02.4 | **Klient robi `POST /transfers`.** API zapisuje przelew i wiersz outboxa (`ProcessedAt = NULL`). **Worker o tym nie wie**, bo nikt go nie powiadamia. |
| 12:00:03 | Tyk 3: zapytanie → **1 wiersz**. Publikacja do RabbitMQ, `ProcessedAt = 12:00:03`, commit. |
| 12:00:04 | Tyk 4: zapytanie → 0 wierszy (tamten ma już datę). |
| ... | ... |
| 12:30:00 | Ctrl+C → `ct` anulowany → pętla się kończy → `ExecuteAsync` się kończy → Worker się zamyka. |

Wniosek: **opóźnienie między `POST` a wysyłką do brokera to maksymalnie ok. 1 sekunda**, bo tyle czeka dispatcher między sprawdzeniami.

#### To jest "polling", a nie "nasłuchiwanie"

Dispatcher **nie jest powiadamiany** przez API. Co sekundę **sam pyta** bazę: "czy masz coś dla mnie?". Takie podejście nazywa się *polling* (odpytywanie).

| | Polling (u nas) | Powiadamianie (np. PostgreSQL `LISTEN/NOTIFY`) |
|---|---|---|
| Prostota | bardzo prosta, wystarczy pętla | bardziej skomplikowane |
| Opóźnienie | do 1 s | prawie zero |
| Koszt | tanie zapytanie co sekundę | brak pustych zapytań |
| Odporność | działa też po restarcie (wiersze czekają w tabeli) | trzeba i tak mieć polling "na wszelki wypadek" |

Na etapie MVP polling jest dobrym wyborem: prosty i niezawodny. Częstotliwość (1 s) to tylko parametr w `new PeriodicTimer(...)`, który możesz zmienić.

#### Dlaczego `try/catch` jest wewnątrz pętli

```csharp
while (await timer.WaitForNextTickAsync(ct))
{
    try { await DispatchBatchAsync(ct); }
    catch (Exception ex) { logger.LogError(ex, "Outbox dispatch failed, retrying on next tick"); }
}
```

Gdyby wyjątek (np. RabbitMQ chwilowo niedostępny) wyleciał poza pętlę, **`ExecuteAsync` by się zakończył** i dispatcher przestałby działać na zawsze (w zależności od ustawień hosta mógłby też wyłączyć cały Worker). Z `try/catch` w środku iteracji błąd jest tylko logowany, a transakcja wycofana (wiersze nadal mają `ProcessedAt = NULL`). **Następny tick spróbuje jeszcze raz.** Tak właśnie niedostępny broker nie powoduje utraty wiadomości.

#### Gdzie dokładnie może powstać duplikat (powiązanie z 4.4)

Kolejność w jednej iteracji: **(a) publikacja do brokera**, **(b) `ProcessedAt` + commit w bazie**. Jeśli Worker padnie dokładnie **pomiędzy (a) i (b)**, broker wiadomość ma, ale baza nie wie, że została wysłana. Po restarcie wiersz nadal ma `ProcessedAt = NULL`, więc wyśle się **drugi raz**. To jest ten duplikat (*at-least-once*), który w Stage 3 obsłuży idempotencja.

#### Jak to zobaczyć na własne oczy

1. Uruchom Workera. Nic się nie wypisuje, bo nie ma nic do wysłania (to normalne).
2. W `psql` wstrzymaj się z `POST`, wykonaj `SELECT "Id","Type","ProcessedAt" FROM outbox_messages;` i zapamiętaj stan.
3. Zrób `POST /transfers` i **od razu** powtarzaj zapytanie z punktu 2. Zobaczysz wiersz z `ProcessedAt = NULL`, a po sekundzie-dwóch z datą.
4. Opcjonalnie dodaj w `DispatchBatchAsync` po pobraniu paczki log, np. `logger.LogInformation("Dispatching {Count} outbox messages", batch.Count);` (tylko gdy `batch.Count > 0`, żeby nie spamować co sekundę). Zobaczysz w konsoli Workera moment, w którym wiadomość została odebrana z outboxa.
5. Żeby zobaczyć **zaleganie wiadomości**: zatrzymaj Workera (Ctrl+C), zrób 3 razy `POST`, a w `psql` zobaczysz 3 wiersze z `ProcessedAt = NULL`. Uruchom Workera i po sekundzie wszystkie dostaną datę. To pokazuje sedno outboxa: nic nie ginie, gdy ktoś jest chwilowo wyłączony.

#### Mini-ściągawka

| Pytanie | Odpowiedź |
|---|---|
| Ile razy wywoływane jest `ExecuteAsync`? | **Raz**, przy starcie Workera |
| Co się powtarza co 1 s? | Ciało pętli `while`, czyli `DispatchBatchAsync` |
| Kto steruje częstotliwością? | `PeriodicTimer(TimeSpan.FromSeconds(1))` |
| Skąd dispatcher wie, że jest coś do wysłania? | **Nie wie**, tylko co sekundę pyta bazę o wiersze z `ProcessedAt IS NULL` |
| Co oznacza `ProcessedAt = NULL`? | Wiadomość czeka na wysłanie |
| Co sprawia, że wiadomość nie jest wysłana drugi raz? | Ustawienie `ProcessedAt` i commit po udanej publikacji |
| Co zatrzymuje pętlę? | Anulowanie `CancellationToken` (Ctrl+C / zamknięcie hosta) |
| Dlaczego nowy scope w każdym tyknięciu? | Bo `DbContext` jest scoped, a `BackgroundService` singletonem |

---

### 4.7. Dlaczego odpowiedź (`TransferCategorized`) też idzie przez outbox

Consumer w jednej transakcji: zmienia status przelewu **i** dodaje wiersz outboxa `transfer.categorized`. Ten sam problem dual write wystąpiłby, gdyby consumer zapisywał status, a potem publikował wprost. Dzięki temu masz **jeden spójny wzorzec** w całym systemie i nie dublujesz kodu wysyłki.

### 4.8. Kto właściwie "czyta" z RabbitMQ i gdzie jest jaka konfiguracja

#### 4.8.1. RabbitMQ niczego nie czyta

To najczęstsze nieporozumienie. **RabbitMQ jest bierny w sensie logiki biznesowej:** przyjmuje wiadomości, trzyma je w kolejkach i rozdaje. Sam nie "czyta", nie kategoryzuje ani nie wie, co wiadomość znaczy. Pomyśl o nim jak o skrytce pocztowej: skrytka nie czyta listów, tylko je przechowuje, aż ktoś po nie przyjdzie.

Dwie strony tej samej skrytki:

| Strona | Kto | Co robi |
|---|---|---|
| **Wrzucanie** | `OutboxDispatcher` przez `RabbitMqPublisher` | `BasicPublishAsync(...)`: wrzuca wiadomość do exchange'a `transfers`, a ten kieruje ją do kolejki |
| **Odbieranie** | `TransferCreatedConsumer` (krok 8, jeszcze niezrobiony) | `BasicConsumeAsync(...)`: mówi brokerowi "chcę dostawać wiadomości z kolejki `transfers.categorizer`" |

#### 4.8.2. Dwa różne mechanizmy: dispatcher PYTA, consumer jest ZASILANY

Mamy w systemie dwa różne sposoby, w jaki ktoś dowiaduje się o nowych danych. Łatwo je pomylić:

| | `OutboxDispatcher` ← baza | `TransferCreatedConsumer` ← RabbitMQ |
|---|---|---|
| Model | **pull / polling**: sam pyta co 1 s | **push**: broker sam dostarcza |
| Kto inicjuje dostawę | dispatcher (zapytanie SQL) | broker (wysyła do subskrybenta) |
| Czy trzeba pętli z timerem | tak, `PeriodicTimer` | **nie**, wystarczy jednorazowa subskrypcja |
| Kiedy działa | co tyknięcie zegara | od razu, gdy w kolejce pojawi się wiadomość |

Jak działa subskrypcja (push) w consumerze:

1. Przy starcie Workera `ExecuteAsync` consumera otwiera kanał do RabbitMQ i woła **jednorazowo** `BasicConsumeAsync(kolejka, autoAck: false, consumer)`.
2. To jest rejestracja: "od teraz wysyłaj mi wiadomości z tej kolejki". Połączenie TCP **zostaje otwarte**.
3. Gdy w kolejce jest wiadomość, **broker wypycha ją przez to otwarte połączenie**, a biblioteka `RabbitMQ.Client` wywołuje nasz handler `consumer.ReceivedAsync`.
4. Handler przetwarza wiadomość i woła `BasicAckAsync`, co znaczy "załatwione, usuń".
5. Do czasu odebrania `Ack` broker traktuje wiadomość jako "w trakcie przetwarzania" i nie wysyła jej nikomu innemu.

Czyli odpowiedź na Twoje pytanie: **tak, wiadomości są czytane z kolejki, ale robi to nasz consumer (w Workerze), a nie sam RabbitMQ.** Broker tylko przechowuje i dostarcza.

#### 4.8.3. Cykl życia jednej wiadomości w kolejce (to widzisz w UI na `localhost:15672`)

| Stan w UI (zakładka Queues) | Znaczenie |
|---|---|
| **Ready** | wiadomość leży w kolejce, nikt jej jeszcze nie odebrał |
| **Unacked** | wiadomość wysłana do consumera, ten jeszcze nie potwierdził (przetwarza) |
| (znika) | consumer zrobił `Ack`: wiadomość usunięta z kolejki |
| wraca do **Ready** | consumer rozłączył się bez `Ack` albo zrobił `Nack` z `requeue: true` |

`BasicQosAsync(prefetchCount: 10)` ogranicza, ile wiadomości naraz może być w stanie **Unacked** u jednego consumera. Bez tego broker wysłałby mu całą kolejkę naraz.

**Co dzieje się teraz, zanim napiszesz consumera (krok 8):** nikt nie jest zasubskrybowany do `transfers.categorizer`, więc wiadomości `transfer.created` po prostu **leżą w stanie Ready** i się kumulują. To normalne i właśnie dlatego w kroku 6 "Sprawdź" pisało "jedna wiadomość czeka w kolejce". Po uruchomieniu consumera od razu je odbierze.

Podobnie kolejka `transfers.audit` (na `transfer.categorized`) **nie ma żadnego consumera celowo**: służy tylko do podejrzenia wiadomości w UI.

#### 4.8.4. Droga jednej wiadomości: od `POST` do kategorii

```
 (1) klient ── POST /transfers ──────────────────────────► Transfers.Api
 (2) Api: jedna transakcja ─► PostgreSQL: transfers (Pending) + outbox_messages (Type=transfer.created, ProcessedAt=NULL)
 (3) Worker/OutboxDispatcher ── co 1 s SELECT ... WHERE ProcessedAt IS NULL ──► PostgreSQL   [PULL]
 (4) Worker/OutboxDispatcher ── BasicPublishAsync(exchange "transfers", routingKey "transfer.created") ──► RabbitMQ
 (5) RabbitMQ: exchange "transfers" + binding "transfer.created" ──► kolejka "transfers.categorizer"   [leży jako Ready]
 (6) RabbitMQ ── PUSH przez otwarte połączenie ──► Worker/TransferCreatedConsumer                       [Unacked]
 (7) Consumer: kategoryzuje ─► jedna transakcja: transfers.Status=Categorized + outbox_messages(Type=transfer.categorized)
 (8) Consumer ── BasicAckAsync ──► RabbitMQ usuwa wiadomość z kolejki "transfers.categorizer"
 (9) Dispatcher (tak jak w 3-4) wysyła transfer.categorized ──► exchange ──► kolejka "transfers.audit" (do podglądu)
(10) klient ── GET /transfers/{id} ──► Api czyta z PostgreSQL ──► Categorized, Groceries
```

Zwróć uwagę: **RabbitMQ jest tylko w krokach 4-6, 8 i 9.** API (1, 2, 10) nigdy z nim nie rozmawia.

Klucz do całego routingu to jeden łańcuch tekstów, który musi się zgadzać:

```
outbox_messages.Type = "transfer.created"          (zapisane w POST, stała OutboxMessageTypes.TransferCreated)
        │  dispatcher: PublishAsync(routingKey = m.Type, ...)
        ▼
exchange "transfers"  ── binding "transfer.created" ──►  kolejka "transfers.categorizer"
                                                                   │  BasicConsumeAsync("transfers.categorizer")
                                                                   ▼
                                                      TransferCreatedConsumer
```

Dlatego `OutboxMessageTypes` to wspólne stałe: ten sam tekst jest używany w `POST` (zapis do outboxa) i w `RabbitMqTopology` (binding). Literówka w jednym z miejsc = wiadomość trafia donikąd (broker ją cicho odrzuca, gdy żadna kolejka nie ma pasującego bindingu).

#### 4.8.5. Mapa konfiguracji: co jest gdzie

Masz rację, że ważny jest `Program.cs`, ale konfiguracja jest rozproszona w kilku miejscach o różnych rolach. Poniższa tabela mówi, **gdzie szukać czego**.

**A. Infrastruktura (kontenery)**

| Plik | Co konfiguruje |
|---|---|
| `docker-compose.yml` | kontenery PostgreSQL i RabbitMQ: obrazy, **mapowanie portów** (`5432`, `5672` AMQP, `15672` UI), `POSTGRES_USER/PASSWORD/DB`, domyślny `guest/guest` RabbitMQ |

**B. Ustawienia aplikacji (wartości: adresy, hasła)**

| Gdzie | Co | Kto to czyta |
|---|---|---|
| `Transfers.Api`: `appsettings*.json` lub User Secrets | `ConnectionStrings:Default` | Api |
| `Transfers.Worker`: `appsettings*.json` lub User Secrets | `ConnectionStrings:Default` **oraz** sekcja `RabbitMq` (`Host`, `Port`, `User`, `Password`) | Worker |
| zmienna `DOTNET_ENVIRONMENT=Development` | decyduje, czy wczytają się `appsettings.Development.json` i User Secrets | host każdej aplikacji |

Api i Worker mają **osobne** ustawienia. Api nie potrzebuje sekcji `RabbitMq`, bo nie rozmawia z brokerem.

**C. Składanie aplikacji (rejestracja usług): `Program.cs`**

`Transfers.Api/Program.cs`:

```csharp
builder.Services.AddInfrastructure(connectionString);   // DbContext + IOutbox
// brak AddMessaging, bo Api nie zna brokera
// + endpointy: MapGroup("/transfers"), POST i GET
```

`Transfers.Worker/Program.cs` (docelowo, po kroku 8):

```csharp
var builder = Host.CreateApplicationBuilder(args);
var cs = builder.Configuration.GetConnectionString("Default")!;

builder.Services.AddInfrastructure(cs);                                 // DbContext + IOutbox
builder.Services.AddMessaging(builder.Configuration);                   // połączenie RabbitMQ + publisher
builder.Services.AddSingleton<ITransferCategorizer, RuleBasedCategorizer>();
builder.Services.AddHostedService<OutboxDispatcher>();                  // pętla: baza → RabbitMQ (pull)
builder.Services.AddHostedService<TransferCreatedConsumer>();           // subskrypcja: RabbitMQ → baza (push)

await builder.Build().RunAsync();
```

`Program.cs` mówi tylko **"jakie klocki i z jakich implementacji"**. Szczegóły każdego klocka są dalej.

**D. Szczegóły rejestracji: `Transfers.Infrastructure/DependencyInjection.cs`**

| Metoda | Co robi |
|---|---|
| `AddInfrastructure(cs)` | `AddDbContext<TransfersDbContext>(UseNpgsql(cs))`, `IOutbox → EfOutbox` (scoped) |
| `AddMessaging(config)` | `Configure<RabbitMqOptions>(config.GetSection("RabbitMq"))` (**tu sekcja JSON zamienia się w obiekt opcji**), `RabbitMqConnection` (singleton), `IMessagePublisher → RabbitMqPublisher` (singleton) |

**E. Konfiguracja RabbitMQ w kodzie (nie w plikach JSON)**

| Plik | Co ustawia |
|---|---|
| `Messaging/RabbitMqOptions.cs` | klasa, do której trafiają wartości z sekcji `RabbitMq` (domyślnie `localhost`, `5672`, `guest/guest`) |
| `Messaging/RabbitMqConnection.cs` | tworzy **jedno** połączenie (`ConnectionFactory` z hostem, portem i hasłem z opcji); współdzielone przez publishera i consumera, a każdy ma własny **kanał** |
| `Messaging/RabbitMqTopology.cs` | **topologia**: exchange `transfers` (typ `topic`, durable), kolejki `transfers.categorizer` i `transfers.audit` (durable), **bindingi** (`transfer.created` → categorizer, `transfer.categorized` → audit) |
| `Messaging/RabbitMqPublisher.cs` | zachowanie przy wysyłce: **publisher confirms**, `Persistent = true`, `MessageId`, `ContentType` |
| `TransferCreatedConsumer.cs` (Worker) | zachowanie przy odbiorze: nazwa kolejki, `BasicQosAsync(prefetch 10)`, `autoAck: false` (ręczny ack) |
| `Application/OutboxMessageTypes.cs` | **routing keys** jako stałe (`transfer.created`, `transfer.categorized`) |

Topologia jest deklarowana **idempotentnie, z kodu** (`DeclareAsync`), a nie ustawiana ręcznie w UI RabbitMQ. Robi to każdy, kto pierwszy się połączy: publisher przy pierwszej wysyłce i consumer przy starcie. Wielokrotne wywołanie niczego nie psuje, a obie strony mają pewność, że exchange, kolejki i bindingi istnieją. Dzięki temu wiadomość nie "spadnie w próżnię" z powodu braku kolejki.

**F. Konfiguracja bazy w kodzie**

| Plik | Co ustawia |
|---|---|
| `Persistence/TransfersDbContext.cs` | `DbSet<Transfer>`, `DbSet<OutboxMessage>`, `ApplyConfigurationsFromAssembly` |
| `Persistence/Outbox/OutboxMessageConfiguration.cs` | tabela `outbox_messages`, `jsonb` dla `Payload`, `varchar(100)` dla `Type`, **indeks częściowy** `ix_outbox_pending` |
| `Persistence/Outbox/EfOutbox.cs` | implementacja `IOutbox`: serializacja zdarzenia do JSON i dodanie wiersza do `DbContext` |
| `Migrations/` | wygenerowany schemat, zastosowany przez `dotnet ef database update` |

**G. Kontrakty i interfejsy (bez konfiguracji, ale wiążą całość)**

| Projekt | Zawartość |
|---|---|
| `Transfers.Contracts` | `TransferCreated`, `TransferCategorized` (kształt wiadomości, wspólny dla nadawcy i odbiorcy) |
| `Transfers.Application` | `IOutbox`, `IMessagePublisher`, `ITransferCategorizer`, `OutboxMessageTypes` |

#### 4.8.6. Kto z kim się łączy (mapa połączeń sieciowych)

```
                       ┌──────────────────────── PostgreSQL :5432 ────────────────────────┐
                       │                                                                    │
   Transfers.Api ──────┤ (Npgsql, ConnectionStrings:Default w Api)                          │
                       │                                                                    │
   Transfers.Worker ───┤ (Npgsql, ConnectionStrings:Default w Workerze)                     │
     ├ OutboxDispatcher ┘                                                                   │
     └ TransferCreatedConsumer ─ zapis statusu i outboxa ──────────────────────────────────┘

   Transfers.Worker ─── jedno połączenie AMQP :5672 (sekcja "RabbitMq" w Workerze) ──► RabbitMQ
     ├ kanał 1: OutboxDispatcher/RabbitMqPublisher     → PUBLIKUJE  (kierunek: Worker → broker)
     └ kanał 2: TransferCreatedConsumer                 ← ODBIERA    (kierunek: broker → Worker)

   Transfers.Api ──✗── RabbitMQ   (brak połączenia, tak ma być)
```

Zauważ, że **Worker ma dwa kierunki rozmowy z brokerem w jednym połączeniu**: publikuje (dispatcher) i odbiera (consumer). To dwa osobne kanały w tym samym połączeniu TCP.

#### 4.8.7. Szybkie pytania kontrolne

| Pytanie | Odpowiedź |
|---|---|
| Kto czyta z kolejki `transfers.categorizer`? | `TransferCreatedConsumer` w Workerze (po zrobieniu kroku 8), nie sam RabbitMQ |
| Czy consumer pyta brokera co sekundę? | **Nie.** Subskrybuje raz, a broker wypycha wiadomości (push) |
| Czy dispatcher dostaje powiadomienie z bazy? | **Nie.** Sam pyta co sekundę (pull) |
| Co się dzieje z wiadomościami, gdy nie ma consumera? | Leżą w kolejce (**Ready**) i czekają |
| Gdzie zmienię adres/hasło RabbitMQ? | sekcja `RabbitMq` w ustawieniach **Workera**; porty/hasło kontenera w `docker-compose.yml` |
| Gdzie zmienię nazwy kolejek i bindingi? | `RabbitMqTopology.cs` (i ewentualnie `OutboxMessageTypes`) |
| Gdzie zdecyduję, które klasy są używane? | `Program.cs` (Api i Worker) oraz `DependencyInjection.cs` |
| Dlaczego Api nie ma sekcji `RabbitMq`? | Bo nie woła `AddMessaging`; zapisuje tylko do bazy (outbox) |

---

## 5. Problemy napotkane w sesji (i czego uczą)

### 5.1. `AppDbContext could not be found` (CS0246)

- **Przyczyna:** w przykładach użyłem nazwy `AppDbContext`, którą sam wymyśliłem. W Twoim projekcie klasa nazywa się `TransfersDbContext`. To był **mój błąd** w przykładach, nie Twój.
- **Rozwiązanie:** zamienić wszędzie na `TransfersDbContext`.
- **Lekcja:** kopiując przykłady, zawsze dopasuj nazwy do własnego kodu. Błąd kompilacji "type not found" prawie zawsze znaczy: zła nazwa albo brak `using`/referencji projektu.

### 5.2. Gdzie powinien leżeć `OutboxMessage`?

- **Pierwotnie napisałem** "Domain + Infrastructure", co było nieprecyzyjne.
- **Poprawnie:** `OutboxMessage` leży w **`Transfers.Infrastructure`**. Outbox to mechanizm techniczny (niezawodna wysyłka), a nie pojęcie biznesowe, więc nie powinien trafiać do `Domain` (które ma pozostać bez zależności).
- **Jak use case go używa:** przez interfejs `IOutbox` zdefiniowany w `Application`, a zaimplementowany (`EfOutbox`) w `Infrastructure`. To jest **odwrócenie zależności** (Dependency Inversion): wyższa warstwa definiuje, czego potrzebuje, niższa to dostarcza.
- **Lekcja:** reguła zależności w "czystej architekturze" to `Domain ← Application ← Infrastructure/Api`. Strzałki zależności wskazują do środka.

### 5.3. `jsonb` i `timestamptz` "nie istnieją" w C#

- **Przyczyna:** to typy kolumn **PostgreSQL**, a nie typy C#. W encji używasz `string` i `DateTimeOffset`, a EF Core/Npgsql tłumaczy je na kolumny.
- **Konfiguracja:** `HasColumnType("jsonb")` dla `Payload` (domyślnie byłby `text`). `DateTimeOffset` Npgsql sam mapuje na `timestamptz`.
- **Lekcja:** model w C# i schemat w bazie to dwa osobne światy, a EF Core jest tłumaczem między nimi. Zawsze patrz na **wygenerowaną migrację** i `\d tabela` w `psql`, żeby zobaczyć, co faktycznie powstało.

### 5.4. `varchar(100)` zamiast enum dla `Type`

- **Pytanie:** dlaczego nie enum?
- **Odpowiedź:** `Type` służy jako klucz routingu, który wędruje do brokera jako tekst i będzie się rozrastał. Opcje: (a) `varchar` + stałe w kodzie (`OutboxMessageTypes`), (b) C# enum zapisany jako tekst (`HasConversion<string>()`), (c) natywny enum PostgreSQL (odradzany: dodanie wartości to kłopotliwe `ALTER TYPE`).
- **Lekcja:** to kompromis, a nie jedyna poprawna odpowiedź. Unikaj zapisu enuma jako liczby w bazie (nieczytelne `0`/`1` w `SELECT`).

### 5.5. Rejestracja w DI przy dwóch tabelach

- **Pytanie:** "Jak z `AddInfrastructure`, skoro mamy dwie tabele?"
- **Odpowiedź:** **jeden `DbContext` = jedna rejestracja**, niezależnie od liczby `DbSet`. Doszły tylko nowe usługi (`IOutbox`, publisher, opcje).
- **Rozdzielenie na `AddInfrastructure` (baza + outbox) i `AddMessaging` (broker):** API nie potrzebuje brokera, więc działa nawet przy wyłączonym RabbitMQ.
- **Czasy życia (lifetime):** `DbContext` i `IOutbox` są *scoped* (jeden na żądanie), połączenie i publisher RabbitMQ są *singleton* (drogie w tworzeniu). Scoped może zależeć od singletona, **nie odwrotnie**.
- **Lekcja:** `BackgroundService` jest singletonem, więc nie wstrzykniesz do niego `DbContext` wprost. Używasz `IServiceScopeFactory` i tworzysz scope w każdej iteracji.

### 5.6. `dotnet ef migrations add AddOutbox` – jak to ma działać

- Potrzebne: narzędzie `dotnet-ef`, paczka `Microsoft.EntityFrameworkCore.Design` w **projekcie startowym** (Api), migracje w projekcie z `DbContext` (Infrastructure).
- Polecenie:
  ```powershell
  dotnet ef migrations add AddOutbox --project src/Transfers.Infrastructure --startup-project src/Transfers.Api
  ```
- **Lekcja:** `migrations add` tylko **generuje plik**. Zmiany w bazie dzieją się dopiero po `dotnet ef database update`. Projekt startowy jest potrzebny, bo EF musi uruchomić aplikację, żeby poznać konfigurację `DbContext`.

### 5.7. Jak sprawdzić bazę w `psql`

- Kontener musi działać (`podman compose up -d`), potem:
  ```powershell
  podman exec -it <nazwa-kontenera> psql -U transfers -d transfers
  ```
- Przydatne: `\dt`, `\d outbox_messages`, `SELECT * FROM "__EFMigrationsHistory";`.
- **Lekcja:** nazwy z wielką literą trzeba brać w cudzysłów (`"__EFMigrationsHistory"`, `"ProcessedAt"`), inaczej PostgreSQL zamienia je na małe litery i nie znajduje obiektu.

### 5.8. `psql` i "connection string"

- `psql` nie zwraca connection stringa w formacie .NET. `\conninfo` pokazuje bazę i użytkownika **wewnątrz kontenera** (przez socket).
- Connection string dla aplikacji składasz sama:
  `Host=localhost;Port=5432;Database=transfers;Username=transfers;Password=...`
- **Host to `localhost`** (aplikacja działa na komputerze, poza kontenerem), a **port** to lewa strona mapowania `ports:` w `docker-compose.yml`.
- **Lekcja:** "wewnątrz kontenera" i "z komputera" to dwa różne punkty widzenia sieciowego.

### 5.9. DBeaver nie pokazuje tabeli `outbox_messages`

- **Przyczyny, od najczęstszej:** (1) cache nawigatora, więc **F5 / Refresh**, (2) DBeaver połączony z inną bazą (`postgres` zamiast `transfers`), (3) dwie instancje PostgreSQL na jednym porcie (lokalna i kontener).
- **Diagnostyka jednym zapytaniem** w obu narzędziach: `SELECT system_identifier FROM pg_control_system();`. Inny identyfikator oznacza inny serwer.
- **Lekcja:** gdy dwa narzędzia pokazują różne rzeczy, nie zgaduj. Znajdź zapytanie, które jednoznacznie identyfikuje, na co patrzysz.

### 5.10. Endpoint POST: `outbox.Add` musiało być przed `SaveChangesAsync`

- W Twoim kodzie `SaveChangesAsync` było **przed** `messageId`, więc zdarzenie nigdy nie trafiłoby do outboxa.
- **Poprawnie:** `db.Transfers.Add` → `outbox.Add(..., messageId)` → **jedno** `SaveChangesAsync`.
- Jedna transakcja działa tylko dlatego, że `IOutbox` i endpoint dostają **ten sam** `TransfersDbContext` (scoped w obrębie jednego żądania).
- Zwróć uwagę: zdarzenie używa `transfer.Id` **przed** zapisem, więc `Id` musi być generowane w kodzie (`Guid`), a nie przez bazę.

### 5.11. Worker: `Missing connection string 'Default'`

- **Przyczyna:** Worker to **osobna aplikacja z własną konfiguracją**. To, co ustawiłaś w Api (appsettings, User Secrets), nie działa w Workerze.
- **Rozwiązania:** `dotnet user-secrets set ... --project src/Transfers.Worker`, albo `appsettings.Development.json` w Workerze, albo zmienna środowiskowa `ConnectionStrings__Default`.
- **Pułapka środowiska:** `Host.CreateApplicationBuilder` domyślnie używa środowiska `Production`, a User Secrets i `appsettings.Development.json` ładują się tylko w `Development`. Ustaw `$env:DOTNET_ENVIRONMENT="Development"`.
- **Lekcja:** każdy projekt uruchamialny (Api, Worker) ma własne źródła konfiguracji. Błąd typu "brak klucza" to zwykle problem konfiguracji, a nie kodu.

### 5.12. Nazwy kolumn w surowym SQL

- Dispatcher używa `FromSqlRaw`. EF **nie tłumaczy** surowego SQL, więc piszesz nazwy tak, jak są **w bazie** (np. `"ProcessedAt"`), a nie jak właściwości w C#.
- Jeśli włączone jest `UseSnakeCaseNamingConvention()`, kolumny to `processed_at`, a nie `"ProcessedAt"`. Sprawdzasz w `\d outbox_messages`.

---

## 6. Pytania do przemyślenia (sprawdź, czy rozumiesz)

1. Co dokładnie stałoby się z przelewem, gdyby API zapisywało do bazy, a potem publikowało do RabbitMQ, i proces padłby pomiędzy? Jak outbox to rozwiązuje?
2. Dlaczego outbox daje *at-least-once*, a nie *exactly-once*? W którym dokładnie momencie może powstać duplikat?
3. Dlaczego consumer robi `Ack` **po** zapisie do bazy, a nie przed? Co by się stało przy odwrotnej kolejności?
4. Dlaczego API działa, gdy RabbitMQ jest wyłączony? Które elementy architektury za to odpowiadają?
5. Do czego służy `SKIP LOCKED`? Co by się stało z dwiema instancjami workera bez niego?
6. Dlaczego `IOutbox` jest zdefiniowany w `Application`, a zaimplementowany w `Infrastructure`? Co by się zepsuło, gdyby `Application` znało `DbContext`?
7. Dlaczego `DbContext` jest *scoped*, a połączenie RabbitMQ *singleton*? Dlaczego `BackgroundService` potrzebuje `IServiceScopeFactory`?
8. Co zyskujesz na tym, że `IMessagePublisher` przyjmuje gotowy `string` JSON, a nie typowany obiekt?
9. Jaki jest koszt wzorca outbox? (Podpowiedź: dodatkowa tabela, opóźnienie do 1 s, dodatkowy proces, duplikaty.) Kiedy **nie** warto go stosować?
10. Co jeszcze brakuje do "produkcyjnej" niezawodności? (Podpowiedź: Stage 3: retry, dead-letter queue, idempotencja.)

---

## 7. Stan prac i co dalej

**Status: Stage 2 zakończony.** Warunek "Done when" jest spełniony: `POST` → po chwili `GET` pokazuje `Categorized` i kategorię.

### Zrobione w Stage 2

- [x] Kontrakty zdarzeń (`TransferCreated`, `TransferCategorized`)
- [x] Tabela `outbox_messages` (migracja, indeks częściowy), widoczna w `psql`
- [x] `DbContext` rozszerzony o `DbSet<OutboxMessage>`, konfiguracja encji
- [x] Rejestracja w DI (`AddInfrastructure`, `AddMessaging`)
- [x] Endpoint `POST /transfers` zapisuje przelew i outbox w jednej transakcji
- [x] Adapter RabbitMQ (`RabbitMqOptions`, `RabbitMqConnection`, `RabbitMqTopology`, `RabbitMqPublisher` z publisher confirms)
- [x] Worker: `Program.cs` i konfiguracja (connection string, sekcja `RabbitMq`)
- [x] `OutboxDispatcher`: `ProcessedAt` się wypełnia, wiadomości trafiają do RabbitMQ
- [x] `ITransferCategorizer` + `RuleBasedCategorizer` + `Transfer.MarkCategorized`
- [x] `TransferCreatedConsumer`: kategoryzuje, zapisuje status i dodaje `TransferCategorized` do outboxa
- [x] Test "Done when": POST → po chwili GET pokazuje `Categorized`

### Do domknięcia przed przejściem do Stage 3

- [ ] Testy jednostkowe `RuleBasedCategorizer` i `Transfer.MarkCategorized` (jeśli jeszcze ich nie ma; `[Theory]` na danych z seeda)
- [ ] Szybka kontrola końcowa: w `outbox_messages` wszystkie wiersze mają `ProcessedAt`, kolejka `transfers.categorizer` jest pusta, a `transfers.audit` ma wiadomości `TransferCategorized`
- [ ] Odhaczyć Stage 2 w `docs/PLAN.md`, dopisać wpis do `docs/PROGRESS.md`, zrobić commit
- [ ] Zaktualizować ten dokument (np. dopisać, co sprawiło największy problem)

### Znane ograniczenia (celowo zostawione na Stage 3)

- **Wiadomość z błędem przepada:** `Nack` z `requeue: false` bez dead-letter queue oznacza utratę wiadomości.
- **Duplikaty:** outbox daje *at-least-once*, a obecnie chroni nas tylko prosty warunek `if (Status == Categorized) return;`, bez tabeli przetworzonych `MessageId`.
- **Brak retry z backoffem:** chwilowy błąd bazy w consumerze kończy się `Nack`, a nie ponowieniem.
- **Brak testów integracyjnych i kontraktowych:** sprawdzasz działanie ręcznie (curl, `psql`, UI RabbitMQ).

### Następny krok: Stage 3 – niezawodność i testy

- [ ] Retry z backoffem, dead-letter queue
- [ ] Idempotencja: tabela przetworzonych `MessageId`
- [ ] Testy integracyjne z Testcontainers (prawdziwy PostgreSQL i RabbitMQ)
- [ ] Testy kontraktowe kształtu zdarzeń
- [ ] CI: build, testy, obraz Dockera
- [ ] SQL: zapytanie z `EXPLAIN` przed i po dodaniu indeksu

Reguła z planu nadal obowiązuje: wąskie MVP (etapy 0-3), a rozszerzenia dopiero potem.

---

## 8. Słowniczek

| Termin | Znaczenie |
|---|---|
| **Broker** | serwer pośredniczący w przekazywaniu wiadomości (RabbitMQ, Azure Service Bus, Kafka) |
| **Event / zdarzenie** | fakt, który się wydarzył ("przelew utworzony"), niezmienny |
| **Event-driven** | styl architektury, w którym części systemu komunikują się zdarzeniami |
| **Outbox** | tabela w bazie, w której zapisujesz wiadomości do wysłania razem z danymi biznesowymi |
| **Dual write** | próba zapisu do dwóch systemów (baza + broker) bez wspólnej transakcji; źródło niespójności |
| **At-least-once** | wiadomość dotrze co najmniej raz (możliwe duplikaty) |
| **Idempotencja** | wielokrotne przetworzenie tej samej wiadomości daje taki sam efekt jak jednokrotne |
| **Dead-letter queue (DLQ)** | kolejka na wiadomości, których nie udało się przetworzyć po kilku próbach |
| **Ack / Nack** | potwierdzenie / odrzucenie wiadomości przez konsumenta |
| **Scoped / Singleton** | czas życia obiektu w DI: jeden na żądanie / jeden na całą aplikację |
| **Dependency Inversion** | wyższa warstwa definiuje interfejs, niższa go implementuje |
| **BackgroundService** | klasa .NET uruchamiana w tle przez hosta, działająca przez cały czas życia aplikacji |
| **Partial index** | indeks obejmujący tylko wiersze spełniające warunek (`WHERE ...`) |

---

## 9. Ściągawka komend (PowerShell)

```powershell
# infrastruktura
podman compose up -d
podman ps

# migracje
dotnet ef migrations add NazwaMigracji --project src/Transfers.Infrastructure --startup-project src/Transfers.Api
dotnet ef database update               --project src/Transfers.Infrastructure --startup-project src/Transfers.Api
dotnet ef migrations remove             --project src/Transfers.Infrastructure --startup-project src/Transfers.Api

# psql w kontenerze
podman exec -it <nazwa-kontenera> psql -U transfers -d transfers
#   \dt   \d outbox_messages   SELECT * FROM "__EFMigrationsHistory";

# uruchomienie aplikacji (dwa terminale)
$env:DOTNET_ENVIRONMENT="Development"
dotnet run --project src/Transfers.Api
dotnet run --project src/Transfers.Worker

# User Secrets dla Workera
dotnet user-secrets init --project src/Transfers.Worker
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5432;Database=transfers;Username=transfers;Password=..." --project src/Transfers.Worker

# test POST
curl.exe -i -X POST http://localhost:5000/transfers -H "Content-Type: application/json" -d "{\"amount\":49.99,\"currency\":\"PLN\",\"description\":\"Biedronka zakupy\"}"
```

UI RabbitMQ: <http://localhost:15672> (guest / guest)
