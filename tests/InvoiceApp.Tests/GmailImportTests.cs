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
            "has:attachment filename:pdf after:2026/10/31 before:2026/12/02 -in:drafts (arve OR invoice OR \"tasumisele kuulub\" OR from:elektrum.ee)",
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
    public async Task Authorization_url_asks_only_for_read_access_and_carries_state()
    {
        using var host = new TestHost();
        var google = Create(host);
        await google.SaveClientSecretsAsync(Bilderman.Id, DesktopClient);

        var url = await google.CreateAuthorizationUrlAsync(Bilderman.Id, "http://127.0.0.1:5180/google/callback", "abc123");

        Assert.Contains("gmail.readonly", Uri.UnescapeDataString(url));
        Assert.DoesNotContain("gmail.compose", Uri.UnescapeDataString(url));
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
