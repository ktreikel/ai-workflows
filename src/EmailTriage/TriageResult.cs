using Anthropic.Helpers;

namespace EmailTriage;

// ─────────────────────────────────────────────────────────────────────────────
// See klass ON skeem, mille mudel peab täitma.
//
// Anthropicu SDK teeb sellest JSON-skeemi (client.Messages.Create<TriageResult>):
//   • C# enum → lubatud väärtuste loend snake_case kujul (SalesInquiry → "sales_inquiry").
//     Mudel ei saa vastata kategooriaga, mida siin pole.
//   • mitte-nullable omadus → kohustuslik väli; nullable (string?) → valikuline.
//   • [SchemaProperty("...")] kirjeldus läheb skeemi – see on osa promptist!
//   • omaduste järjekord säilib. Reasoning on esimene, et mudel põhjendaks enne otsust.
// ─────────────────────────────────────────────────────────────────────────────

public enum EmailCategory
{
    /// <summary>Hinnapäring, pakkumise soov, huvi teenuse/toote vastu.</summary>
    SalesInquiry,

    /// <summary>Olemasoleva kliendi probleem, kaebus, küsimus tellimuse kohta.</summary>
    SupportRequest,

    /// <summary>Arve, maksemeeldetuletus, raamatupidamisdokument.</summary>
    Invoice,

    /// <summary>Koostöö- või partnerluspakkumine, mis ei ole otsene müük meile.</summary>
    Partnership,

    /// <summary>Uudiskiri, teavitus, automaatne süsteemikiri.</summary>
    Newsletter,

    /// <summary>Rämpspost, pettus, õngitsus.</summary>
    Spam,

    /// <summary>Kõik muu.</summary>
    Other,
}

public enum Priority
{
    High,
    Normal,
    Low,
}

[SchemaClass("Sissetuleva e-kirja liigitus ja kirjast tuvastatud andmed.")]
public sealed class TriageResult
{
    [SchemaProperty("Lühike põhjendus (1–2 lauset), miks see kategooria ja prioriteet.")]
    public string Reasoning { get; set; } = "";

    public EmailCategory Category { get; set; }

    public Priority Priority { get; set; }

    [SchemaProperty("Kirja sisu ühe lausega eesti keeles.")]
    public string Summary { get; set; } = "";

    [SchemaProperty("Kirja keel ISO 639-1 koodina, näiteks et, en, ru.")]
    public string Language { get; set; } = "";

    [SchemaProperty("Saatja nimi, kui see kirjast selgub.")]
    public string? ContactName { get; set; }

    [SchemaProperty("Saatja ettevõte, kui see kirjast selgub.")]
    public string? Company { get; set; }

    [SchemaProperty("Tellimuse või arve number, kui kirjas on.")]
    public string? ReferenceNumber { get; set; }

    [SchemaProperty("true, kui inimene peaks kirja enne automaatset tegevust üle vaatama.")]
    public bool NeedsHumanReview { get; set; }

    [SchemaProperty("Kui kindel on mudel oma liigituses, vahemikus 0 kuni 1.", Minimum = 0, Maximum = 1)]
    public double Confidence { get; set; }

    // 🧩 HARJUTUS 1.3 (docs/01): lisa siia uus väli, näiteks SuggestedReply
    // (vastuse mustand) või Deadline (tähtaeg, kui kirjas on). Vaata, kuidas
    // eval ja CLI väljund muutuvad, ja mõtle, millised väljad peaksid olema nullable.
}
