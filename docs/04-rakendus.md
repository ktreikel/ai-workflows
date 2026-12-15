# Etapp 4 – Arvete rakendus (Blazor + SQLite), allalaaditav programm

Rakendus kasutab sama loogikat mis käsurida (`InvoiceCollector`: Claude loeb, kood otsustab, käibemaksu reeglid).
Kasutajaliides on brauseris ja andmed on SQLite'i failis kasutaja arvutis.
Kasutaja ei paigalda midagi: ta laeb alla zip-faili ja käivitab `Arved.exe`.

```
Brauser (Blazor Server)
   │  lohista PDF ──► DocumentService ──► failihoidla (…/Arved/files) + SQLite (…/Arved/arved.db)
   │                        │
   │                        └─► ExtractionQueue ──► ExtractionWorker (taustal, 2 korraga)
   │                                                   └─► Claude loeb → InvoiceFilter: ost/müük/kõrvale
   │  vaata üle, paranda, kinnita
   └─ kuu vaade: KMD hinnang + CSV
```

## Käivitamine

**Kasutajale:** vaata README „Kasutamine“. Lae alla, paki lahti, käivita `Arved.exe` ja lisa seadetes API võti.

**Arendajale:**
```powershell
dotnet run --project src/InvoiceApp          # http://127.0.0.1:5180, andmebaas luuakse ise
```

### Miks SQLite, mitte PostgreSQL?

Esimene versioon kasutas PostgreSQL-i Dockeris. See on mõistlik serveris, kus kasutajaid on palju, aga
tavakasutaja jaoks oli see liiga keeruline (Docker, pordid, paroolid). Üks inimene oma arvutis vajab
**ühte faili**, ja seda SQLite pakub. EF Core'i tõttu muutus koodis vähe: `UseNpgsql` asendus `UseSqlite`-ga,
lisandus DateTimeOffseti konverter (SQLite ei oska selle järgi sorteerida) ja migratsioonid tehti uuesti.

### Migratsioonid

Andmebaasi muudatused on koodina kaustas `Data/Migrations`. Rakendus rakendab need käivitamisel ise.
Kui muudad faili `Data/Entities.cs`:
1. käivita GitHubis **Actions → EF migratsioon → Run workflow** ja anna sellele nimi (nt `LisasinMarkuse`),
   või kohalikult `dotnet ef migrations add LisasinMarkuse --project src/InvoiceApp --output-dir Data/Migrations`;
2. merge'i loodud haru `migration/<nimi>`.

Test `Migrations_create_the_same_schema_as_the_model` kukub, kui mudel muutus, aga migratsioon jäi tegemata.

### Seaded ja API võti

Claude'i API võti sisestatakse lehel **Seaded**. See salvestatakse **krüpteeritult**
(ASP.NET Data Protection, mille võtmed on kaustas `…/Arved/keys` ja Windowsis lisaks DPAPI-ga kaitstud).
Kui keegi saab kätte ainult andmebaasifaili, ei saa ta sealt võtit kätte. Arendajale toimib ka keskkonnamuutuja `ANTHROPIC_API_KEY`.

### Allalaaditav programm

`.github/workflows/release.yml` ehitab iseseisva programmi (self-contained ja single-file) Windowsi, Maci ja Linuxi jaoks.
Uus versioon tehakse nii: `git tag v0.2.0 && git push origin v0.2.0`. Zip-failid ilmuvad lehele GitHub → Releases.

## E-arve enne AI-d

Paljudele arvetele pole AI-d vaja. **E-arve** on arve masinloetava XML-ina ja `EInvoiceReader` loeb selle koodiga:

| Vorming | Kus kohtab |
|---|---|
| UBL 2.1 (EN 16931, Peppol BIS 3) | Euroopa e-arve, Peppol-võrk |
| UN/CEFACT CII | Factur-X, ZUGFeRD, XRechnung (sageli PDF-i **sees** manusena) |
| Eesti e-arve (EVS 923) | Eesti pangad, operaatorid, raamatupidamistarkvarad |

Järjekord on `EInvoiceFirstExtractor`-is: kõigepealt XML-fail, siis PDF-i sisse peidetud XML ja alles siis AI.
E-arve lugemiseks pole API võtit vaja. Kui sama arve on olemas nii AI loetud PDF-ina kui ka e-arvena,
jääb alles e-arve.

Alates 1. juulist 2025 võib ettevõte, kes on äriregistris märgitud e-arve vastuvõtjaks, eeldada, et talle esitatakse e-arveid.
E-arved liiguvad tavaliselt e-arve operaatori või raamatupidamistarkvara kaudu. Siia saab XML-faili üles laadida või
Gmailist importida, kui saatja paneb selle kirjale manusena.

