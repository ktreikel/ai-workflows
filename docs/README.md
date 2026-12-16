# Dokumentatsioon

| Kellele | Fail | Sisu |
|---|---|---|
| Kasutaja, raamatupidaja | [07 Raamatupidamise reeglid](07-raamatupidamise-reeglid.md) | Mida programm arvete, käibemaksu, panga, palga, TSD ja e-arveldajaga teeb ning mida mitte |
| Kasutaja | [../README.md](../README.md#kasutamine-ei-vaja-programmeerimist) | Allalaadimine, esimene käivitus, kuu töövoog |
| Kasutaja | [02 Arved Gmailist](02-arved-gmailist.md) | Google'i võtmefaili loomine postist importimiseks |
| Kasutaja | [06 e-arveldaja](06-e-arveldaja.md) | API võtme loomine, õigused, demokeskkond, mis saadetakse |
| Arendaja | [01 Struktureeritud väljund ja eval](01-struktureeritud-valjund.md) | Skeem, prompt, evalid, mudeli valik, kulu |
| Arendaja | [01 Näidisprompt](01-naidisprompt.md) | Miks prompt on just selline |
| Arendaja | [03 Käibemaks](03-kaibemaks.md) | Käibemaksu reeglid koodis, CSV raamatupidajale |
| Arendaja | [04 Rakendus](04-rakendus.md) | Blazor, SQLite, migratsioonid, krüpteeritud seaded, allalaaditav programm |
| Arendaja | [05 Pank, palk ja TSD](05-pank-ja-tsd.md) | camt.053, pangarea sidumine, autotäitmine, palgamaksud |

Põhimõte kõigis osades: **mudel tuvastab fakte, kood otsustab, inimene kinnitab.**

Maksumäärad (2026 ja 2027) on koodis aasta kaupa. Aasta, mille määrasid pole, annab vea, mitte ei arva.
Kui seadus muutub, on muudatus ühes failis: `src/InvoiceCollector/Payroll/EstonianTax.cs` (palk) või
`src/InvoiceCollector/VatClassifier.cs` (käibemaks).
