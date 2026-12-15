using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Anthropic;
using InvoiceCollector;
using InvoiceCollector.EInvoice;
using InvoiceCollector.Evals;
using InvoiceCollector.Gmail;

// ─────────────────────────────────────────────────────────────────────────────
// Kasutamine (repo juurkaustast):
//   dotnet run --project src/InvoiceCollector.Cli -- extract evals/invoices/arve-tarnija.pdf
//   dotnet run --project src/InvoiceCollector.Cli -- eval --repeat 3
//   dotnet run --project src/InvoiceCollector.Cli -- collect --dry-run          (eelmine kuu, mustandit ei tee)
//   dotnet run --project src/InvoiceCollector.Cli -- collect --month 2026-11    (teeb Gmaili mustandi)
//
// Teine mudel (võrdle evaliga!):
//   eval --provider openai --model <mudel>                       võti: OPENAI_API_KEY
//   eval --provider custom --base-url http://localhost:11434/v1 --model qwen3   (Ollama, vLLM, …)
// ─────────────────────────────────────────────────────────────────────────────

var command = args.FirstOrDefault();
var options = ParseOptions(args.Skip(1).ToArray());
var root = FindRepoRoot();

if (command is not ("collect" or "extract" or "eval"))
{
    Console.WriteLine("""
        Kasutamine:
          arved extract <fail.pdf>
          arved eval [--repeat 3] [--model claude-haiku-5-5]
          arved eval --provider openai --model <mudel>
          arved eval --provider custom --base-url http://localhost:11434/v1 --model <mudel>
          arved collect [--month 2026-11] [--dry-run]
        """);
    return 1;
}

var provider = options.GetValueOrDefault("provider") ?? "claude";
IInvoiceExtractor extractor;
ExtractorOptions extractorOptions;

if (provider == "claude")
{
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")))
    {
        WriteColored(ConsoleColor.Yellow, "ANTHROPIC_API_KEY puudub. Vaata README „Seadistus“.");
        return 1;
    }
    extractorOptions = new ExtractorOptions
    {
        Model = options.GetValueOrDefault("model") ?? "claude-haiku-5-5",
        Effort = options.GetValueOrDefault("effort"),
        PromptCaching = !options.ContainsKey("no-cache"),
    };
    extractor = new ClaudeInvoiceExtractor(new AnthropicClient(), extractorOptions);
}
else if (provider is "openai" or "custom")
{
    var model = options.GetValueOrDefault("model");
    if (model is null)
    {
        WriteColored(ConsoleColor.Yellow, "Anna mudeli nimi: --model <nimi>");
        return 1;
    }
    var openAi = new OpenAiOptions
    {
        Model = model,
        BaseUrl = options.GetValueOrDefault("base-url") ?? "https://api.openai.com/v1",
        ApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
        SendPdf = provider == "openai" && !options.ContainsKey("text"),   // oma server: tekst kohalikult
        StrictSchema = !options.ContainsKey("no-strict"),
    };
    if (provider == "openai" && string.IsNullOrWhiteSpace(openAi.ApiKey))
    {
        WriteColored(ConsoleColor.Yellow, "OPENAI_API_KEY puudub.");
        return 1;
    }
    extractorOptions = new ExtractorOptions { Model = model };   // ainult nime näitamiseks väljundis
    extractor = new OpenAiCompatibleExtractor(new HttpClient { Timeout = TimeSpan.FromMinutes(3) }, openAi);
}
else
{
    WriteColored(ConsoleColor.Yellow, "--provider peab olema claude, openai või custom.");
    return 1;
}

// E-arve (XML või PDF-i sisse peidetud XML) loetakse koodiga, AI ainult siis, kui seda pole.
var aiExtractor = extractor;
extractor = new EInvoiceFirstExtractor(() => aiExtractor);

try
{
    return command switch
    {
        "extract" => await ExtractAsync(extractor, options, root),
        "eval" => await EvalAsync(extractor, extractorOptions, options, root),
        _ => await CollectAsync(extractor, extractorOptions, options, root),
    };
}
catch (Exception ex) when (ex is InvoiceExtractionException or Anthropic.Exceptions.AnthropicException or FileNotFoundException or FormatException)
{
    WriteColored(ConsoleColor.Red, $"Viga: {ex.Message}");
    return 1;
}
catch (Google.GoogleApiException ex)
{
    // Google'i vead on pikad – näita ainult sisulist teadet (nt „Gmail API … is disabled“ koos lingiga).
    WriteColored(ConsoleColor.Red, $"Gmaili viga ({(int)ex.HttpStatusCode}): {ex.Error?.Message ?? ex.Message}");
    return 1;
}

