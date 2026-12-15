using Anthropic.Helpers;

namespace InvoiceCollector;

// ─────────────────────────────────────────────────────────────────────────────
// Skeem, mille mudel täidab iga PDF-i kohta.
//
// Põhimõte (1. etapi õppetund): MUDEL TUVASTAB FAKTE, KOOD OTSUSTAB.
// Mudel ei otsusta, kas arve on „meie oma“ või „õige kuu oma“ – ta ainult loeb
// dokumendist, mis seal kirjas on. Otsuse teeb InvoiceFilter.cs deterministlikult.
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

    [SchemaProperty("Tasumisele kuuluv kogusumma koos käibemaksuga. Kreeditarvel negatiivne.")]
    public decimal? TotalAmount { get; set; }

    [SchemaProperty("Lühike märkus, kui midagi oli ebaselge (loetamatu, mitu võimalikku summat…). Muidu tühi.")]
    public string? Notes { get; set; }
}
