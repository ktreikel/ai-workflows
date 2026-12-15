using System.Net;
using System.Text;
using InvoiceCollector.Outlook;

namespace InvoiceCollector.Tests;

public class OutlookClientTests
{
    [Fact]
    public void Search_is_kql_with_dates_attachments_and_keywords() =>
        Assert.Equal(
            "received>=2026-11-01 AND received<=2026-11-30 AND hasattachments:true AND (arve OR (tasumisele AND kuulub) OR from:elektrum.ee)",
            OutlookClient.BuildSearch(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ["arve", "tasumisele kuulub", "from:elektrum.ee"]));

    [Theory]
    [InlineData("\"arve\") OR (x", "(arve AND OR AND x)")]   // kasutaja ei saa päringu struktuuri muuta
    [InlineData("   ", "")]
    public void Kql_terms_are_sanitized(string input, string expected) => Assert.Equal(expected, OutlookClient.KqlTerm(input));

    [Fact]
    public async Task Finds_pdf_and_xml_attachments_and_skips_others()
    {
        var pdf = Convert.ToBase64String("%PDF-1.4 x"u8.ToArray());
        var handler = new RoutingHandler(new()
        {
            ["/me/messages?"] = """{"value":[{"id":"m1","subject":"Telia arve","receivedDateTime":"2026-11-02T08:00:00Z","from":{"emailAddress":{"name":"Telia","address":"arve@telia.ee"}}}]}""",
            ["/me/messages/m1/attachments"] = "{\"value\":[" +
                $"{{\"@odata.type\":\"#microsoft.graph.fileAttachment\",\"name\":\"arve.pdf\",\"contentBytes\":\"{pdf}\"}}," +
                $"{{\"@odata.type\":\"#microsoft.graph.fileAttachment\",\"name\":\"logo.png\",\"contentBytes\":\"{pdf}\"}}," +
                $"{{\"@odata.type\":\"#microsoft.graph.fileAttachment\",\"name\":\"e-arve.xml\",\"contentBytes\":\"{Convert.ToBase64String("<x/>"u8.ToArray())}\"}}" +
                "]}",
        });
        var client = new OutlookClient(new HttpClient(handler), _ => Task.FromResult("token-1"));

        var found = new List<MailAttachment>();
        await foreach (var a in client.GetInvoiceAttachmentsAsync(new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), ["arve"]))
            found.Add(a);

        Assert.Equal(new[] { "arve.pdf", "e-arve.xml" }, found.Select(f => f.FileName));
        Assert.Equal("Telia <arve@telia.ee>", found[0].From);
        Assert.Equal("Bearer token-1", handler.Requests[0].Headers.Authorization!.ToString());
        Assert.Contains("%24search=", handler.Requests[0].RequestUri!.AbsoluteUri.Replace("$", "%24"));
    }

    [Fact]
    public async Task Draft_is_created_from_mime_as_base64()
    {
        var handler = new RoutingHandler(new() { ["/me/messages"] = """{"id":"d1","webLink":"https://outlook.live.com/owa/?ItemID=d1"}""" });
        var client = new OutlookClient(new HttpClient(handler), _ => Task.FromResult("t"));
        var message = new MimeKit.MimeMessage { Subject = "Arved" };
        message.To.Add(MimeKit.MailboxAddress.Parse("rp@naide.ee"));
        message.Body = new MimeKit.TextPart("plain") { Text = "Tere" };

        var link = await client.CreateDraftAsync(message);

        Assert.Equal("https://outlook.live.com/owa/?ItemID=d1", link);
        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("text/plain", handler.Requests[0].Content!.Headers.ContentType!.MediaType);
        Assert.Contains("Subject: Arved", Encoding.ASCII.GetString(Convert.FromBase64String(handler.Bodies[0]!)));
    }

    internal sealed class RoutingHandler(Dictionary<string, string> routes) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];
        public List<string?> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            var url = request.RequestUri!.PathAndQuery;
            var match = routes.Where(r => url.Contains(r.Key, StringComparison.Ordinal)).OrderByDescending(r => r.Key.Length).FirstOrDefault();
            return match.Key is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":{"message":"not found"}}""") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(match.Value) };
        }
    }
}
