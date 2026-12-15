namespace InvoiceApp.Services;

/// <summary>
/// Kus PDF-id asuvad. v1: kaust kettal. SaaS-is hiljem objektisalvestus (S3, Azure Blob) –
/// selleks on liides: vahetad teostuse, ülejäänud kood ei muutu.
/// </summary>
public interface IFileStore
{
    Task<string> SaveAsync(Guid organizationId, Guid documentId, byte[] data, string extension = ".pdf", CancellationToken ct = default);
    Task<byte[]> ReadAsync(string path, CancellationToken ct = default);
}

public sealed class LocalFileStore(string root) : IFileStore
{
    readonly string _root = Path.GetFullPath(root);

    public async Task<string> SaveAsync(Guid organizationId, Guid documentId, byte[] data, string extension = ".pdf", CancellationToken ct = default)
    {
        // Suhteline tee andmebaasi: {org}/{dokument}.pdf. Nimed on Guid-id, kasutaja failinimi siia ei satu.
        var ext = extension is ".xml" ? ".xml" : ".pdf";
        var relative = Path.Combine(organizationId.ToString("N"), documentId.ToString("N") + ext);
        var full = Resolve(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await File.WriteAllBytesAsync(full, data, ct);
        return relative.Replace('\\', '/');
    }

    public Task<byte[]> ReadAsync(string path, CancellationToken ct = default) => File.ReadAllBytesAsync(Resolve(path), ct);

    /// <summary>Kaitse „../../etc/passwd“ stiilis teede vastu: tulemus peab jääma juurkausta sisse.</summary>
    string Resolve(string relative)
    {
        var full = Path.GetFullPath(Path.Combine(_root, relative));
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Tee on väljaspool failihoidlat.");
        return full;
    }
}