// ── extract: üks PDF ────────────────────────────────────────────────────────

static async Task<int> ExtractAsync(IInvoiceExtractor extractor, Dictionary<string, string?> options, string root)
{
    var path = options.GetValueOrDefault("_");
    if (path is null || !File.Exists(path))
    {
        WriteColored(ConsoleColor.Yellow, "Anna olemasolev PDF, näiteks:  extract evals/invoices/arve-tarnija.pdf");
        return 1;
    }

    var attachment = new MailAttachment("local", "", "", DateTimeOffset.Now, Path.GetFileName(path), await File.ReadAllBytesAsync(path));
    var outcome = await extractor.ExtractAsync(attachment);

    Console.WriteLine(JsonSerializer.Serialize(outcome.Data, Json));
    Console.WriteLine();
    // Sinu ettevõte seadete failist; kui seda pole, siis näidisettevõte (sama, mille kohta on eval-dokumendid).
    var configPath = Path.Combine(root, "invoice-collector.json");
    var company = CompanyIdentity.Bilderman;
    if (File.Exists(configPath))
    {
        var c = CollectorConfig.Load(configPath).Company;
        company = new CompanyIdentity(c.Name, c.RegCode);
    }
    Console.WriteLine($"Ostja vastavus ({company.Name}): {InvoiceFilter.MatchBuyer(outcome.Data, company)}");
    var direction = InvoiceFilter.MatchSeller(outcome.Data, company) is InvoiceFilter.PartyMatch.ByRegCode or InvoiceFilter.PartyMatch.ByName
        ? InvoiceDirection.Sale : InvoiceDirection.Purchase;
    var vat = VatClassifier.Classify(outcome.Data, direction);
    Console.WriteLine($"Liik: {(direction == InvoiceDirection.Sale ? "müügiarve" : "ostuarve")}");
    Console.WriteLine($"Käibemaks: {VatClassifier.Label(vat.Treatment)} – {vat.Explanation}");
    PrintUsage(outcome.Model, outcome.Usage, outcome.Duration);
    return 0;
}

// ── eval: näidis-PDF-id ─────────────────────────────────────────────────────

