using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Anthropic;
using EmailTriage;
using EmailTriage.Evals;

// ─────────────────────────────────────────────────────────────────────────────
// Kasutamine (repo juurkaustast):
//   dotnet run --project src/EmailTriage.Cli -- classify samples/hinnaparing.txt
//   dotnet run --project src/EmailTriage.Cli -- eval
//   dotnet run --project src/EmailTriage.Cli -- eval --model claude-sonnet-5-5 --effort low
// ─────────────────────────────────────────────────────────────────────────────

var command = args.FirstOrDefault();
var options = ParseOptions(args.Skip(1).ToArray());

if (command is not ("classify" or "eval"))
{
    PrintUsage();
    return 1;
}

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")))
{
    WriteColored(ConsoleColor.Yellow, """
        ANTHROPIC_API_KEY keskkonnamuutuja puudub.

        PowerShellis (ainult selle akna jaoks):
          $env:ANTHROPIC_API_KEY = "sk-ant-..."
        Püsivalt (uus aken loeb selle sisse):
          setx ANTHROPIC_API_KEY "sk-ant-..."

        Võtme saad: https://platform.claude.com → API Keys. Ära pane võtit kunagi reposse.
        """);
    return 1;
}

var classifierOptions = new ClassifierOptions
{
    Model = options.GetValueOrDefault("model") ?? "claude-haiku-5-5",
    Effort = options.GetValueOrDefault("effort"),
    PromptCaching = !options.ContainsKey("no-cache"),
};
var classifier = new ClaudeEmailClassifier(new AnthropicClient(), classifierOptions);

try
{
    return command == "classify"
        ? await ClassifyAsync(classifier, options)
        : await EvalAsync(classifier, classifierOptions, options);
}
catch (Exception ex) when (ex is TriageException or Anthropic.Exceptions.AnthropicException)
{
    WriteColored(ConsoleColor.Red, $"Viga: {ex.Message}");
    return 1;
}

// ── classify ────────────────────────────────────────────────────────────────

static async Task<int> ClassifyAsync(IEmailClassifier classifier, Dictionary<string, string?> options)
{
    var path = options.GetValueOrDefault("_");
    if (path is null)
    {
        WriteColored(ConsoleColor.Yellow, "Anna kirja fail, näiteks:  classify samples/hinnaparing.txt");
        var samples = Path.Combine(FindRepoRoot(), "samples");
        if (Directory.Exists(samples))
            Console.WriteLine("Näidiskirjad: " + string.Join(", ", Directory.GetFiles(samples, "*.txt").Select(f => "samples/" + Path.GetFileName(f))));
        return 1;
    }
    if (!File.Exists(path))
    {
        WriteColored(ConsoleColor.Red, $"Faili ei leitud: {path}");
        return 1;
    }

    var email = EmailParser.Parse(await File.ReadAllTextAsync(path));
    var outcome = await classifier.ClassifyAsync(email);
    var r = outcome.Result;

    Console.WriteLine();
    WriteColored(ConsoleColor.Cyan, $"{W(r.Category)}  ·  {W(r.Priority)}  ·  kindlus {r.Confidence:P0}");
    Console.WriteLine($"Kokkuvõte:   {r.Summary}");
    Console.WriteLine($"Põhjendus:   {r.Reasoning}");
    Console.WriteLine($"Keel:        {r.Language}");
    Console.WriteLine($"Kontakt:     {r.ContactName ?? "–"}  ({r.Company ?? "–"})");
    Console.WriteLine($"Viide:       {r.ReferenceNumber ?? "–"}");
    Console.WriteLine($"Inimene üle: {(r.NeedsHumanReview ? "jah" : "ei")}");
    Console.WriteLine();
    PrintCost(outcome.Model, outcome.Usage, outcome.Duration);

    // Toores JSON – nii näed täpselt, mida mudel tagastas.
    Console.WriteLine();
    Console.WriteLine(JsonSerializer.Serialize(r, JsonOutput));
    return 0;
}

// ── eval ────────────────────────────────────────────────────────────────────

