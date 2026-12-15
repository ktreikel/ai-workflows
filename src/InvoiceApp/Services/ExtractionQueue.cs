using System.Threading.Channels;
using InvoiceApp.Data;
using Microsoft.EntityFrameworkCore;

namespace InvoiceApp.Services;

/// <summary>
/// Järjekord dokumentidele, mida Claude peab lugema. Üleslaadimine vastab kohe,
/// lugemine (paar sekundit dokumendi kohta) käib taustal.
/// v1: mälus. Kui rakendus taaskäivitub, võtab töötaja „Processing“ olekus dokumendid andmebaasist uuesti üles.
/// SaaS-is mitme serveriga: päris järjekord (nt PostgreSQL-i tabel või RabbitMQ).
/// </summary>
public sealed class ExtractionQueue
{
    readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>();

    public ValueTask EnqueueAsync(Guid documentId, CancellationToken ct = default) => _channel.Writer.WriteAsync(documentId, ct);

    public IAsyncEnumerable<Guid> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

public sealed class ExtractionWorker(
    ExtractionQueue queue,
    DocumentProcessor processor,
    IDbContextFactory<AppDbContext> dbFactory,
    ILogger<ExtractionWorker> log) : BackgroundService
{
    const int MaxParallel = 2;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RequeueUnfinishedAsync(stoppingToken);

        await Parallel.ForEachAsync(queue.ReadAllAsync(stoppingToken),
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = stoppingToken },
            async (id, ct) =>
            {
                try
                {
                    await processor.ProcessAsync(id, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // ProcessAsync salvestab vead ise; siia jõuab ainult ootamatu (nt andmebaas maas).
                    log.LogError(ex, "Dokumendi {DocumentId} töötlemine ebaõnnestus", id);
                }
            });
    }

    async Task RequeueUnfinishedAsync(CancellationToken ct)
    {
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var ids = await db.Documents.Where(d => d.Status == DocumentStatus.Processing).Select(d => d.Id).ToListAsync(ct);
            foreach (var id in ids)
                await queue.EnqueueAsync(id, ct);
            if (ids.Count > 0)
                log.LogInformation("Taaskäivitus: {Count} pooleliolevat dokumenti järjekorda", ids.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Pooleliolevate dokumentide taastamine ebaõnnestus (kas andmebaas töötab?)");
        }
    }
}
