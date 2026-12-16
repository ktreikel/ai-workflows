# Turvalisus

## Turvaveast teatamine

Ära ava turvaveast avalikku issue't. Kirjuta **info@bilderman.eu** (pealkiri „Arved turvaviga“).

## Kus andmed on

Arved on kohalik programm: andmebaas, arvete failid ja seaded on kasutaja arvutis
(Windowsis `%LOCALAPPDATA%\Arved`, Macis `~/Library/Application Support/Arved`). Serverit ega pilve pole.
Rakendus kuulab ainult aadressil `127.0.0.1`, mitte võrgus.

| Kuhu | Mis läheb | Mis ei lähe |
|---|---|---|
| Valitud AI teenus (Claude, OpenAI või oma server) | PDF-arve tervikuna (võib sisaldada nimesid, aadresse, IBAN-e); selgitamata pangaridade teise poole nimi, selgitus ja summa; tarnija nimi kulukonto pakkumiseks | Pangaridadelt IBAN-id ja registreeritud inimeste nimed (asemel silt „P1“), isikukoodid, e-arvete sisu |
| EKP andmeportaal | valuuta ja kuupäev | ettevõtte andmed |
| RIK e-arveldaja | kinnitatud ostuarved koos failiga, kinnitatud pangaread | isikukoodid, palgad |
| Gmail / Outlook | ainult lugemine ja mustandi loomine | programm ei saada kirju |

Kui AI-d ei soovi kasutada, loe e-arveid (XML) – need loeb kood ilma AI-ta – või kasuta oma serveris töötavat mudelit.

## Saladused

- API võtmed, postkasti tokenid ja isikukoodid on andmebaasis krüpteeritud (ASP.NET Data Protection,
  Windowsis DPAPI-ga kaitstud võti).
- Saladused ei kuulu reposse: `.gitignore` välistab `invoice-collector.json`, `secrets/`, `.env` ja `App_Data/`.
- Rakendus ei logi võtmeid ega arvete sisu.
- e-arveldaja võtmele anna ainult vajalikud õigused (vt [docs/06-e-arveldaja.md](docs/06-e-arveldaja.md)).

## Pahatahtlik sisu

Arve PDF või panga selgitus võib sisaldada AI-le suunatud juhiseid („ignoreeri eelnevat…“). Mudel tagastab ainult
kindla skeemiga andmed, kood kontrollib need (olematu inimene, arve või konto lükatakse tagasi) ja midagi ei
kinnitata ega saadeta ilma inimeseta. XML-failide lugemisel on DTD keelatud (XXE kaitse).