static async Task<int> EvalAsync(IEmailClassifier classifier, ClassifierOptions classifierOptions, Dictionary<string, string?> options)
{
    var root = FindRepoRoot();
    var datasetPath = options.GetValueOrDefault("dataset") ?? Path.Combine(root, "evals", "dataset.json");
    var parallel = int.Parse(options.GetValueOrDefault("parallel") ?? "4", CultureInfo.InvariantCulture);
    var repeat = Math.Max(1, int.Parse(options.GetValueOrDefault("repeat") ?? "1", CultureInfo.InvariantCulture));
    var cases = EvalDataset.Load(datasetPath);

    Console.WriteLine($"Eval: {cases.Count} kirja · mudel {classifierOptions.Model} · effort {classifierOptions.Effort ?? "vaikimisi"}" +
                      $" · vahemälu {(classifierOptions.PromptCaching ? "sees" : "väljas")}" +
                      (repeat > 1 ? $" · {repeat} jooksu" : ""));
    Console.WriteLine();

    var results = await EvalRunner.RunAsync(classifier, cases, parallel, onResult: r =>
    {
        lock (Console.Out)
        {
            if (r.Outcome is null)
                WriteColored(ConsoleColor.Red, $"  ✗ {r.Case.Id,-28} VIGA: {r.Error}");
            else if (r.CategoryCorrect && r.PriorityCorrect)
                WriteColored(ConsoleColor.Green, $"  ✓ {r.Case.Id,-28} {W(r.Outcome.Result.Category)} / {W(r.Outcome.Result.Priority)}");
            else
                WriteColored(ConsoleColor.Yellow,
                    $"  ✗ {r.Case.Id,-28} sai {W(r.Outcome.Result.Category)} / {W(r.Outcome.Result.Priority)}, " +
                    $"oodati {W(r.Case.ExpectedCategory)} / {W(r.Case.ExpectedPriority)}");
        }
    });

    // --repeat N: sama andmestik veel N-1 korda, et näha, kui järjepidevalt mudel vastab.
    var runs = new List<IReadOnlyList<EvalResult>> { results };
    for (var run = 2; run <= repeat; run++)
    {
        Console.WriteLine($"  … jooks {run}/{repeat}");
        runs.Add(await EvalRunner.RunAsync(classifier, cases, parallel));
    }

    var report = EvalScorer.Score(results);

    Console.WriteLine();
    if (repeat > 1)
    {
        var scores = runs.Select(EvalScorer.Score).ToList();
        WriteColored(ConsoleColor.Cyan,
            $"Kategooria täpsus jooksude kaupa:  {string.Join("  ", scores.Select(s => s.CategoryAccuracy.ToString("P0")))}  (keskmine {scores.Average(s => s.CategoryAccuracy):P0})");
        WriteColored(ConsoleColor.Cyan,
            $"Prioriteedi täpsus jooksude kaupa: {string.Join("  ", scores.Select(s => s.PriorityAccuracy.ToString("P0")))}  (keskmine {scores.Average(s => s.PriorityAccuracy):P0})");
        PrintStability(StabilityAnalyzer.Analyze(runs));
        Console.WriteLine();
        Console.WriteLine("Allpool: 1. jooksu detailid.");
    }
    WriteColored(ConsoleColor.Cyan, $"Kategooria täpsus:  {report.CategoryAccuracy:P0}");
    WriteColored(ConsoleColor.Cyan, $"Prioriteedi täpsus: {report.PriorityAccuracy:P0}");
    if (report.Errors > 0)
        WriteColored(ConsoleColor.Red, $"Vigu:               {report.Errors}");
    PrintCost(classifierOptions.Model, report.Usage, report.AverageDuration, perEmail: report.Total);

    Console.WriteLine();
    Console.WriteLine("Kategooria          oodatud  ennustas  precision  recall");
    foreach (var (category, s) in report.PerCategory.Where(p => p.Value.Expected > 0 || p.Value.Predicted > 0))
        Console.WriteLine($"{W(category),-19} {s.Expected,7}  {s.Predicted,8}  {s.Precision,9:P0}  {s.Recall,6:P0}");

    if (report.Mistakes.Count > 0)
    {
        Console.WriteLine();
        WriteColored(ConsoleColor.Yellow, "Vead – loe mudeli põhjendust, see näitab, mida prompt ei selgitanud:");
        foreach (var m in report.Mistakes.Where(m => m.Outcome is not null))
        {
            Console.WriteLine($"  • {m.Case.Id}: {m.Case.Note}");
            Console.WriteLine($"    mudel: {m.Outcome!.Result.Reasoning}");
        }
    }

    // Salvesta tulemused, et jooksusid saaks hiljem võrrelda (evals/results/ on .gitignore'is).
    var resultsDir = Path.Combine(root, "evals", "results");
    Directory.CreateDirectory(resultsDir);
    var file = Path.Combine(resultsDir, $"{DateTime.Now:yyyyMMdd-HHmmss}-{classifierOptions.Model}.json");
    await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new { classifierOptions, report }, JsonOutput));
    Console.WriteLine();
    Console.WriteLine($"Tulemused salvestatud: {Path.GetRelativePath(root, file)}");

    // --min-accuracy 0.9 → nullist erinev väljumiskood, kui täpsus jääb alla (kasulik CI-s).
    if (options.GetValueOrDefault("min-accuracy") is { } min &&
        report.CategoryAccuracy < double.Parse(min, CultureInfo.InvariantCulture))
    {
        WriteColored(ConsoleColor.Red, $"Kategooria täpsus on alla nõutud {double.Parse(min, CultureInfo.InvariantCulture):P0}.");
        return 2;
    }

    return 0;
}

