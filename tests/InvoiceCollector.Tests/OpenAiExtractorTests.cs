using System.Net;
using System.Text.Json.Nodes;
using static InvoiceCollector.Tests.TestData;

namespace InvoiceCollector.Tests;

public class OpenAiExtractorTests
{
    static readonly string SamplePdf = Path.Combine(AppContext.BaseDirectory, "evals", "invoices", "arve-tarnija.pdf");

    const string OkResponse = """
        {"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":
          "{\"documentType\":\"invoice\",\"supplierName\":\"Tarnija Näide AS\",\"supplierRegCode\":\"10000001\",\"supplierCountry\":\"EE\",\"supplierVatNumber\":null,\"buyerName\":\"Bilderman grupp OÜ\",\"buyerRegCode\":\"14827364\",\"invoiceNumber\":\"2026-118\",\"invoiceDate\":\"2026-11-05\",\"currency\":\"EUR\",\"netAmount\":1000.00,\"vatAmount\":240.00,\"totalAmount\":1240.00,\"reverseChargeMentioned\":false,\"notes\":\"\"}"}}],
         "usage":{"prompt_tokens":1500,"completion_tokens":120,"prompt_tokens_details":{"cached_tokens":1000}}}
        """;

    [Fact]
    public void Strict_schema_makes_every_field_required_and_optional_ones_nullable()
    {
        var schema = OpenAiCompatibleExtractor.StrictSchema();

        var properties = schema["properties"]!.AsObject().Select(p => p.Key).ToList();
        var required = schema["required"]!.AsArray().Select(r => r!.GetValue<string>()).ToList();
        Assert.Equal(properties, required);
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());

