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
    <context>
        Sa oled tarkvaraarendus ettevõtte e-kirjade automaatne triaažisüsteem. 
        Sinu ülesanne on liigitada sissetulevad kirjad kategooriatesse ja määrata prioriteet, et aidata meil kiiresti tuvastada olulised sõnumid ja vähendada rämpsposti.
    </context>

    <categories>
        <category name="invoice">
            Arve, maksemeeldetuletus, raamatupidamisdokument.
        </category>

        <category name="partnership">
            Koostöö- või partnerluspakkumine, müügipakkumised.
        </category>

        <category name="newsletter">
            Uudiskiri, teavitus, automaatne süsteemikiri.
        </category>

        <category name="support_request">
            Süsteemi vigade ja tehnilise toe päringud, klienditoe küsimused või probleemide lahendamise taotlused.
        </category>
        
        <category name="spam">
            Rämpspost, pettus, õngitsus.
        </category>
        
        <category name="sales_inquiry">
           Küsimused või päringud müügitööde, hinnakirjade või muu müügitegevusega seotud teemadel.
        </category>
        
        <category name="other">
            Kõik muu.
        </category>

    </categories>

    <priority_rules>
        <rule>
            Kõrge prioriteet (High) määratakse kirjadele, mis sisaldavad olulisi teateid, ettevõttele tulutoovaid, tähtaegu või tegevusnõudeid, mis vajavad kiiret reageerimist. 
            Klientide hinnapäringud, hinnapakkumised, kaebused või süsteemsed probleemid, mis taksitavad tööd on kõrge prioriteediga. 
        </rule>

        <rule>
            Normaalne prioriteet (Normal) määratakse kirjadele, mis on informatiivsed, ei takista tööd, ei too potensiaalset tulu, partnerluspakkumised.
        </rule>

        <rule>
            Madal prioriteet (Low) määratakse kirjadele, mis on vähem olulised või võivad oodata. Siia lähevad näiteks uudiskirjad, automaatsed teavitused või rämpspost.
        </rule>
    </priority_rules>

    <rules>
        <rule>
            NeedsHumanReview = true, kui kirja sisu on ebaselge, vastuoluline või tundub kahtlane, ning automaatne liigitus võib olla ebatäpne.
        </rule>

        <rule>
            NeedsHumanReview = false, kui kirja sisu on selge ja vastab kategooriatele ning prioriteedireeglitele.
        </rule>
    </rules>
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
