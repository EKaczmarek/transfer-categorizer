# Scenariusz klienta: bank wdraża kategoryzację przelewów

Ten plik jest kręgosłupem Stage 3. Każde zdanie klienta to **obietnica**. Do każdej obietnicy dopisuję decyzję techniczną, **dowód** (test, ćwiczenie awarii, zapytanie) i **artefakt** (dokument, który mogę pokazać klientowi lub rekruterowi). Aktualizuję kolumnę „Status" po każdym kroku Stage 3.

## Kontekst

Bank wdraża u siebie usługę kategoryzacji przelewów: przelew wpada przez API, dostaje kategorię asynchronicznie (outbox → RabbitMQ → worker). Ja jestem inżynierem, który wdraża to u klienta, utrzymuje i tłumaczy, co się dzieje.

## Wymagania klienta i moje odpowiedzi

| # | Wymaganie klienta | Decyzja techniczna | Dowód | Artefakt | Status |
|---|---|---|---|---|---|
| R1 | „Żaden przelew nie może zniknąć" | Outbox (przelew + wiadomość w jednej transakcji), publisher confirms, trwałe kolejki, `Ack` po commicie, retry z backoffem, DLQ | Ćwiczenie awarii 1 i 2, test integracyjny „zawsze błędna wiadomość → DLQ po N próbach" | Postmortem 001, `RUNBOOK.md` (sekcja DLQ) | 🟨 outbox, confirms, ack po commicie są (Stage 2); retry i DLQ do zrobienia (3.2) |
| R2 | „Duplikat nie może dwa razy zmienić stanu" | `processed_messages` z kluczem głównym `MessageId`, jedna transakcja, obsługa `23505` | Test: ten sam `MessageId` 5 razy równolegle → jeden wpis i jedno `TransferCategorized` | Log „duplicate skipped", jednostronicowe wyjaśnienie dla nietechnicznych | 🟨 tylko prosty guard `Status == Categorized` (3.3 do zrobienia) |
| R3 | „Awaria brokera nie może zatrzymać przyjmowania przelewów" | Api nie zna brokera; `ready` w Api nie sprawdza brokera; outbox kumuluje wiadomości | Ćwiczenie awarii 1: RabbitMQ zatrzymany → `POST` przyjęty, status `Pending`; po starcie → `Categorized` | Postmortem 001 | 🟨 zaprojektowane i uruchomione w kontenerach; wynik ćwiczenia do zapisania |
| R4 | „Operator musi móc zdiagnozować problem bez programisty" | Logi strukturalne z `TransferId` i `MessageId`, `/health/live` i `/health/ready`, zapytania operatorskie, runbook | Operator odpowiada na pytanie „co się stało z przelewem X?" wyłącznie z README/RUNBOOK | README („Jak znaleźć, co się stało z przelewem"), `RUNBOOK.md`, `docs/sql/operations.sql` | 🟨 logi i health są; dokumenty i zapytania do napisania |
| R5 | (dodane przeze mnie) „Wdrożenie nie wymaga mojego kodu ani mojego komputera" | Obrazy Dockera, konfiguracja przez zmienne środowiskowe, `compose` z `service_healthy`, osobny krok migracji | `podman compose up --build` na czystej maszynie → wszystko `healthy` | `DEPLOYMENT.md` | 🟨 obrazy i compose są; migracje i dokument do zrobienia |

## Jak ten plik ma działać

1. **Jedno wymaganie = jeden rząd.** Nic nie dodaję do systemu, jeśli nie odpowiada żadnemu wymaganiu. To chroni przed budowaniem „na zapas".
2. **Obietnica bez dowodu się nie liczy.** Rząd jest ✅ dopiero, gdy kolumna „Dowód" jest wykonana (test zielony, ćwiczenie przeprowadzone i opisane), a nie gdy kod istnieje.
3. **Artefakt jest dla człowieka, nie dla kompilatora.** Postmortem, runbook, jednostronicowe wyjaśnienie i demo to rzeczy, które odróżniają inżyniera wdrożeniowego od programisty.
4. **Aktualizuję po każdym kroku.** Na końcu etapu wszystkie rzędy mają status ✅ albo świadomą notkę, czemu nie.
5. **Tłumaczę na język biznesu.** Każdą obietnicę umiem powiedzieć jednym zdaniem bez słów „outbox", „DLQ", „idempotencja", albo z jednym zdaniem objaśnienia.

## Jak z tego korzystać na rozmowie lub demo

- „Opowiedz o awarii, którą diagnozowałaś" → postmortem 001 (R1, R3).
- „Jak zapewniasz, że dane nie giną ani się nie dublują?" → R1 i R2 z dowodami.
- „Jak wdrażasz u klienta bez dostępu do jego kodu?" → R5.
- „Jak klient sam zdiagnozuje problem?" → R4.

## Scenariusz demo (5 minut, skrypt do dopracowania w 3.8)

1. `POST` przelewu → po chwili `GET` pokazuje kategorię (R1).
2. Zatrzymuję RabbitMQ → `POST` nadal działa, status `Pending` (R3).
3. Uruchamiam RabbitMQ → przelew dostaje kategorię bez ręcznej interwencji (R1, R3).
4. Wysyłam wiadomość, która zawsze się wywala → ląduje w DLQ; pokazuję w `RUNBOOK.md`, jak ją zdiagnozować (R4).
5. Publikuję ten sam `MessageId` dwa razy → wynik się nie zmienia (R2).