        Assert.Equal("""["string","null"]""", schema["properties"]!["invoiceNumber"]!["type"]!.ToJsonString());
        Assert.Equal("\"string\"", schema["properties"]!["notes"]!["type"]!.ToJsonString());          // kohustuslik jääb
        Assert.Null(schema["properties"]!["invoiceDate"]!["format"]);                                 // format eemaldatud
    }

    [Fact]
    public void Pdf_mode_sends_the_file_as_base64()
    {
        var body = OpenAiCompatibleExtractor.BuildRequest(Mail("arve.pdf", data: "%PDF-1.4 x"u8.ToArray()), new OpenAiOptions { Model = "m" });

        var part = body["messages"]![1]!["content"]![0]!;
        Assert.Equal("file", part["type"]!.GetValue<string>());
        Assert.StartsWith("data:application/pdf;base64,", part["file"]!["file_data"]!.GetValue<string>());
        Assert.Equal("json_schema", body["response_format"]!["type"]!.GetValue<string>());
        Assert.True(body["response_format"]!["json_schema"]!["strict"]!.GetValue<bool>());
    }

    [Fact]
    public void Text_mode_extracts_pdf_text_locally_inside_document_tags()
    {
        var mail = Mail("arve-tarnija.pdf", data: File.ReadAllBytes(SamplePdf));

        var body = OpenAiCompatibleExtractor.BuildRequest(mail, new OpenAiOptions { Model = "m", SendPdf = false });

        var content = body["messages"]![1]!["content"]!.GetValue<string>();
        Assert.Contains("<document>", content);
        Assert.Contains("2026-118", content);           // arve number tuli PDF-i tekstist
        Assert.DoesNotContain("base64", content);
    }

    [Fact]
    public void Scanned_pdf_without_text_gives_a_clear_error()
    {
        var empty = Convert.FromBase64String(MinimalPdfBase64);

        var ex = Assert.Throws<InvoiceExtractionException>(() => OpenAiCompatibleExtractor.ExtractText(empty));
        Assert.Contains("skänn", ex.Message);
    }

    [Fact]
    public void Response_is_parsed_with_usage_and_cache()
    {
        var (data, usage) = OpenAiCompatibleExtractor.ParseResponse(OkResponse);

        Assert.Equal(DocumentType.Invoice, data.DocumentType);
        Assert.Equal(1240m, data.TotalAmount);
        Assert.Null(data.SupplierVatNumber);
        Assert.Equal(new TokenUsage(500, 120, 0, 1000), usage);
    }

    [Theory]
    [InlineData("""{"choices":[{"finish_reason":"stop","message":{"refusal":"Ei saa aidata"}}]}""", "keeldus")]
    [InlineData("""{"choices":[{"finish_reason":"length","message":{"content":"{"}}]}""", "pooleli")]
    [InlineData("""{"choices":[{"finish_reason":"stop","message":{"content":"{\"documentType\":\"banana\"}"}}]}""", "skeemile")]
    [InlineData("pole json", "JSON")]
    public void Bad_responses_become_clear_errors(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<InvoiceExtractionException>(() => OpenAiCompatibleExtractor.ParseResponse(json)).Message);

    [Theory]
    [InlineData("```json\n{\"a\":1}\n```", "{\"a\":1}")]
    [InlineData("{\"a\":1}", "{\"a\":1}")]
    public void Code_fences_are_removed(string input, string expected) =>
        Assert.Equal(expected, OpenAiCompatibleExtractor.StripCodeFence(input));

    [Fact]
    public async Task Calls_chat_completions_with_bearer_key()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, OkResponse);
        var extractor = new OpenAiCompatibleExtractor(new HttpClient(handler),
            new OpenAiOptions { Model = "test-model", BaseUrl = "https://llm.naide.ee/v1/", ApiKey = "secret" });

        var outcome = await extractor.ExtractAsync(Mail("arve.pdf", data: "%PDF-1.4"u8.ToArray()));

        Assert.Equal("https://llm.naide.ee/v1/chat/completions", handler.Request!.RequestUri!.ToString());
        Assert.Equal("Bearer secret", handler.Request.Headers.Authorization!.ToString());
        Assert.Equal("test-model", JsonNode.Parse(handler.Body!)!["model"]!.GetValue<string>());
        Assert.Equal("2026-118", outcome.Data.InvoiceNumber);
        Assert.Equal("test-model", outcome.Model);
    }

    [Fact]
    public async Task Server_error_message_is_shown()
    {
        var handler = new FakeHandler(HttpStatusCode.BadRequest, """{"error":{"message":"model not found"}}""");
        var extractor = new OpenAiCompatibleExtractor(new HttpClient(handler), new OpenAiOptions { Model = "x" });

        var ex = await Assert.ThrowsAsync<InvoiceExtractionException>(() => extractor.ExtractAsync(Mail("a.pdf", data: "%PDF-1.4"u8.ToArray())));
        Assert.Contains("400", ex.Message);
        Assert.Contains("model not found", ex.Message);
    }

    /// <summary>Kehtiv üheleheküljeline PDF ilma ühegi tekstita (nagu skänn ilma OCR-ita).</summary>
    const string MinimalPdfBase64 =
        "JVBERi0xLjQKMSAwIG9iago8PCAvVHlwZSAvQ2F0YWxvZyAvUGFnZXMgMiAwIFIgPj4KZW5kb2JqCjIgMCBvYmoKPDwgL1R5cGUgL1BhZ2VzIC9LaWRzIFszIDAgUl0gL0NvdW50IDEgPj4KZW5kb2JqCjMgMCBvYmoKPDwgL1R5cGUgL1BhZ2UgL1BhcmVudCAyIDAgUiAvTWVkaWFCb3ggWzAgMCA2MTIgNzkyXSA+PgplbmRvYmoKeHJlZgowIDQKMDAwMDAwMDAwMCA2NTUzNSBmIAowMDAwMDAwMDA5IDAwMDAwIG4gCjAwMDAwMDAwNTggMDAwMDAgbiAKMDAwMDAwMDExNSAwMDAwMCBuIAp0cmFpbGVyCjw8IC9TaXplIDQgL1Jvb3QgMSAwIFIgPj4Kc3RhcnR4cmVmCjE4NgolJUVPRgo=";

    sealed class FakeHandler(HttpStatusCode status, string response) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(response) };
        }
    }
}
