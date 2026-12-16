using InvoiceCollector.Bank;
using InvoiceCollector.Payroll;
using Microsoft.AspNetCore.Identity;

namespace InvoiceApp.Data;

// ─────────────────────────────────────────────────────────────────────────────
// Andmemudel. SaaS-i põhimõte: IGA rida kuulub ühele organisatsioonile (ettevõttele)
// ja iga päring filtreerib OrganizationId järgi. Üks klient ei tohi kunagi näha
// teise klienti arveid – vt DocumentServiceTests.Other_organization_cannot_see_document.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Klientettevõte (tenant). Selle järgi otsustab InvoiceFilter, kas arve on „meie“ ost või müük.</summary>
public sealed class Organization
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string RegCode { get; set; }
    public string? VatNumber { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Claude'i API võti KRÜPTEERITULT (ASP.NET Data Protection). Lahtist võtit andmebaasis pole –
    /// kui keegi saab andmebaasifaili, ei saa ta sellest võtit kätte.
    /// </summary>
    public string? AnthropicApiKeyProtected { get; set; }

    /// <summary>Võtme viimased 4 märki, et seadetes näidata „…AbCd“ ilma võtit lahti krüpteerimata.</summary>
    public string? AnthropicApiKeyHint { get; set; }

    public AiProvider AiProvider { get; set; } = AiProvider.Claude;

    /// <summary>Mudeli nimi. Claude'il valikuline (vaikimisi Haiku), OpenAI-l ja oma serveril kohustuslik.</summary>
    public string? AiModel { get; set; }

    /// <summary>Oma serveri aadress, nt https://llm.minuasutus.ee/v1 või http://localhost:11434/v1.</summary>
    public string? AiBaseUrl { get; set; }

    /// <summary>OpenAI või oma serveri API võti krüpteeritult (kohalik server ei pruugi võtit vajada).</summary>
    public string? OpenAiApiKeyProtected { get; set; }
    public string? OpenAiApiKeyHint { get; set; }

    /// <summary>Google'i OAuth Desktop clienti JSON (kasutaja enda Google Cloudi projektist), krüpteeritult.</summary>
    public string? GoogleClientSecretsProtected { get; set; }

    /// <summary>Gmaili ligipääsuluba (refresh token), krüpteeritult. null = Gmail pole ühendatud.</summary>
    public string? GoogleTokenProtected { get; set; }

    /// <summary>Ühendatud Gmaili aadress – ainult näitamiseks.</summary>
    public string? GoogleAccountEmail { get; set; }

    /// <summary>Gmaili otsingu märksõnad, üks rea kohta. null = vaikimisi märksõnad.</summary>
    public string? GmailKeywords { get; set; }

    /// <summary>Kellele kuu arved saadetakse (mustandina – saadab kasutaja ise).</summary>
    public string? AccountantEmail { get; set; }

    /// <summary>Microsofti (Outlook) rakenduse ID kasutaja enda Entra ID registreeringust.</summary>
    public string? MicrosoftClientId { get; set; }
    public string? MicrosoftTokenProtected { get; set; }
    public string? MicrosoftAccountEmail { get; set; }

    /// <summary>Ettemaksukonto viitenumber (e-MTA → Maksukonto). Näidatakse maksude tasumise juhises.</summary>
    public string? TaxReferenceNumber { get; set; }

    /// <summary>e-arveldaja API võti (id, avalik võti, parool) krüpteeritult JSON-ina.</summary>
    public string? EArveldajaKeyProtected { get; set; }
    public bool EArveldajaDemo { get; set; } = true;
    /// <summary>Millise ettevõttega ühendus on (KMKR või „demo“) – kasutajale näitamiseks.</summary>
    public string? EArveldajaConnectedAs { get; set; }
    /// <summary>Pangarea liik → e-arveldaja konto (JSON), nt {"TaxPayment":1516}.</summary>
    public string? EArveldajaKindAccountsJson { get; set; }

    /// <summary>Pärast väljavõtte importi paku selgitamata ridadele kohe AI-ga liik.</summary>
    public bool AutoAiBank { get; set; }

    public CompanyIdentity ToIdentity() => new(Name, RegCode, VatNumber);
}