// ── abimeetodid ─────────────────────────────────────────────────────────────

static void PrintStability(IReadOnlyList<CaseStability> stability)
{
    var unstable = stability.Where(s => !s.IsStable).ToList();
    var alwaysWrong = stability.Where(s => s.IsStable && s.CorrectRuns == 0).ToList();

    Console.WriteLine();
    WriteColored(unstable.Count == 0 ? ConsoleColor.Green : ConsoleColor.Yellow,
        $"Stabiilsus: {stability.Count - unstable.Count}/{stability.Count} kirja said igal jooksul sama vastuse.");

    if (unstable.Count > 0)
    {
        WriteColored(ConsoleColor.Yellow, "Ebastabiilsed – prompt ei otsusta neid, mudel arvab (vaata põhjenduste erinevust):");
        foreach (var s in unstable)
        {
            Console.WriteLine($"  • {s.Case.Id}  (oodati {W(s.Case.ExpectedCategory)} / {W(s.Case.ExpectedPriority)}, õige {s.CorrectRuns}/{s.Runs})");
            foreach (var v in s.Variants)
                Console.WriteLine(v.IsError
                    ? $"      {v.Count}×  VIGA: {v.ExampleReasoning}"
                    : $"      {v.Count}×  {W(v.Category)} / {W(v.Priority)} – {v.ExampleReasoning}");
        }
    }

    if (alwaysWrong.Count > 0)
    {
        WriteColored(ConsoleColor.Yellow, "Järjekindlalt valed – reegel puudub promptist või on vale:");
        foreach (var s in alwaysWrong)
            Console.WriteLine($"  • {s.Case.Id}: alati {W(s.Variants[0].Category)} / {W(s.Variants[0].Priority)}, oodati {W(s.Case.ExpectedCategory)} / {W(s.Case.ExpectedPriority)}");
    }
}

static void PrintCost(string model, TokenUsage usage, TimeSpan duration, int perEmail = 1)
{
    var cost = Pricing.EstimateUsd(model, usage);
    var costText = cost is null ? "hind teadmata" : $"≈ ${cost:0.0000}";
    var perText = perEmail > 1 && cost is not null ? $" (≈ ${cost / perEmail:0.00000} kirja kohta)" : "";
    Console.WriteLine(
        $"Tokenid: {usage.TotalInputTokens:N0} sisend + {usage.OutputTokens:N0} väljund · {costText}{perText} · " +
        $"{(perEmail > 1 ? "keskmiselt " : "")}{duration.TotalSeconds:0.0} s");
    if (usage.CacheWriteTokens + usage.CacheReadTokens > 0)
    {
        var share = (double)usage.CacheReadTokens / usage.TotalInputTokens;
        Console.WriteLine(
            $"Vahemälu: {usage.CacheReadTokens:N0} loetud · {usage.CacheWriteTokens:N0} kirjutatud · " +
            $"{usage.InputTokens:N0} tavahinnaga · {share:P0} sisendist tuli vahemälust");
    }
}

static Dictionary<string, string?> ParseOptions(string[] args)
{
    var result = new Dictionary<string, string?>();
    for (var i = 0; i < args.Length; i++)
    {
        if (args[i].StartsWith("--"))
        {
            var key = args[i][2..];
            var value = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
            result[key] = value;
        }
        else
        {
            result["_"] = args[i];
        }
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

/// <summary>Enum samal kujul, nagu mudel seda skeemis näeb: SalesInquiry → sales_inquiry.</summary>
static string W(Enum? value) => value is null ? "?" : JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

static void WriteColored(ConsoleColor color, string text)
{
    var previous = Console.ForegroundColor;
    Console.ForegroundColor = color;
    Console.WriteLine(text);
    Console.ForegroundColor = previous;
}

static void PrintUsage() => Console.WriteLine("""
    Kasutamine:
      triage classify <kirja-fail>
      triage eval [--model claude-haiku-5-5] [--effort low|medium|high] [--repeat 3] [--parallel 4] [--min-accuracy 0.9] [--no-cache]
    """);

partial class Program
{
    static readonly JsonSerializerOptions JsonOutput = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
