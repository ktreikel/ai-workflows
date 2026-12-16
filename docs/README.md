# Dokumentatsioon

| Kellele | Fail | Sisu |
|---|---|---|
| Kasutaja, raamatupidaja | [Raamatupidamise reeglid](raamatupidamise-reeglid.md) | Mida programm arvete, käibemaksu, panga ja e-arveldajaga teeb ning mida mitte |
| Kasutaja | [Kasutamine](../README.md#kasutamine-ei-vaja-programmeerimist) | Allalaadimine, esimene käivitus, kuu töövoog |
| Kasutaja | [Arved postist](arved-postist.md) | Google'i võtmefaili loomine postist importimiseks |
| Kasutaja | [e-arveldaja](e-arveldaja.md) | API võtme loomine, õigused, demokeskkond, mis saadetakse |
| Arendaja | [Käibemaks](kaibemaks.md) | Käibemaksu käsitluse reeglid koodis |
| Arendaja | [Rakendus](rakendus.md) | Blazor, SQLite, migratsioonid, krüpteeritud seaded, allalaaditav programm |
| Arendaja | [Pank](pank.md) | camt.053, pangarea sidumine, autotäitmine, kuu kontrollid |

Põhimõte kõigis osades: **mudel tuvastab fakte, kood otsustab, inimene kinnitab.**

Programm teeb eeltöö e-arveldaja jaoks. Deklaratsioone (KMD, TSD) ta ei koosta.
Käibemaksu reeglid on ühes failis: `src/InvoiceCollector/VatClassifier.cs`; KMD kuu: `src/InvoiceCollector/TaxPoint.cs`.
