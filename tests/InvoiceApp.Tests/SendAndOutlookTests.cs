using System.Net;
using System.Text;
using InvoiceApp.Data;
using InvoiceApp.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using MimeKit;
using static InvoiceApp.Tests.TestHost;

namespace InvoiceApp.Tests;

public class MonthMailTests
{
    [Fact]
    public async Task Email_has_confirmed_invoices_csv_and_opens_as_draft()
    {
        using var host = new TestHost();
        var settings = new OrganizationSettings(host.Db, new EphemeralDataProtectionProvider());
        var doc = await host.UploadAndProcessAsync(Bilderman.Id, "ost.pdf", Invoices.Purchase());
        await host.Documents.ConfirmAsync(Bilderman.Id, doc.Id);
        await host.UploadAndProcessAsync(Bilderman.Id, "kinnitamata.pdf", Invoices.Purchase(number: "X-9"));

        var mail = new MonthMail(host.Documents, host.Files, settings);
        var message = (await mail.BuildAsync(Bilderman.Id, Period.Month(2026, 11), "rp@naide.ee"))!;

        Assert.Equal("rp@naide.ee", message.To.Mailboxes.Single().Address);
        var files = message.Attachments.OfType<MimePart>().Select(a => a.FileName).ToList();
        Assert.Equal(2, files.Count);                                     // 1 kinnitatud arve + CSV
        Assert.Contains("kaibemaks-2026-11.csv", files);

        var eml = Encoding.UTF8.GetString(MonthMail.ToEml(message));
        Assert.Contains("X-Unsent: 1", eml);                              // Outlook avab mustandina
    }

    [Fact]
    public async Task No_email_without_confirmed_invoices()
    {
        using var host = new TestHost();
        var mail = new MonthMail(host.Documents, host.Files, new OrganizationSettings(host.Db, new EphemeralDataProtectionProvider()));

        Assert.Null(await mail.BuildAsync(Bilderman.Id, Period.Month(2026, 11), "rp@naide.ee"));
    }

    [Fact]
    public async Task Accountant_email_is_validated()
    {
        using var host = new TestHost();
        var settings = new OrganizationSettings(host.Db, new EphemeralDataProtectionProvider());

        await Assert.ThrowsAsync<InvalidOperationException>(() => settings.SetAccountantEmailAsync(Bilderman.Id, "pole aadress"));
        await settings.SetAccountantEmailAsync(Bilderman.Id, " rp@naide.ee ");
        Assert.Equal("rp@naide.ee", (await settings.GetAsync(Bilderman.Id))!.AccountantEmail);
    }
}

public class MicrosoftConnectionTests
{
    sealed class Http(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>Microsofti sisselogimine: koodi päring → „ootan“ → token → /me.</summary>
    sealed class FakeMicrosoft : HttpMessageHandler
    {
        public int TokenCalls;
        public List<string> Forms { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            if (request.Content is not null)
                Forms.Add(await request.Content.ReadAsStringAsync(ct));
            string json;
            var status = HttpStatusCode.OK;
            if (url.EndsWith("/devicecode"))
                json = """{"user_code":"ABCD-1234","device_code":"dev-1","verification_uri":"https://microsoft.com/devicelogin","expires_in":900,"interval":1}""";
            else if (url.EndsWith("/token") && ++TokenCalls == 1)
                (json, status) = ("""{"error":"authorization_pending"}""", HttpStatusCode.BadRequest);
            else if (url.EndsWith("/token"))
                json = """{"access_token":"at-1","refresh_token":"rt-1","expires_in":3600}""";
            else
                json = """{"mail":"kert@bilderman.eu"}""";
            return new HttpResponseMessage(status) { Content = new StringContent(json) };
        }
    }

    [Fact]
    public async Task Device_code_flow_connects_and_stores_token_encrypted()
    {
        using var host = new TestHost();
        var fake = new FakeMicrosoft();
        var config = new ConfigurationBuilder().Build();
        var ms = new MicrosoftConnection(host.Db, new EphemeralDataProtectionProvider(), new Http(fake), config, TimeProvider.System);
        await ms.SaveClientIdAsync(Bilderman.Id, "11111111-2222-3333-4444-555555555555");

        var code = await ms.StartAsync(Bilderman.Id);
        Assert.Equal("ABCD-1234", code.UserCode);
        Assert.Contains("Mail.ReadWrite", Uri.UnescapeDataString(fake.Forms[0]));

        Assert.False(await ms.PollAsync(Bilderman.Id, code));    // kasutaja pole veel sisestanud
        Assert.True(await ms.PollAsync(Bilderman.Id, code));

        await using var db = host.Db.CreateDbContext();
        var org = db.Organizations.Single(o => o.Id == Bilderman.Id);
        Assert.Equal("kert@bilderman.eu", org.MicrosoftAccountEmail);
        Assert.DoesNotContain("rt-1", org.MicrosoftTokenProtected);
        Assert.NotNull(await ms.GetClientAsync(Bilderman.Id));
    }

    [Fact]
    public async Task Client_id_must_be_a_guid()
    {
        using var host = new TestHost();
        var ms = new MicrosoftConnection(host.Db, new EphemeralDataProtectionProvider(), new Http(new FakeMicrosoft()),
            new ConfigurationBuilder().Build(), TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ms.SaveClientIdAsync(Bilderman.Id, "minu-rakendus"));
    }
}
