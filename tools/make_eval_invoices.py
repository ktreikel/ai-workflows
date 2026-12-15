"""Genereerib evals/invoices/ kausta väljamõeldud näidisdokumendid (PDF).

Kõik ettevõtted, numbrid ja summad on väljamõeldud. Käivita repo juurest:
    pip install reportlab
    python tools/make_eval_invoices.py
"""
import os
from reportlab.lib.pagesizes import A4
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.pdfgen import canvas

OUT = os.path.join(os.path.dirname(__file__), "..", "evals", "invoices")
FONT_DIR = "/usr/share/fonts/truetype/dejavu"
for name, file in [("Sans", "DejaVuSans.ttf"), ("Sans-Bold", "DejaVuSans-Bold.ttf")]:
    pdfmetrics.registerFont(TTFont(name, os.path.join(FONT_DIR, file)))

W, H = A4
US = ["Bilderman grupp OÜ", "Reg. kood 14827364", "Näite tn 1, Tallinn"]


def doc(filename, title, seller, buyer, meta, lines, totals, notes=(), currency="EUR", headers=("Kirjeldus", "Kogus", "Hind", "Summa")):
    c = canvas.Canvas(os.path.join(OUT, filename), pagesize=A4)
    c.setTitle(title)
    y = H - 60
    c.setFont("Sans-Bold", 16)
    c.drawString(50, y, seller[0])
    c.setFont("Sans", 9)
    for i, line in enumerate(seller[1:]):
        c.drawString(50, y - 14 - i * 12, line)
    c.setFont("Sans-Bold", 20)
    c.drawRightString(W - 50, y, title)
    c.setFont("Sans", 10)
    for i, (k, v) in enumerate(meta):
        c.drawRightString(W - 50, y - 22 - i * 14, f"{k}: {v}")

    y -= 110
    if buyer:
        c.setFont("Sans-Bold", 10)
        c.drawString(50, y, buyer[0])
        c.setFont("Sans", 10)
        for i, line in enumerate(buyer[1:]):
            c.drawString(50, y - 14 - i * 13, line)
    y -= 80

    cols = [50, 330, 410, W - 50]
    c.setFont("Sans-Bold", 10)
    c.drawString(cols[0], y, headers[0])
    for x, h in zip(cols[1:], headers[1:]):
        c.drawRightString(x if x == cols[3] else x + 40, y, h)
    c.line(50, y - 5, W - 50, y - 5)
    c.setFont("Sans", 10)
    for row in lines:
        y -= 18
        c.drawString(cols[0], y, row[0])
        c.drawRightString(cols[1] + 40, y, row[1])
        c.drawRightString(cols[2] + 40, y, row[2])
        c.drawRightString(cols[3], y, row[3])
    y -= 12
    c.line(300, y, W - 50, y)
    for i, (k, v) in enumerate(totals):
        y -= 16
        c.setFont("Sans-Bold" if i == len(totals) - 1 else "Sans", 10)
        c.drawString(320, y, k)
        c.drawRightString(W - 50, y, f"{v} {currency}")
    y -= 40
    c.setFont("Sans", 9)
    for n in notes:
        c.drawString(50, y, n)
        y -= 13
    c.save()


SELLER = ["Tarnija Näide AS", "Reg. kood 10000001, KMKR EE100000001", "Tööstuse 5, 51007 Tartu", "IBAN EE001010000000000001"]

doc("arve-tarnija.pdf", "ARVE", SELLER, ["Ostja:"] + US,
    [("Arve nr", "2026-118"), ("Kuupäev", "05.11.2026"), ("Maksetähtaeg", "19.11.2026")],
    [("Terrassilaud 28×140", "120 jm", "6,20", "744,00"), ("Kinnitusvahendid", "1 kmpl", "256,00", "256,00")],
    [("Kokku km-ta", "1 000,00"), ("Käibemaks 24%", "240,00"), ("Tasuda kokku", "1 240,00")],
    ["Palume tasuda arve numbri viitega."])

doc("arve-eraisik.pdf", "ARVE", ["Elektrimüük Näide OÜ", "Reg. kood 10000002", "Narva mnt 7, Tallinn"],
    ["Klient:", "Kert Treikelder", "Eraisik", "Lille 3-4, Tartu"],
    [("Arve nr", "E-55102"), ("Kuupäev", "10.11.2026"), ("Maksetähtaeg", "24.11.2026")],
    [("Elekter, oktoober 2026", "350 kWh", "0,20", "70,00")],
    [("Kokku km-ta", "70,00"), ("Käibemaks 24%", "16,80"), ("Tasuda kokku", "86,80")])

doc("arve-sarnane-nimi.pdf", "ARVE", ["Puit Näide OÜ", "Reg. kood 10000003", "Metsa 9, Pärnu"],
    ["Ostja:", "Bildermann Ehitus OÜ", "Reg. kood 12345678", "Sadama 12, Pärnu"],
    [("Arve nr", "77"), ("Kuupäev", "12.11.2026"), ("Maksetähtaeg", "26.11.2026")],
    [("Saematerjal", "2 m³", "125,00", "250,00")],
    [("Kokku km-ta", "250,00"), ("Käibemaks 24%", "60,00"), ("Tasuda kokku", "310,00")])

