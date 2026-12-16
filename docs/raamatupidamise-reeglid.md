# Raamatupidamise reeglid: mida programm teeb ja miks

Seis: 16.12.2026. Kirjutatud raamatupidajale ülevaatamiseks; iga reegel on koodis ja testitud.

Arved on mikroettevõtjale mõeldud programm, mis teeb kuu raamatupidamise eeltöö ära ja jätab inimesele kontrolli. Pearaamat, majandusaasta aruanne ja deklaratsioonide esitamine jäävad RIK-i e-arveldajasse ja e-MTA-sse. See dokument kirjeldab, milliseid reegleid programm rakendab. See ei ole maksunõustamine: vastutus deklaratsioonide õigsuse eest jääb ettevõttele.

## Eesmärk ja tööjaotus

Programm otsustab ainult seal, kus reegel on üheselt kindel. Kõik muu jääb pakkumiseks, mille inimene kinnitab.

| Kes | Mida teeb |
| --- | --- |
| Arved-programm (kasutaja arvutis) | Toob arved postist (Gmail, Outlook) ja failidest, loeb e-arved ja PDF-id, määrab käibemaksu käsitluse, KMD kuu ja valuutakursi, seob pangaread arvete ja inimestega, näitab kuu kontrollnimekirja, saadab kinnitatud andmed e-arveldajasse |
| Inimene (ettevõtja) | Kinnitab arved ja pangaread, otsustab kahtlased juhtumid (isiklik ost, laen, dividend), esitab deklaratsioonid, vastutab andmete õigsuse eest |
| RIK-i e-arveldaja | Pearaamat ja kanded, kontoplaan, müügiarved ja e-arvete saatmine, KMD koostamine ja esitamine, majandusaasta aruanne |
| LHV / e-MTA | Palgamakse makseliigiga „Palgamakse“ → TSD tekib e-MTA-s; dividend ja erisoodustus deklareeritakse e-MTA-s |

Programm ei saada e-kirju ega koosta deklaratsioone; postkasti õigus on ainult lugemiseks.

## Kuu töövoog

Üks kuu läbib seitse sammu; inimese töö on sammudes 3, 5 ja 7.

1. **Arved sisse.** Programm otsib postkastist valitud perioodi ja märksõnade järgi PDF- ja XML-manused ning võtab vastu ka lohistatud failid.
2. **Arved loetakse.** E-arve XML loetakse koodiga, PDF AI-ga. Topeltarved märgitakse, välisvaluuta teisendatakse eurodeks.
3. **Inimene kinnitab arved.** Vajadusel parandab summa, käibemaksu või KMD kuu.
4. **Pangaväljavõte sisse.** LHV (ja teiste pankade) ISO 20022 XML-väljavõte; iga rida seotakse arve, maksu, pangatasu või inimesega.
5. **Inimene kinnitab pangaread.** Hoiatuseta pakkumised korraga, hoiatusega read ükshaaval.
6. **e-arveldajasse.** Kinnitatud ostuarved (koos failiga) ja pangaread saadetakse e-arveldajasse, kus tekivad kanded.
7. **Kuu kontroll ja deklaratsioonid.** Kontrollnimekiri näitab, mis on tegemata; KMD esitab inimene e-arveldajast.

## Arvete sisselugemine

E-arve loetakse koodiga täpselt; PDF-ist loeb andmed AI, aga otsused (kas on arve, käibemaksu käsitlus, topelt) teeb kood ja kinnitab inimene.

| Allikas | Kuidas loetakse |
| --- | --- |
| E-arve XML (UBL, CII, Eesti e-arve standard EVS 923) | Kood, ilma AI-ta |
| PDF, mille sees on e-arve (Factur-X) | Kood loeb sisemise XML-i |
| Tavaline PDF | AI (Claude, OpenAI või ettevõtte oma mudeliserver) loeb tarnija, ostja, numbri, kuupäeva, valuuta, neto, KM ja kogusumma |
| Postkast | Gmail või Outlook: ainult PDF- ja XML-manused valitud perioodist ja märksõnadega; õigus ainult lugeda |

**Ost või müük** määratakse registrikoodi järgi: kui ostjaks on ettevõte ise, on tegu ostuarvega, kui müüjaks, siis müügiarvega.

**Topeltarved.** Võti on suund + tarnija + normaliseeritud arve number. Topelt jääb kuu kokkuvõttest välja ja kasutajale näidatakse hoiatust. Kui sama arve tuleb hiljem e-arvena, asendab see AI-ga loetud kinnitamata versiooni.

