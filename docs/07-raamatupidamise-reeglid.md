# 7. Raamatupidamise reeglid: mida programm teeb ja miks

Seis: 16.12.2026. Kirjutatud raamatupidajale ülevaatamiseks; iga reegel on koodis ja testitud.

Arved on mikroettevõtjale mõeldud programm, mis teeb kuu raamatupidamise eeltöö ära ja jätab inimesele kontrolli. Pearaamat, majandusaasta aruanne ja deklaratsioonide esitamine jäävad RIK-i e-arveldajasse ja e-MTA-sse. See dokument kirjeldab, milliseid reegleid programm rakendab. See ei ole maksunõustamine: vastutus deklaratsioonide õigsuse eest jääb ettevõttele.

## Eesmärk ja tööjaotus

Programm otsustab ainult seal, kus reegel on üheselt kindel. Kõik muu jääb pakkumiseks, mille inimene kinnitab.

| Kes | Mida teeb |
| --- | --- |
| Arved-programm (kasutaja arvutis) | Toob arved postist (Gmail, Outlook) ja failidest, loeb e-arved ja PDF-id, arvutab käibemaksu ja valuutakursid, seob pangaread arvetega, arvutab palgamaksud ja TSD summad, näitab kuu kontrollnimekirja, saadab kinnitatud andmed e-arveldajasse |
| Inimene (ettevõtja) | Kinnitab arved ja pangaread, otsustab kahtlased juhtumid (isiklik ost, laen, dividend), esitab deklaratsioonid, vastutab andmete õigsuse eest |
| RIK-i e-arveldaja | Pearaamat ja kanded, kontoplaan, müügiarved ja e-arvete saatmine, palgaarvestuse kanded, majandusaasta aruanne |
| e-MTA | KMD ja TSD esitamine (fail või käsitsi sisestus) |

Programm ei saada kunagi ise e-kirju ega deklaratsioone. Raamatupidajale minev kiri koostatakse mustandina ja selle saadab inimene.

## Kuu töövoog

Üks kuu läbib kaheksa sammu; inimese töö on sammudes 3, 5 ja 8 kinnitamine.

1. **Arved sisse.** Programm otsib postkastist valitud perioodi ja märksõnade järgi PDF- ja XML-manused ning võtab vastu ka lohistatud failid.
2. **Arved loetakse.** E-arve XML loetakse koodiga, PDF AI-ga. Topeltarved märgitakse, välisvaluuta teisendatakse eurodeks.
3. **Inimene kinnitab arved.** Vajadusel parandab summa, käibemaksu või KMD kuu.
4. **Pangaväljavõte sisse.** LHV (ja teiste pankade) ISO 20022 XML-väljavõte; iga rida seotakse arve, maksu, pangatasu või inimesega.
5. **Inimene kinnitab pangaread.** Hoiatuseta pakkumised korraga, hoiatusega read ükshaaval.
6. **Palk ja TSD.** Programm arvutab palgamaksud, dividendi ja erisoodustuste maksud ning kontrollib, et pangas makstud neto klapib.
7. **e-arveldajasse.** Kinnitatud ostuarved (koos failiga) ja pangaread saadetakse e-arveldajasse, kus tekivad kanded.
8. **Kuu sulgemine.** Kontrollnimekiri näitab, mis on tegemata, ning KMD ja TSD summad ja tähtajad; deklaratsioonid esitab inimene.

## Arvete sisselugemine

E-arve loetakse koodiga täpselt; PDF-ist loeb andmed AI, aga otsused (kas on arve, käibemaksu käsitlus, topelt) teeb kood ja kinnitab inimene.

| Allikas | Kuidas loetakse |
| --- | --- |
| E-arve XML (UBL, CII, Eesti e-arve standard EVS 923) | Kood, ilma AI-ta |
| PDF, mille sees on e-arve (Factur-X) | Kood loeb sisemise XML-i |
| Tavaline PDF | AI (Claude, OpenAI või ettevõtte oma mudeliserver) loeb tarnija, ostja, numbri, kuupäeva, valuuta, neto, KM ja kogusumma |
| Postkast | Gmail või Outlook: ainult PDF- ja XML-manused valitud perioodist ja märksõnadega; õigus ainult lugeda ja mustandit teha |

