# Etapp 3 – Käibemaksu tehinguread raamatupidajale

**Eesmärk:** raamatupidaja saab iga kuu lisaks arvetele ka **iga ostuarve käibemaksu käsitluse**:
kas see on Eesti sisendkäibemaks, pöördmaksustamine EL-ist või väljastpoolt EL-i,
või midagi, mida peab kontrollima. KMD koostab ja esitab endiselt raamatupidaja.

```
PDF ──► Claude loeb FAKTE ─────────────► VatClassifier (KOOD) ──► CSV-manus + kokkuvõte kirjas
        riik, KMKR, KM summa,             sisendkäibemaks?          raamatupidaja kontrollib
        „reverse charge“ märge            pöördmaksustamine?        ja esitab KMD
                                          välisriigi KM?
```

> ⚠️ See on abivahend, mitte maksunõustamine. Reeglid on lihtsustatud ja soovitus võib olla vale.
> Raamatupidaja otsustab ja deklaratsiooni allkirjastad sina.

## 1. Miks mitte otse Maksuametisse?

- Masin-masin esitamine käib **X-tee** kaudu, millega liitumiseks on vaja turvaserverit. See on mõeldud
  raamatupidamistarkvaradele, mitte ühe ettevõtte skriptile.
- **Aprillist 2027 muutub KMD andmepõhiseks:** esitatakse tehingute andmed ja Maksuamet arvutab koondi ise.
  Vanad failivormingud lähevad siis kasutusest välja. Täna kirjutatud ekspordi vana vormingusse peaks
  mõne kuu pärast ümber tegema.
- Ostuarved on ainult pool KMD-st. Müügiarved on sinu arveldustarkvaras.

Seepärast teeb kood **tehinguread**. Need on andmed, mida vajab nii tänane KMD kui ka 2027. aasta andmepõhine KMD.

## 2. Reeglid (`VatClassifier.cs`)

| Tarnija | Arvel KM? | Käsitlus | Mida kood arvutab |
|---|---|---|---|
| Eesti | jah | **Sisendkäibemaks** | arvel olev KM |
| Eesti | ei | **KM-ita** | – |
| Eesti | „pöördmaksustamine“ | **Vajab kontrolli** | – (siseriiklik erijuhtum) |
| EL (mitte EE) | ei | **Pöördmaksustamine (EL)** | neto × 24% juurde, sama summa maha |
| EL-i väline | ei | **Pöördmaksustamine (EL-i väline)** | neto × 24% juurde, sama summa maha |
| välismaa | jah | **Välisriigi KM** | ei arvata maha |
| riik/KM teadmata | – | **Vajab kontrolli** | – |

Lisaks:

- **Määr sõltub kuupäevast:** kuni 30.06.2025 oli 22%, alates 01.07.2025 on 24%.
- **Riik:** kui mudel riiki ei leidnud, võetakse see KMKR numbri eesliitest (`IE…`, `EL…` → Kreeka).
  Kui mudel vastas „Estonia“ (koodi asemel), siis kood **ei arva**. Sel juhul on tulemus „vajab kontrolli“.
- **Valuuta:** USD-arve summasid KMD-sse otse panna ei saa. Kood märgib rea kontrollimiseks („teisenda eurodeks“).

Pane tähele **mudeli ja koodi tööjaotust**. Mudel ütleb ainult seda, kas arvel on „Reverse charge“
märge. Kas pöördmaksustamine kehtib, otsustab kood. Mudelilt otsustamist ei küsita, sest:

1. reegleid saab testida (`VatTests.cs` – 16 juhtumit ilma API-ta, millisekunditega),
2. reegli muutus (nt uus KM määr) on üks koodirida, mitte prompti ümberkirjutamine ja uus eval,
3. raamatupidaja näeb CSV-s iga rea **selgitust**: miks just see käsitlus.

### Õppetund: „400 Schema is too complex“

