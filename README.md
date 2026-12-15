# AI-töövood .NET-iga

Õppeprojekt: päris AI-automatsioonide ehitamine C#-is ja Claude API-ga, etapp-etapilt.

| Töövoog | Mida teeb |
|---|---|
| **EmailTriage** | liigitab e-kirja (kategooria, prioriteet, andmed) |
| **InvoiceCollector** | kogub Gmailist eelmise kuu ostuarved ja teeb raamatupidajale mustandi koos arvete, kokkuvõtte ja käibemaksu tehingureaga (CSV) |

| Etapp | Teema | Mida õpid |
|---|---|---|
| **1** | [Struktureeritud väljund ja eval](docs/01-struktureeritud-valjund.md) | skeem kui leping, süsteemiprompt, prompt injection, evalid, mudeli valik, kulu, prompt caching |
| **2** | [Arved Gmailist raamatupidajale](docs/02-arved-gmailist.md) | PDF-id Claude'iga, mudel tuvastab ja kood otsustab, Gmail API (OAuth), duplikaadid, inimene kinnitab |
| **3** | [Käibemaksu tehinguread](docs/03-kaibemaks.md) | ärireeglid koodis koos selgitusega, CSV Excelile, mudeli ja koodi ühine eval |
| **4** | [Arvete rakendus](docs/04-rakendus.md) | Blazor, PostgreSQL + EF Core, mitme kliendi eraldatus, taustatöö, inimene kinnitab |
| 3 | Salvestus ja olek | EF Core, töövoo olekud, auditlogi |
| 4 | Tegevused ja tööriistad | tool use, CRM-kanne, vastuse mustand, inimkinnitus |
| 5 | Tootmisse | Docker, Kubernetes, logid ja kulud, eval CI-s |

## Seadistus

Vaja on **.NET 10 SDK-d** ja **Anthropicu API võtit** (https://platform.claude.com → API Keys).

API võti loetakse keskkonnamuutujast `ANTHROPIC_API_KEY`. **Võti ei lähe kunagi reposse.**

```powershell
# ainult selle PowerShelli akna jaoks
$env:ANTHROPIC_API_KEY = "sk-ant-..."

# või püsivalt (avab uue akna järel)
setx ANTHROPIC_API_KEY "sk-ant-..."
```

Soovitus: pane Console'is võtmele kulupiirang (Limits), siis ei saa ükski viga palju maksma minna.

## Käivitamine

```powershell
dotnet build
dotnet test

# liigita üks kiri
dotnet run --project src/EmailTriage.Cli -- classify samples/hinnaparing.txt

# jooksuta eval (16 testkirja; Haikuga maksab see alla paari sendi)
dotnet run --project src/EmailTriage.Cli -- eval

# võrdle mudeleid ja mõtlemise taset
dotnet run --project src/EmailTriage.Cli -- eval --model claude-sonnet-5-5
dotnet run --project src/EmailTriage.Cli -- eval --effort low

# kui järjepidevad vastused on? (3 jooksu, näitab kõikuvad kirjad)
dotnet run --project src/EmailTriage.Cli -- eval --repeat 3

# prompt caching on vaikimisi sees; võrdluseks ilma
dotnet run --project src/EmailTriage.Cli -- eval --no-cache
```

## Ülesehitus

```
src/AiWorkflows.Core/        ühine: tokenite arvestus ja hinnad
src/InvoiceApp/               veebirakendus (Blazor + PostgreSQL) – vt docs/04
src/InvoiceCollector/        arvete koguja (2. etapp)
  InvoiceExtraction.cs       skeem: mida mudel PDF-ist loeb                 ← 🧩
  InvoicePrompt.cs           prompt                                         ← 🧩
  InvoiceFilter.cs           ärireeglid koodis: meie? see kuu? kuludokument? ← 🧩
  VatClassifier.cs           käibemaksu käsitlus: sisend-KM, pöördmaksustamine… ← 🧩
  VatCsv.cs                  tehinguread CSV-na raamatupidajale
  Gmail/GmailClient.cs       PDF-manuste otsing ja mustandi loomine
src/InvoiceCollector.Cli/    käsurida: extract, eval, collect
evals/invoices/              10 näidisdokumenti (PDF) + oodatud väärtused
src/EmailTriage/             töövoo tuum (ei sõltu konsoolist)
  TriageResult.cs            skeem, mille mudel täidab
  TriagePrompt.cs            süsteemiprompt + kirja vormistamine   ← 🧩 sinu töö
  ClaudeEmailClassifier.cs   Claude API kutse struktureeritud väljundiga
  IEmailClassifier.cs        liides – testid ja töövoog ei sõltu konkreetsest mudelist
  Evals/                     andmestiku laadimine, jooksutamine, hindamine
src/EmailTriage.Cli/         käsurida: classify, eval
tests/EmailTriage.Tests/     ühiktestid (ilma API-ta, FakeClassifier)
evals/dataset.json           testkirjad koos oodatud vastusega
samples/                     näidiskirjad käsitsi proovimiseks
docs/                        etappide õppematerjal ja harjutused
```

`🧩 HARJUTUS` kommentaarid koodis näitavad kohti, kus on sinu kord.

## CI

GitHub Actions kompileerib ja testib iga pushi. Kui lisad repo seadetesse secreti
`ANTHROPIC_API_KEY`, jookseb CI-s ka eval päris mudeliga (vt docs/01, „Eval CI-s“).
