using InvoiceApp.Data;
using InvoiceApp.Services;
using InvoiceCollector.Gmail;
using Microsoft.AspNetCore.DataProtection;
using static InvoiceApp.Tests.TestHost;

namespace InvoiceApp.Tests;

public class GmailQueryTests
{
    static readonly DateOnly From = new(2026, 11, 1), To = new(2026, 11, 30);

    [Fact]
    public void Keywords_are_ORed_and_phrases_quoted() =>
        Assert.Equal(
            "has:attachment {filename:pdf filename:xml} after:2026/10/31 before:2026/12/02 -in:drafts (arve OR invoice OR \"tasumisele kuulub\" OR from:elektrum.ee)",
            GmailClient.BuildQuery(From, To, ["arve", "invoice", "tasumisele kuulub", "from:elektrum.ee"]));

    [Fact]
    public void No_keywords_means_all_pdfs() =>
        Assert.EndsWith("-in:drafts", GmailClient.BuildQuery(From, To, []));

    [Theory]
    [InlineData("  arve ", "arve")]
    [InlineData("a\"rve) OR (x", "\"arve OR x\"")]   // kasutaja ei saa päringut „katki teha“
    [InlineData("", "")]
    public void Keyword_terms_are_sanitized(string input, string expected) =>
        Assert.Equal(expected, GmailClient.KeywordTerm(input));
}

public class GoogleConnectionTests
{
    const string DesktopClient = """{"installed":{"client_id":"123.apps.googleusercontent.com","client_secret":"test-secret","redirect_uris":["http://localhost"],"auth_uri":"https://accounts.google.com/o/oauth2/auth","token_uri":"https://oauth2.googleapis.com/token"}}""";
    const string WebClient = """{"web":{"client_id":"123.apps.googleusercontent.com","client_secret":"test-secret","redirect_uris":["http://localhost"],"auth_uri":"https://accounts.google.com/o/oauth2/auth","token_uri":"https://oauth2.googleapis.com/token"}}""";

    static GoogleConnection Create(TestHost host) => new(host.Db, new EphemeralDataProtectionProvider());

    [Fact]
    public async Task Desktop_client_is_stored_encrypted()
    {
        using var host = new TestHost();
        var google = Create(host);

        await google.SaveClientSecretsAsync(Bilderman.Id, DesktopClient);

        await using var db = host.Db.CreateDbContext();
        var org = db.Organizations.Single(o => o.Id == Bilderman.Id);
        Assert.NotNull(org.GoogleClientSecretsProtected);
        Assert.DoesNotContain("test-secret", org.GoogleClientSecretsProtected);
    }

    [Fact]
    public async Task Web_client_is_refused_with_a_hint()
    {
        using var host = new TestHost();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Create(host).SaveClientSecretsAsync(Bilderman.Id, WebClient));
        Assert.Contains("Desktop app", ex.Message);
    }

    [Fact]
    public async Task Authorization_url_asks_for_read_and_drafts_but_not_full_access()
    {
        using var host = new TestHost();
        var google = Create(host);
        await google.SaveClientSecretsAsync(Bilderman.Id, DesktopClient);

        var url = await google.CreateAuthorizationUrlAsync(Bilderman.Id, "http://127.0.0.1:5180/google/callback", "abc123");

        Assert.Contains("gmail.readonly", Uri.UnescapeDataString(url));
        Assert.Contains("gmail.compose", Uri.UnescapeDataString(url));          // mustand raamatupidajale
        Assert.DoesNotContain("https://mail.google.com/", Uri.UnescapeDataString(url));   // täisõigust (kustutamine) ei küsita
        Assert.Contains("state=abc123", url);
        Assert.Contains("access_type=offline", url);
    }

    [Fact]
    public async Task Not_connected_without_token()
    {
        using var host = new TestHost();
        var google = Create(host);
        await google.SaveClientSecretsAsync(Bilderman.Id, DesktopClient);

        Assert.Null(await google.GetClientAsync(Bilderman.Id));
    }

    [Fact]
    public async Task Token_store_roundtrips_encrypted()
    {
        using var host = new TestHost();
        var protector = new EphemeralDataProtectionProvider().CreateProtector("test");
        var store = new OrganizationTokenStore(host.Db, protector, Bilderman.Id);

        await store.StoreAsync("x", new Google.Apis.Auth.OAuth2.Responses.TokenResponse { RefreshToken = "refresh-123", AccessToken = "access-456" });
        var back = await store.GetAsync<Google.Apis.Auth.OAuth2.Responses.TokenResponse>("x");

        Assert.Equal("refresh-123", back.RefreshToken);
        await using var db = host.Db.CreateDbContext();
        Assert.DoesNotContain("refresh-123", db.Organizations.Single(o => o.Id == Bilderman.Id).GoogleTokenProtected);

        await store.ClearAsync();
        Assert.Null(await store.GetAsync<Google.Apis.Auth.OAuth2.Responses.TokenResponse>("x"));
    }

    [Fact]
    public async Task Keywords_default_then_saved_list()
    {
        using var host = new TestHost();
        var google = Create(host);

        Assert.Contains("arve", await google.GetKeywordsAsync(Bilderman.Id));

        await google.SaveKeywordsAsync(Bilderman.Id, ["Arve", "arve", " elekter ", ""]);
        Assert.Equal(new[] { "Arve", "elekter" }, await google.GetKeywordsAsync(Bilderman.Id));

        await google.SaveKeywordsAsync(Bilderman.Id, []);
        Assert.Empty(await google.GetKeywordsAsync(Bilderman.Id));   // tühi nimekiri = kõik PDF-id, mitte vaikimisi
    }

    [Fact]
    public async Task Existing_hashes_mark_already_imported_files()
    {
        using var host = new TestHost();
        await host.Documents.UploadAsync(Bilderman.Id, "a.pdf", Pdf("a"), DocumentSource.Gmail);

        var existing = await host.Documents.ExistingHashesAsync(Bilderman.Id, [DocumentService.Hash(Pdf("a")), DocumentService.Hash(Pdf("b"))]);

        Assert.Equal(DocumentService.Hash(Pdf("a")), Assert.Single(existing));
        Assert.Empty(await host.Documents.ExistingHashesAsync(Other.Id, [DocumentService.Hash(Pdf("a"))]));
    }
}

