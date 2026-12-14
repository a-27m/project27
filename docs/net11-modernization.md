# .NET 11 / C# 15 modernization catalog

Status: **in progress.** The owner reviewed the catalog on 2026-12-14. Done: M5, S2 and S3. Moved to issues: M3 (#60), M4 (#61) and M6 (#62).
Still waiting for a decision: M1, M2a, M2b and M7.
Phase 1 (`upgrade/net11-migrate`) is complete: it targets net11.0, has no behavior change,
builds with 0 warnings, and passes 474/474 tests.

Rules this catalog follows:

- Every item cites a skill or an official doc. If an item had no source, it was left out.
- Occurrence counts come from a scan of `src/` and `tests/`. Generated code under `obj/` is excluded.
- Risk is one of: **none**, **behavioral**, **perf**, **public API**, **wire** (a serialization
  or contract change).
- Status is one of: **proposed** (ready to do once approved), **needs decision**, **skipped** (with the reason).

Sources used:

| Key | Source |
|---|---|
| `skill:process` | dotnet/skills `plugins/dotnet11/skills/process-api-net11/SKILL.md` (commit 37a179d) |
| `skill:stj` | dotnet/skills `plugins/dotnet11/skills/system-text-json-net11/SKILL.md` (commit 37a179d) |
| `skill:migrate` | dotnet/skills `plugins/dotnet-upgrade/skills/migrate-dotnet10-to-dotnet11` (commit 37a179d) |
| `doc:libs` | https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/libraries |
| `doc:runtime` | https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/runtime |
| `doc:sdk` | https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-11/sdk |
| `doc:cs15` | https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-15 |
| `doc:closed` | https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/keywords/closed and the spec at https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/proposals/csharp-15.0/closed-hierarchies |
| `doc:aspnet` | https://learn.microsoft.com/en-us/aspnet/core/release-notes/aspnetcore-11 |
| `doc:stj-poly` | https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/polymorphism (section "Infer polymorphism from a closed hierarchy") |

EF Core 11 does not apply: the repo doesn't use EF Core.

## Summary

| # | Item | Sites | Risk | Status |
|---|---|---|---|---|
| M1 | Process APIs: concurrent capture with `RunAndCaptureText`, and dispose the shell-launch `Process` | 2 | none | proposed, awaiting go-ahead |
| M2a | `closed` hierarchy: `SessionConnection` (Mcp host) | 1 type, 2 switches | none | proposed, awaiting go-ahead |
| M2b | `closed` hierarchies in Core: `Recurrence`, `FilterNode`, `FormulaNode`, `ProjectCommand` | 4 types, 6 switches | **public API** | needs decision |
| M3 | `Base64Url` instead of hand-rolled base64url (fixes a decode bug) | 3 | behavioral (bug fix) | moved to issue #60 |
| M4 | Exact `TimeSpan` → `decimal` minutes in `ProjectStats` | 2 | behavioral | moved to issue #61 |
| M5 | Let OpenAPI use the 3.2 default (drop the Phase 1 pin) | 1 | wire (docs) | **done** (`upgrade/net11-m5-openapi32`) |
| M6 | Declare binary file responses for the 3 download endpoints | 3 | none (OpenAPI doc only) | moved to issue #62 |
| M7 | Run-level `dotnet test --timeout` in CI | 1 | none | proposed, awaiting go-ahead |
| S2 | C# 15 collection-expression arguments `[with(comparer)]` | 6 | none | **done** (`upgrade/net11-s2-collection-syntax`) |
| S3 | Runtime async for all projects | 1 (Directory.Build.props) | perf | **done** (`upgrade/net11-s3-runtime-async`) |
| S1, S4–S9 | Considered and not proposed | — | — | skipped |

## Proposed / needs decision

### M1 — Process APIs (`skill:process`, `doc:libs` "Process API expansion")

The pattern, at `tests/Project27.Cli.Tests/CompletionScriptTests.cs:125-132`:

```csharp
using var process = Process.Start(new ProcessStartInfo("/bin/bash", [driver]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
var stdout = process.StandardOutput.ReadToEnd();
var stderr = process.StandardError.ReadToEnd();
process.WaitForExit(30_000);          // result ignored
```

The skill names this exact shape as a pipe-buffer deadlock: reading stdout to EOF, then stderr.
If bash fills the stderr buffer, both processes block. The 30 s wait also never applies, and
its result is ignored.

The replacement is `Process.RunAndCaptureText(startInfo, TimeSpan.FromSeconds(30))`, which
drains both streams concurrently, waits for exit, and throws `TimeoutException` when the
time runs out. I checked that it works on this SDK, linux-arm64.

The second site is `src/Project27.Cli/Auth/OidcLogin.cs:556-562` (`SystemBrowser`), which calls
`Process.Start(psi)` with `UseShellExecute = true` and never disposes the result. The skill says
to keep `Process.Start` for shell launches and dispose the nullable result:
`using var _ = Process.Start(psi);`. `StartAndForget` throws when `UseShellExecute` is set,
so it is not an option here.

- Occurrences: 2 (one in tests, one in src).
- Risk: none. The test gets stricter, since a hang now fails it. The CLI behavior is unchanged.
- Method: edit by hand, because there is no code fix for either.

### M2 — Closed hierarchies (`doc:cs15`, `doc:closed`)

**What `closed` means, in plain terms:** `closed` is a new C# 15 keyword for a base type.
It says "every subtype of this type is declared here, in this project." The compiler can then
check that a `switch` over the type handles every subtype. A forgotten case becomes a build error,
where today it only shows up at run time as an "Unknown …" exception. The cost is that no other
project can add new subtypes of the type.

Five `abstract record` bases have a fixed set of `sealed record` subtypes, all in the same
assembly. Today, switches over them end with `_ => throw …("Unknown …")`, so a subtype that
a switch forgets only fails at run time.

With `public closed record X;`, which replaces `abstract`, an incomplete switch expression is
compile-time warning CS8509, and this repo's `TreatWarningsAsErrors` makes it an error. I
checked on SDK 11.0.101 that `closed record` compiles, that a switch with no `_` arm gives no
warning, and that leaving a subtype out raises CS8509.

| Hierarchy | Subtypes | Switch sites (unreachable `_` arm to remove) |
|---|---|---|
| **M2a** `Project27.Mcp.Session.SessionConnection` | 2 | `ProjectSessionHost.cs:48`, `:72` |
| **M2b** `Project27.Core.Time.Recurrence` | 6 | `Persistence/ProjectDocumentMapper.cs:433`, `Cli/Render.cs:96`, `Server/ScheduleProjection.cs:369` (`_ => ("unknown", 1)`; unreachable, so removing it doesn't change behavior) |
| **M2b** `Project27.Core.Views.FilterNode` | 4 | `Views/FilterExpression.cs:38` |
| **M2b** `Project27.Core.Fields.FormulaNode` | 6 | `Fields/FormulaEvaluator.cs:100`. This is a switch *statement* with `default: throw`, so it gets no exhaustiveness check unless it is turned into a switch expression (a judgment edit) |
| **M2b** `Project27.Core.Commands.ProjectCommand` | 36 | `Commands/CommandExecutor.cs:140`. `CommandInverter.cs:51` (`_ => null`) is a deliberate "no inverse" default and **stays** |

- Risk for M2a: none. Mcp is an executable, so its public types are not a library API.
- Risk for M2b: **public API**. The spec's Drawbacks section says adding `closed` to an existing
  class can be a breaking change for consumers. Constructors also gain
  `[CompilerFeatureRequired("ClosedClasses")]`. Only code in this repo uses Core, and no test
  derives from these types (I checked).
- Wire format: none. `ProjectCommand` keeps its explicit `[JsonDerivedType(..., "addTask")]`
  registrations. Per `doc:stj-poly`, explicit registrations replace inference, so the `op`
  discriminators stay the same (see S1).
- Method: edit by hand. There is no analyzer or code fix for "use closed" (`doc:cs15` and
  `doc:closed` list none).

### M3 — moved to issue #60: `System.Buffers.Text.Base64Url` (API docs: https://learn.microsoft.com/en-us/dotnet/api/system.buffers.text.base64url)

Base64url is written by hand in three places:

- `src/Project27.Cli/Auth/OidcLogin.cs:64-70` encodes the PKCE challenge with `ToBase64String` + `Replace('+','-')` + `Replace('/','_')` + `TrimEnd('=')`.
- `src/Project27.Cli/Auth/OidcLogin.cs:463-465` decodes the ID token payload by mapping characters and adding `=` padding.
- `src/Project27.Cli/AuthCommands.cs:163-165` decodes the ID token payload **without** mapping
  `-`/`_`. Any JWT whose payload contains those characters throws `FormatException`. The broad
  `catch` swallows it, and `ExtractDisplayName` returns `null`, so the display name is silently missing.

The replacement is `Base64Url.EncodeToString(bytes)` / `Base64Url.DecodeFromChars(text)`.

Note: `Base64Url` shipped in .NET 9 (the API page's earliest moniker is net-9.0). It is not
new in .NET 11. I'm including it as a current-practice item that removes a workaround and
fixes a bug.

- Occurrences: 3. Risk: **behavioral**, because the third site starts returning names that it
  silently dropped before. No tests cover any of the three, so the change would add tests.

### M4 — moved to issue #61: Exact minute deltas in `ProjectStats` (`skill:migrate` core-libraries; https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/11/decimal-biginteger-floating-point-conversions)

`src/Project27.Core/Tracking/ProjectStats.cs:45` and `:50` compute
`(decimal)(a - b).TotalMinutes`, a `double`-to-`decimal` cast. .NET 11 now rounds this conversion
correctly. For minute-aligned dates, which is everything the tests and examples use, the result
is the same as on .NET 10. A span that isn't a whole number of minutes now produces the binary
tail: 20 s gives `0.333333333333333314829616256`, where .NET 10 gave `0.333333333333333`.

The replacement is `(decimal)(a - b).Ticks / TimeSpan.TicksPerMinute`. The engine already uses
this pattern at `Time/WorkCalendar.WorkingTime.cs:132`. It is exact, so it matches neither
.NET 10 nor .NET 11 for sub-minute spans.

- Risk: **behavioral** (sub-minute spans only).
- I reviewed the other `(decimal)`, `Convert.ToDecimal` and `Math.Round` sites. All of them
  operate on `decimal`, not `double`, so they are unaffected.

### M5 — OpenAPI 3.2 — **done**

The owner confirmed that nothing outside the repo reads `/openapi/v1.json`. The pin is removed and
the document now reports `"openapi": "3.2.0"`. Build: 0 warnings; tests: 474/474.

#### Original analysis (`skill:migrate` aspnetcore; https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/11/openapi-version-default-3-2)

Phase 1 pinned `OpenApiVersion = OpenApi3_1` in `src/Project27.Server/Program.cs` to keep the
.NET 10 output. Removing the pin moves the document to 3.2.0.

The document is served only in Development, and nothing in the repo consumes it (no client
generation in `web/` and no snapshot tests).

- Risk: **wire**, for the documentation contract only. This needs your call: do any external
  tools read `/openapi/v1.json`?

### M6 — moved to issue #62: Binary file responses in OpenAPI (`doc:aspnet` "Describe binary file responses")

`GET /export/csv`, `/file` and `/export/mspdi` (`src/Project27.Server/ProjectEndpoints.cs:333`,
`:367`, `:394`) return `Results.File(...)` with no response metadata. The page says the binary
schema is emitted when the endpoint is annotated with `.Produces<FileContentHttpResult>(contentType: …)`.

- Occurrences: 3. Risk: none. Only the dev-only OpenAPI document changes, and run-time
  responses are unchanged.

### S2 — Collection-expression arguments (`doc:cs15`) — **done**

The owner asked for this in scope, so it was reversed from "skipped (cosmetic)". There are six
`new Dictionary/HashSet<…>(comparer)` sites. They now read `Dictionary<…> x = [with(StringComparer.OrdinalIgnoreCase)]`.

- Three of them were done by the IDE0028 code fix (`dotnet format style --diagnostics IDE0028`):
  `Core/Fields/FieldCatalog.cs:34`, `Core/Project.cs:510`, `Core/ProjectTask.cs:471`.
- Three were done by hand, because they are `var` declarations and need an explicit target type:
  `Mcp/Program.cs:237`, `Core/Time/Duration.cs:179`, `Cli/Completion/CompletionEngine.cs:85`.
- `Core/Fields/CustomFields.cs:40` is unchanged. It is a keyed initializer typed as
  `IReadOnlyDictionary`, and C# 15 collection expressions don't cover that.
- Not applied: the same code-fix scan reports 18 more IDE0028/IDE0090 sites (15 are
  System.CommandLine `command.Add(...)` builders) and 4 IDE0305 sites (`.ToList()` → `[.. x]`).
  Those are C# 12 collection expressions, not the C# 15 syntax (see Q9).
- Build: 0 warnings; tests: 474/474.

### S3 — Runtime async (`doc:runtime`) — **done**

The owner asked for this in scope. `Directory.Build.props` now sets
`<Features>$(Features);runtime-async=on</Features>`. I confirmed in the IL that it takes effect:
`Project27.Server.dll` goes from 64 compiler-generated `IAsyncStateMachine` types to 1 (an async
iterator), with 63 methods marked as runtime-async.

The benchmark was an HTTP load test against the Release server: SQLite storage, the apex example
project, `GET` schedule/view/usage/history/projects, concurrency 8, 2000 requests per round,
warm-up round discarded, two A/B runs, on linux-arm64 (Raspberry Pi), with the client on the same host:

| | Throughput (mean of rounds) | p50 | Server RSS after load |
|---|---|---|---|
| runtime async off | 152.1 req/s | ~27.8 ms | 180.6 / 186.4 MB |
| runtime async on | 153.8 req/s | ~28.4 ms | 168.5 / 174.8 MB |

Throughput changes by +1%, which is inside the ±3% spread between rounds, so it is not a measurable
gain on this workload. RSS is about 6% lower in both runs, but that's only two samples. The build
is clean (0 warnings), tests pass 474/474, the Server and MCP Release publishes succeed, and the
MCP server answers `initialize` and `tools/list` over stdio.

### M7 — Run-level test timeout in CI (`doc:sdk` "Test improvements")

`dotnet test --timeout <n>m` (exit code 3 on timeout) guards the test step in
`.github/workflows/build-dotnet.yaml`. Today a hung process test would run until the GitHub
job limit. A local run takes about 1.5 min, so a limit such as `20m` is generous.

- Risk: none.

## Considered, not proposed

| # | Pattern / feature | Source | Finding | Status |
|---|---|---|---|---|
| S1 | `InferClosedTypePolymorphism` for `ProjectCommand` (would drop 36 `[JsonDerivedType]` attributes) | `doc:libs`, `doc:stj-poly` | Inference uses the simple type name (`"AddTaskCommand"`), not `"addTask"`. That changes the wire contract with `web/` and saved command history | skipped (wire) |
| S4 | IDE0410 (labeled `break`/`continue` instead of flags or `goto`) | `doc:cs15` | 0 `goto` or flag-break sites found. On SDK 11.0.101 the rule fired neither in the build nor in `dotnet format` on a test case, so enabling it in `.editorconfig` would enforce nothing | skipped |
| S5 | `JsonNamingPolicy.PascalCase`, `GetTypeInfo<T>()`, `TryGetTypeInfo<T>()` | `skill:stj` | 0 custom naming policies and 0 `GetTypeInfo(typeof(T))` casts | not applicable |
| S6 | `LeftJoin` / `RightJoin` / `FullJoin` | `doc:libs` | The 3 `DefaultIfEmpty` uses are aggregates, not joins | not applicable |
| S7 | C# 15 union types | `doc:cs15` | Possible fit: `FormulaEvaluator`'s `object?` values (3 `_ => throw` conversions). But it is a large refactor of engine code that `engineering-decisions.md` covers | skipped; see Q5 |
| S8 | New CA rules | `doc:sdk` | `AnalysisLevel=latest-recommended` already resolves to `EffectiveAnalysisLevel` 11.0, and the build is clean at 0 warnings | nothing to do |
| S9 | Polyfills, shims, and packages the BCL now covers | `skill:migrate` (NU1510) | No polyfills or `#if NET` blocks. No NU1510. `Microsoft.Bcl.Cryptography` is still needed (see Phase 1) | nothing to do |

## Questions for the owner

- **Q1 (M2b, public API):** May Core's `Recurrence`, `FilterNode`, `FormulaNode` and
  `ProjectCommand` become `closed` (see "What `closed` means" under M2)? It means no
  subtypes can be declared outside Project27.Core.
- **Q2:** Should M1 (Process APIs), M2a (`closed` on the MCP host's `SessionConnection`) and M7
  (CI test timeout) go ahead? They have no behavior change.
- **Q4:** `Directory.Packages.props` still has `Microsoft.Extensions.Hosting`, but no project
  references it (Mcp gets it from the `Microsoft.AspNetCore.App` framework). Should it be removed?
- **Q5:** Union types for formula values (S7). Is that worth an epic of its own?
- **Q7:** `Project27.Core.csproj` repeats `TargetFramework`, `ImplicitUsings` and `Nullable` from
  `Directory.Build.props`. Should those lines be removed?
- **Q9:** Should the older C# 12 collection-expression code fixes (22 sites, mostly
  System.CommandLine builders) also be applied? I'd leave them, since that's style churn.

Resolved: the earlier M3 question is now issue #60. Q3 was answered: nobody reads the OpenAPI document, so M5 was
done. Q6 was answered: the owner asked for runtime async, so S3 was done. Q8 (Postgres CI) is
dropped at the owner's request.

## Plan once approved

There will be one branch per item or group (`upgrade/net11-m1-process`, `upgrade/net11-m2-closed`,
…) and one commit per item. Each commit gets a build (0 warnings) and the full test suite.
`dotnet format` has no fixes for these items, so every edit is made by hand. The status column
above will be updated to done / skipped as each item lands.
