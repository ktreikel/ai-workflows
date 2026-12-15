# Etapp 4 – Arvete rakendus (Blazor + PostgreSQL), tulevase SaaS-i alus

Rakendus kasutab sama loogikat mis käsurida (`InvoiceCollector`: Claude loeb, kood otsustab, käibemaksu reeglid).
Kasutajaliides on brauseris ja andmed on PostgreSQL-is.

```
Brauser (Blazor Server)
   │  lohista PDF ──► DocumentService ──► failihoidla (App_Data/files) + PostgreSQL (Documents)
   │                        │
   │                        └─► ExtractionQueue ──► ExtractionWorker (taustal, 2 korraga)
   │                                                   └─► Claude loeb → InvoiceFilter: ost/müük/kõrvale
   │  vaata üle, paranda, kinnita
   └─ kuu vaade: KMD hinnang + CSV
```

## Käivitamine (kohalikult)

```powershell
# 1. Andmebaas (Docker Desktop peab töötama)
docker compose up -d          # andmebaas pordil 55432

# 2. EF Core tööriist (üks kord)
dotnet tool install --global dotnet-ef

# 3. Esimene migratsioon – loob andmebaasi tabelite kirjelduse koodina (src/InvoiceApp/Migrations)
dotnet ef migrations add Algus --project src/InvoiceApp

# 4. Käivita (ANTHROPIC_API_KEY peab olema seatud nagu varem)
dotnet run --project src/InvoiceApp --launch-profile https
```

Ava https://localhost:7180 → **Registreeri ettevõte** (nimi, registrikood, e-post, parool) → lohista PDF-id.

**Migratsioonid commit'i repo'sse.** Need on andmebaasi ajalugu. Kui muudad `Entities.cs` faili
(nt lisad välja), tee uus migratsioon (`dotnet ef migrations add LisasinXxx --project src/InvoiceApp`).
Arenduses rakendub see käivitamisel automaatselt.

## Mida koodist vaadata

| Fail | Mis seal on |
|---|---|
| `Data/Entities.cs` | Organization (klientettevõte), AppUser, Document, InvoiceData |
| `Data/AppDbContext.cs` | indeksid, unikaalne `(OrganizationId, Sha256)`, enumid tekstina |
| `Services/DocumentService.cs` | üleslaadimine, duplikaadid, parandamine, kinnitamine. **Iga päring filtreerib OrganizationId järgi** |
| `Services/ExtractionQueue.cs` | taustatöö: üleslaadimine vastab kohe, Claude loeb taustal |
| `Services/MonthReport.cs` | KMD hinnang: müügi KM + pöörd-KM − sisend-KM, ainult kinnitatud arvetest |
| `Services/OrganizationClaims.cs` | organisatsioon tuleb sisselogimise küpsisest, mitte URL-ist |
| `Components/Pages/*.razor` | lehed: ülevaade, kuu, dokument |

### SaaS-i põhimõtted, mis on juba sees

1. **Mitme kliendi eraldatus.** Iga rida kuulub organisatsioonile ja iga päring filtreerib selle järgi.
   Test `Other_organization_cannot_see_document` kontrollib, et võõra dokumendi id-ga saab vastuseks „ei leitud“.
2. **Inimene kinnitab.** Claude'i loetud arve on olekus „Vaata üle“. Kuu kokkuvõttesse läheb ainult **kinnitatud** arve.
3. **Audit.** `ExtractedJson` hoiab mudeli algset vastust, nii et näed, mida mudel luges ja mida inimene parandas.
   Tokenid on salvestatud dokumendi juurde, sest SaaS-is pead teadma, palju üks klient Claude'i kulu tekitab.
4. **Kinnitatud dokumenti ei saa kustutada.** See on raamatupidamise algdokument.
5. **Liidesed vahetatavatele osadele:** `IFileStore` (ketas → S3), `IInvoiceExtractor` (Claude → muu).

## Enne kui seda müüa saab (teekaart)

| Teema | Miks |
|---|---|
| **Gmaili import** (järgmine etapp) | Iga kliendi Gmail läbi veebi-OAuthi, token krüpteeritult andmebaasis |
| **Google'i kontroll** | `gmail.readonly` on Google'i „restricted“ scope. Teiste inimeste postkastide jaoks on vaja Google'i läbivaatust ja **iga-aastast turvaauditit (CASA)**. Alternatiiv: igale kliendile oma sisend-e-posti aadress (arved+firma@…), kuhu ta arved edasi saadab. Siis Gmaili õigusi pole vaja |
| Tellimused | Stripe: paketid, prooviperiood, arveldus |
| Mitu kasutajat firmas | liikmesus + rollid (omanik, raamatupidaja) |
| Andmekaitse (GDPR) | privaatsustingimused, andmetöötluse leping (DPA), andmete kustutamine soovi korral, Anthropic alamtöötlejana |
| Majutus | Docker-konteiner, hallatud PostgreSQL, failid objektisalvestuses, varukoopiad |
| KMD fail | XML e-MTA jaoks (ootab Maksuameti skeemifaile), aprillist 2027 XBRL GL |
| Valuutakurss | EKP kurss USD-arvetele (harjutus 3.2) |

## Harjutused

### 🧩 4.1 Migratsioon
Tee esimene migratsioon (vt „Käivitamine“) ja ava loodud fail `Migrations/*_Algus.cs`. Leia sealt:
unikaalne indeks `(OrganizationId, Sha256)`, `numeric(18,2)` summad ja `Data_`-eesliitega veerud (omatud tüüp).

### 🧩 4.2 Summade kontroll serveris
Dokumendi lehel on hoiatus „Ilma KM-ta + KM ≠ kokku“, aga see on ainult kasutajaliideses.
Lisa sama kontroll `DocumentService.ConfirmAsync`-i: kinnitamine ebaõnnestub, kui summad ei klapi (± 0,02).
Kirjuta test. Mõtle: miks ei piisa kontrollist ainult brauseris?

### 🧩 4.3 Organisatsiooni seaded
Lisa leht `/seaded`, kus saab muuta ettevõtte nime, registrikoodi ja KMKR numbrit.
Mis peaks juhtuma juba loetud dokumentidega, kui registrikood muutub?