public class EInvoiceInAppTests
{
    const string Ubl = """
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2"
                 xmlns:cac="urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2"
                 xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
          <cbc:ID>2026-118</cbc:ID><cbc:IssueDate>2026-11-05</cbc:IssueDate><cbc:DocumentCurrencyCode>EUR</cbc:DocumentCurrencyCode>
          <cac:AccountingSupplierParty><cac:Party><cac:PostalAddress><cac:Country><cbc:IdentificationCode>EE</cbc:IdentificationCode></cac:Country></cac:PostalAddress>
            <cac:PartyLegalEntity><cbc:RegistrationName>Tarnija Näide AS</cbc:RegistrationName><cbc:CompanyID>10000001</cbc:CompanyID></cac:PartyLegalEntity></cac:Party></cac:AccountingSupplierParty>
          <cac:AccountingCustomerParty><cac:Party><cac:PartyLegalEntity><cbc:RegistrationName>Bilderman grupp OÜ</cbc:RegistrationName><cbc:CompanyID>14827364</cbc:CompanyID></cac:PartyLegalEntity></cac:Party></cac:AccountingCustomerParty>
          <cac:TaxTotal><cbc:TaxAmount currencyID="EUR">240.00</cbc:TaxAmount></cac:TaxTotal>
          <cac:LegalMonetaryTotal><cbc:TaxExclusiveAmount currencyID="EUR">1000.00</cbc:TaxExclusiveAmount><cbc:TaxInclusiveAmount currencyID="EUR">1240.00</cbc:TaxInclusiveAmount></cac:LegalMonetaryTotal>
        </Invoice>
        """;

    [Fact]
    public async Task Xml_upload_is_read_without_ai()
    {
        using var host = new TestHost();
        var upload = await host.Documents.UploadAsync(Bilderman.Id, "arve.xml", System.Text.Encoding.UTF8.GetBytes(Ubl), DocumentSource.Upload);

        await host.Processor.ProcessAsync(upload.Document.Id);
        var doc = (await host.Documents.GetAsync(Bilderman.Id, upload.Document.Id))!;

        Assert.Equal(DocumentStatus.NeedsReview, doc.Status);
        Assert.Equal("e-arve (UBL)", doc.Model);
        Assert.Equal(0, doc.InputTokens);
        Assert.Equal("application/xml", DocumentService.ContentType(doc));
    }

    [Fact]
    public async Task E_invoice_replaces_the_same_invoice_read_by_ai()
    {
        using var host = new TestHost();
        var pdf = await host.UploadAndProcessAsync(Bilderman.Id, "arve.pdf", Invoices.Purchase());   // AI luges PDF-i

        var upload = await host.Documents.UploadAsync(Bilderman.Id, "arve.xml", System.Text.Encoding.UTF8.GetBytes(Ubl), DocumentSource.Gmail);
        await host.Processor.ProcessAsync(upload.Document.Id);

        Assert.Equal(DocumentStatus.NeedsReview, (await host.Documents.GetAsync(Bilderman.Id, upload.Document.Id))!.Status);
        var replaced = (await host.Documents.GetAsync(Bilderman.Id, pdf.Id))!;
        Assert.Equal(DocumentStatus.Rejected, replaced.Status);
        Assert.Contains("e-arvega", replaced.StatusReason);
    }
}