/// <summary>Kes arveid loeb. Kõigil sama skeem, prompt ja reeglid – vahetub ainult mudel.</summary>
public enum AiProvider
{
    /// <summary>Anthropic Claude (vaikimisi): loeb PDF-i koos piltidega, ka skännid.</summary>
    Claude,

    /// <summary>OpenAI API: loeb PDF-i koos piltidega.</summary>
    OpenAi,

    /// <summary>
    /// Oma või partneri server OpenAI-ühilduva API-ga (Azure OpenAI, vLLM, Ollama, LiteLLM,
    /// riiklik keelemudel…). PDF-i tekst võetakse välja sinu arvutis; skännitud PDF-e see ei loe.
    /// </summary>
    Custom,
}

/// <summary>Kasutaja. v1: üks kasutaja = üks organisatsioon. Hiljem: liikmesused ja rollid.</summary>
public sealed class AppUser : IdentityUser
{
    public Guid OrganizationId { get; set; }
    public Organization? Organization { get; set; }
}

public enum DocumentStatus
{
    /// <summary>Ootab või on Claude'i juures lugemisel.</summary>
    Processing,

    /// <summary>Loetud – inimene peab üle vaatama ja kinnitama.</summary>
    NeedsReview,

    /// <summary>Kinnitatud – läheb kuu kokkuvõttesse ja KMD-sse.</summary>
    Confirmed,

    /// <summary>Ei ole meie ost/müük (pakkumine, eraisiku arve…). Saab taastada.</summary>
    Rejected,

    /// <summary>Lugemine ebaõnnestus – vaata Error, proovi uuesti.</summary>
    Failed,
}

public enum DocumentSource { Upload, Gmail, Outlook }

/// <summary>Üks PDF ja sellest loetud (ning inimese parandatud) andmed.</summary>
public sealed class Document
{
    /// <summary>e-arveldaja ostuarve id, kui saadetud.</summary>
    public int? EArveldajaId { get; set; }
    public string? EArveldajaError { get; set; }

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }

    public required string FileName { get; set; }
    public required string Sha256 { get; set; }
    public long SizeBytes { get; set; }
    public required string StoragePath { get; set; }

    public DocumentSource Source { get; set; }
    public string? GmailMessageId { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset UploadedAt { get; set; } = DateTimeOffset.UtcNow;

    public DocumentStatus Status { get; set; } = DocumentStatus.Processing;
    public InvoiceDirection Direction { get; set; } = InvoiceDirection.Purchase;

    /// <summary>Miks kood nii otsustas („ostja registrikood klapib“ …) või miks lugemine ebaõnnestus.</summary>
    public string? StatusReason { get; set; }

    /// <summary>Raamatupidamise kuupäev: arve kuupäev või, kui puudub, saabumise päev. Selle järgi kuu.</summary>
    public DateOnly AccountingDate { get; set; }

    /// <summary>Andmed, mida inimene näeb ja parandab.</summary>
    public InvoiceData Data { get; set; } = new();

    /// <summary>Mudeli algne vastus (JSON) – audit: mida mudel luges vs mida inimene parandas.</summary>
    public string? ExtractedJson { get; set; }
    public string? Model { get; set; }
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }

    public DateTimeOffset? ConfirmedAt { get; set; }

    /// <summary>EKP kurss (1 EUR = X valuutat) arve kuupäeval, kui arve pole eurodes. null = kurss puudub veel.</summary>
    public decimal? EurRate { get; set; }
    public DateOnly? EurRateDate { get; set; }

    /// <summary>
    /// Arve jagatud ridadeks: mitu KM määra või mitu kulukontot. Tühi = üks rida kogu arve ulatuses
    /// tarnija vaikimisi kulukontole. Ridade summa peab võrduma arve neto ja KM-iga.
    /// </summary>
    public List<DocumentLine> Lines { get; set; } = [];

    /// <summary>Selle arve kulukonto (e-arveldaja ostuartikkel), kui see erineb tarnija vaikimisi kontost.</summary>
    public int? PurchaseArticleId { get; set; }
}

