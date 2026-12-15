using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace InvoiceCollector.Bank;

/// <summary>
/// Üks rida pangaväljavõttel. Amount on märgiga: + raha tuli sisse, − läks välja.
/// Counterparty on teine pool: väljamineku puhul saaja, laekumise puhul maksja.
/// </summary>
public sealed record BankEntry(
    string AccountIban,
    DateOnly BookingDate,
    decimal Amount,
    string Currency,
    string? CounterpartyName,
    string? CounterpartyIban,
    string? Reference,
    string? Description,
    string BankRef,
    string? BankCode)
{
    public bool IsIncoming => Amount > 0;

    /// <summary>Kõik tekstid ühes – sidumisel otsitakse siit arve numbrit ja tarnija nime.</summary>
    public string SearchText => string.Join(' ', new[] { CounterpartyName, Reference, Description }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>
/// ISO 20022 kontoväljavõte (camt.053). Eesti pangad (LHV, SEB, Swedbank, Luminor) annavad selle
/// internetipangas „XML“ valikuga. Toetab versioone 001.02 ja 001.08 – loeme elementide nimede
/// järgi, nimeruumist sõltumata. Pole AI-d: väljavõte on masinloetav, nii et kood loeb selle täpselt.
/// </summary>
public static class Camt053Reader
{
    public static bool LooksLikeCamt053(byte[] data)
    {
        var head = Encoding.UTF8.GetString(data, 0, Math.Min(data.Length, 2048));
        return head.Contains("camt.053", StringComparison.Ordinal) || head.Contains("BkToCstmrStmt", StringComparison.Ordinal);
    }

    public static IReadOnlyList<BankEntry> Read(byte[] data)
    {
        XDocument doc;
        try
        {
            // DTD keelatud (XXE kaitse), nagu e-arvete lugemisel.
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new MemoryStream(data), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FormatException($"Fail ei ole korrektne XML: {ex.Message}", ex);
        }

        var statements = doc.Descendants().Where(e => e.Name.LocalName == "Stmt").ToList();
        if (statements.Count == 0)
            throw new FormatException("See ei ole camt.053 kontoväljavõte (puudub <Stmt>). Vali internetipangas väljavõtte vorminguks XML (ISO 20022).");

        var result = new List<BankEntry>();
        foreach (var stmt in statements)
        {
            var account = Normalize(At(stmt, "Acct", "Id", "IBAN")?.Value) ?? "";
            foreach (var entry in Children(stmt, "Ntry"))
                result.AddRange(ReadEntry(account, entry));
        }
        return result;
    }

    static IEnumerable<BankEntry> ReadEntry(string account, XElement entry)
    {
        var status = At(entry, "Sts", "Cd")?.Value ?? At(entry, "Sts")?.Value;
        if (status is not null && !status.Trim().Equals("BOOK", StringComparison.OrdinalIgnoreCase))
            yield break;   // broneeritud, aga veel kirjendamata read ei ole raamatupidamises

        var amountEl = Child(entry, "Amt") ?? throw new FormatException("Väljavõtte real puudub summa.");
        var currency = amountEl.Attribute("Ccy")?.Value ?? "EUR";
        var amount = ParseAmount(amountEl.Value);
        var debit = Child(entry, "CdtDbtInd")?.Value.Trim() == "DBIT";
        var date = ParseDate(At(entry, "BookgDt", "Dt")?.Value ?? At(entry, "BookgDt", "DtTm")?.Value ?? At(entry, "ValDt", "Dt")?.Value);
        var entryRef = Child(entry, "AcctSvcrRef")?.Value.Trim();
        var bankCode = BankCode(entry);

        var details = Children(entry, "NtryDtls").SelectMany(d => Children(d, "TxDtls")).ToList();
        // Ühel kirjel võib olla mitu tehingut (nt koondmakse) – kui igal on oma summa, jagame need ridadeks.
        var split = details.Count > 1 && details.All(d => TxAmount(d) is not null);
        if (details.Count == 0)
        {
            yield return Make(null, amount, currency, 0);
            yield break;
        }

        for (var i = 0; i < details.Count; i++)
        {
            var tx = details[i];
            var (a, c) = split ? TxAmount(tx)!.Value : (amount, currency);
            yield return Make(tx, a, c, i);
            if (!split)
                yield break;
        }

        BankEntry Make(XElement? tx, decimal a, string c, int index)
        {
            var parties = tx is null ? null : Child(tx, "RltdPties");
            // Väljaminek: teine pool on saaja (Cdtr); laekumine: maksja (Dbtr).
            var party = parties is null ? null : Child(parties, debit ? "Cdtr" : "Dbtr");
            var partyAccount = parties is null ? null : Child(parties, debit ? "CdtrAcct" : "DbtrAcct");
            var name = party?.Descendants().FirstOrDefault(e => e.Name.LocalName == "Nm")?.Value;
            var iban = partyAccount?.Descendants().FirstOrDefault(e => e.Name.LocalName == "IBAN")?.Value;

            var remittance = tx is null ? null : Child(tx, "RmtInf");
            var reference = remittance?.Descendants().FirstOrDefault(e => e.Name.LocalName == "Ref" && e.Parent?.Name.LocalName == "CdtrRefInf")?.Value;
            var text = remittance is null ? null : string.Join(" ", Children(remittance, "Ustrd").Select(u => u.Value.Trim()));

            var txRef = tx is null ? null : (At(tx, "Refs", "AcctSvcrRef")?.Value ?? At(tx, "Refs", "TxId")?.Value ?? At(tx, "Refs", "EndToEndId")?.Value);
            var bankRef = FirstNonEmpty(split ? txRef : null, entryRef, txRef)
                          ?? Fingerprint(account, date, a, name, text);
            if (split && txRef is null)
                bankRef = $"{bankRef}#{index}";

            return new BankEntry(
                account, date, debit ? -Math.Abs(a) : Math.Abs(a), c,
                Clean(name), Normalize(iban), Clean(reference), Clean(text), bankRef, bankCode);
        }
    }

    static (decimal, string)? TxAmount(XElement tx)
    {
        var amt = At(tx, "Amt") ?? At(tx, "AmtDtls", "TxAmt", "Amt") ?? At(tx, "AmtDtls", "InstdAmt", "Amt");
        return amt is null ? null : (ParseAmount(amt.Value), amt.Attribute("Ccy")?.Value ?? "EUR");
    }

    static string? BankCode(XElement entry)
    {
        var domain = At(entry, "BkTxCd", "Domn", "Cd")?.Value;
        var family = At(entry, "BkTxCd", "Domn", "Fmly", "Cd")?.Value;
        var sub = At(entry, "BkTxCd", "Domn", "Fmly", "SubFmlyCd")?.Value;
        var proprietary = At(entry, "BkTxCd", "Prtry", "Cd")?.Value;
        var parts = new[] { domain, family, sub }.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return parts.Count > 0 ? string.Join('/', parts) : Clean(proprietary);
    }

    static decimal ParseAmount(string s) =>
        decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d)
            ? d
            : throw new FormatException($"Vigane summa väljavõttel: {s}");

    static DateOnly ParseDate(string? s)
    {
        if (s is null)
            throw new FormatException("Väljavõtte real puudub kuupäev.");
        var text = s.Trim();
        return DateOnly.TryParseExact(text.Length >= 10 ? text[..10] : text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : throw new FormatException($"Vigane kuupäev väljavõttel: {s}");
    }

    /// <summary>Kui pank ei anna viidet, teeme selle sisust – sama rida teist korda importides ei teki topelt.</summary>
    static string Fingerprint(string account, DateOnly date, decimal amount, string? name, string? text) =>
        "h:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{account}|{date:yyyy-MM-dd}|{amount.ToString(CultureInfo.InvariantCulture)}|{name}|{text}")))[..24];

    static XElement? Child(XElement e, string name) => e.Elements().FirstOrDefault(x => x.Name.LocalName == name);

    static IEnumerable<XElement> Children(XElement e, string name) => e.Elements().Where(x => x.Name.LocalName == name);

    static XElement? At(XElement e, params string[] names)
    {
        XElement? current = e;
        foreach (var n in names)
        {
            current = current is null ? null : Child(current, n);
        }
        return current;
    }

    static string? FirstNonEmpty(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>IBAN ilma tühikuteta suurtähtedes.</summary>
    public static string? Normalize(string? iban) =>
        string.IsNullOrWhiteSpace(iban) ? null : new string(iban.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
}