**KMD kuu.** Käibe kuupäeva kuu: tarne või teenuse osutamise päev, perioodi eest esitatud arvel perioodi lõpp (KMS § 11 lg 1). Käibe kuupäeva loeb e-arvelt kood ja PDF-ilt AI; kui arvel seda pole, kasutatakse arve kuupäeva. Postiga tulnud ostuarve, mis saabus pärast selle kuu KMD tähtaega, läheb saabumise kuusse (KMS § 31 lg 9). Arve lehel on näha, miks kuu valiti, ja inimene saab selle muuta.

**Mis ei ole arve** (pakkumine, meeldetuletus, kviitung ilma arve andmeteta) – AI märgib dokumendi tüübi, kood jätab selle arvestusest välja.

## Käibemaks

Programm määrab iga arve käibemaksu käsitluse tarnija riigi ja arvel oleva KM summa järgi. See on soovitus, mis läheb arvega e-arveldajasse; KMD koostab e-arveldaja.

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

Iga pangarida saab pakkumise kolmest kihist järjest; kontrollidesse (omaniku saldo, kuu kontroll) ja e-arveldajasse lähevad ainult inimese kinnitatud read.

1. **Reeglid.** Arvega seotakse ainult siis, kui summa klapib sendi pealt ja selgituses on arve number või tarnija nimi; makse võib olla 20 päeva enne kuni 90 päeva pärast arvet. Kaks võrdselt sobivat arvet → ei seo, küsib. Lisaks tuntakse ära Maksu- ja Tolliamet, pangatasu, oma kontode vaheline ülekanne ja inimeste (töötaja, omanik) kontod.
2. **Varasemad otsused.** Sama IBAN, nimi või kaardimakse koht saab inimese eelmise otsuse. Inimesele tehtud makse kordub ainult sama summa korral (palk ja dividend ei segune). Kui saajalt on varem tulnud arve, aga nüüd pole, märgitakse „arve puudu“.
3. **AI** (valikuline). Ainult selgitamata ridadele pakub AI liigi ja lühikese põhjenduse. Arveid AI ei seo. Kood lükkab tagasi suunaga sobimatu liigi või olematu inimese.

| Liik | Tähendus | Kuhu läheb |
| --- | --- | --- |
| Ostuarve / müügiarve | Arve tasumine või laekumine | Seotakse arvega |
| Maksud | Makse MTA-le või tagastus | Ettemaksukonto |
| Pangatasu | Panga teenustasu, dokument on väljavõte | Kulu |
| Kulu ilma arveta | Riigilõiv, parkimisautomaat jms | Kulu, märkus kohustuslik |
| Palk | Netopalk töötajale | Valitud konto (TSD tekib LHV palgamaksega) |
| Dividend | Väljamakse osanikule | Dividendivõlg; deklareeritakse TSD lisal 7 |
| Kuluhüvitis | Firma kulu, mille inimene maksis ise; seotakse firma nimel arvega | Arve tasumine |
| Km-hüvitis | Isikliku auto hüvitis sõidupäeviku järgi | Valitud konto; üle piiri TSD lisa 4 |
| Omaniku laen | Laen omanikult või omanikule, tagasimaksed | Omaniku arvelduskonto saldo |
| Isiklik, maksan tagasi | Isiklik ost firma kaardiga | Omaniku võlg firmale |
| Isiklik, erisoodustus | Isiklik ost, mida tagasi ei maksta | Valitud konto; TSD lisa 4 |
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

## Palk, dividend ja muud maksed inimestele

Palgamakse, TSD ja dividendi tulumaksu programm ei arvuta. Palk makstakse LHV internetipangas makseliigiga „Palgamakse“, mille andmetest tekib TSD e-MTA-s ise; dividend ja erisoodustus deklareeritakse e-MTA-s (TSD lisa 7 ja 4). Programm seob pangaread inimestega ja hoiatab kuu kontrollis:

- töölepinguga töötajale pole kuu jooksul palka makstud → sotsiaalmaks kuumääralt tuleb siiski deklareerida ja tasuda (erand märgitakse inimese juures);
- kuluhüvitis ilma firma nimel arveta → muidu erisoodustus;
- isikliku ostu arve oleks KMD-s sisendkäibemaksuna;
- omanik võlgneb firmale → äriseadustiku § 159 järgi ei tohi osaühing anda laenu osanikule, kellel on üle 5% osakapitalist;
- dividend, erisoodustus ja km-hüvitis → meeldetuletus, kus need deklareeritakse (km-hüvitis on maksuvaba ainult sõidupäevikuga ja kuni 550 € kuus).

