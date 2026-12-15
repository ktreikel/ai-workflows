using Anthropic.Helpers;

namespace InvoiceCollector;

// ─────────────────────────────────────────────────────────────────────────────
// Skeem, mille mudel täidab iga PDF-i kohta.
//
// Põhimõte (1. etapi õppetund): MUDEL TUVASTAB FAKTE, KOOD OTSUSTAB.
// Mudel ei otsusta, kas arve on „meie oma“ või „õige kuu oma“ – ta ainult loeb
// dokumendist, mis seal kirjas on. Otsuse teeb InvoiceFilter.cs deterministlikult.
// Sama käibemaksuga: mudel loeb riigi, KM summa ja pöördmaksustamise märke,
// käsitluse (sisendkäibemaks / pöördmaksustamine / …) otsustab VatClassifier.cs.
// ─────────────────────────────────────────────────────────────────────────────

public enum DocumentType
{
    /// <summary>Arve (ostuarve meile või müügiarve kellelegi).</summary>
    Invoice,

    /// <summary>Kreeditarve – vähendab varasemat arvet.</summary>
    CreditNote,

    /// <summary>Kviitung, maksekinnitus (nt kaardimakse tšekk).</summary>
    Receipt,

    /// <summary>Maksemeeldetuletus – viitab olemasolevale arvele, ei ole uus kuludokument.</summary>
    PaymentReminder,

    /// <summary>Hinnapakkumine, eelarve, tellimuse kinnitus.</summary>
    Quote,

    /// <summary>Muu dokument (leping, tutvustus, aruanne…).</summary>
    Other,
}

[SchemaClass("Dokumendist loetud andmed. Ainult see, mis dokumendis päriselt kirjas on.")]
public sealed class InvoiceExtraction
{
    public DocumentType DocumentType { get; set; }

    [SchemaProperty("Müüja/tarnija nimi, nagu dokumendis kirjas.")]
    public string? SupplierName { get; set; }

    [SchemaProperty("Müüja registrikood, kui on.")]
    public string? SupplierRegCode { get; set; }

    [SchemaProperty("Müüja asukohariik ISO 3166-1 alpha-2 koodina (EE, IE, US …), kui see on aadressist selge.")]
    public string? SupplierCountry { get; set; }

    [SchemaProperty("Müüja KMKR/VAT number, kui on (nt EE100000001, IE1234567X).")]
    public string? SupplierVatNumber { get; set; }

    [SchemaProperty("Ostja/maksja/kliendi nimi („Ostja“, „Maksja“, „Klient“, „Bill to“, „Customer“).")]
    public string? BuyerName { get; set; }

    [SchemaProperty("Ostja registrikood, kui on.")]
    public string? BuyerRegCode { get; set; }

    [SchemaProperty("Ostja KMKR/VAT number, kui on (nt EE102030405).")]
    public string? BuyerVatNumber { get; set; }

    [SchemaProperty("Arve või dokumendi number.")]
    public string? InvoiceNumber { get; set; }

    [SchemaProperty("Arve kuupäev.", Format = StringFormat.Date)]
    public string? InvoiceDate { get; set; }

    [SchemaProperty("Maksetähtaeg.", Format = StringFormat.Date)]
    public string? DueDate { get; set; }

    [SchemaProperty("Valuuta ISO 4217 koodina (EUR, USD …).")]
    public string? Currency { get; set; }

    [SchemaProperty("Summa ilma käibemaksuta. Kreeditarvel negatiivne.")]
    public decimal? NetAmount { get; set; }

    [SchemaProperty("Käibemaksu summa. Kreeditarvel negatiivne.")]
    public decimal? VatAmount { get; set; }

    [SchemaProperty("Käibemaksumäär protsentides (24, 13, 9, 0). Kui arvel on mitu määra, jäta tühjaks ja kirjuta märkusesse.")]
    public decimal? VatRate { get; set; }

    [SchemaProperty("Tasumisele kuuluv kogusumma koos käibemaksuga. Kreeditarvel negatiivne.")]
    public decimal? TotalAmount { get; set; }

    [SchemaProperty("true, kui arvel on märge pöördmaksustamise kohta („Reverse charge“, „pöördmaksustamine“, „VAT to be accounted for by the recipient“, „Article 196“).")]
    public bool ReverseChargeMentioned { get; set; }

    [SchemaProperty("Lühike märkus, kui midagi oli ebaselge (loetamatu, mitu võimalikku summat…). Muidu tühi.")]
    public string? Notes { get; set; }
}
