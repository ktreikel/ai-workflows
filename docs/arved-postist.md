# Arved postist raamatupidajale (Gmail)

**Eesmärk:** eelmise kuu ostuarved kogutakse Gmailist automaatselt kokku ja raamatupidajale
koostatakse kiri koos arvete ja kokkuvõttega. **Mustandina**: saadad selle ise.

```
Gmail ──► PDF-manused ──► Claude loeb PDF-i ──► InvoiceFilter ──► duplikaadid ──► Gmaili mustand
          (eelmine kuu    (InvoiceExtraction)   (KOOD otsustab:    eemaldatakse     (inimene vajutab
           + 10 päeva)                           meie? see kuu?                      „Saada“)
                                                 kuludokument?)
```

Põhimõtted:

- PDF-e loeb Claude (tekst + pilt, ka skännid);
- **tuvastamine ja otsustamine on lahus**: mudel loeb fakte, kood teeb ärireeglite järgi otsuse;
- Gmail API minimaalsete õigustega (OAuth);
- inimene jääb otsuse juurde (mustand, mitte saatmine; „vajab ülevaatust“ nimekiri).

---

## 1. Miks mudel ei otsusta, kas arve on „meie oma“

Keelemudel on piirjuhtumites ebajärjekindel. Siin oleks viga kallis:
eraisiku arve raamatupidajale või meie arve kaduma.

Seepärast:

| Mudel (`InvoiceExtraction`) | Kood (`InvoiceFilter`) |
|---|---|
| Mis dokument see on? (arve, pakkumine, meeldetuletus…) | Kas see on kuludokument? |
| Mis on ostja nimi ja registrikood? | Kas ostja oleme meie? (registrikood > nimi) |
| Mis on arve kuupäev? | Kas see kuulub sellesse kuusse? |
| Mis on summad? | Kas midagi on puudu → inimesele? |

Kood on **deterministlik ja testitav**: `InvoiceFilterTests` kontrollib iga reeglit ilma API-ta.
Prompt ei tea isegi, kes „meie“ oleme. Nii ei saa mudel kirjale „meeldida“ ega seda „aidata“.

**Registrikood võidab nime.** „Bildermann Ehitus OÜ“ on teine ettevõte. Nime võrdlus
(`NormalizeName`) on ainult siis, kui registrikoodi pole (nt välismaa SaaS-arved).

## 2. PDF Claude'ile

`ClaudeInvoiceExtractor.cs`:

```csharp
new DocumentBlockParam
{
    Source = new Base64PdfSource { Data = Convert.ToBase64String(document.Data) },
    Title = document.FileName,
},
new TextBlockParam { Text = InvoicePrompt.FormatContext(document) },
```

Claude näeb PDF-i nii tekstina kui ka iga lehe pildina, nii et ka tabelid, logod ja skännitud arved
on loetavad. Dokument on enne teksti: pikemate dokumentide puhul annab see paremaid tulemusi.

Kulu: üks lehekülg on umbes paar tuhat tokenit. Haikuga teeb see alla sendi arve kohta.

## 3. Kuu, mis ei lõpe kuu lõpus

Novembri arve võib tulla 3. detsembril. Seepärast:

- otsitakse kirju **perioodi algusest kuni 10 päeva pärast lõppu** (`GraceDays`),
- perioodi kuuluvuse otsustab **arve kuupäev**, mitte kirja saabumise aeg,
- kui arve kuupäeva ei leitud, kasutatakse saabumise päeva ja arve läheb **ülevaatusele**.

Käivita `collect` seega **kuu 10.–11. kuupäeval**. Kui käivitad varem, võivad hilinenud arved puududa.

## 4. Duplikaadid

Sama arve võib tulla mitu korda (edasisaadetud kiri, korduv saatmine). `Deduplicator`:

- sama fail (SHA-256) → duplikaat,
- sama tarnija + arve number → duplikaat (alles jääb varasem).

Meeldetuletust filter juba ei lisa, sest see viitab olemasolevale arvele.

---

## 5. Google'i seadistus (üks kord)

1. Ava https://console.cloud.google.com ja loo uus projekt, nt **bilderman-arved**.
2. **APIs & Services → Library** → otsi **Gmail API** → **Enable**.
3. **OAuth consent screen** (Google Auth Platform):
   - User type / Audience: **External**
   - App name: nt „Bilderman arvete koguja“, support e-post: sinu Gmail
   - **Test users → lisa oma Gmaili aadress**
4. **Clients → Create client → Desktop app** → **Download JSON**.
   Salvesta see faili `secrets/google-client.json` (kaust `secrets/` on `.gitignore`'is).
5. Kopeeri `invoice-collector.example.json` → `invoice-collector.json` ja kirjuta raamatupidaja e-post.

Esimesel käivitamisel avaneb brauser. Google ütleb „Google hasn't verified this app“. See on
normaalne, sest tegu on sinu enda rakendusega. Vali **Continue**. Token salvestatakse kausta `secrets/google-token/`.

> **Testimisrežiimis** (Testing) aegub Google'i token 7 päeva pärast ja brauser küsib uuesti
> sisselogimist. Kord kuus käivitatava tööriista puhul ei sega see.

**Õigused:** `gmail.readonly` (lugemine) ja `gmail.compose` (mustandid). Kood ei kustuta ega saada midagi.
`secrets/` kausta sisu on sama tundlik kui parool.

## 6. Käivitamine

```powershell
# üks PDF – vaata, mida mudel loeb
dotnet run --project src/InvoiceCollector.Cli -- extract evals/invoices/arve-tarnija.pdf

# eval 10 näidisdokumendiga
dotnet run --project src/InvoiceCollector.Cli -- eval --repeat 3

# päris postkast, ilma mustandita: kiri salvestatakse out/arved-2026-11.eml
dotnet run --project src/InvoiceCollector.Cli -- collect --dry-run

# päris mustand Gmaili
dotnet run --project src/InvoiceCollector.Cli -- collect
dotnet run --project src/InvoiceCollector.Cli -- collect --month 2026-11
```

Väljund näitab kolme nimekirja koos **põhjusega**: lisatud, vajab sinu otsust ja välja jäetud.
Vaata esimestel kuudel ka välja jäetud nimekiri üle. Nii saad teada, kas filter on liiga range.

---
