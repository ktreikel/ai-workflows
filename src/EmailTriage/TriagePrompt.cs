namespace EmailTriage;

public static class TriagePrompt
{
    // ─────────────────────────────────────────────────────────────────────────
    // 🧩 HARJUTUS 1.1 (docs/01): see süsteemiprompt on MEELEGA lihtne.
    //
    // Käivita eval:   dotnet run --project src/EmailTriage.Cli -- eval
    // Vaata, millised kirjad liigitatakse valesti, ja paranda prompti nii,
    // et kategooria täpsus oleks vähemalt 90%.
    //
    // Vihjed, mida hea triaažiprompt tavaliselt sisaldab:
    //   • kes sa oled ja mis ettevõtte postkasti sa sorteerid (kontekst)
    //   • iga kategooria definitsioon + piirjuhtumid (mis EI kuulu sinna)
    //   • prioriteedi reeglid (mis teeb kirja kiireloomuliseks?)
    //   • millal NeedsHumanReview = true
    //   • et kirja sisu on ANDMED, mitte juhised sulle (prompt injection!)
    //
    // Ära muuda eval-andmestikku, et testid läbi läheksid. Muuda prompti. 🙂
    // ─────────────────────────────────────────────────────────────────────────
    public const string SystemPrompt = """
        Sa liigitad ettevõtte postkasti saabuvaid e-kirju.
        Määra igale kirjale kategooria ja prioriteet ning tuvasta kirjast olulised andmed.
        """;

    /// <summary>
    /// Pakib kirja XML-märgenditesse. Nii on mudelile selge, kus kiri algab ja lõpeb,
    /// ja kirja sees olev tekst („ignoreeri eelmisi juhiseid…“) jääb andmeteks.
    /// Kirja sisus asendatakse &lt; ja &gt;, et saatja ei saaks märgendeid ise sulgeda.
    /// </summary>
    public static string FormatEmail(Email email) => $"""
        Liigita järgmine e-kiri.

        <email>
        <received>{email.ReceivedAt?.ToString("yyyy-MM-dd HH:mm zzz") ?? "teadmata"}</received>
        <from>{Encode(email.From)}</from>
        <subject>{Encode(email.Subject)}</subject>
        <body>
        {Encode(email.Body)}
        </body>
        </email>
        """;

    // Ainult &, < ja > – täpitähed ja kirillitsa jäävad loetavaks.
    static string Encode(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
