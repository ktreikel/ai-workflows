using InvoiceApp.Data;
using InvoiceCollector.Bank;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

/// <summary>Arve makse, mis tehti enne arve KMD kuud.</summary>
public sealed record Prepayment(Document Document, DateOnly PaidOn);

public sealed record BankImportResult(int Added, int AlreadyThere, IReadOnlyList<string> Months);

/// <summary>
/// Pangaväljavõte: import (camt.053), sidumine arvete ja inimestega, inimese otsused.
/// Kood pakub, inimene kinnitab – kinnitatud rida koodi uuesti sidumine ei muuda.
/// </summary>
public sealed class BankService(IDbContextFactory<AppDbContext> dbFactory, TimeProvider clock)
{
    public const long MaxFileBytes = 20 * 1024 * 1024;

    public async Task<BankImportResult> ImportAsync(Guid organizationId, byte[] data, CancellationToken ct = default)
    {
        if (data.Length == 0 || data.Length > MaxFileBytes)
            throw new InvalidOperationException("Väljavõtte fail on tühi või liiga suur (kuni 20 MB).");
        if (!Camt053Reader.LooksLikeCamt053(data))
            throw new InvalidOperationException("See ei ole ISO 20022 kontoväljavõte. LHV internetipangas: Konto väljavõte → vorming „XML“ (või „XML (uus)“).");

        IReadOnlyList<BankEntry> entries;
        try { entries = Camt053Reader.Read(data); }
        catch (FormatException ex) { throw new InvalidOperationException(ex.Message, ex); }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var refs = entries.Select(e => e.BankRef).ToList();
        var existing = (await db.BankTransactions.AsNoTracking()
                .Where(t => t.OrganizationId == organizationId && refs.Contains(t.BankRef))
                .Select(t => new { t.AccountIban, t.BankRef })
                .ToListAsync(ct))
            .Select(t => (t.AccountIban, t.BankRef))
            .ToHashSet();

        var fresh = entries
            .Where(e => !existing.Contains((e.AccountIban, e.BankRef)))
            .DistinctBy(e => (e.AccountIban, e.BankRef))
            .ToList();
        var now = clock.GetUtcNow();
        var added = fresh.Select(e => new BankTransaction
        {
            OrganizationId = organizationId,
            AccountIban = e.AccountIban,
            BookingDate = e.BookingDate,
            Amount = e.Amount,
            Currency = e.Currency,
            CounterpartyName = Cut(e.CounterpartyName, 300),
            CounterpartyIban = e.CounterpartyIban,
            Reference = Cut(e.Reference, 100),
            Description = Cut(e.Description, 1000),
            BankRef = Cut(e.BankRef, 100)!,
            BankCode = Cut(e.BankCode, 50),
            ImportedAt = now,
        }).ToList();

        db.BankTransactions.AddRange(added);
        await db.SaveChangesAsync(ct);

        if (added.Count > 0)
            await SuggestAsync(db, organizationId, added, ct);

        var months = added.Select(t => t.BookingDate.ToString("yyyy-MM")).Distinct().Order().ToList();
        return new BankImportResult(added.Count, entries.Count - fresh.Count, months);
    }

