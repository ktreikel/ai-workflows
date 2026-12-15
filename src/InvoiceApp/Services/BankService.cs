using InvoiceApp.Data;
using InvoiceCollector.Bank;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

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
        if (forPeriod is not null)
            _ = Period.Parse(forPeriod);   // viskab FormatException, kui vigane

        tx.Kind = kind;
        tx.DocumentId = KeepsDocument(kind) ? documentId : null;
        tx.PersonId = NeedsPerson(kind) || kind == BankKind.ExpenseReimbursement ? personId : null;
        tx.ForPeriod = kind is BankKind.Salary or BankKind.Mileage ? forPeriod : null;
        tx.Note = string.IsNullOrWhiteSpace(note) ? tx.Note : note.Trim()[..Math.Min(note.Trim().Length, 500)];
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
        var sure = rows.Where(t => t.Kind is BankKind.PurchaseInvoice or BankKind.SalesInvoice or BankKind.TaxPayment
                                                or BankKind.BankFee or BankKind.OwnTransfer
                                   && (t.Kind is not (BankKind.PurchaseInvoice or BankKind.SalesInvoice) || t.DocumentId is not null)
                                   && !(t.Note?.Contains("vali õige", StringComparison.Ordinal) ?? false))
            .ToList();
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
        foreach (var tx in tracked.Where(t => !t.Confirmed).OrderBy(t => t.BookingDate))
        {
            var candidates = docs.Where(d => !used.Contains(d.Id)).Select(Candidate).ToList();
            var suggestion = BankMatcher.Suggest(ToEntry(tx), candidates, people, ownIbans, org.Name);
            tx.Kind = suggestion.Kind;
            tx.DocumentId = suggestion.DocumentId;
            tx.PersonId = suggestion.PersonId;
            tx.Note = suggestion.Reason;
            if (suggestion.DocumentId is { } d)
                used.Add(d);
        }
        await db.SaveChangesAsync(ct);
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
        _ => kind.ToString(),
    };
}
