# Dokumentatsioon

| Kellele | Fail | Sisu |
|---|---|---|
| Kasutaja, raamatupidaja | [Raamatupidamise reeglid](raamatupidamise-reeglid.md) | Mida programm arvete, käibemaksu, panga, palga, TSD ja e-arveldajaga teeb ning mida mitte |
| Kasutaja | [Kasutamine](../README.md#kasutamine-ei-vaja-programmeerimist) | Allalaadimine, esimene käivitus, kuu töövoog |
| Kasutaja | [Arved postist](arved-postist.md) | Google'i võtmefaili loomine postist importimiseks |
| Kasutaja | [e-arveldaja](e-arveldaja.md) | API võtme loomine, õigused, demokeskkond, mis saadetakse |
| Arendaja | [Käibemaks](kaibemaks.md) | Käibemaksu reeglid koodis, CSV raamatupidajale |
| Arendaja | [Rakendus](rakendus.md) | Blazor, SQLite, migratsioonid, krüpteeritud seaded, allalaaditav programm |
| Arendaja | [Pank, palk ja TSD](pank-ja-tsd.md) | camt.053, pangarea sidumine, autotäitmine, palgamaksud |

Põhimõte kõigis osades: **mudel tuvastab fakte, kood otsustab, inimene kinnitab.**

Maksumäärad (2026 ja 2027) on koodis aasta kaupa. Aasta, mille määrasid pole, annab vea, mitte ei arva.
Kui seadus muutub, on muudatus ühes failis: `src/InvoiceCollector/Payroll/EstonianTax.cs` (palk) või
`src/InvoiceCollector/VatClassifier.cs` (käibemaks).