/// <summary>Arve rida (summad arve valuutas). VatRate null = KM arvutatakse summast; PurchaseArticleId null = tarnija vaikimisi kulukonto.</summary>
public sealed class DocumentLine
{
    public int Position { get; set; }
    public string? Description { get; set; }
    public decimal Net { get; set; }
    public decimal? VatRate { get; set; }
    public decimal Vat { get; set; }
    /// <summary>e-arveldaja ostuartikkel (kulukonto) just sellele reale.</summary>
    public int? PurchaseArticleId { get; set; }

    public DocumentLine Clone() => (DocumentLine)MemberwiseClone();
}

/// <summary>EKP päevakursside vahemälu – avalikud andmed, kõigile ettevõtetele ühised.</summary>
public sealed class ExchangeRateEntry
{
    public required string Currency { get; set; }
    public DateOnly Date { get; set; }
    public decimal Rate { get; set; }
}

/// <summary>Sama sisu mis InvoiceExtraction, aga andmebaasi jaoks (kuupäev DateOnly, mitte tekst).</summary>
public sealed class InvoiceData
{
    public DocumentType DocumentType { get; set; } = DocumentType.Other;
    public string? SupplierName { get; set; }
    public string? SupplierRegCode { get; set; }
    public string? SupplierCountry { get; set; }
    public string? SupplierVatNumber { get; set; }
    public string? BuyerName { get; set; }
    public string? BuyerRegCode { get; set; }
    public string? InvoiceNumber { get; set; }
    public DateOnly? InvoiceDate { get; set; }
    /// <summary>Käibe kuupäev (tarne, teenuse osutamine, perioodi lõpp), kui arvel eraldi. Määrab KMD kuu.</summary>
    public DateOnly? SupplyDate { get; set; }
    public string? Currency { get; set; }
    public decimal? NetAmount { get; set; }
    public decimal? VatAmount { get; set; }
    public decimal? TotalAmount { get; set; }
    public bool ReverseChargeMentioned { get; set; }
    public string? Notes { get; set; }

    public InvoiceData Clone() => (InvoiceData)MemberwiseClone();

    /// <summary>
    /// Kopeerib väärtused olemasolevasse objekti. EF jälgib omatud (owned) objekti –
    /// uue objektiga asendamise asemel muudame olemasolevat.
    /// </summary>
    public void CopyFrom(InvoiceData other)
    {
        DocumentType = other.DocumentType;
        SupplierName = other.SupplierName;
        SupplierRegCode = other.SupplierRegCode;
        SupplierCountry = other.SupplierCountry;
        SupplierVatNumber = other.SupplierVatNumber;
        BuyerName = other.BuyerName;
        BuyerRegCode = other.BuyerRegCode;
        InvoiceNumber = other.InvoiceNumber;
        InvoiceDate = other.InvoiceDate;
        SupplyDate = other.SupplyDate;
        Currency = other.Currency;
        NetAmount = other.NetAmount;
        VatAmount = other.VatAmount;
        TotalAmount = other.TotalAmount;
        ReverseChargeMentioned = other.ReverseChargeMentioned;
        Notes = other.Notes;
    }
}