    public async Task<IReadOnlyList<BankTransaction>> ListAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.BankTransactions.AsNoTracking()
            .Where(t => t.OrganizationId == organizationId && t.BookingDate >= period.From && t.BookingDate <= period.ToInclusive)
            .OrderBy(t => t.BookingDate).ThenBy(t => t.ImportedAt)
            .ToListAsync(ct);
    }

    /// <summary>Kõik read kuni kuupäevani – omaniku arvelduskonto saldo jaoks.</summary>
    public async Task<decimal> OwnerBalanceAsync(Guid organizationId, Guid personId, DateOnly upTo, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var amounts = await db.BankTransactions.AsNoTracking()
            .Where(t => t.OrganizationId == organizationId && t.PersonId == personId && t.BookingDate <= upTo && t.Confirmed
                        && (t.Kind == BankKind.OwnerAccount || t.Kind == BankKind.PrivateOwed))
            .Select(t => t.Amount)
            .ToListAsync(ct);
        // + = firma võlgneb omanikule (omanik laenas), − = omanik võlgneb firmale.
        return amounts.Sum();
    }

    /// <summary>Inimese otsus: mis see rida on. Salvestamine = kinnitamine.</summary>
    public async Task SetAsync(Guid organizationId, Guid id, BankKind kind, Guid? documentId, Guid? personId, string? forPeriod, string? note, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tx = await db.BankTransactions.FirstOrDefaultAsync(t => t.OrganizationId == organizationId && t.Id == id, ct)
                 ?? throw new InvalidOperationException("Pangarida ei leitud.");

        if (documentId is { } docId && !await db.Documents.AnyAsync(d => d.OrganizationId == organizationId && d.Id == docId, ct))
            throw new InvalidOperationException("Arvet ei leitud.");
        if (personId is { } pid && !await db.People.AnyAsync(p => p.OrganizationId == organizationId && p.Id == pid, ct))
            throw new InvalidOperationException("Inimest ei leitud.");
        if (NeedsPerson(kind) && personId is null)
            throw new InvalidOperationException("Vali inimene, kellele see makse tehti.");
        if (kind is BankKind.PurchaseInvoice or BankKind.SalesInvoice && documentId is null)
            throw new InvalidOperationException("Vali arve, millega see makse seotud on.");
        if (kind == BankKind.Unexplained)
            throw new InvalidOperationException("Vali, mis see rida on.");
        if (NeedsNote(kind) && string.IsNullOrWhiteSpace(note) && string.IsNullOrWhiteSpace(tx.Note))
            throw new InvalidOperationException("Kirjuta märkusesse, mis see oli (raamatupidaja ja maksuamet küsivad).");
        if (forPeriod is not null)
            _ = Period.Parse(forPeriod);   // viskab FormatException, kui vigane

        tx.Kind = kind;
        tx.DocumentId = KeepsDocument(kind) ? documentId : null;
        tx.PersonId = NeedsPerson(kind) || kind == BankKind.ExpenseReimbursement ? personId : null;
        tx.ForPeriod = kind is BankKind.Salary or BankKind.Mileage ? forPeriod : null;
        tx.Note = string.IsNullOrWhiteSpace(note) ? tx.Note : note.Trim()[..Math.Min(note.Trim().Length, 500)];
        tx.Flag = null;          // inimene vaatas üle ja otsustas
        tx.Confirmed = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Võta kinnitus maha (vale otsus) – rida läheb tagasi koodi pakkumise juurde.</summary>
    public async Task ReopenAsync(Guid organizationId, Guid id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tx = await db.BankTransactions.FirstOrDefaultAsync(t => t.OrganizationId == organizationId && t.Id == id, ct);
        if (tx is null)
            return;
        tx.Confirmed = false;
        await db.SaveChangesAsync(ct);
        await SuggestAsync(db, organizationId, [tx], ct);
    }

    /// <summary>Kinnita kõik kindlad pakkumised korraga (arved, maksud, pangatasud, oma kontod).</summary>
    public async Task<int> ConfirmSuggestionsAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.BankTransactions
            .Where(t => t.OrganizationId == organizationId && !t.Confirmed
                        && t.BookingDate >= period.From && t.BookingDate <= period.ToInclusive)
            .ToListAsync(ct);
        var sure = rows.Where(Confirmable).ToList();
        foreach (var t in sure)
            t.Confirmed = true;
        await db.SaveChangesAsync(ct);
        return sure.Count;
    }

    /// <summary>Seo kinnitamata read uuesti – nt kui vahepeal tuli postist puuduv arve.</summary>
    public async Task RematchAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.BankTransactions
            .Where(t => t.OrganizationId == organizationId && !t.Confirmed
                        && t.BookingDate >= period.From && t.BookingDate <= period.ToInclusive)
            .ToListAsync(ct);
        if (rows.Count > 0)
            await SuggestAsync(db, organizationId, rows, ct);
    }

    /// <summary>Arved, mida pangareaga siduda saab (valikukasti jaoks): ±3 kuud, veel sidumata.</summary>
    public async Task<IReadOnlyList<Document>> LinkableDocumentsAsync(Guid organizationId, BankTransaction tx, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (from, to) = (tx.BookingDate.AddMonths(-4), tx.BookingDate.AddMonths(1));
        var linked = await LinkedDocumentIdsAsync(db, organizationId, except: tx.Id, ct);
        var direction = tx.Amount > 0 ? InvoiceDirection.Sale : InvoiceDirection.Purchase;
        var docs = await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && d.Direction == direction
                        && d.Status != DocumentStatus.Rejected && d.Status != DocumentStatus.Failed
                        && d.AccountingDate >= from && d.AccountingDate <= to)
            .ToListAsync(ct);
        return docs.Where(d => !linked.Contains(d.Id))
            .OrderBy(d => Math.Abs((d.EurData().TotalAmount ?? 0) - Math.Abs(tx.Amount)))
            .ThenByDescending(d => d.AccountingDate)
            .ToList();
    }

    /// <summary>Kas arve on makstud (seotud pangareaga) – arve id → makse kuupäev.</summary>
    public async Task<Dictionary<Guid, DateOnly>> PaymentsAsync(Guid organizationId, IEnumerable<Guid> documentIds, CancellationToken ct = default)
    {
        var ids = documentIds.ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return (await db.BankTransactions.AsNoTracking()
                .Where(t => t.OrganizationId == organizationId && t.DocumentId != null && ids.Contains(t.DocumentId.Value))
                .Select(t => new { t.DocumentId, t.BookingDate })
                .ToListAsync(ct))
            .GroupBy(t => t.DocumentId!.Value)
            .ToDictionary(g => g.Key, g => g.Max(t => t.BookingDate));
    }

    async Task SuggestAsync(AppDbContext db, Guid organizationId, IReadOnlyList<BankTransaction> rows, CancellationToken ct)
    {
        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == organizationId, ct);
        var from = rows.Min(r => r.BookingDate).AddMonths(-4);
        var to = rows.Max(r => r.BookingDate).AddMonths(1);
        var docs = await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId
                        && d.Status != DocumentStatus.Rejected && d.Status != DocumentStatus.Failed && d.Status != DocumentStatus.Processing
                        && d.AccountingDate >= from && d.AccountingDate <= to)
            .ToListAsync(ct);
        var people = (await db.People.AsNoTracking().Where(p => p.OrganizationId == organizationId && p.Active).ToListAsync(ct))
            .Select(p => new MatchPerson(p.Id, p.Name, p.Iban, p.IsOwner))
            .ToList();
        var ownIbans = (await db.BankTransactions.AsNoTracking()
                .Where(t => t.OrganizationId == organizationId)
                .Select(t => t.AccountIban).Distinct().ToListAsync(ct))
            .ToHashSet();

        var rowIds = rows.Select(r => r.Id).ToHashSet();
        var used = (await LinkedDocumentIdsAsync(db, organizationId, except: null, ct))
            .Where(id => !rows.Any(r => r.DocumentId == id && !r.Confirmed))
            .ToHashSet();
        // Kinnitatud ridade arved jäävad hõivatuks; kinnitamata ridade omad vabanevad uueks sidumiseks.
        foreach (var r in rows.Where(r => !r.Confirmed))
            r.DocumentId = null;

        var tracked = await db.BankTransactions.Where(t => rowIds.Contains(t.Id)).ToListAsync(ct);
        var history = await HistoryAsync(db, organizationId, ct);
        var monthFrom = new DateOnly(tracked.Min(t => t.BookingDate).Year, tracked.Min(t => t.BookingDate).Month, 1).AddDays(-7);
        var monthTo = tracked.Max(t => t.BookingDate).AddDays(7);
        var neighbours = (await db.BankTransactions.AsNoTracking()
                .Where(t => t.OrganizationId == organizationId && t.BookingDate >= monthFrom && t.BookingDate <= monthTo)
                .ToListAsync(ct))
            .Select(ToEntry).ToList();

        foreach (var tx in tracked.Where(t => !t.Confirmed).OrderBy(t => t.BookingDate))
        {
            var entry = ToEntry(tx);
            var candidates = docs.Where(d => !used.Contains(d.Id)).Select(Candidate).ToList();
            var suggestion = BankMatcher.Suggest(entry, candidates, people, ownIbans, org.Name);
            tx.Kind = suggestion.Kind;
            tx.DocumentId = suggestion.DocumentId;
            tx.PersonId = suggestion.PersonId;
            tx.Note = suggestion.Reason;
            tx.SuggestedBy = suggestion.Kind == BankKind.Unexplained ? null : "reegel";
            var flags = new List<string>();
            // Reegel, mis pole kindel (nt kuluhüvitis summa järgi, laekumine omanikult), vajab inimese pilku.
            if (!suggestion.Certain && suggestion.Kind != BankKind.Unexplained)
                flags.Add(suggestion.Reason);

            // Reeglid ei osanud: kas inimene on sama asja varem kinnitanud?
            if (suggestion.Kind == BankKind.Unexplained && BankHistory.Guess(entry, suggestion.PersonId, history) is { } guess)
            {
                tx.Kind = guess.Kind;
                tx.PersonId = guess.PersonId ?? suggestion.PersonId;
                tx.Note = guess.Reason;
                tx.SuggestedBy = "ajalugu";
                if (guess.Flag is not null)
                    flags.Add(guess.Flag);
            }
            if (suggestion.DocumentId is { } d)
                used.Add(d);

            flags.AddRange(BankHistory.Flags(entry, tx.Kind, history, neighbours));
            tx.Flag = Cut(flags.Count == 0 ? null : string.Join("; ", flags.Distinct()), 300);
        }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Inimese kinnitatud read viimase kahe aasta jooksul – nendest õpitakse.</summary>
    static async Task<List<HistoryRow>> HistoryAsync(AppDbContext db, Guid organizationId, CancellationToken ct)
    {
        var since = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-2);
        return (await db.BankTransactions.AsNoTracking()
                .Where(t => t.OrganizationId == organizationId && t.Confirmed && t.BookingDate >= since)
                .ToListAsync(ct))
            .Select(t => new HistoryRow(ToEntry(t), t.Kind, t.PersonId))
            .ToList();
    }

    /// <summary>Selgitamata read, mida AI-le saata saab (kuu kaupa, kinnitamata).</summary>
    public async Task<int> UnexplainedCountAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.BankTransactions.CountAsync(t => t.OrganizationId == organizationId && !t.Confirmed && t.Kind == BankKind.Unexplained
                                                          && t.BookingDate >= period.From && t.BookingDate <= period.ToInclusive, ct);
    }

    /// <summary>
    /// AI pakub selgitamata ridadele liigi. AI-le läheb teise poole nimi, selgitus, viide, summa ja kuupäev;
    /// inimeste nimede asemel sildid (P1 = omanik…), IBAN-e ja isikukoode ei saadeta.
    /// Pakkumine jääb kinnitamata; ebakindel või isiklik märgitakse üle vaatamiseks.
    /// </summary>
    public async Task<int> SuggestWithAiAsync(Guid organizationId, Period period, InvoiceCollector.Ai.IStructuredAi ai, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == organizationId, ct);
        var rows = await db.BankTransactions
            .Where(t => t.OrganizationId == organizationId && !t.Confirmed && t.Kind == BankKind.Unexplained
                        && t.BookingDate >= period.From && t.BookingDate <= period.ToInclusive)
            .OrderBy(t => t.BookingDate)
            .ToListAsync(ct);
        if (rows.Count == 0)
            return 0;

        var people = await db.People.AsNoTracking().Where(p => p.OrganizationId == organizationId && p.Active).OrderByDescending(p => p.IsOwner).ThenBy(p => p.Name).ToListAsync(ct);
        var labels = people.Select((p, i) => (Person: p, Label: $"P{i + 1}")).ToList();
        var labelOf = labels.ToDictionary(x => x.Person.Id, x => x.Label);
        var personOf = labels.ToDictionary(x => x.Label, x => x.Person, StringComparer.OrdinalIgnoreCase);
        var aiPeople = labels.Select(x => new AiPersonInfo(x.Label,
            (x.Person.IsOwner ? "omanik, " : "") + (x.Person.Contract == ContractType.Employment ? "tööleping" : "juhatuse liige"))).ToList();
        var soleOwner = people.Count(p => p.IsOwner) == 1 ? people.First(p => p.IsOwner) : null;

        var examples = (await HistoryAsync(db, organizationId, ct))
            .Where(h => h.PersonId is null)
            .OrderByDescending(h => h.Entry.BookingDate)
            .Select(h => (Name: BankHistory.Display(h.Entry), h.Kind))
            .Where(h => h.Name is not null)
            .DistinctBy(h => h.Name)
            .Take(40)
            .Select(h => new AiHistoryExample(h.Name!, h.Kind))
            .ToList();

        var applied = 0;
        foreach (var batch in rows.Chunk(BankAiClassifier.MaxRows))
        {
            var input = batch.Select(t => new AiBankRow(
                // Inimese nimi ja konto jäävad siia arvutisse – AI näeb ainult silti.
                t.PersonId is { } pid && labelOf.ContainsKey(pid)
                    ? ToEntry(t) with { CounterpartyName = null, CounterpartyIban = null }
                    : ToEntry(t) with { CounterpartyIban = null },
                t.PersonId is { } id && labelOf.TryGetValue(id, out var l) ? l : null)).ToList();

            var suggestions = await BankAiClassifier.SuggestAsync(ai, org.Name, input, aiPeople, examples, ct);
            foreach (var s in suggestions)
            {
                var tx = batch[s.Index];
                var person = s.PersonLabel is { } label && personOf.TryGetValue(label, out var p) ? p.Id : tx.PersonId;
                if (NeedsPerson(s.Kind) && person is null)
                    person = soleOwner?.Id;
                if (NeedsPerson(s.Kind) && person is null)
                    continue;   // ei tea, kellega seotud – jääb inimese otsustada

                tx.Kind = s.Kind;
                tx.PersonId = NeedsPerson(s.Kind) ? person : tx.PersonId;
                tx.Note = "AI: " + s.Reason;
                tx.SuggestedBy = s.Kind == BankKind.Unexplained ? tx.SuggestedBy : "AI";
                var flags = new[] { tx.Flag, s.Flag }.Where(f => f is not null).Distinct();
                tx.Flag = Cut(string.Join("; ", flags) is { Length: > 0 } joined ? joined : null, 300);
                applied++;
            }
        }
        await db.SaveChangesAsync(ct);
        return applied;
    }

    static async Task<HashSet<Guid>> LinkedDocumentIdsAsync(AppDbContext db, Guid organizationId, Guid? except, CancellationToken ct) =>
        (await db.BankTransactions.AsNoTracking()
            .Where(t => t.OrganizationId == organizationId && t.DocumentId != null && (except == null || t.Id != except))
            .Select(t => t.DocumentId!.Value)
            .ToListAsync(ct))
        .ToHashSet();

    static MatchCandidate Candidate(Document d)
    {
        var eur = d.EurData();
        return new MatchCandidate(d.Id, d.Direction, d.Counterparty(), d.Data.InvoiceNumber,
            d.Data.InvoiceDate ?? d.AccountingDate,
            eur.Currency == "EUR" ? eur.TotalAmount : null,
            d.Data.TotalAmount, d.Data.Currency ?? "EUR");
    }

    public static BankEntry ToEntry(BankTransaction t) =>
        new(t.AccountIban, t.BookingDate, t.Amount, t.Currency, t.CounterpartyName, t.CounterpartyIban, t.Reference, t.Description, t.BankRef, t.BankCode);

    /// <summary>
    /// Kas pakkumise võib kinnitada koos teistega: liik on valitud, vajalik arve/inimene olemas ja
    /// hoiatust pole (hoiatusega read vaatab inimene ükshaaval üle).
    /// </summary>
    /// <summary>
    /// Ettemaksud: selle kuu kinnitatud makse on seotud arvega, mille KMD kuu on hilisem. Käive (ja ostja
    /// sisendkäibemaks) tekib makse päeval, kui see on varasem kui tarne (KMS § 11 lg 1).
    /// </summary>
    public async Task<IReadOnlyList<Prepayment>> PrepaymentsAsync(Guid organizationId, Period period, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.BankTransactions.AsNoTracking()
            .Where(t => t.OrganizationId == organizationId && t.Confirmed && t.DocumentId != null
                        && (t.Kind == BankKind.PurchaseInvoice || t.Kind == BankKind.SalesInvoice)
                        && t.BookingDate >= period.From && t.BookingDate <= period.ToInclusive)
            .ToListAsync(ct);
        var ids = rows.Select(t => t.DocumentId!.Value).Distinct().ToList();
        var docs = await db.Documents.AsNoTracking()
            .Where(d => d.OrganizationId == organizationId && ids.Contains(d.Id) && d.AccountingDate > period.ToInclusive)
            .ToDictionaryAsync(d => d.Id, ct);
        return rows.Where(t => docs.ContainsKey(t.DocumentId!.Value))
            .Select(t => new Prepayment(docs[t.DocumentId!.Value], t.BookingDate))
            .ToList();
    }

    /// <summary>Muu tulu ja tagastus kinnitatakse alati ükshaaval, selgitusega – need mõjutavad tulu ja KM-i.</summary>
    public static bool Confirmable(BankTransaction t) =>
        !t.Confirmed && t.Kind is not (BankKind.Unexplained or BankKind.OtherIncome or BankKind.Refund) && t.Flag is null
        && (t.Kind is not (BankKind.PurchaseInvoice or BankKind.SalesInvoice) || t.DocumentId is not null)
        && (!NeedsPerson(t.Kind) || t.PersonId is not null)
        && !(t.Note?.Contains("vali õige", StringComparison.Ordinal) ?? false);

    public static bool NeedsNote(BankKind kind) =>
        kind is BankKind.ExpenseWithoutInvoice or BankKind.OtherIncome or BankKind.Refund;

    public static bool NeedsPerson(BankKind kind) =>
        kind is BankKind.Salary or BankKind.Dividend or BankKind.Mileage or BankKind.OwnerAccount or BankKind.PrivateOwed or BankKind.FringeBenefit or BankKind.ExpenseReimbursement;

    public static bool KeepsDocument(BankKind kind) =>
        kind is BankKind.PurchaseInvoice or BankKind.SalesInvoice or BankKind.ExpenseReimbursement or BankKind.FringeBenefit or BankKind.PrivateOwed;

    static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    /// <summary>Selgitused kasutajale – sama sõnastus pangalehel ja kontrollis.</summary>
    public static string Label(BankKind kind) => kind switch
    {
        BankKind.Unexplained => "selgitamata",
        BankKind.PurchaseInvoice => "ostuarve",
        BankKind.SalesInvoice => "müügiarve",
        BankKind.TaxPayment => "maksud",
        BankKind.BankFee => "pangatasu",
        BankKind.OwnTransfer => "oma kontode vahel",
        BankKind.Salary => "palk",
        BankKind.Dividend => "dividend",
        BankKind.ExpenseReimbursement => "kuluhüvitis",
        BankKind.Mileage => "km-hüvitis",
        BankKind.OwnerAccount => "omaniku laen",
        BankKind.PrivateOwed => "isiklik, maksan tagasi",
        BankKind.FringeBenefit => "isiklik, erisoodustus",
        BankKind.ExpenseWithoutInvoice => "kulu ilma arveta",
        BankKind.OtherIncome => "muu tulu",
        BankKind.Interest => "intress",
        BankKind.Refund => "tagastus tarnijalt",
        _ => kind.ToString(),
    };
}
