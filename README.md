# AI-töövood .NET-iga · AI workflows in .NET

[![CI](https://github.com/ktreikel/ai-workflows/actions/workflows/ci.yml/badge.svg)](https://github.com/ktreikel/ai-workflows/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

> **EN:** A local, open-source bookkeeping assistant for Estonian micro-companies, built in C# (.NET 10).
> It collects invoices from Gmail, Outlook or uploads; e-invoice XML is parsed by code, other PDFs are read by an LLM
> (Claude, OpenAI or a self-hosted model), and plain, tested code decides purchase vs sale, VAT treatment and VAT month.
> It matches bank statements (camt.053) to invoices, people and taxes, calculates payroll taxes and the monthly TSD,
> shows a month-close checklist, and sends confirmed purchase invoices and bank rows to the state's free ledger
> (RIK e-arveldaja). A person confirms every step. It ships with evals, 230+ tests and a downloadable app.
> The docs are in Estonian because the domain (KMD, TSD, e-MTA) is Estonian.

Eesmärk: mikro- ja väikeettevõtja teeb kuu raamatupidamise ise ära, ilma raamatupidamisteenust sisse ostmata.
Programm teeb tüütu töö (arved kokku, pangaread selgeks, maksud välja), inimene ainult kontrollib.
Pearaamat ja majandusaasta aruanne jäävad RIK-i tasuta e-arveldajasse, deklaratsioonid e-MTA-sse.

Projekti ehitas [Bilderman](https://bilderman.eu). Kood on avatud, et seda saaks kontrollida, kasutada ja edasi arendada.
Reeglid, mille järgi programm raamatupidamist teeb, on kirjas failis
**[docs/07-raamatupidamise-reeglid.md](docs/07-raamatupidamise-reeglid.md)**.

## Mida see teeb

| Töövoog | Mida teeb |
|---|---|
| **EmailTriage** | liigitab sissetuleva e-kirja (kategooria, prioriteet, kontaktandmed) |
| **InvoiceCollector** (käsurida) | otsib Gmailist kuu ostu- ja müügiarved, Claude loeb PDF-id, kood otsustab, raamatupidajale tehakse **Gmaili mustand** koos arvete, kokkuvõtte ja käibemaksu CSV-ga |
| **InvoiceApp** (allalaaditav programm „Arved“) | arved postist või failist, pangaväljavõte, palk ja TSD, kuu sulgemise kontroll, saatmine e-arveldajasse |

```
PDF ─► Claude loeb FAKTE ─► KOOD otsustab ─────────────► inimene kinnitab ─► kokkuvõte / CSV / mustand
       (struktureeritud      ost või müük? meie arve?
        väljund, skeem)      see kuu? käibemaksu käsitlus?
```

**AI ainult siis, kui vaja:** e-arve (XML: UBL/Peppol, CII/Factur-X, Eesti e-arve, ka PDF-i sisse peidetud XML)
loetakse **koodiga**. See on täpne, tasuta ja AI-d ei kasutata. Keelemudel loeb ainult PDF-e, millel struktureeritud andmeid pole.

**Mudel on vahetatav:** Claude (vaikimisi), OpenAI või **oma server** OpenAI-ühilduva API-ga (Azure OpenAI, vLLM,
Ollama, asutuse või riigi keelemudel). Oma serveri puhul ei lahku arve sellest serverist. Kõigi mudelitega töötavad
sama skeem, samad reeglid ja sama eval, nii et mudeleid saab omavahel võrrelda:
`arved eval --provider custom --base-url http://localhost:11434/v1 --model qwen3`.

Põhimõte, millel kõik põhineb: **mudel tuvastab fakte, kood teeb otsused.** Registrikoodi võrdlus,
perioodid ja käibemaksu reeglid on deterministlik ja testitud kood, mitte prompt.

## Kasutamine (ei vaja programmeerimist)

1. Lae alla oma arvuti versioon lehelt **[Releases](https://github.com/ktreikel/ai-workflows/releases/latest)**:
   `Arved-win-x64.zip` (Windows), `Arved-osx-arm64.zip` (Mac M1–M4) või `Arved-linux-x64.zip`.
   Kui seal veel versiooni pole, käivita programm lähtekoodist (vt *Arendajale*).
2. Paki zip lahti ja käivita **Arved.exe** (Macis `Arved`). Brauser avaneb ise aadressil http://127.0.0.1:5180.
   - Windows võib öelda „Windows protected your PC“, sest programm pole allkirjastatud. Vali **More info → Run anyway**.
   - Macis tee esimesel korral paremklõps → **Open**.
3. **Registreeri** oma ettevõte (nimi, registrikood, e-post, parool).
4. **Seaded → mudel ja API võti.** Vaikimisi kasutatakse Claude'i: loo võti lehel [platform.claude.com](https://platform.claude.com) (API Keys)
   ja pane seal ka kulupiirang. Ühe arve lugemine maksab alla 0,1 sendi. Võid valida ka OpenAI või oma serveri.
   Nupp **Proovi näidisarvega** näitab kohe, kas valitud mudel töötab.
5. Lohista PDF-arved aknasse, vaata üle ja kinnita. Kuu vaates on käibemaksu hinnang ja CSV raamatupidajale.
6. Soovi korral **Too postist** (Gmail või Outlook / Microsoft 365): vali ajavahemik ja märksõnad
   (nt arve, invoice, `from:elektrum.ee`). Ühekordselt on vaja luua oma Google'i võtmefail või Microsofti
   rakenduse registreering. Rakendus juhendab samm-sammult.
7. Kuu vaates **Saada raamatupidajale**: rakendus teeb kirja (arved, kokkuvõte, CSV) **mustandina** Gmaili
   või Outlooki või annab `.eml` faili, mis avaneb Outlookis/Windows Mailis saatmata kirjana. Saadad ise.

8. **Pank:** lae internetipangast kuu väljavõte XML-ina (LHV: Konto väljavõte → vorming XML). Programm seob iga rea
   arve, maksu, pangatasu või inimesega. Kindlad pakkumised kinnitad ühe klõpsuga, ülejäänud valid ise
   (palk, dividend, kuluhüvitis, km-hüvitis, omaniku laen, isiklik ost). Puuduvat arvet saab pangarealt otsida postist.
9. **Palk ja TSD:** lisa lehel *Inimesed* töötajad. Programm arvutab palgamaksud, dividendi ja erisoodustuste maksud,
   kontrollib, et pangas makstud netopalk klapib, ja näitab täpselt, mida e-MTA-sse sisestada ja kui palju maksukontole kanda.
10. **Kuu sulgemine:** kuu lehe ülaosas on kontrollnimekiri: väljavõte, selgitatud pangaread, kinnitatud arved, KMD, TSD,
    tasumise summad ja tähtajad. Kui kõik on linnukesega, on kuu valmis.

11. **e-arveldaja:** raamatupidamine (pearaamat, majandusaasta aruanne, KMD) käib RIK-i e-arveldajas. Lisa seadetes
    e-arveldaja API võti; lehel *e-arveldaja* vali iga tarnija jaoks üks kord kulukonto ja saada kinnitatud
    ostuarved (koos PDF-iga) ja pangaread. Mitme KM määraga arve jaga arve lehel ridadeks.
    Proovimiseks on demokeskkond (ainult väljamõeldud näidisarvega – demo andmed on avalikud).

**Valuuta:** muus valuutas arve summad teisendatakse eurodeks **Euroopa Keskpanga (EKP)** kursiga arve kuupäeval
(nädalavahetusel ja pühadel viimane avaldatud kurss). Kursid tulevad EKP avalikust andmeportaalist
`data-api.ecb.europa.eu` ja jäävad andmebaasi alles. Algne summa ja kurss on näha CSV selgituses.

Kõik andmed (andmebaas, PDF-id) jäävad **sinu arvutisse**: Windowsis `%LOCALAPPDATA%\Arved`, Macis
`~/Library/Application Support/Arved`. Varunda seda kausta (algdokumente tuleb säilitada 7 aastat).
Mis andmed kuhu lähevad, on kirjas failis [SECURITY.md](SECURITY.md).

## Arendajale

Vaja on [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/ktreikel/ai-workflows.git
cd ai-workflows
dotnet test                                                # 230+ testi, API-t pole vaja
dotnet run --project src/InvoiceApp                        # rakendus: http://127.0.0.1:5180
```

Käsurea töövoogudeks (e-kirjade liigitus, Gmail → raamatupidaja) on vaja API võtit keskkonnamuutujas:

```powershell
$env:ANTHROPIC_API_KEY = "sk-ant-..."                      # AINULT keskkonnamuutujas, mitte repos
copy invoice-collector.example.json invoice-collector.json # pane OMA ettevõte ja raamatupidaja e-post
dotnet run --project src/InvoiceCollector.Cli -- eval --repeat 3
dotnet run --project src/InvoiceCollector.Cli -- collect --dry-run
```
Gmaili jaoks on vaja oma Google Cloudi projekti. Juhend on failis [docs/02-arved-gmailist.md](docs/02-arved-gmailist.md).
Uus versioon allalaadimiseks: `git tag v0.2.0 && git push origin v0.2.0`. Release workflow ehitab zip-failid.

## Õppematerjal

Iga etapp on eraldi juhend koos harjutustega (🧩):

| Etapp | Teema | Mida õpid |
|---|---|---|
| 1 | [Struktureeritud väljund ja eval](docs/01-struktureeritud-valjund.md) | skeem kui leping, süsteemiprompt, prompt injection, evalid, mudeli valik, kulu, prompt caching |
| 2 | [Arved Gmailist raamatupidajale](docs/02-arved-gmailist.md) | PDF-id Claude'iga, mudel tuvastab ja kood otsustab, Gmail API (OAuth), duplikaadid |
| 3 | [Käibemaksu tehinguread](docs/03-kaibemaks.md) | ärireeglid koodis, müügiarved, CSV Excelile, skeemi keerukuse piirid |
| 4 | [Arvete rakendus](docs/04-rakendus.md) | Blazor, SQLite + EF Core migratsioonid, krüpteeritud seaded, taustatöö, allalaaditav programm |
| 5 | [Pank, palk ja TSD](docs/05-pank-ja-tsd.md) | camt.053, reeglid → ajalugu → AI → inimene, hoiatused, palgamaksud |
| 6 | [e-arveldaja](docs/06-e-arveldaja.md) | RIK-i API allkiri, ostuarved, pangatehingud, demo ohutus |
| 7 | [Raamatupidamise reeglid](docs/07-raamatupidamise-reeglid.md) | kõik reeglid ühes kohas raamatupidajale ülevaatamiseks |

Kogu dokumentatsiooni indeks: [docs/README.md](docs/README.md).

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
  TaxPoint.cs                KMD kuu: käibe kuupäev, hilja saabunud arve (KMS § 11, § 31)
  EInvoice/EInvoiceReader.cs e-arve XML (UBL, CII, Eesti e-arve) ilma AI-ta
  Gmail/GmailClient.cs       PDF-manuste otsing ja mustandi loomine
  Outlook/OutlookClient.cs   sama Microsoft Graphiga (Outlook, Microsoft 365)
  Currency/EcbExchangeRates.cs  EKP euro kursid
  Bank/Camt053Reader.cs      pangaväljavõte (ISO 20022 camt.053)
  Bank/BankMatcher.cs        pangarea sidumine arve või inimesega (reeglid)
  Bank/BankHistory.cs        varasemate otsuste kordamine ja hoiatused
  Bank/BankAiClassifier.cs   AI pakkumine selgitamata ridadele (ilma nimede ja IBAN-ideta)
  EArveldaja/                RIK e-arveldaja API (allkiri, ostuarved, pangatehingud)
  Payroll/EstonianTax.cs     palgamaksud, erisoodustus, dividend, km-hüvitis (2026, 2027)
src/InvoiceCollector.Cli/    käsurida: extract, eval, collect
src/InvoiceApp/              rakendus (Blazor Server + SQLite), allalaaditav Arved.exe
evals/                       näidisandmed (kõik väljamõeldud) + oodatud vastused
tests/                       ühiktestid (ilma API-ta)
```

## Turvalisus ja privaatsus

- Saladused (API võti, Google'i OAuth fail ja token, `invoice-collector.json`) on ainult sinu arvutis
  ja `.gitignore`'is. Ära commit'i neid.
- Postkasti õigused on minimaalsed: Gmailis lugemine ja mustandi loomine (`gmail.readonly`, `gmail.compose`),
  Outlookis `Mail.ReadWrite` (Graphis ei saa mustandit teha ainult lugemisõigusega). Programm **ei saada** ise midagi.
- Arvete PDF-id lähevad lugemiseks valitud AI teenusesse (Claude, OpenAI või oma server). PDF võib sisaldada
  isikuandmeid; kui kasutad seda klientide andmetega, arvesta andmekaitsega (GDPR). Täpsemalt: [SECURITY.md](SECURITY.md).
- RIK-i e-arveldaja demokeskkonda päris andmeid ei saadeta (demo andmed on kõigile nähtavad).
- Kõik eval-dokumendid ja ettevõtted on väljamõeldud.

## Lahtiütlus

Programm ei ole maksu- ega raamatupidamisnõustamine. Käibemaksu, TSD ja kannete reeglid on kirjas failis
[docs/07-raamatupidamise-reeglid.md](docs/07-raamatupidamise-reeglid.md) koos teadaolevate piirangutega
(nt kreeditarved, sõiduauto 50% KM, riigipühad). Deklaratsioonide õigsuse eest vastutab ettevõte:
kontrolli tulemusi enne esitamist ja küsi kahtluse korral raamatupidajalt.

## Kaasa aitamine

Vead ja ettepanekud: GitHubi issue. Raamatupidajate tagasiside reeglitele on eriti oodatud.
Turvaviga: vt [SECURITY.md](SECURITY.md). Koodi muudatused: pull request koos testiga; `dotnet test` peab läbima.

## Litsents

[MIT](LICENSE). Kasuta, muuda ja ehita edasi. Kui sellest oli abi, anna teada: info@bilderman.eu.
