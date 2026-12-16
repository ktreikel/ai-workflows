# Arved: kuu raamatupidamise eeltöö mikroettevõttele · Bookkeeping assistant for Estonian micro-companies

[![CI](https://github.com/ktreikel/bilderman-arved/actions/workflows/ci.yml/badge.svg)](https://github.com/ktreikel/bilderman-arved/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

> **EN:** A local, open-source helper that does the monthly pre-work for Estonia's free state ledger
> (RIK e-arveldaja). It collects invoices from Gmail, Outlook or uploads; e-invoice XML is parsed by code, other PDFs
> are read by an LLM (Claude, OpenAI or a self-hosted model), and plain, tested code decides purchase vs sale,
> VAT treatment and VAT month. It matches bank statements (camt.053) to invoices and people, flags missing invoices,
> and sends confirmed purchase invoices (with the PDF) and bank rows to e-arveldaja. Bookkeeping and tax returns stay
> in e-arveldaja and e-MTA. A person confirms every step. The docs are in Estonian.

**Arved teeb e-arveldaja jaoks kuu eeltöö ära.** Raamatupidamine (pearaamat, KMD, majandusaasta aruanne) käib
RIK-i tasuta e-arveldajas. Programm teeb selle, mis jääb sinna jõudmiseks käsitsi:

- korjab kuu arved postist (Gmail, Outlook) ja failidest kokku ning loeb need sisse;
- määrab iga arve käibemaksu käsitluse ja KMD kuu, jagab mitme määraga arved ridadeks, leiab topeltarved;
- seob pangaväljavõtte read arvete ja inimestega ning näitab, millise makse arve on puudu;
- saadab kinnitatud ostuarved koos PDF-iga ja pangaread e-arveldajasse.

Deklaratsioone programm ei koosta: KMD esitad e-arveldajast, palga TSD tekib LHV palgamaksega või e-MTA-s.
Projekti ehitas [Bilderman](https://bilderman.eu). Reeglid, mille järgi programm töötab:
**[docs/raamatupidamise-reeglid.md](docs/raamatupidamise-reeglid.md)**.

```
post / failid ─► arve loetakse ─► KOOD otsustab ─► inimene kinnitab ─► e-arveldaja
pangaväljavõte ─► read seotakse ─► puuduvad arved ─┘                    (KMD, pearaamat)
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

1. Lae alla oma arvuti versioon lehelt **[Releases](https://github.com/ktreikel/bilderman-arved/releases/latest)**:
   `Arved-win-x64.zip` (Windows), `Arved-osx-arm64.zip` (Mac M1–M4) või `Arved-linux-x64.zip`.
   Kui seal veel versiooni pole, käivita programm lähtekoodist (vt *Arendajale*).
2. Paki zip lahti ja käivita **Arved.exe** (Macis `Arved`). Brauser avaneb ise aadressil http://127.0.0.1:5180.
   - Windows võib öelda „Windows protected your PC“, sest programm pole allkirjastatud. Vali **More info → Run anyway**.
   - Macis tee esimesel korral paremklõps → **Open**.
3. **Registreeri** oma ettevõte (nimi, registrikood, e-post, parool).
4. **Seaded → mudel ja API võti.** Vaikimisi kasutatakse Claude'i: loo võti lehel [platform.claude.com](https://platform.claude.com) (API Keys)
   ja pane seal ka kulupiirang. Ühe arve lugemine maksab alla 0,1 sendi. Võid valida ka OpenAI või oma serveri.
   Nupp **Proovi näidisarvega** näitab kohe, kas valitud mudel töötab.
5. Lohista PDF-arved aknasse või **Too postist** (Gmail või Outlook / Microsoft 365): vali ajavahemik ja
   märksõnad (nt arve, invoice, `from:elektrum.ee`). Postkasti ühendamiseks on üks kord vaja oma Google'i võtmefaili
   või Microsofti rakenduse registreeringut, rakendus juhendab. Vaata arved üle ja kinnita.
6. **Pank:** lae internetipangast kuu väljavõte XML-ina (LHV: Konto väljavõte → vorming XML). Programm seob iga rea
   arve, maksu, pangatasu või inimesega. Kindlad pakkumised kinnitad ühe klõpsuga, ülejäänud valid ise
   (palk, dividend, kuluhüvitis, omaniku laen, isiklik ost, intress, tagastus). Puuduvat arvet saab pangarealt otsida postist.
   Lehel *Inimesed* lisa enda ja töötajate nimed ja pangakontod, et makseid saaks nendega siduda.
7. **e-arveldaja:** lisa seadetes e-arveldaja API võti; lehel *e-arveldaja* vali iga tarnija jaoks üks kord kulukonto
   ja saada kinnitatud ostuarved (koos PDF-iga) ja pangaread. Proovimiseks on demokeskkond (ainult väljamõeldud
   näidisarvega – demo andmed on avalikud).
8. **Kuu kontroll:** kuu lehe ülaosas on nimekiri: väljavõte, selgitatud pangaread, kinnitatud arved, käibemaksu
   andmete hoiatused ja kas kõik on e-arveldajas. Kui kõik on linnukesega, esita KMD e-arveldajast.

**Valuuta:** muus valuutas arve summad teisendatakse eurodeks **Euroopa Keskpanga (EKP)** kursiga arve kuupäeval
(nädalavahetusel ja pühadel viimane avaldatud kurss). Kursid tulevad EKP avalikust andmeportaalist
`data-api.ecb.europa.eu` ja jäävad andmebaasi alles. Algne summa ja kurss on näha arve juures.

Kõik andmed (andmebaas, PDF-id) jäävad **sinu arvutisse**: Windowsis `%LOCALAPPDATA%\Arved`, Macis
`~/Library/Application Support/Arved`. Varunda seda kausta (algdokumente tuleb säilitada 7 aastat).
Mis andmed kuhu lähevad, on kirjas failis [SECURITY.md](SECURITY.md).

## Arendajale

Vaja on [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/ktreikel/bilderman-arved.git
cd bilderman-arved
dotnet test                                                # 230+ testi, API-t pole vaja
dotnet run --project src/InvoiceApp                        # rakendus: http://127.0.0.1:5180
```

Käsurea töövoo (Gmail → raamatupidaja) jaoks on vaja API võtit keskkonnamuutujas:

```powershell
$env:ANTHROPIC_API_KEY = "sk-ant-..."                      # AINULT keskkonnamuutujas, mitte repos
copy invoice-collector.example.json invoice-collector.json # pane OMA ettevõte ja raamatupidaja e-post
dotnet run --project src/InvoiceCollector.Cli -- eval --repeat 3
dotnet run --project src/InvoiceCollector.Cli -- collect --dry-run
```
Gmaili jaoks on vaja oma Google Cloudi projekti. Juhend on failis [docs/arved-postist.md](docs/arved-postist.md).
Uus versioon allalaadimiseks: `git tag v0.2.0 && git push origin v0.2.0`. Release workflow ehitab zip-failid.

## Dokumentatsioon

| Fail | Sisu |
|---|---|
| [Reeglid](docs/raamatupidamise-reeglid.md) | kõik reeglid ühes kohas ülevaatamiseks |
| [Arved postist](docs/arved-postist.md) | Gmaili ühendus, PDF-ide lugemine, mudel tuvastab ja kood otsustab, duplikaadid |
| [Käibemaks](docs/kaibemaks.md) | käibemaksu käsitluse reeglid koodis |
| [Rakendus](docs/rakendus.md) | Blazor, SQLite ja migratsioonid, krüpteeritud seaded, taustatöö, allalaaditav programm |
| [Pank](docs/pank.md) | camt.053, reeglid → ajalugu → AI → inimene, hoiatused |
| [e-arveldaja](docs/e-arveldaja.md) | RIK-i API allkiri, ostuarved, pangatehingud, demo ohutus |

## Ülesehitus

```
src/Arved.Core/              tokenite arvestus ja hinnad
src/InvoiceCollector/        arvete tuum
  InvoiceExtraction.cs       skeem: mida mudel PDF-ist loeb
  InvoicePrompt.cs           prompt
  InvoiceFilter.cs           ärireeglid: ost või müük, meie või mitte, periood
  VatClassifier.cs           käibemaksu käsitlus (sisend-KM, pöördmaksustamine, müük…)
  TaxPoint.cs                KMD kuu: käibe kuupäev, hilja saabunud arve (KMS § 11, § 31)
  EInvoice/EInvoiceReader.cs e-arve XML (UBL, CII, Eesti e-arve) ilma AI-ta
  Gmail/GmailClient.cs       PDF-manuste otsing (käsureal ka mustand)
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
- Rakendusel on postkastis ainult lugemisõigus (`gmail.readonly`, Outlookis `Mail.Read`). Programm ei koosta ega saada kirju.
- Arvete PDF-id lähevad lugemiseks valitud AI teenusesse (Claude, OpenAI või oma server). PDF võib sisaldada
  isikuandmeid; kui kasutad seda klientide andmetega, arvesta andmekaitsega (GDPR). Täpsemalt: [SECURITY.md](SECURITY.md).
- RIK-i e-arveldaja demokeskkonda päris andmeid ei saadeta (demo andmed on kõigile nähtavad).
- Kõik eval-dokumendid ja ettevõtted on väljamõeldud.

## Lahtiütlus

Programm ei ole maksu- ega raamatupidamisnõustamine. Käibemaksu ja kannete reeglid on kirjas failis
[docs/raamatupidamise-reeglid.md](docs/raamatupidamise-reeglid.md) koos teadaolevate piirangutega
(nt kreeditarved, sõiduauto 50% KM, riigipühad). Deklaratsioonide õigsuse eest vastutab ettevõte:
kontrolli tulemusi enne esitamist ja küsi kahtluse korral raamatupidajalt.

## Kaasa aitamine

Vead ja ettepanekud: GitHubi issue. Raamatupidajate tagasiside reeglitele on eriti oodatud.
Turvaviga: vt [SECURITY.md](SECURITY.md). Koodi muudatused: pull request koos testiga; `dotnet test` peab läbima.

## Litsents

[MIT](LICENSE). Kasuta, muuda ja ehita edasi. Kui sellest oli abi, anna teada: info@bilderman.eu.