static async Task<int> EvalAsync(IInvoiceExtractor extractor, ExtractorOptions extractorOptions, Dictionary<string, string?> options, string root)
{
    var dir = Path.Combine(root, "evals", "invoices");
    var cases = InvoiceEval.Load(Path.Combine(dir, "expected.json"));
    var repeat = Math.Max(1, int.Parse(options.GetValueOrDefault("repeat") ?? "1", CultureInfo.InvariantCulture));

    Console.WriteLine($"Eval: {cases.Count} dokumenti · mudel {extractorOptions.Model} · {repeat} jooks(u) · periood {InvoiceEval.EvalPeriod.DisplayName}");
    Console.WriteLine();

    var all = new List<InvoiceEvalResult>();
    var usage = TokenUsage.Zero;

    for (var run = 1; run <= repeat; run++)
    {
        if (repeat > 1)
            Console.WriteLine($"── jooks {run}/{repeat}");

        // Järjest, mitte paralleelselt: dokumente on vähe ja nii on väljund loetav.
        foreach (var c in cases)
        {
            InvoiceEvalResult result;
            try
            {
                var attachment = InvoiceEval.ToAttachment(c, dir);
                var outcome = await extractor.ExtractAsync(attachment);
                var decision = InvoiceFilter.Decide(outcome.Data, attachment, CompanyIdentity.Bilderman, InvoiceEval.EvalPeriod);
                usage += outcome.Usage;
                result = InvoiceEval.Score(c, outcome, decision, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                result = InvoiceEval.Score(c, null, null, ex.Message);
            }

            all.Add(result);
            if (result.AllOk)
                WriteColored(ConsoleColor.Green, $"  ✓ {c.File,-24} {Wire(c.DocumentType)} → {Wire(c.Decision)}");
            else
            {
                WriteColored(ConsoleColor.Yellow, $"  ✗ {c.File,-24} {c.Note}");
                if (result.Error is not null)
                    WriteColored(ConsoleColor.Red, $"      VIGA: {result.Error}");
                foreach (var check in result.Checks.Where(x => !x.Ok))
                    Console.WriteLine($"      {check.Field}: sai {check.Actual ?? "null"}, oodati {check.Expected}");
                if (result.Decision is not null)
                    Console.WriteLine($"      filtri põhjendus: {result.Decision.Reason}");
            }
        }
    }

    Console.WriteLine();
    WriteColored(ConsoleColor.Cyan, $"Täiesti õiged dokumendid: {all.Count(r => r.AllOk)}/{all.Count}");
    Console.WriteLine("Väli              õigeid");
    foreach (var (field, (ok, total)) in InvoiceEval.FieldAccuracy(all).OrderBy(f => f.Key))
        Console.WriteLine($"{field,-17} {ok,3}/{total,-3} {(double)ok / total,5:P0}");
    PrintUsage(extractorOptions.Model, usage, null, perDocument: all.Count);
    return 0;
}

// ── collect: päris Gmail ────────────────────────────────────────────────────

static async Task<int> CollectAsync(IInvoiceExtractor extractor, ExtractorOptions extractorOptions, Dictionary<string, string?> options, string root)
{
    var config = CollectorConfig.Load(Path.Combine(root, "invoice-collector.json"));
    var today = Period.Today();
    var period = options.GetValueOrDefault("month") is { } month ? Period.Parse(month) : Period.PreviousMonth(today);
    var dryRun = options.ContainsKey("dry-run");

    Console.WriteLine($"Periood: {period.DisplayName} · {(dryRun ? "kuivkäivitus (mustandit ei tehta)" : "teen Gmaili mustandi")}");
    Console.WriteLine("Ühendun Gmailiga (esimesel korral avaneb brauser sisselogimiseks)…");

    var gmail = await GmailClient.ConnectAsync(Path.Combine(root, config.GoogleClientSecrets), Path.Combine(root, config.GoogleTokenDirectory));
    var me = await gmail.GetEmailAddressAsync();

    var service = new InvoiceCollectorService(gmail, extractor, new CollectorOptions
    {
        Company = new CompanyIdentity(config.Company.Name, config.Company.RegCode),
        AccountantEmail = config.AccountantEmail,
        FromEmail = me,
    });

    Console.WriteLine($"Otsin PDF-manuseid postkastist {me}…");
    var result = await service.CollectAsync(period, today);

    Console.WriteLine();
    PrintGroup("✓ Lisatakse kirja", ConsoleColor.Green, result.Included);
    PrintGroup("? Vajab sinu otsust (EI ole kirjas)", ConsoleColor.Yellow, result.NeedsReview);
    PrintGroup("· Jäeti välja", ConsoleColor.DarkGray, result.Skipped);

    foreach (var direction in new[] { InvoiceDirection.Purchase, InvoiceDirection.Sale })
        foreach (var t in DraftComposer.Totals(result.Included.Where(d => d.Direction == direction)))
            WriteColored(ConsoleColor.Cyan, $"{(direction == InvoiceDirection.Sale ? "Müük" : "Ost"),-4} kokku {t.Currency}: {t.Net:N2} + KM {t.Vat:N2} = {t.Total:N2}");
    PrintVat(result.Included);
    PrintUsage(extractorOptions.Model, result.Usage, null, perDocument: result.Documents.Count);

    if (result.Draft is null)
    {
        Console.WriteLine("Ühtegi arvet ei lisatud – mustandit ei tehtud.");
        return 0;
    }

    if (dryRun)
    {
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);
        var file = Path.Combine(outDir, $"arved-{period.Key}.eml");
        await result.Draft.WriteToAsync(file);
        Console.WriteLine($"Kuivkäivitus: kiri salvestatud {Path.GetRelativePath(root, file)} (ava Outlookis/Thunderbirdis).");
        return 0;
    }

    var draftId = await gmail.CreateDraftAsync(result.Draft);
    WriteColored(ConsoleColor.Green, $"Mustand loodud (id {draftId}). Ava Gmail → Mustandid, vaata üle ja vajuta „Saada“.");
    return 0;
}