/// <summary>
/// Üks pangaväljavõtte rida. Kood pakub, mis see on (Kind, seotud arve või inimene),
/// inimene kinnitab (Confirmed). Kuu sulgemisel peab iga rida olema kinnitatud.
/// </summary>
public sealed class BankTransaction
{
    /// <summary>e-arveldaja tehingu id, kui saadetud.</summary>
    public int? EArveldajaId { get; set; }
    public string? EArveldajaError { get; set; }

    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }

    public required string AccountIban { get; set; }
    public DateOnly BookingDate { get; set; }
    /// <summary>+ laekumine, − väljaminek.</summary>
    public decimal Amount { get; set; }
    public required string Currency { get; set; }
    public string? CounterpartyName { get; set; }
    public string? CounterpartyIban { get; set; }
    public string? Reference { get; set; }
    public string? Description { get; set; }
    /// <summary>Panga viide – sama rida teist korda ei impordita.</summary>
    public required string BankRef { get; set; }
    public string? BankCode { get; set; }

    public BankKind Kind { get; set; } = BankKind.Unexplained;
    public Guid? DocumentId { get; set; }
    public Guid? PersonId { get; set; }
    /// <summary>Mis kuu eest (palk, km-hüvitis): „2026-11“. null = sama kuu.</summary>
    public string? ForPeriod { get; set; }
    /// <summary>Miks kood nii pakkus või inimese märkus.</summary>
    public string? Note { get; set; }
    /// <summary>Kes pakkus: „reegel“, „ajalugu“, „AI“ (või null – inimene valis).</summary>
    public string? SuggestedBy { get; set; }
    /// <summary>Hoiatus, mis nõuab inimese pilku (topelt, tavatu summa, AI ebakindel…). Selline rida ei kinnitu koos teistega.</summary>
    public string? Flag { get; set; }
    public bool Confirmed { get; set; }
    public DateTimeOffset ImportedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Töötaja või juhatuse liige – palga ja erisoodustuste arvutamiseks.</summary>
public sealed class Person
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public required string Name { get; set; }
    /// <summary>Isikukood krüpteeritult – TSD-s on seda vaja, aga lahtiselt andmebaasis ei hoita.</summary>
    public string? PersonalCodeProtected { get; set; }
    public string? PersonalCodeHint { get; set; }
    public string? Iban { get; set; }
    public bool IsOwner { get; set; }
    public ContractType Contract { get; set; } = ContractType.Employment;
    /// <summary>Brutopalk kuus vaikimisi (saab iga kuu muuta).</summary>
    public decimal? MonthlyGross { get; set; }
    /// <summary>II sammas: 0, 0,02, 0,04 või 0,06.</summary>
    public decimal PensionRate { get; set; } = 0.02m;
    /// <summary>Maksuvaba tulu avalduse järgi (0 = avaldust pole).</summary>
    public decimal TaxFreeIncome { get; set; }
    /// <summary>Sotsiaalmaksu miinimum kehtib (töölepingu puhul üldjuhul jah; erandid SMS § 2 lg 2).</summary>
    public bool SocialTaxMinimum { get; set; } = true;
    public bool Active { get; set; } = true;
}

/// <summary>Kuu palk ühele inimesele. TSD on kassapõhine: kuu = millal välja maksti.</summary>
public sealed class PayrollEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid PersonId { get; set; }
    /// <summary>Väljamakse kuu „2026-12“.</summary>
    public required string PaidPeriod { get; set; }
    /// <summary>Mis kuu töö eest „2026-11“.</summary>
    public required string WorkPeriod { get; set; }
    public decimal Gross { get; set; }
    public string? Note { get; set; }
}

/// <summary>Sõidupäeviku rida isikliku auto hüvitise jaoks (Vabariigi Valitsuse määrus nr 164).</summary>
public sealed class Trip
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid PersonId { get; set; }
    public DateOnly Date { get; set; }
    public required string Route { get; set; }
    public required string Purpose { get; set; }
    public decimal Kilometres { get; set; }
    public int? OdometerStart { get; set; }
    public int? OdometerEnd { get; set; }
}

/// <summary>Tarnija → e-arveldaja ostuartikkel ja kulukonto. Valitakse üks kord, edaspidi läheb arve ise õigesse kohta.</summary>
public sealed class SupplierCost
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    /// <summary>Registrikood või normaliseeritud nimi.</summary>
    public required string SupplierKey { get; set; }
    public required string SupplierName { get; set; }
    public int PurchaseArticleId { get; set; }
    public int AccountId { get; set; }
    /// <summary>Pöördmaksustamisel: kaup (true) või teenus (false).</summary>
    public bool ReverseChargeGoods { get; set; }
}
