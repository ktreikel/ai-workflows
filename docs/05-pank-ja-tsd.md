# 5. Pank, palk ja TSD: masin teeb, inimene kontrollib

Eesmärk: kuu lõpus on tüütu töö tehtud ja inimesele jääb ainult kontroll. Iga otsus, mida kood kindlalt teha ei saa,
muutub küsimuseks, mitte oletuseks.

## Pangaväljavõte

Eesti pangad annavad väljavõtte ISO 20022 **camt.053** XML-ina (LHV „XML“ = 001.02, „XML (uus)“ = 001.08).
`Camt053Reader` loeb elemente nime järgi (nimeruum ei loe), jätab välja kirjendamata read (`Sts` ≠ `BOOK`) ja
kasutab panga viidet (`AcctSvcrRef`), et sama rida teist korda ei tekiks. DTD on keelatud.

`BankMatcher` reeglid järjekorras:

1. oma konto või oma firma nimi → ülekanne oma kontode vahel;
2. Maksu- ja Tolliamet → maksud;
3. arve: **summa sendi pealt** + kas **arve number** selgituses või **tarnija nimi** (täpitähed, suurtähed ja „OÜ/AS“ ei loe),
   makse 20 päeva enne kuni 90 päeva pärast arvet; kaks võrdset kandidaati → ei seo, küsib;
4. inimene (IBAN või nimi) → laekumine = omaniku laen, väljamaks = küsib (palk? dividend? …); sama summa nagu arvel → kuluhüvitis?;
5. panga teenustasu (`CHRG` või „kuutasu“ jne);
6. laekumine selgitusega „intress“ → intress (kindel, kui teine pool on pank ise).

Kood **pakub**, inimene **kinnitab**. TSD arvutusse lähevad ainult kinnitatud read.

Laekumiste liigid on eraldi, sest neil on eri tähendus: **oma kontode vahel** (ei ole tulu), **intress**,
**tagastus tarnijalt** (KM-iga ostu puhul on vaja kreeditarvet) ja **muu tulu** (toetus, kindlustushüvitis).
Muu tulu, tagastus ja kulu ilma arveta vajavad märkust; muu tulu ja tagastus kinnitatakse alati ükshaaval.

## Maksud (`EstonianPayroll`)

| | 2026 | 2027 |
|---|---|---|
| Tulumaks | 22% | 22% |
| Sotsiaalmaks / miinimumi kuumäär | 33% / 886 € | 33% / 946 € |
| Töötuskindlustus töötaja / tööandja | 1,6% / 0,8% | 1,6% / 0,8% |
| Maksuvaba tulu | kuni 700 € kuus | kuni 700 € kuus |
| Isikliku auto hüvitis | 0,50 €/km, kuni 550 € kuus | sama |

Allikas: MTA „Maksumuudatused 2026. aastal“ ja „Maksumuudatused 2027. aastal“. Tundmatu aasta → programm keeldub, mitte ei arva.

- Tööleping: II sammas ja töötuskindlustus brutost; tulumaks (bruto − II s − TK − maksuvaba tulu) × 22%; sotsiaalmaks vähemalt kuumääralt.
- Juhatuse liige: töötuskindlustust ega sotsiaalmaksu miinimumi pole.
- Erisoodustus: tulumaks hind × 22/78, sotsiaalmaks (hind + tulumaks) × 33% (TSD lisa 4; auto hüvitis üle piiri kood 4030).
- Dividend: 22/78 väljamakstud summalt (TSD lisa 7).
- `GrossFromNet`: kui pangas on ainult netopalk, leiab programm bruto ja pakub selle.

Testid kontrollivad MTA juhendite näiteid (600 € palk alla miinimumi, 190 kW auto, 6000 € laen, 1500 km).

## TSD esitamine

Alates oktoobrist 2026 asendas TSD lisad 1 ja 2 e-MTA vaade „Väljamaksed“ (fail XBRL GL või CSV kuni 2027 lõpuni, või X-tee).
X-tee vajab turvaserveri teenusepakkujat, mis ühe inimese firmale on liiga kallis. Rakendus näitab iga väljamakse andmed
(isikukood, liik, bruto, maksuvaba tulu, II sammas, kuupäev) ja kogusummad, mida e-MTA arvutusega võrrelda.
Failiekspordi jaoks on vaja MTA näidisfaile (`ncfailid.emta.ee`), mis pole siit keskkonnast kättesaadavad.

## Kontrollid

- pangas makstud neto ≠ arvutatud neto; palk pangas, aga bruto sisestamata;
- töölepinguga töötajale pole palka makstud → sotsiaalmaksu miinimum võib kehtida;
- kuluhüvitis ilma arveta; km-hüvitis ilma sõidupäevikuta;
- isikliku ostu arve on KMD-s sisendkäibemaksuna;
- omanik võlgneb firmale (laen omanikule / isiklikud ostud);
- dividend: osanike otsus ja äriseadustik § 157.

## Autotäitmine: reeglid → ajalugu → AI → inimene

Iga pangarida läbib kolm kihti, igaühel oma silt (`reegel`, `ajalugu`, `AI`):

1. **Reeglid** (`BankMatcher`): arve summa + nimi/number, MTA, pangatasu, oma kontod, inimesed.
2. **Ajalugu** (`BankHistory`): sama IBAN, nimi või kaardimakse koht (kaupmehe esimene sõna) saab inimese varasema otsuse.
   Inimesele tehtud makse kordub ainult sama summa korral (palk vs dividend). Kui sellelt saajalt on varem olnud arve,
   aga nüüd pole → „arve puudu“.
3. **AI** (`BankAiClassifier`, nupp „Paku AI-ga“ või automaatselt pärast importi): ainult selgitamata read, korraga kuni 40.
   AI-le läheb teise poole nimi, selgitus, viide, summa ja kuupäev; **IBAN-e, isikukoode ega inimeste nimesid ei saadeta**
   (sildid P1 = omanik). AI ei seo arveid. Kood kontrollib vastuse: suunaga sobimatu liik, olematu inimene või rida → ignoreeritakse.

**Hoiatused** (kood): topeltmakse (sama summa samale saajale 7 päeva jooksul), tavalisest erinev summa (mediaanist > 30% ja > 10 €),
uus saaja ≥ 200 €, AI pole kindel, võimalik isiklik ost, ebakindel reegel. „Kinnita märkimata“ kinnitab ainult hoiatuseta
pakkumised; hoiatusega rida kinnitab inimene ükshaaval (siis hoiatus kustub).

Sama põhimõte e-arveldaja kulukontodel: AI pakub tarnijale ostuartikli ainult e-arveldaja loendist, kindlad saab kinnitada
korraga, valik jääb tarnija kaupa meelde.
