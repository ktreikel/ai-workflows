# AI-töövood .NET-iga

Õppeprojekt: päris AI-automatsioonide ehitamine C#-is ja Claude API-ga, etapp-etapilt.
Esimene töövoog on **e-kirjade triaaž**: kiri postkastist → AI liigitab ja tuvastab andmed →
kanne → teavitus. Iga etapp lisab ühe tootmises vajaliku oskuse.

| Etapp | Teema | Mida õpid |
|---|---|---|
| **1** | [Struktureeritud väljund ja eval](docs/01-struktureeritud-valjund.md) | skeem kui leping, süsteemiprompt, prompt injection, evalid, mudeli valik ja kulu |
| 2 | Päris postkast | IMAP (MailKit), taustateenus, idempotentsus, korduskatsed |
| 3 | Salvestus ja olek | EF Core, töövoo olekud, auditlogi |
| 4 | Tegevused ja tööriistad | tool use, CRM-kanne, vastuse mustand, inimkinnitus |
| 5 | Tootmisse | Docker, Kubernetes, logid ja kulud, eval CI-s |

## Seadistus

Vaja on **.NET 10 SDK-d** ja **Anthropicu API võtit** (https://platform.claude.com → API Keys).

API võti loetakse keskkonnamuutujast `ANTHROPIC_API_KEY`. **Võti ei lähe kunagi reposse.**

```powershell
# ainult selle PowerShelli akna jaoks
$env:ANTHROPIC_API_KEY = "sk-ant-..."

# või püsivalt (avab uue akna järel)
setx ANTHROPIC_API_KEY "sk-ant-..."
```

Soovitus: pane Console'is võtmele kulupiirang (Limits), siis ei saa ükski viga palju maksma minna.

## Käivitamine

```powershell
dotnet build
dotnet test

# liigita üks kiri
dotnet run --project src/EmailTriage.Cli -- classify samples/hinnaparing.txt

# jooksuta eval (16 testkirja; Haikuga maksab see alla paari sendi)
dotnet run --project src/EmailTriage.Cli -- eval

# võrdle mudeleid ja mõtlemise taset
dotnet run --project src/EmailTriage.Cli -- eval --model claude-sonnet-5-5
dotnet run --project src/EmailTriage.Cli -- eval --effort low

# kui järjepidevad vastused on? (3 jooksu, näitab kõikuvad kirjad)
dotnet run --project src/EmailTriage.Cli -- eval --repeat 3

# prompt caching on vaikimisi sees; võrdluseks ilma
dotnet run --project src/EmailTriage.Cli -- eval --no-cache
```

## Ülesehitus

```
src/EmailTriage/             töövoo tuum (ei sõltu konsoolist)
  TriageResult.cs            skeem, mille mudel täidab
  TriagePrompt.cs            süsteemiprompt + kirja vormistamine   ← 🧩 sinu töö
  ClaudeEmailClassifier.cs   Claude API kutse struktureeritud väljundiga
  IEmailClassifier.cs        liides – testid ja töövoog ei sõltu konkreetsest mudelist
  Evals/                     andmestiku laadimine, jooksutamine, hindamine
src/EmailTriage.Cli/         käsurida: classify, eval
tests/EmailTriage.Tests/     ühiktestid (ilma API-ta, FakeClassifier)
evals/dataset.json           testkirjad koos oodatud vastusega
samples/                     näidiskirjad käsitsi proovimiseks
docs/                        etappide õppematerjal ja harjutused
```

`🧩 HARJUTUS` kommentaarid koodis näitavad kohti, kus on sinu kord.

## CI

GitHub Actions kompileerib ja testib iga pushi. Kui lisad repo seadetesse secreti
`ANTHROPIC_API_KEY`, jookseb CI-s ka eval päris mudeliga (vt docs/01, „Eval CI-s“).