**Ost või müük** määratakse registrikoodi järgi: kui ostjaks on ettevõte ise, on tegu ostuarvega, kui müüjaks, siis müügiarvega.

**Topeltarved.** Võti on suund + tarnija + normaliseeritud arve number. Topelt jääb kuu kokkuvõttest välja ja kasutajale näidatakse hoiatust. Kui sama arve tuleb hiljem e-arvena, asendab see AI-ga loetud kinnitamata versiooni.

**KMD kuu.** Käibe kuupäeva kuu: tarne või teenuse osutamise päev, perioodi eest esitatud arvel perioodi lõpp (KMS § 11 lg 1). Käibe kuupäeva loeb e-arvelt kood ja PDF-ilt AI; kui arvel seda pole, kasutatakse arve kuupäeva. Postiga tulnud ostuarve, mis saabus pärast selle kuu KMD tähtaega, läheb saabumise kuusse (KMS § 31 lg 9). Arve lehel on näha, miks kuu valiti, ja inimene saab selle muuta.

**Mis ei ole arve** (pakkumine, meeldetuletus, kviitung ilma arve andmeteta) – AI märgib dokumendi tüübi, kood jätab selle arvestusest välja.

## Käibemaks

Programm määrab iga arve käibemaksu käsitluse tarnija riigi ja arvel oleva KM summa järgi. See on soovitus: KMD ridadele kannab summad raamatupidaja või e-arveldaja.

| Olukord arvel | Programmi käsitlus |
| --- | --- |
| Eesti tarnija, KM-iga | Sisendkäibemaks arvel oleva summa järgi |
| Eesti tarnija, KM-ita | Midagi deklareerida pole (tarnija pole KMKR või maksuvaba käive) |
| Eesti tarnija, arvel mainitud pöördmaksustamine | Erijuhtum (kinnisasi, metall) – ei otsusta, märgib üle vaatamiseks |
| EL tarnija, KM-ita | Pöördmaksustamine: KM arvutatakse juurde ja arvatakse sisendina maha |
| EL-i väline tarnija, KM-ita | Teenuse pöördmaksustamine samamoodi; kauba import käib tolli kaudu |
| Välismaa tarnija lisas oma riigi KM-i | Eestis maha ei arvata, märgib üle vaatamiseks |
| Tarnija riik või KM summa pole selge | Ei otsusta, märgib üle vaatamiseks |
| Meie müügiarve KM-iga | Käibemaks tasumisele |
| Meie müügiarve KM-ita | 0% käive välismaale või maksuvaba – märgib üle vaatamiseks |

**Määr.** Pöördmaksustamisel 22% kuni 30.06.2025 ja 24% alates 01.07.2025, arve kuupäeva järgi. Arvel oleva KM-iga arvetel kasutatakse arvel olevat summat.

**Välisvaluuta.** Summad teisendatakse eurodeks Euroopa Keskpanga kursiga (EKP andmeportaal), mis kehtib arve kuupäeval; nädalavahetusel ja pühadel võetakse viimane avaldatud kurss. Kurss = „1 EUR = X valuutat“, summa eurodes = summa / kurss, ümardatud sendini. Algne summa ja kurss kirjutatakse selgitusse. Alus: EMTA juhend (KM arvestamisel EKP euro kurss KMS § 11 järgi määratud päeval).

## Pangaväljavõte

Iga pangarida saab pakkumise kolmest kihist järjest; arvutusse (TSD, omaniku saldo, e-arveldaja) lähevad ainult inimese kinnitatud read.

