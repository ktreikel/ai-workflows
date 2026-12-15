# AI-töövood .NET-iga · AI workflows in .NET

[![CI](https://github.com/ktreikel/ai-workflows/actions/workflows/ci.yml/badge.svg)](https://github.com/ktreikel/ai-workflows/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

> **EN:** Practical AI automations in C# with the Claude API: e-mail triage, and an invoice pipeline
> for Estonian small businesses. It takes PDFs from Gmail or uploads, Claude reads them, and plain code
> decides whether each one is a purchase or a sale and how VAT applies. A person confirms every invoice,
> and the result is a monthly VAT (KMD) estimate plus a CSV for the accountant. It ships with evals,
> ~90 tests and a Blazor + PostgreSQL app. The docs are in Estonian because the domain (KMD, e-MTA) is Estonian.

Projekti ehitas [Bilderman](https://bilderman.eu) õppe- ja näidisprojektina, et näidata, kuidas AI-automatsioon
käib päriselt: struktureeritud väljund, evalid, testid ja inimene otsuse juures, mitte ainult demo.

## Mida see teeb

| Töövoog | Mida teeb |
|---|---|
| **EmailTriage** | liigitab sissetuleva e-kirja (kategooria, prioriteet, kontaktandmed) |
| **InvoiceCollector** (käsurida) | otsib Gmailist kuu ostu- ja müügiarved, Claude loeb PDF-id, kood otsustab, raamatupidajale tehakse **Gmaili mustand** koos arvete, kokkuvõtte ja käibemaksu CSV-ga |
| **InvoiceApp** (veebirakendus) | lohista PDF-id brauserisse, vaata üle ja paranda, kinnita. Kuu vaates on KMD hinnang ja CSV |

```
PDF ─► Claude loeb FAKTE ─► KOOD otsustab ─────────────► inimene kinnitab ─► kokkuvõte / CSV / mustand
       (struktureeritud      ost või müük? meie arve?
        väljund, skeem)      see kuu? käibemaksu käsitlus?
```

Põhimõte, millel kõik põhineb: **mudel tuvastab fakte, kood teeb otsused.** Registrikoodi võrdlus,
perioodid ja käibemaksu reeglid on deterministlik ja testitud kood, mitte prompt.

## Kiirstart

Vaja on [.NET 10 SDK](https://dotnet.microsoft.com/download) ja [Anthropicu API võtit](https://platform.claude.com).
Rakenduse jaoks on vaja ka [Dockerit](https://www.docker.com/) (PostgreSQL).

```powershell
git clone https://github.com/ktreikel/ai-workflows.git
cd ai-workflows
$env:ANTHROPIC_API_KEY = "sk-ant-..."     # võti AINULT keskkonnamuutujas, mitte repos

dotnet test                                # ~90 testi, API-t pole vaja
```

### Veebirakendus

```powershell
docker compose up -d                                       # PostgreSQL pordil 55432
dotnet tool install --global dotnet-ef
dotnet ef migrations add Algus --project src/InvoiceApp
dotnet run --project src/InvoiceApp --launch-profile https
```
Ava https://localhost:7180, registreeri **oma ettevõte** (nimi ja registrikood) ja lohista sinna PDF-arved.
Täpsem juhend: [docs/04-rakendus.md](docs/04-rakendus.md).

### Käsurida (Gmail → raamatupidaja)

```powershell
copy invoice-collector.example.json invoice-collector.json   # pane OMA ettevõte ja raamatupidaja e-post
dotnet run --project src/InvoiceCollector.Cli -- extract evals/invoices/arve-tarnija.pdf
dotnet run --project src/InvoiceCollector.Cli -- eval --repeat 3
dotnet run --project src/InvoiceCollector.Cli -- collect --dry-run
```
Gmaili seadistamiseks on vaja oma Google Cloudi projekti ja OAuth Desktop clienti. Juhend on failis
[docs/02-arved-gmailist.md](docs/02-arved-gmailist.md).

## Õppematerjal

Iga etapp on eraldi juhend koos harjutustega (🧩):

| Etapp | Teema | Mida õpid |
|---|---|---|
| 1 | [Struktureeritud väljund ja eval](docs/01-struktureeritud-valjund.md) | skeem kui leping, süsteemiprompt, prompt injection, evalid, mudeli valik, kulu, prompt caching |
| 2 | [Arved Gmailist raamatupidajale](docs/02-arved-gmailist.md) | PDF-id Claude'iga, mudel tuvastab ja kood otsustab, Gmail API (OAuth), duplikaadid |
| 3 | [Käibemaksu tehinguread](docs/03-kaibemaks.md) | ärireeglid koodis, müügiarved, CSV Excelile, skeemi keerukuse piirid |
| 4 | [Arvete rakendus](docs/04-rakendus.md) | Blazor, PostgreSQL + EF Core, mitme kliendi eraldatus, taustatöö |

## Ülesehitus

```
src/AiWorkflows.Core/        ühine: tokenite arvestus ja hinnad
src/EmailTriage/             e-kirjade liigitus (skeem, prompt, eval)
src/EmailTriage.Cli/         käsurida: classify, eval
src/InvoiceCollector/        arvete tuum
  InvoiceExtraction.cs       skeem: mida mudel PDF-ist loeb
  InvoicePrompt.cs           prompt
  InvoiceFilter.cs           ärireeglid: ost või müük, meie või mitte, periood
  VatClassifier.cs           käibemaksu käsitlus (sisend-KM, pöördmaksustamine, müük…)
  Gmail/GmailClient.cs       PDF-manuste otsing ja mustandi loomine
src/InvoiceCollector.Cli/    käsurida: extract, eval, collect
src/InvoiceApp/              veebirakendus (Blazor Server + PostgreSQL)
evals/                       näidisandmed (kõik väljamõeldud) + oodatud vastused
tests/                       ühiktestid (ilma API-ta)
```

## Turvalisus ja privaatsus

- Saladused (API võti, Google'i OAuth fail ja token, `invoice-collector.json`) on ainult sinu arvutis
  ja `.gitignore`'is. Ära commit'i neid.
- Gmaili õigused on minimaalsed: lugemine ja mustandi loomine. Programm **ei saada** ise midagi.
- Arvete PDF-id lähevad lugemiseks Anthropicu API-sse. Kui kasutad seda klientide andmetega, arvesta andmekaitsega (GDPR).
- Kõik eval-dokumendid ja ettevõtted on väljamõeldud.

## Lahtiütlus

Käibemaksu käsitlus ja KMD hinnang põhinevad **lihtsustatud reeglitel** ega ole maksunõustamine.
Deklaratsiooni õigsuse eest vastutab ettevõte. Kontrolli tulemusi enne esitamist.

## Litsents

[MIT](LICENSE). Kasuta, muuda ja ehita edasi. Kui sellest oli abi, anna teada: info@bilderman.eu.
