using InvoiceApp.Data;
using InvoiceApp.Services;
using Microsoft.AspNetCore.DataProtection;
using static InvoiceApp.Tests.TestHost;

namespace InvoiceApp.Tests;

public class AiProviderTests
{
    sealed class Http : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    static (OrganizationSettings Settings, ExtractorFactory Factory) Create(TestHost host)
    {
        var settings = new OrganizationSettings(host.Db, new EphemeralDataProtectionProvider());
        return (settings, new ExtractorFactory(settings, new Http()));
    }

    [Theory]
    [InlineData("http://llm.asutus.ee/v1")]     // võrgus ainult https
    [InlineData("ftp://llm.asutus.ee")]
    [InlineData("pole aadress")]
    public async Task Custom_server_address_is_validated(string url)
    {
        using var host = new TestHost();
        var (settings, _) = Create(host);

        await Assert.ThrowsAsync<InvalidOperationException>(() => settings.SetProviderAsync(Bilderman.Id, AiProvider.Custom, "qwen3", url));
    }

    [Theory]
    [InlineData("https://llm.asutus.ee/v1/")]
    [InlineData("http://localhost:11434/v1")]   // kohalik Ollama võib olla http
    public async Task Custom_server_works_without_api_key(string url)
    {
        using var host = new TestHost();
        var (settings, factory) = Create(host);
        await settings.SetProviderAsync(Bilderman.Id, AiProvider.Custom, "qwen3", url);
        var org = (await settings.GetAsync(Bilderman.Id))!;

        Assert.True(settings.IsReady(org));
        Assert.IsType<OpenAiCompatibleExtractor>(factory.CreateAi(org));
        Assert.False(org.AiBaseUrl!.EndsWith('/'));
    }

    [Fact]
    public async Task OpenAi_needs_model_and_key()
    {
        using var host = new TestHost();
        var (settings, factory) = Create(host);

        await Assert.ThrowsAsync<InvalidOperationException>(() => settings.SetProviderAsync(Bilderman.Id, AiProvider.OpenAi, null, null));

        await settings.SetProviderAsync(Bilderman.Id, AiProvider.OpenAi, "some-model", null);
        var withoutKey = (await settings.GetAsync(Bilderman.Id))!;
        Assert.False(settings.IsReady(withoutKey));
        Assert.Throws<InvoiceExtractionException>(() => factory.CreateAi(withoutKey));

        await settings.SetOpenAiKeyAsync(Bilderman.Id, "sk-proj-test-9876");
        var ready = (await settings.GetAsync(Bilderman.Id))!;
        Assert.True(settings.IsReady(ready));
        Assert.Equal("…9876", ready.OpenAiApiKeyHint);
        Assert.IsType<OpenAiCompatibleExtractor>(factory.CreateAi(ready));
    }

    [Fact]
    public async Task Claude_is_the_default()
    {
        using var host = new TestHost();
        var (settings, factory) = Create(host);
        var org = (await settings.GetAsync(Bilderman.Id))!;
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);

        Assert.Equal(AiProvider.Claude, org.AiProvider);
        Assert.IsType<InvoiceCollector.EInvoice.EInvoiceFirstExtractor>(factory.Create(org));   // e-arve enne AI-d, ka ilma võtmeta
        Assert.Throws<InvoiceExtractionException>(() => factory.CreateAi(org));   // võtit pole

        await settings.SetApiKeyAsync(Bilderman.Id, "sk-ant-test-1234");
        Assert.IsType<ClaudeInvoiceExtractor>(factory.CreateAi((await settings.GetAsync(Bilderman.Id))!));
    }
}