1. **Reeglid.** Arvega seotakse ainult siis, kui summa klapib sendi pealt ja selgituses on arve number või tarnija nimi; makse võib olla 20 päeva enne kuni 90 päeva pärast arvet. Kaks võrdselt sobivat arvet → ei seo, küsib. Lisaks tuntakse ära Maksu- ja Tolliamet, pangatasu, oma kontode vaheline ülekanne ja inimeste (töötaja, omanik) kontod.
2. **Varasemad otsused.** Sama IBAN, nimi või kaardimakse koht saab inimese eelmise otsuse. Inimesele tehtud makse kordub ainult sama summa korral (palk ja dividend ei segune). Kui saajalt on varem tulnud arve, aga nüüd pole, märgitakse „arve puudu“.
3. **AI** (valikuline). Ainult selgitamata ridadele pakub AI liigi ja lühikese põhjenduse. Arveid AI ei seo. Kood lükkab tagasi suunaga sobimatu liigi või olematu inimese.

| Liik | Tähendus | Kuhu läheb |
| --- | --- | --- |
| Ostuarve / müügiarve | Arve tasumine või laekumine | Seotakse arvega |
| Maksud | Makse MTA-le või tagastus | Ettemaksukonto |
| Pangatasu | Panga teenustasu, dokument on väljavõte | Kulu |
| Kulu ilma arveta | Riigilõiv, parkimisautomaat jms | Kulu, märkus kohustuslik |
| Palk | Netopalk töötajale | TSD kontroll |
| Dividend | Väljamakse osanikule | TSD lisa 7 |
| Kuluhüvitis | Firma kulu, mille inimene maksis ise; seotakse firma nimel arvega | Arve tasumine |
| Km-hüvitis | Isikliku auto hüvitis sõidupäeviku järgi | TSD (üle piiri lisa 4) |
| Omaniku laen | Laen omanikult või omanikule, tagasimaksed | Omaniku arvelduskonto saldo |
| Isiklik, maksan tagasi | Isiklik ost firma kaardiga | Omaniku võlg firmale |
| Isiklik, erisoodustus | Isiklik ost, mida tagasi ei maksta | TSD lisa 4 |
| Oma kontode vahel | Ülekanne firma enda kontode vahel | Ei ole tulu; kirjendatakse e-arveldajas |
| Intress | Intress pangalt või antud laenult | Intressitulu konto |
| Tagastus tarnijalt | Raha tagasi tagastatud ostu või ülemakse eest; KM-iga ostu puhul on vaja kreeditarvet | Valitud konto, märkus kohustuslik, kinnitatakse ükshaaval |
| Muu tulu | Toetus, kindlustushüvitis jms, mis pole müük, laen, intress ega tagastus | Valitud konto, märkus kohustuslik, kinnitatakse ükshaaval |

**Hoiatused**, mille korral rida ei kinnitu koos teistega:

- sama summa samale saajale 7 päeva jooksul mitu korda (topeltmakse?);
- summa erineb sama saaja tavalisest üle 30% ja üle 10 €;
- uus saaja, väljaminek vähemalt 200 €;
- AI pole kindel või pakub isiklikku ostu (tagasimakse või erisoodustus on alati inimese otsus);
- reegel pole kindel (nt kuluhüvitis summa järgi, laekumine omanikult).

## Palk, dividend, erisoodustused ja TSD

TSD arvutatakse kassapõhiselt: kuusse läheb see, mis sel kuul pangast välja maksti. Programm arvutab ja kontrollib; TSD sisestab ja kinnitab e-MTA-s inimene.

| Määr | 2026 | 2027 |
| --- | --- | --- |
| Tulumaks | 22% | 22% |
| Sotsiaalmaks | 33% | 33% |
| Sotsiaalmaksu miinimumi kuumäär | 886 € | 946 € |
| Töötuskindlustus töötaja / tööandja | 1,6% / 0,8% | 1,6% / 0,8% |
| Maksuvaba tulu (avalduse alusel) | kuni 700 € kuus | kuni 700 € kuus |
| Isikliku auto hüvitis | 0,50 €/km, kuni 550 € kuus | 0,50 €/km, kuni 550 € kuus |

