using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using MimeMessage = MimeKit.MimeMessage;

namespace InvoiceCollector.Outlook;

/// <summary>
/// Outlook / Microsoft 365 / Outlook.com postkast Microsoft Graphi kaudu – sama töö mis GmailClient:
/// leia PDF/XML-manustega kirjad ja loo mustand (EI saada).
/// Õigus: Mail.ReadWrite (lugemine + mustandid). Ligipääsutoken tuleb väljastpoolt (device code voog rakenduses).
/// </summary>
public sealed class OutlookClient(HttpClient http, Func<CancellationToken, Task<string>> accessToken)
{
    public const string Graph = "https://graph.microsoft.com/v1.0";

    public async Task<string> GetEmailAddressAsync(CancellationToken ct = default)
    {
        var me = await GetJsonAsync($"{Graph}/me?$select=mail,userPrincipalName", ct);
        return me["mail"]?.GetValue<string>() ?? me["userPrincipalName"]?.GetValue<string>() ?? "";
    }

    /// <summary>
    /// KQL otsing kogu postkastist (ka „Saadetud“). Kuupäev on KQL-is päeva täpsusega;
    /// täpne vahemik kontrollitakse koodis Eesti aja järgi.
    /// </summary>
    public static string BuildSearch(DateOnly from, DateOnly to, IEnumerable<string>? keywords = null)
    {
        var kql = $"received>={from:yyyy-MM-dd} AND received<={to:yyyy-MM-dd} AND hasattachments:true";
        var terms = (keywords ?? []).Select(KqlTerm).Where(t => t.Length > 0).Distinct().ToList();
        return terms.Count == 0 ? kql : $"{kql} AND ({string.Join(" OR ", terms)})";
    }

    /// <summary>Märksõna KQL-iks: mitmesõnaline → (sõna AND sõna); operaator (from:x) jääb; jutumärgid ja sulud eemaldatakse.</summary>
    public static string KqlTerm(string keyword)
    {
        var k = keyword.Replace("\"", " ").Replace("(", " ").Replace(")", " ").Trim();
        if (k.Length == 0)
            return "";
        var words = k.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 1 ? words[0] : $"({string.Join(" AND ", words)})";
    }

    public async IAsyncEnumerable<MailAttachment> GetInvoiceAttachmentsAsync(
        DateOnly receivedFrom, DateOnly receivedTo, IEnumerable<string>? keywords, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var search = Uri.EscapeDataString($"\"{BuildSearch(receivedFrom.AddDays(-1), receivedTo.AddDays(1), keywords)}\"");
        string? url = $"{Graph}/me/messages?$search={search}&$select=id,subject,from,receivedDateTime&$top=50";

        while (url is not null)
        {
            var page = await GetJsonAsync(url, ct);
            foreach (var message in page["value"]?.AsArray() ?? [])
            {
                if (message is null)
                    continue;
                var received = DateTimeOffset.Parse(message["receivedDateTime"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture);
                var day = Period.ToTallinnDate(received);
                if (day < receivedFrom || day > receivedTo)
                    continue;

                var id = message["id"]!.GetValue<string>();
                var from = message["from"]?["emailAddress"] is { } address
                    ? $"{address["name"]?.GetValue<string>()} <{address["address"]?.GetValue<string>()}>"
                    : "";
                var subject = message["subject"]?.GetValue<string>() ?? "";

                var attachments = await GetJsonAsync($"{Graph}/me/messages/{Uri.EscapeDataString(id)}/attachments", ct);
                foreach (var attachment in attachments["value"]?.AsArray() ?? [])
                {
                    if (attachment?["@odata.type"]?.GetValue<string>() != "#microsoft.graph.fileAttachment")
                        continue;
                    var name = attachment["name"]?.GetValue<string>() ?? "";
                    if (!IsInvoiceFile(name) || attachment["contentBytes"]?.GetValue<string>() is not { } base64)
                        continue;
                    yield return new MailAttachment(id, from, subject, received, name, Convert.FromBase64String(base64));
                }
            }
            url = page["@odata.nextLink"]?.GetValue<string>();
        }
    }

    /// <summary>Loob mustandi MIME-kirjast (Graph: POST /me/messages, Content-Type text/plain, keha base64). Tagastab veebilingi.</summary>
    public async Task<string?> CreateDraftAsync(MimeMessage message, CancellationToken ct = default)
    {
        using var buffer = new MemoryStream();
        await message.WriteToAsync(buffer, ct);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Graph}/me/messages")
        {
            Content = new StringContent(Convert.ToBase64String(buffer.ToArray()), Encoding.ASCII, "text/plain"),
        };
        var created = await SendAsync(request, ct);
        return created["webLink"]?.GetValue<string>();
    }

    public static bool IsInvoiceFile(string name) =>
        name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase);

    async Task<JsonNode> GetJsonAsync(string url, CancellationToken ct) =>
        await SendAsync(new HttpRequestMessage(HttpMethod.Get, url), ct);

    async Task<JsonNode> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await accessToken(ct));
            using var response = await http.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                var message = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>() ?? body;
                throw new InvalidOperationException($"Outlook vastas veaga {(int)response.StatusCode}: {message}");
            }
            return JsonNode.Parse(body) ?? new JsonObject();
        }
    }
}