// ── abimeetodid ─────────────────────────────────────────────────────────────

static void PrintGroup(string title, ConsoleColor color, IEnumerable<ProcessedDocument> docs)
{
    var list = docs.ToList();
    if (list.Count == 0)
        return;
    WriteColored(color, $"{title} ({list.Count}):");
    foreach (var d in list)
    {
        var x = d.Extraction?.Data;
        var kind = d.Direction == InvoiceDirection.Sale ? "MÜÜK " : "";
        var party = d.Direction == InvoiceDirection.Sale ? x?.BuyerName : x?.SupplierName;
        var what = x is null ? d.Source.FileName : $"{kind}{x.InvoiceDate ?? "?"}  {party ?? "?"}  nr {x.InvoiceNumber ?? "?"}  {x.TotalAmount:N2} {x.Currency}";
        Console.WriteLine($"   {what}");
        Console.WriteLine($"      ← {d.Decision.Reason} · kiri: „{d.Source.Subject}“ ({d.Source.FileName})");
    }
    Console.WriteLine();
}

static void PrintVat(IEnumerable<ProcessedDocument> included)
{
    var rows = included.Where(d => d.Extraction is not null)
        .Select(d => (d.Extraction!.Data, Vat: VatClassifier.Classify(d.Extraction!.Data, d.Direction))).ToList();
    if (rows.Count == 0)
        return;

    Console.WriteLine();
    Console.WriteLine("Käibemaks (soovitus):");
    foreach (var v in VatClassifier.Summarize(rows))
        Console.WriteLine($"   {VatClassifier.Label(v.Treatment),-34} {v.Count,2} tk  ilma KM-ta {v.Net,10:N2}  müügi-KM {v.OutputVat,9:N2}  sisend-KM {v.InputVat,9:N2}  pöörd-KM {v.ReverseChargeVat,9:N2} {v.Currency}");
    foreach (var (data, vat) in rows.Where(r => r.Vat.NeedsAttention))
        WriteColored(ConsoleColor.Yellow, $"   ! {data.SupplierName} nr {data.InvoiceNumber}: {vat.Explanation}");
    Console.WriteLine();
}

static void PrintUsage(string model, TokenUsage usage, TimeSpan? duration, int perDocument = 1)
{
    var cost = Pricing.EstimateUsd(model, usage);
    Console.WriteLine(
        $"Tokenid: {usage.TotalInputTokens:N0} sisend ({usage.CacheReadTokens:N0} vahemälust) + {usage.OutputTokens:N0} väljund · " +
        (cost is null ? "hind teadmata" : $"≈ ${cost:0.0000}" + (perDocument > 1 ? $" (≈ ${cost / perDocument:0.00000} dokumendi kohta)" : "")) +
        (duration is null ? "" : $" · {duration.Value.TotalSeconds:0.0} s"));
}

static string Wire(Enum value) => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

static Dictionary<string, string?> ParseOptions(string[] args)
{
    var result = new Dictionary<string, string?>();
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i].StartsWith("--"))
            result[args[i][2..]] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
        else
            result["_"] = args[i];
    }
    return result;
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AiWorkflows.slnx")))
        dir = dir.Parent;
    return dir?.FullName ?? Directory.GetCurrentDirectory();
}

static void WriteColored(ConsoleColor color, string text)
{
    var previous = Console.ForegroundColor;
    Console.ForegroundColor = color;
    Console.WriteLine(text);
    Console.ForegroundColor = previous;
}

partial class Program
{
    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

sealed record CollectorConfig
{
    public required string AccountantEmail { get; init; }
    public required CompanyConfig Company { get; init; }
    public string GoogleClientSecrets { get; init; } = "secrets/google-client.json";
    public string GoogleTokenDirectory { get; init; } = "secrets/google-token";

    public sealed record CompanyConfig(string Name, string RegCode);

    public static CollectorConfig Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException(
                $"Seadete faili ei leitud: {path}. Kopeeri invoice-collector.example.json → invoice-collector.json ja täida.");

        return JsonSerializer.Deserialize<CollectorConfig>(File.ReadAllText(path), new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? throw new FormatException($"Seadete fail on tühi: {path}");
    }
}