Allikas: MTA „Maksumuudatused 2026. aastal“ ja „Maksumuudatused 2027. aastal“. Aasta, mille määrasid programmis pole (praegu 2028), annab vea, mitte ei arva.

**Töölepingu palk.** II sammas (0, 2, 4 või 6%) ja töötaja töötuskindlustus arvutatakse brutost; maksuvaba tulu rakendub ainult väljamakse ulatuses; sotsiaalmaks vähemalt miinimumi kuumäärast (välja arvatud märgitud erand, SMS § 2 lg 2). Juhatuse liikme tasul töötuskindlustust ega sotsiaalmaksu miinimumi pole.

```math
\text{tulumaks} = 0{,}22 \times \max\bigl(0,\ \text{bruto} - \text{II sammas} - \text{TK}_{\text{töötaja}} - \text{maksuvaba tulu}\bigr)
```

**Erisoodustus** (isiklik ost firma rahaga, km-hüvitis üle piiri): tulumaks = hind × 22/78, sotsiaalmaks = (hind + tulumaks) × 33%. **Dividend**: ettevõtte tulumaks = väljamakstud summa × 22/78, osanikult kinni ei peeta. Kõik summad ümardatakse sendini.

Testid kontrollivad MTA juhendite näiteid: 600 € palk alla miinimumi (sotsiaalmaks 292,38 €), 372,40 € erisoodustus (105,04 € + 157,56 €), 6000 € dividend (1692,31 €), 1500 km (550 € maksuvaba, 200 € erisoodustus).

**Kontrollid TSD lehel:**

- pangas makstud netopalk ≠ arvutatud neto (kui bruto puudub, pakub programm netost tagasi arvutatud bruto);
- töölepinguga töötajale pole palka makstud → sotsiaalmaks kuumääralt (2027: 946 € × 33% = 312,18 €) läheb TSD summasse ja TSD tuleb esitada; erand (nt palgata lapsehoolduspuhkus) märgitakse inimese juures;
- km-hüvitis ilma sõidupäevikuta → kogu summa loetakse erisoodustuseks;
- kuluhüvitis ilma firma nimel arveta;
- isikliku ostu arve on KMD-s sisendkäibemaksuna;
- omanik võlgneb firmale (laen omanikule või tagasi maksmata isiklikud ostud) → viga: äriseadustiku § 159 järgi ei tohi osaühing anda laenu osanikule, kellel on üle 5% osakapitalist;
- dividendi meeldetuletus: osanike otsus ja äriseadustik § 157.

**Esitamine.** Programm näitab iga väljamakse andmed e-MTA vaate „Väljamaksed“ jaoks (isikukood, väljamakse liik 10 töötasu korral, bruto, maksuvaba tulu, II sammas, väljamakse kuupäev), lisa 4 ja 7 summad ning tasumisele kuuluva kogusumma. TSD tähtaeg on järgmise kuu 10. kuupäev (nädalavahetusel järgmine esmaspäev; riigipühi ei arvestata). TSD faili (XBRL GL või CSV) programm veel ei tee.

## e-arveldajasse saatmine

Programm saadab e-arveldajasse ainult inimese kinnitatud ostuarved ja pangaread, igaühe üks kord; kanded teeb e-arveldaja ise. Ühendus käib e-arveldaja API kaudu ettevõtte loodud võtmega, millel on ainult ostuarvete, laekumiste/tasumiste, hankijate ja loendite õigused.

**Ostuarve.** Tarnija leitakse registrikoodi või nime järgi, puudumisel luuakse. Kulukonto (ostuartikkel) valitakse iga tarnija jaoks üks kord ja jäetakse meelde; AI võib pakkuda, inimene kinnitab. Üksikule arvele saab valida oma kulukonto või jagada arve ridadeks (neto, KM määr, KM, kulukonto). Ridade summa peab võrduma arve neto ja KM-iga. Mitme KM määraga e-arvel teeb programm read ise. Arvele lisatakse PDF või e-arve XML ja arve kinnitatakse.