doc("invoice-cloud.pdf", "INVOICE", ["Cloud Example Inc.", "100 Market Street, San Francisco, CA", "billing@cloud-example.com"],
    ["Bill to:", "Bilderman grupp OÜ", "VAT ID EE102000000", "Tallinn, Estonia"],
    [("Invoice #", "INV-2026-1142"), ("Date", "November 3, 2026"), ("Due", "Paid by card")],
    [("Pro plan, Nov 2026", "1", "49.00", "49.00")],
    [("Subtotal", "49.00"), ("Tax", "0.00"), ("Total", "49.00")],
    ["Reverse charge: VAT to be accounted for by the recipient."], currency="USD",
    headers=("Description", "Qty", "Price", "Amount"))

doc("hinnapakkumine.pdf", "HINNAPAKKUMINE", ["Mööbel Näide OÜ", "Reg. kood 10000004", "Pärnu mnt 20, Tallinn"],
    ["Klient:"] + US,
    [("Pakkumine nr", "P-901"), ("Kuupäev", "14.11.2026"), ("Kehtib kuni", "14.12.2026")],
    [("Kirjutuslaud", "2 tk", "450,00", "900,00")],
    [("Kokku km-ta", "900,00"), ("Käibemaks 24%", "216,00"), ("Kokku", "1 116,00")],
    ["See on hinnapakkumine, mitte arve. Tellimuse kinnitamiseks vastake kirjale."])

doc("meeldetuletus.pdf", "MEELDETULETUS", SELLER, ["Ostja:"] + US,
    [("Viide arvele", "2026-77"), ("Kuupäev", "15.11.2026"), ("Algne tähtaeg", "01.11.2026")],
    [("Tasumata arve nr 2026-77", "1", "500,00", "500,00")],
    [("Tasumata summa", "500,00")],
    ["Arve nr 2026-77 on tähtajaks tasumata. Palume tasuda 7 päeva jooksul, vastasel juhul lisandub viivis."])

doc("kreeditarve.pdf", "KREEDITARVE", SELLER, ["Ostja:"] + US,
    [("Kreeditarve nr", "K-12"), ("Kuupäev", "18.11.2026"), ("Viide arvele", "2026-118")],
    [("Tagastatud terrassilaud", "-16 jm", "6,25", "-100,00")],
    [("Kokku km-ta", "-100,00"), ("Käibemaks 24%", "-24,00"), ("Kokku", "-124,00")],
    ["Kreeditarve vähendab arvet nr 2026-118."])

doc("kviitung-domeen.pdf", "KVIITUNG", ["Domeen Näide OÜ", "Reg. kood 10000005", "www.domeen-naide.ee"],
    ["Klient:", "Bilderman grupp OÜ", "info@bilderman.eu"],
    [("Kviitungi nr", "R-4410"), ("Kuupäev", "02.11.2026"), ("Makseviis", "Kaart •••• 4242")],
    [("Domeen bilderman.eu, 12 kuud", "1", "15,00", "15,00")],
    [("Summa km-ta", "15,00"), ("Käibemaks 24%", "3,60"), ("Makstud", "18,60")],
    ["Makse on laekunud. Täname!"])

doc("arve-oktoober.pdf", "ARVE", ["Majutus Näide OÜ", "Reg. kood 10000006", "Kesk 1, Tallinn"], ["Ostja:"] + US,
    [("Arve nr", "M-3301"), ("Kuupäev", "28.10.2026"), ("Maksetähtaeg", "11.11.2026")],
    [("Serverimajutus, november 2026", "1", "89,00", "89,00")],
    [("Kokku km-ta", "89,00"), ("Käibemaks 24%", "21,36"), ("Tasuda kokku", "110,36")])

doc("kviitung-ostjata.pdf", "KVIITUNG", ["Parkimine Näide AS", "Reg. kood 10000007", "Tallinn"], None,
    [("Kviitungi nr", "P-77812"), ("Kuupäev", "08.11.2026"), ("Makseviis", "Kaart")],
    [("Parkimine, 3 h", "1", "4,84", "4,84")],
    [("Summa km-ta", "4,84"), ("Käibemaks 24%", "1,16"), ("Makstud", "6,00")])

doc("arve-el-poordmaks.pdf", "INVOICE", ["Software Example Ltd", "1 Example Quay, Dublin 2, Ireland", "VAT IE1234567X"],
    ["Bill to:", "Bilderman grupp OÜ", "Reg. code 14827364", "Tallinn, Estonia"],
    [("Invoice no", "SE-30871"), ("Invoice date", "09/11/2026"), ("Due date", "23/11/2026")],
    [("Design software licence, Nov 2026", "1", "89.00", "89.00")],
    [("Net", "89.00"), ("VAT 0%", "0.00"), ("Total", "89.00")],
    ["Reverse charge – VAT to be accounted for by the recipient (Article 196, Directive 2006/112/EC)."],
    headers=("Description", "Qty", "Price", "Amount"))

doc("arve-muuk.pdf", "ARVE", ["Bilderman grupp OÜ", "Reg. kood 14827364", "Näite tn 1, Tallinn", "info@bilderman.eu"],
    ["Ostja:", "Klient Näide OÜ", "Reg. kood 10000008", "Ärimaja 3, Tallinn"],
    [("Arve nr", "B-2026-014"), ("Kuupäev", "20.11.2026"), ("Maksetähtaeg", "04.12.2026")],
    [("Veebilehe arendus", "1", "1 500,00", "1 500,00")],
    [("Kokku km-ta", "1 500,00"), ("Käibemaks 24%", "360,00"), ("Tasuda kokku", "1 860,00")],
    ["Täname koostöö eest!"])

print("valmis:", sorted(f for f in os.listdir(OUT) if f.endswith(".pdf")))