Turvalisus: XML tuleb võõralt saatjalt, seega on DTD keelatud (XXE kaitse). Test `Dtd_is_refused_xxe_protection` kontrollib seda.

## Mudelid: Claude, OpenAI või oma server

Lehel **Seaded → Kes arveid loeb** saab valida:

| Valik | Kuidas arve mudelini jõuab | Skännitud PDF | Kuhu arve läheb |
|---|---|---|---|
| Claude (vaikimisi) | PDF tervikuna | loeb | Anthropic |
| OpenAI | PDF tervikuna | loeb | OpenAI |
| Oma server | PDF-ist võetakse tekst **sinu arvutis** (PdfPig) | ei loe | ainult sinu, asutuse või partneri server |

„Oma server“ tähendab ükskõik millist **OpenAI-ühilduvat** API-t (`POST …/v1/chat/completions`):
Azure OpenAI, vLLM, Ollama, LiteLLM, ettevõtte enda mudel või tulevikus mõni riiklik keelemudel. Kui asutus nõuab,
et dokumendid ei lahkuks tema taristust, piisab serveri aadressi ja mudeli nime sisestamisest. Võrgus asuva serveriga
suhtleb rakendus ainult üle https.

Kõigil on **sama skeem, sama prompt ja samad reeglid** (`InvoiceFilter`, `VatClassifier`), sest mudel on liidese
`IInvoiceExtractor` taga. Seepärast saab mudeleid ka ausalt võrrelda sama evaliga:

```powershell
arved eval --repeat 3                                                    # Claude Haiku
arved eval --provider openai --model <mudel>                             # OPENAI_API_KEY
arved eval --provider custom --base-url http://localhost:11434/v1 --model qwen3
```

Väikesed kohalikud mudelid eksivad sagedamini (kuupäevavormingud, kreeditarve miinusmärk). Eval näitab täpselt, kus,
ja inimene kinnitab niikuinii iga arve.

## Mida koodist vaadata

| Fail | Mis seal on |
|---|---|
| `Data/Entities.cs` | Organization (klientettevõte), AppUser, Document, InvoiceData |
| `Data/AppDbContext.cs` | indeksid, unikaalne `(OrganizationId, Sha256)`, enumid tekstina, DateTimeOffset → arv |
| `Services/OrganizationSettings.cs` | ettevõtte andmed, krüpteeritud API võti, iga ettevõte oma võtmega |
| `Services/DocumentService.cs` | üleslaadimine, duplikaadid, parandamine, kinnitamine. **Iga päring filtreerib OrganizationId järgi** |
| `Services/ExtractionQueue.cs` | taustatöö: üleslaadimine vastab kohe, Claude loeb taustal |
| `Services/MonthReport.cs` | KMD hinnang: müügi KM + pöörd-KM − sisend-KM, ainult kinnitatud arvetest |
| `Services/OrganizationClaims.cs` | organisatsioon tuleb sisselogimise küpsisest, mitte URL-ist |
| `Components/Pages/*.razor` | lehed: ülevaade, kuu, dokument, seaded |

### SaaS-i põhimõtted, mis on juba sees

1. **Mitme kliendi eraldatus.** Iga rida kuulub organisatsioonile ja iga päring filtreerib selle järgi.
   Test `Other_organization_cannot_see_document` kontrollib, et võõra dokumendi id-ga saab vastuseks „ei leitud“.
2. **Inimene kinnitab.** Claude'i loetud arve on olekus „Vaata üle“. Kuu kokkuvõttesse läheb ainult **kinnitatud** arve.
3. **Audit.** `ExtractedJson` hoiab mudeli algset vastust, nii et näed, mida mudel luges ja mida inimene parandas.
   Tokenid on salvestatud dokumendi juurde, sest SaaS-is pead teadma, palju üks klient Claude'i kulu tekitab.
4. **Kinnitatud dokumenti ei saa kustutada.** See on raamatupidamise algdokument.
5. **Liidesed vahetatavatele osadele:** `IFileStore` (ketas → S3), `IInvoiceExtractor` (Claude → muu).

## Kui sellest kunagi SaaS teha (teekaart)