| Arve käsitlus | e-arveldaja rida |
| --- | --- |
| Eesti, KM-iga | Määr summa järgi (24, 22, 13, 9 või 5%), KM konto 1510, KM artikkel 1 |
| Pöördmaksustamine | Määr 0%, pöördmaksustamise valik: teenus või kaup (tarnija kaupa) |
| KM-ita või välisriigi KM | Määr „-“, kogu summa kuluks |
| Ettevõte pole KMKR (e-arveldaja järgi) | Määr „-“, KM artikkel 11, kogu summa kuluks |
| Kreeditarve, käsitlus ebaselge, mitu KM määra ilma ridadeta | Ei saadeta – põhjus näidatakse |

Käibe kuupäev = arve KMD kuu kuupäev programmis. Välisvaluuta arvel antakse kaasa EKP kurss ja summad eurodes. Maksetähtaega arvelt praegu ei loeta (0 päeva).

**Pangarida.** Luuakse laekumine või tasumine ettevõtte pangakontole (IBAN-i järgi) ja seotakse:

- ostuarvega, kui see on juba e-arveldajas (koos sama tarnijaga);
- kontoga, mille inimene valib iga liigi jaoks üks kord. Soovitus standardkontoplaanist ainult siis, kui selline konto on olemas: 1516 ettemaksukonto (maksud), 2650 dividendivõlg, 2110 võlg omanikule (omaniku laen, kuluhüvitis, km-hüvitis).

Müügiarve laekumised ja oma kontode vahelised ülekanded tehakse e-arveldajas, sest müügiarved koostatakse seal.

**Demokeskkond.** RIK-i tingimuste järgi on demo andmed kõigile nähtavad, seega demosse päris andmeid ei saadeta – ainult väljamõeldud näidisarve. Proovikord demos: arve kinnitati, PDF lisati, kanne D 5355 / K 2310 100 € ja tasumine seoti arvega.

## Kuu sulgemise kontroll

Kuu lehe ülaosas olev kontrollnimekiri näitab, mis on veel tegemata. Kuu on valmis, kui kõik punktid on tehtud või pole vajalikud.

| Punkt | Tehtud, kui |
| --- | --- |
| Pangaväljavõte | Selle kuu väljavõte on laaditud |
| Pangaread selgitatud | Iga rida on kinnitatud ega ole selgitamata |
| Laekumised ja tasumised | Info: mitu kinnitatud arvet pangas veel ei paista (võib olla järgmise kuu makse) |
| Arved kinnitatud | Ülevaatust ootavaid ega topeltarveid pole |
| Käibedeklaratsioon (KMD) | Summa, tähtaeg järgmise kuu 20.; hoiatus, kui kurss puudub, KM vajab tähelepanu või sel kuul makstud arve on hilisema kuu KMD-s (ettemaks: käive tekib makse kuul). Ilma KMKR-ita pole vaja, aga välismaise KM-ita ostu korral hoiatab programm piiratud maksukohustuslase registreerimise kohustuse eest (KMS § 21) |
| TSD | Summa, tähtaeg järgmise kuu 10.; probleemid (nt neto ei klapi). Pole vaja ainult siis, kui väljamakseid, erisoodustusi ega töölepinguga töötajat pole; palgata kuul arvutatakse sotsiaalmaks kuumääralt |
| e-arveldaja | Kinnitatud ostuarved ja pangaread on e-arveldajas (kui ühendatud) |

All on maksejuhis: KMD ja TSD summa koos tähtajaga ning ettevõtte ettemaksukonto viitenumber (kontrollnumber kontrollitakse 7-3-1 meetodil). Tähtaeg nihkub nädalavahetuselt esmaspäevale; riigipühi programm ei arvesta.

## Andmekaitse ja turve