Isikukoode ega palgaandmeid programm ei hoia.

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
| Käibemaksu andmed | Hoiatus, kui kurss puudub, KM vajab tähelepanu, makse oli enne arve KMD kuud (ettemaks) või isikliku ostu KM läheks maha. Muidu: KMD esitad e-arveldajast, tähtaeg järgmise kuu 20. |
| Inimestele tehtud maksed | Hoiatused: palgata töötaja (sotsiaalmaksu miinimum), kuluhüvitis ilma arveta, omaniku võlg (ÄS § 159); meeldetuletused dividendi, erisoodustuse ja km-hüvitise kohta |
| e-arveldaja | Kinnitatud ostuarved ja pangaread on e-arveldajas (kui ühendatud) |


## Andmekaitse ja turve

Kõik andmed (arved, pangaread, isikud) on kasutaja enda arvutis; välja läheb ainult see, mis on allpool nimetatud.

| Kuhu | Mis läheb | Mis ei lähe |
| --- | --- | --- |
| AI teenus (Claude, OpenAI või oma server) | Kogu arve PDF lugemiseks (sisaldab tarnija ja ostja nimesid, aadresse, sageli IBAN-e ja isiku nime); selgitamata pangaridade teise poole nimi, selgitus, viide, summa, kuupäev; tarnija nimi kulukonto pakkumiseks | Pangaridadelt IBAN-id ja registreeritud inimeste nimed (asemel silt „P1 = omanik“); isikukoodid; e-arvete sisu. Panga selgitustekstis võib siiski olla nimi või muu isikuandmeid |
| EKP andmeportaal | Valuutakood ja kuupäev | Ettevõtte andmed |
| e-arveldaja | Kinnitatud ostuarved, nende failid, kinnitatud pangaread | Isikukoodid, palgad |
| Postkast (Gmail, Outlook) | Ainult lugemine; programm ei koosta ega saada kirju | – |

API võtmed ja postkasti ühendused hoitakse andmebaasis krüpteeritult (Windowsis DPAPI-ga kaitstud võtmega). e-arveldaja võtmel on ainult vajalikud õigused, mitte seadistuste muutmine ega käsitsi kanded.

**Pahatahtlik sisu dokumendis.** Arve või panga selgitus võib sisaldada AI-le suunatud juhiseid. Mudel tagastab ainult kindla kujuga andmed (summad, liik, kindlus), mida kood kontrollib: olematu inimene, arve või konto lükatakse tagasi ning midagi ei kinnitu ega lähe e-arveldajasse ilma inimeseta.

**Säilitamine.** Algdokumente tuleb säilitada 7 aastat. Programm hoiab arved ja väljavõtted kasutaja arvutis, kuid varukoopia tegemine on praegu kasutaja ülesanne; e-arveldajasse saadetud arved jäävad ka sinna.

## Piirangud ja avatud küsimused

Neid asju programm praegu ei tee; need jäävad e-arveldajasse või inimese teha:

- KMD ja TSD: programm neid ei koosta (KMD e-arveldajas, palga TSD LHV palgamaksega).
- Kreeditarved (saadetakse e-arveldajasse käsitsi).
- Sõiduautoga seotud kulude 50% sisendkäibemaksu piirang.
- Põhivara ja kulum, perioodiseerimine, aastalõpu kanded, majandusaasta aruanne (e-arveldajas).
- Töötamise register, riigipühad tähtaegades, arve maksetähtaeg.

Küsimused raamatupidajale (vastused ja parandused on oodatud GitHubi issue'na):

- [ ] Kas standardkontoplaani kontod 1510, 1516, 2110, 2310 ja 2650 vastavad meie e-arveldaja kontoplaanile?
- [ ] Kas pöördmaksustamisel piisab teenuse/kauba valikust tarnija kaupa?
- [ ] Isiklik ost firma kaardiga: kas vaikimisi „maksan tagasi“ (omaniku võlg) on õige lähekoht, ja millal tuleb see erisoodustuseks lugeda?
- [ ] Laen omanikule: programm näitab vea (ÄS § 159). Kas on vaja täpsemat reeglit väiksema kui 5% osaluse korral (intress, tagasimakse tähtaeg, maksustamine)?
- [ ] Kas müügiarvete koostamine e-arveldajas sobib meie töövooga?