| Teema | Miks |
|---|---|
| **Gmaili import** (järgmine etapp) | Iga kliendi Gmail läbi veebi-OAuthi, token krüpteeritult andmebaasis |
| **Google'i kontroll** | `gmail.readonly` on Google'i „restricted“ scope. Teiste inimeste postkastide jaoks on vaja Google'i läbivaatust ja **iga-aastast turvaauditit (CASA)**. Alternatiiv: igale kliendile oma sisend-e-posti aadress (arved+firma@…), kuhu ta arved edasi saadab. Siis Gmaili õigusi pole vaja |
| Tellimused | Stripe: paketid, prooviperiood, arveldus |
| Mitu kasutajat firmas | liikmesus + rollid (omanik, raamatupidaja) |
| Andmekaitse (GDPR) | privaatsustingimused, andmetöötluse leping (DPA), andmete kustutamine soovi korral, Anthropic alamtöötlejana |
| Majutus | server, PostgreSQL (EF Core'iga vahetatav), failid objektisalvestuses, varukoopiad |
| KMD fail | XML e-MTA jaoks (ootab Maksuameti skeemifaile), aprillist 2027 XBRL GL |
| Valuutakurss | EKP kurss USD-arvetele (harjutus 3.2) |

## Harjutused

### 🧩 4.1 Migratsioon
Ava `Data/Migrations/*_Algus.cs` ja leia sealt: unikaalne indeks `(OrganizationId, Sha256)`,
`Data_`-eesliitega veerud (omatud tüüp) ja `INTEGER` tüüpi `UploadedAt` (DateTimeOffseti konverter).
Seejärel lisa `Document`-ile väli (nt `string? Comment`), tee migratsioon ja vaata, mida see genereeris.

### 🧩 4.2 Summade kontroll serveris
Dokumendi lehel on hoiatus „Ilma KM-ta + KM ≠ kokku“, aga see on ainult kasutajaliideses.
Lisa sama kontroll `DocumentService.ConfirmAsync`-i: kinnitamine ebaõnnestub, kui summad ei klapi (± 0,02).
Kirjuta test. Mõtle: miks ei piisa kontrollist ainult brauseris?

### 🧩 4.3 Varukoopia nupp
Lisa seadete lehele nupp „Laadi alla varukoopia“: zip-fail, milles on `arved.db` ja kaust `files`.
Mõtle järele: miks ei tohiks krüpteerimisvõtmeid (`keys`) samasse faili panna?

## Valuuta, Outlook ja kiri raamatupidajale

**Kurss.** Käibemaksuseaduse järgi teisendatakse välisvaluuta eurodeks Euroopa Keskpanga kursiga, mis kehtib
KMS § 11 järgi määratud päeval (maksukohustuse tekkimise päev). Rakendus võtab arve kuupäeva ja küsib EKP andmeportaalist:

```
https://data-api.ecb.europa.eu/service/data/EXR/D.USD.EUR.SP00.A?startPeriod=2026-10-27&endPeriod=2026-11-06&format=csvdata
```

EKP avaldab kursid tööpäeviti, seepärast vaadatakse 10 päeva tagasi ja võetakse viimane. EKP kurss tähendab
„1 EUR = X valuutat“, nii et summa eurodes on `summa / kurss`. Kurss salvestatakse dokumendi juurde (`EurRate`,
`EurRateDate`) ja tabelisse `ExchangeRates`, nii et aruanne ei muutu hiljem ja võrguta saab edasi töötada.
Mudel ei teisenda midagi: ta loeb valuuta ja summad, teisendab kood (`Mapping.EurData`).

**Outlook.** Microsoft Graph ja *device code* sisselogimine: rakendus näitab koodi, kasutaja sisestab selle lehel
microsoft.com/devicelogin. Pole vaja tagasisuunamise aadressi ega kliendi saladust, sobib töölauaprogrammile.
Vaja on oma rakenduse registreeringut Entra ID-s:

1. [entra.microsoft.com](https://entra.microsoft.com) → **App registrations → New registration**.
2. Nimi nt „Arved“, kontotüübiks **organisatsiooni ja isiklikud Microsofti kontod**.
3. **Authentication → Allow public client flows → Yes**.
4. Kopeeri **Application (client) ID** rakenduse lehele *Too postist → Outlook*.

Õigused (`offline_access User.Read Mail.ReadWrite`) küsitakse sisselogimisel. Otsing on KQL `$search`,
kuupäevad kontrollitakse lisaks Tallinna aja järgi koodis.

**Kiri raamatupidajale.** Sama `DraftComposer`, mis käsureal. Gmailis tehakse mustand (`gmail.compose`; vana ühendus
tuleb uuesti luua), Outlookis `POST /me/messages` MIME-ga, muidu `.eml` päisega `X-Unsent: 1`. Programm ei saada kunagi ise.