Esimene versioon lisas skeemi 4 uut välja. Selle järel kukkusid **kõik** päringud veaga
`400 Schema is too complex`. Struktureeritud väljundi skeem kompileeritakse API poolel grammatikaks,
mis piirab mudeli väljundit. Iga **valikuline** (C#-is nullable) väli teeb grammatika suuremaks.
Anthropicu dokumentatsioonis on piirid ühe päringu peale kokku: 24 valikulist parameetrit ja
16 union-tüüpi parameetrit. Grammatika suurusel on ka sisemine piir, mis võib täis saada juba enne neid.

Lahendus ei olnud lisada veel üks katse-eksitus kordus, vaid **küsida mudelilt vähem**:

- `DueDate`, `BuyerVatNumber` – koodis polnud kasutust → eemaldatud,
- `VatRate` – arvutatakse summadest (`VatCsv.Rate`), mudelilt pole vaja küsida,
- `Notes` – kohustuslik tekst (`""` kui pole midagi), mitte nullable.

Nüüd on valikulisi välju 12. `SchemaBudgetTests` jälgib, et nende arv ei kasvaks märkamatult.
**Iga väli, mida mudelilt küsid, maksab:** tokenid, latentsus, skeemi keerukus ja eksimisvõimalus.
Küsi ainult seda, mida kood päriselt kasutab.

## Müügiarved

KMD on **müügi KM miinus ostu KM**. Müügiarved saadad sa ise Gmailist, seega otsib programm nüüd ka
kaustast **Saadetud**. Arve suuna otsustab kood (`InvoiceFilter.MatchSeller`):

- **müüja registrikood on meie** (või nimi, kui koodi pole) → müügiarve,
- muidu ostuarve nagu enne (ostja peab olema meie).

Samad reeglid kehtivad registrikoodi eelistamise kohta: „Bilderman grupp OÜ“ **teise** registrikoodiga
müüjana ei ole meie müük.

Müügiarve käibemaks (`VatClassifier.ClassifySale`):

| Arvel KM | Käsitlus |
|---|---|
| on | **Müük KM-iga** → käibemaks tasumisele |
| pole | **Müük KM-ita** → 0% käive (välismaale) või maksuvaba – **kontrolli** |

Ostja riiki skeem ei küsi (valikuliste väljade eelarve!). Kui hakkad müüma EL-i ettevõtetele,
on see järgmine fakt, mille mudelilt küsida – ja siis tuleb ka mõni muu väli eemaldada või kohustuslikuks teha.

Kiri raamatupidajale on nüüd kahes osas (ostuarved, müügiarved) ja CSV-s on veerg **Liik**.

## 3. Mida raamatupidaja saab

Kirjas on lisaks arvete tabelile käibemaksu kokkuvõte käsitluse ja valuuta kaupa.
Manuses on `kaibemaks-2026-11.csv`, kus on üks rida arve kohta:

`Kuupäev; Tarnija; Riik; Reg.kood; KMKR; Arve nr; … ; KM käsitlus; Sisendkäibemaks; Pöördmaksustatav KM; Kontrolli; Selgitus; Fail`

- Eesti Excel avab faili topeltklõpsuga õigesti (semikoolon, kümnendkoma, UTF-8 BOM).
- Veerg **Fail** on sama nimi, mis PDF-manusel, nii et rea ja arve saab omavahel siduda.
- Veerus **Kontrolli = JAH** on read, mida kood ei osanud kindlalt otsustada.
- Tarnija nimi, mis algab `=`-ga, ei käivitu Excelis valemina (CSV injection). Vaata `VatCsv.Escape`.

**Küsi raamatupidajalt**, kas see formaat sobib. Võib-olla tahab ta veerge teises järjekorras või
importfaili oma tarkvara jaoks (Merit, SimplBooks …). See oleks hea järgmine samm.

## 4. Käivitamine

Samad käsud nagu 2. etapis. Uus info tuleb väljundisse ja kirja ise:

```powershell
dotnet run --project src/InvoiceCollector.Cli -- extract evals/invoices/arve-el-poordmaks.pdf
dotnet run --project src/InvoiceCollector.Cli -- eval --repeat 3
dotnet run --project src/InvoiceCollector.Cli -- collect --dry-run
```

Evalis on uued väljad: `supplierCountry` ja `vatTreatment`. `vatTreatment` kontrollib **mudelit ja koodi koos**.
Kui see kukub, vaata kõigepealt, kumb eksis: kas mudel luges fakti valesti või on reegel vale.

## 5. Harjutused

### 🧩 3.1 Sõiduauto 50%
Sõiduautoga seotud kuludelt (kütus, remont, liising) arvatakse sisendkäibemaksust üldjuhul maha 50%.
1. Lisa `InvoiceExtraction`-isse fakt, mida mudel saab arvelt lugeda. Näiteks `bool VehicleRelated`
   (kirjelduses: kütus, autoremont, rehvid, liising). Tee see **kohustuslikuks** (mitte `bool?`), siis ei kasva
   valikuliste väljade arv (vt `SchemaBudgetTests`).
2. Lisa reegel `VatClassifier.Classify`-sse (koht on märgitud): sisendkäibemaks × 0,5 ja selgitus.
3. Lisa test `VatClassifierTests`-i.
4. Lisa `tools/make_eval_invoices.py`-sse tanklaarve ja `expected.json`-isse oodatud käsitlus.

Mõtle: miks on parem lasta mudelil lugeda „kas see on autokulu“, aga 50% arvutada koodis?

### 🧩 3.2 Valuutakurss
USD-arve vajab euro summat. Kasuta Euroopa Keskpanga päevakurssi arve kuupäeval.
Lisa `IExchangeRates` liides ja teosta see (EKP avaldab kursid avalikult XML-ina).
Testides kasuta võlts-kursse, mitte võrku. Kuhu see sobib: kas `VatClassifier`-isse või eraldi sammuks?

### 🧩 3.3 Müügiarved
KMD teine pool. Kust tulevad sinu müügiarved? Gmaili saadetud kirjadest (`in:sent`) või arveldustarkvara API-st?
Joonista enne koodi kirjutamist töövoog paberile.
