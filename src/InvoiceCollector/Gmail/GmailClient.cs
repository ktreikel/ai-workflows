using System.Runtime.CompilerServices;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Gmail.v1;
using Google.Apis.Gmail.v1.Data;
using Google.Apis.Services;
using Google.Apis.Util.Store;
using MimeMessage = MimeKit.MimeMessage;

namespace InvoiceCollector.Gmail;

/// <summary>
/// Gmail API: PDF-manuste otsing ja mustandi loomine.
///
/// Õigused (scope'id) on minimaalsed:
///   gmail.readonly – loeb kirju, ei saa midagi muuta ega kustutada
///   gmail.compose  – saab luua mustandeid (ja saata, aga see kood ei saada kunagi)
/// </summary>
public sealed class GmailClient(GmailService service) : IMailSource, IDraftWriter
{
    static readonly string[] Scopes = [GmailService.Scope.GmailReadonly, GmailService.Scope.GmailCompose];

    /// <summary>
    /// Avab brauseri Google'i sisselogimiseks (ainult esimesel korral).
    /// Token salvestatakse tokenDirectory kausta – see on sama tundlik kui parool, ära pane reposse.
    /// </summary>
    public static async Task<GmailClient> ConnectAsync(string clientSecretsPath, string tokenDirectory, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(clientSecretsPath))
            throw new FileNotFoundException(
                $"Google'i OAuth faili ei leitud: {clientSecretsPath}. Vaata docs/02-arved-gmailist.md, „Google'i seadistus“.");

        await using var stream = File.OpenRead(clientSecretsPath);
        var secrets = (await GoogleClientSecrets.FromStreamAsync(stream, cancellationToken)).Secrets;

        var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
            secrets, Scopes, "user", cancellationToken, new FileDataStore(tokenDirectory, fullPath: true));

        var service = new GmailService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "Bilderman arvete koguja",
        });
        return new GmailClient(service);
    }

    /// <summary>Valmis volitusega (nt veebirakenduse OAuth-voost) – ilma brauseri avamiseta.</summary>
    public static GmailClient FromCredential(Google.Apis.Http.IConfigurableHttpClientInitializer credential, string applicationName = "Arved") =>
        new(new GmailService(new BaseClientService.Initializer { HttpClientInitializer = credential, ApplicationName = applicationName }));

    public async Task<string> GetEmailAddressAsync(CancellationToken cancellationToken = default) =>
        (await service.Users.GetProfile("me").ExecuteAsync(cancellationToken)).EmailAddress;

    /// <summary>
    /// Gmaili otsingupäring. after/before tõlgendab Gmail oma ajavööndis, seega võtame
    /// ühe päeva varu mõlemalt poolt ja filtreerime täpse aja järgi koodis.
    /// „Saadetud“ on sees – sealt tulevad meie müügiarved. Mustandid mitte.
    /// </summary>
    public static string BuildQuery(DateOnly receivedFrom, DateOnly receivedTo, IEnumerable<string>? keywords = null)
    {
        var query = $"has:attachment {{filename:pdf filename:xml}} after:{receivedFrom.AddDays(-1):yyyy/MM/dd} before:{receivedTo.AddDays(2):yyyy/MM/dd} -in:drafts";
        var terms = (keywords ?? []).Select(KeywordTerm).Where(t => t.Length > 0).Distinct().ToList();
        return terms.Count == 0 ? query : $"{query} ({string.Join(" OR ", terms)})";
    }

    /// <summary>
    /// Üks märksõna Gmaili otsingu jaoks. Mitmesõnaline → jutumärkides fraas („tasumisele kuulub“).
    /// Gmaili operaator (from:elektrum.ee, subject:arve) jääb nii, nagu on.
    /// </summary>
    public static string KeywordTerm(string keyword)
    {
        var k = keyword.Trim().Replace("\"", "").Replace("(", "").Replace(")", "");
        if (k.Length == 0)
            return "";
        if (k.Contains(':') && !k.Contains(' '))
            return k;
        return k.Contains(' ') ? $"\"{k}\"" : k;
    }

    public IAsyncEnumerable<MailAttachment> GetPdfAttachmentsAsync(
        DateOnly receivedFrom, DateOnly receivedTo, CancellationToken cancellationToken = default) =>
        GetPdfAttachmentsAsync(receivedFrom, receivedTo, null, cancellationToken);

    public async IAsyncEnumerable<MailAttachment> GetPdfAttachmentsAsync(
        DateOnly receivedFrom, DateOnly receivedTo, IEnumerable<string>? keywords, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = service.Users.Messages.List("me");
        request.Q = BuildQuery(receivedFrom, receivedTo, keywords);
        request.MaxResults = 100;

        do
        {
            var page = await request.ExecuteAsync(cancellationToken);
            foreach (var reference in page.Messages ?? [])
            {
                var message = await service.Users.Messages.Get("me", reference.Id).ExecuteAsync(cancellationToken);
                var received = DateTimeOffset.FromUnixTimeMilliseconds(message.InternalDate ?? 0);
                var day = Period.ToTallinnDate(received);
                if (day < receivedFrom || day > receivedTo)
                    continue;

                var from = Header(message, "From");
                var subject = Header(message, "Subject");

                foreach (var part in Flatten(message.Payload).Where(IsInvoiceFile))
                {
                    var data = part.Body?.AttachmentId is { } attachmentId
                        ? (await service.Users.Messages.Attachments.Get("me", message.Id, attachmentId).ExecuteAsync(cancellationToken)).Data
                        : part.Body?.Data;
                    if (data is null)
                        continue;

                    yield return new MailAttachment(message.Id, from, subject, received, part.Filename ?? "dokument.pdf", Base64Url.Decode(data));
                }
            }
            request.PageToken = page.NextPageToken;
        }
        while (!string.IsNullOrEmpty(request.PageToken));
    }

    public async Task<string> CreateDraftAsync(MimeMessage message, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await message.WriteToAsync(buffer, cancellationToken);

        var draft = new Draft { Message = new Message { Raw = Base64Url.Encode(buffer.ToArray()) } };
        var created = await service.Users.Drafts.Create(draft, "me").ExecuteAsync(cancellationToken);
        return created.Id;
    }

    static string Header(Message message, string name) =>
        message.Payload?.Headers?.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase))?.Value ?? "";

    /// <summary>Kirja osad on puu (multipart/mixed → multipart/alternative → …). Käime kõik läbi.</summary>
    static IEnumerable<MessagePart> Flatten(MessagePart? part)
    {
        if (part is null)
            yield break;
        yield return part;
        foreach (var child in part.Parts ?? [])
            foreach (var nested in Flatten(child))
                yield return nested;
    }

    /// <summary>Mõned saatjad märgivad PDF-i application/octet-stream'iks – vaatame ka faililaiendit.</summary>
    static bool IsInvoiceFile(MessagePart part) => IsPdf(part) || IsXml(part);

    /// <summary>E-arve XML (UBL, CII, Eesti e-arve) – loetakse ilma AI-ta.</summary>
    static bool IsXml(MessagePart part) =>
        !string.IsNullOrEmpty(part.Filename) && part.Filename.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    static bool IsPdf(MessagePart part) =>
        !string.IsNullOrEmpty(part.Filename) &&
        (part.MimeType == "application/pdf" || part.Filename.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Gmail kasutab URL-safe base64 kodeeringut (- ja _ + ja / asemel).</summary>
public static class Base64Url
{
    public static byte[] Decode(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }

    public static string Encode(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