Kõik andmed (arved, pangaread, isikud) on kasutaja enda arvutis; välja läheb ainult see, mis on allpool nimetatud.

| Kuhu | Mis läheb | Mis ei lähe |
| --- | --- | --- |
| AI teenus (Claude, OpenAI või oma server) | Kogu arve PDF lugemiseks (sisaldab tarnija ja ostja nimesid, aadresse, sageli IBAN-e ja isiku nime); selgitamata pangaridade teise poole nimi, selgitus, viide, summa, kuupäev; tarnija nimi kulukonto pakkumiseks | Pangaridadelt IBAN-id ja registreeritud inimeste nimed (asemel silt „P1 = omanik“); isikukoodid; e-arvete sisu. Panga selgitustekstis võib siiski olla nimi või muu isikuandmeid |
| EKP andmeportaal | Valuutakood ja kuupäev | Ettevõtte andmed |
| e-arveldaja | Kinnitatud ostuarved, nende failid, kinnitatud pangaread | Isikukoodid, palgad |
| Postkast (Gmail, Outlook) | Ainult lugemine ja mustandi loomine; programm ei saada kirju | – |

API võtmed, postkasti ühendused ja isikukoodid hoitakse andmebaasis krüpteeritult (Windowsis DPAPI-ga kaitstud võtmega). e-arveldaja võtmel on ainult vajalikud õigused, mitte seadistuste muutmine ega käsitsi kanded.

**Pahatahtlik sisu dokumendis.** Arve või panga selgitus võib sisaldada AI-le suunatud juhiseid. Mudel tagastab ainult kindla kujuga andmed (summad, liik, kindlus), mida kood kontrollib: olematu inimene, arve või konto lükatakse tagasi ning midagi ei kinnitu ega lähe e-arveldajasse ilma inimeseta.

**Säilitamine.** Algdokumente tuleb säilitada 7 aastat. Programm hoiab arved ja väljavõtted kasutaja arvutis, kuid varukoopia tegemine on praegu kasutaja ülesanne; e-arveldajasse saadetud arved jäävad ka sinna.

## Piirangud ja avatud küsimused

Neid asju programm praegu ei tee; need jäävad e-arveldajasse või inimese teha:

- KMD ja TSD faili (XBRL GL või CSV) eksport; 2027. aasta andmepõhine KMD lisandub, kui MTA failikirjeldus on käes.
- Kreeditarved (saadetakse e-arveldajasse käsitsi).
- Sõiduautoga seotud kulude 50% sisendkäibemaksu piirang.
- Põhivara ja kulum, perioodiseerimine, aastalõpu kanded, majandusaasta aruanne (e-arveldajas).
- Töötamise register, riigipühad tähtaegades, arve maksetähtaeg.

Küsimused raamatupidajale (vastused ja parandused on oodatud GitHubi issue'na):

- [ ] Kas standardkontoplaani kontod 1510, 1516, 2110, 2310 ja 2650 vastavad meie e-arveldaja kontoplaanile?
- [ ] Kas pöördmaksustamisel piisab teenuse/kauba valikust tarnija kaupa?
- [ ] Isiklik ost firma kaardiga: kas vaikimisi „maksan tagasi“ (omaniku võlg) on õige lähekoht, ja millal tuleb see erisoodustuseks lugeda?
- [ ] Laen omanikule: programm näitab vea (ÄS § 159). Kas on vaja täpsemat reeglit väiksema kui 5% osaluse korral (intress, tagasimakse tähtaeg, maksustamine)?
- [ ] Km-hüvitis ilma sõidupäevikuta: programm loeb kogu summa erisoodustuseks. Kas see on õige tõlgendus?
- [ ] Palk ja TSD: kas kassapõhine arvestus (väljamakse kuu) ja palgata kuu sotsiaalmaksu kuumäär (väljamakse liik 10, väljamakse 0 €) on õigesti kajastatud?
- [ ] Kas müügiarvete koostamine e-arveldajas sobib meie töövooga?
