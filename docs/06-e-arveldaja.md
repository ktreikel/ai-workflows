# 6. e-arveldaja: rakendus automatiseerib, riik peab raamatupidamist

Eesmärk: mikro- ja väikeettevõtja teeb raamatupidamise ise. Rakendus teeb tüütu töö (arved postist, pangaread,
kontrollid), **RIK-i e-arveldaja** on pearaamat, majandusaasta aruanne ja (2027) andmepõhine KMD. Vormingute
muutumisega peab sammu riik, mitte see rakendus.

## API

- Keskkonnad: demo `https://demo-rmp-api.rik.ee/v1`, päris `https://rmp-api.rik.ee/v1` (OpenAPI: `/openapi.yaml`).
- Võti: e-arveldajas Seadistused → Üldised seadistused → API (id, avalik võti, parool).
- Allkiri: `X-AUTH-QUERYTIME` = UTC aeg sekundi täpsusega; `X-AUTH-KEY` = `avalik:BASE64(HMAC-SHA-384("id:aeg:tee", parool))`,
  tee ilma hosti ja päringuta (nt `/v1/clients`). 10 vigast katset 5 minutiga blokeerib IP.

## Demo: ainult väljamõeldud andmed

RIK-i e-arveldaja kasutustingimuste p 4.2 järgi on demo andmed **kõigile nähtavad** ja päris andmeid sinna sisestada ei tohi.
Seepärast keeldub rakendus demosse arveid ja pangaridu saatmast. Demos on ainult nupp „Proovi näidisarvega“:
väljamõeldud tarnija „Näidis Tarnija OÜ“, genereeritud PDF, kinnitamine, pangatehing ja sidumine arvega.
Test kontrollib, et ükski demosse minev päring ei sisalda ettevõtte nime, registrikoodi ega päris arvet.

## Mis saadetakse

**Ostuarve** (ainult kinnitatud, ainult üks kord – id jäetakse meelde):

1. tarnija leitakse registrikoodi või nime järgi, puudumisel luuakse (`POST /clients`);
2. `POST /purchase_invoices` – kulukonto: rea oma → arve oma → tarnija kaupa meelde jäetud ostuartikkel;
3. `PUT /purchase_invoices/{id}/document_user` – PDF või e-arve XML;
4. `PATCH /purchase_invoices/{id}/register` – kinnitamine.

KM käsitlus (`PurchaseInvoiceMapper`):

| Arve | e-arveldaja rida |
|---|---|
| Eesti, KM-iga | määr „24“ (või 22/13/9/5 summa järgi), KM konto 1510, KM artikkel 1 |
| pöördmaksustamine | määr „0“, KM konto ja artikkel tühjad, `reversed_vat_id` 1 (teenus) / 7 (kaup) |
| KM-ita / välisriigi KM | määr „-“, kogu summa kuluks |
| ettevõte pole KMKR | määr „-“, KM artikkel 11, kogu summa kuluks |
| mitu määra ilma ridadeta, kreeditarve, ebaselge | **ei saadeta** – põhjus näidatakse |

**Arve read.** Arve lehel saab arve jagada ridadeks: iga rida = neto, KM määr, KM ja soovi korral oma kulukonto.
Nii lähevad e-arveldajasse mitme KM määraga arved (nt majutus 9% ja toit 24%) ja arved, mille kulu jaguneb
eri kontodele. Ridade summa peab võrduma arve neto ja KM-iga sendi pealt, muidu arvet ei saadeta. Mitme määraga
e-arvel teeb programm read määrade kaupa ise. Ilma ridadeta saab arvele valida ka ühe oma kulukonto.

**Käibe kuupäev.** `journal_date` on arve KMD kuupäev: käibe kuupäev (tarne või perioodi lõpp, KMS § 11 lg 1),
selle puudumisel arve kuupäev; ostuarve, mis saabus postiga pärast selle kuu KMD tähtaega, läheb saabumise
kuusse (KMS § 31 lg 9). Inimene saab kuu arve lehel muuta.

Need väärtused on API kirjelduses dokumenteerimata; need on võetud avatud lähtekoodiga projektist
[iseppo/e-arveldaja-mcp](https://github.com/iseppo/e-arveldaja-mcp) (Apache 2.0), kus neid on päris e-arveldaja vastu kontrollitud.
Enne päris kasutamist proovi demokeskkonnas.

**Pangarida** (ainult kinnitatud): `POST /transactions` (`type` D = laekumine, C = väljaminek; pangakonto dimensioon
`/bank_accounts`-ist IBAN-i järgi), siis `PATCH /transactions/{id}/register` jaotusega:

- ostuarve → `purchase_invoices` (arve peab olema enne saadetud);
- kuluhüvitis seotud arvega → sama arve;
- maks, pangatasu, palk, dividend, omaniku laen jne → konto, mille inimene liigi kaupa valib
  (soovitus standardkontoplaanist: 1516 ettemaksukonto, 2650 dividendivõlg, 2110 võlg omanikule – ainult kui konto on olemas);
- müügiarve ja oma kontode vaheline ülekanne → teha e-arveldajas.

## Mida e-arveldajas edasi teha

Müügiarved (ja e-arvete saatmine), palgaarvestuse kanded, KMD esitamine, majandusaasta aruanne.
