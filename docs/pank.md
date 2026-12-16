# Pank: pangaread selgeks ja e-arveldajasse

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

## Kontrollid kuu lõpus

Palgamakse, TSD ja KMD arvutusi programm ei tee: palga TSD tekib LHV makseliigiga „Palgamakse“, KMD esitatakse
e-arveldajast. Kuu kontroll hoiatab ainult asjade eest, mis teeksid need andmed valeks:

- töölepinguga töötajale pole kuu jooksul palka makstud → sotsiaalmaks kuumääralt tuleb siiski deklareerida;
- kuluhüvitis ilma arveta (muidu erisoodustus);
- isikliku ostu arve oleks sisendkäibemaksuna KMD-s;
- omanik võlgneb firmale (äriseadustik § 159: osaühing ei anna laenu üle 5% osanikule);
- dividend, erisoodustus ja km-hüvitis: meeldetuletus, kus need e-MTA-s deklareeritakse.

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
