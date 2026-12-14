# .NET 11 / C# 15 modernization catalog

Status: **awaiting owner review.** Nothing in this catalog has been implemented yet.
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
| M1 | Process APIs: concurrent capture with `RunAndCaptureText`, and dispose the shell-launch `Process` | 2 | none | proposed |
| M2a | `closed` hierarchy: `SessionConnection` (Mcp host) | 1 type, 2 switches | none | proposed |
| M2b | `closed` hierarchies in Core: `Recurrence`, `FilterNode`, `FormulaNode`, `ProjectCommand` | 4 types, 6 switches | **public API** | needs decision |
| M3 | `Base64Url` instead of hand-rolled base64url (fixes a decode bug) | 3 | behavioral (bug fix) | needs decision |
| M4 | Exact `TimeSpan` → `decimal` minutes in `ProjectStats` | 2 | behavioral | needs decision |
| M5 | Let OpenAPI use the 3.2 default (drop the Phase 1 pin) | 1 | wire (docs) | needs decision |
| M6 | Declare binary file responses for the 3 download endpoints | 3 | none (OpenAPI doc only) | proposed |
| M7 | Run-level `dotnet test --timeout` in CI | 1 | none | proposed |
| S1–S9 | Considered and not proposed | — | — | skipped |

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

### M3 — `System.Buffers.Text.Base64Url` (API docs: https://learn.microsoft.com/en-us/dotnet/api/system.buffers.text.base64url)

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

### M4 — Exact minute deltas in `ProjectStats` (`skill:migrate` core-libraries; https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/11/decimal-biginteger-floating-point-conversions)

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

### M5 — OpenAPI 3.2 (`skill:migrate` aspnetcore; https://learn.microsoft.com/en-us/aspnet/core/breaking-changes/11/openapi-version-default-3-2)

Phase 1 pinned `OpenApiVersion = OpenApi3_1` in `src/Project27.Server/Program.cs` to keep the
.NET 10 output. Removing the pin moves the document to 3.2.0.

The document is served only in Development, and nothing in the repo consumes it (no client
generation in `web/` and no snapshot tests).

- Risk: **wire**, for the documentation contract only. This needs your call: do any external
  tools read `/openapi/v1.json`?

### M6 — Binary file responses in OpenAPI (`doc:aspnet` "Describe binary file responses")

`GET /export/csv`, `/file` and `/export/mspdi` (`src/Project27.Server/ProjectEndpoints.cs:333`,
`:367`, `:394`) return `Results.File(...)` with no response metadata. The page says the binary
schema is emitted when the endpoint is annotated with `.Produces<FileContentHttpResult>(contentType: …)`.

- Occurrences: 3. Risk: none. Only the dev-only OpenAPI document changes, and run-time
  responses are unchanged.

### M7 — Run-level test timeout in CI (`doc:sdk` "Test improvements")

`dotnet test --timeout <n>m` (exit code 3 on timeout) guards the test step in
`.github/workflows/build-dotnet.yaml`. Today a hung process test would run until the GitHub
job limit. A local run takes about 1.5 min, so a limit such as `20m` is generous.

- Risk: none.

## Considered, not proposed

| # | Pattern / feature | Source | Finding | Status |
|---|---|---|---|---|
| S1 | `InferClosedTypePolymorphism` for `ProjectCommand` (would drop 36 `[JsonDerivedType]` attributes) | `doc:libs`, `doc:stj-poly` | Inference uses the simple type name (`"AddTaskCommand"`), not `"addTask"`. That changes the wire contract with `web/` and saved command history | skipped (wire) |
| S2 | Collection-expression arguments `[with(StringComparer.OrdinalIgnoreCase), ...]` | `doc:cs15` | 5 sites (`Mcp/Program.cs:237`, `Core/ProjectTask.cs:471`, `Core/Time/Duration.cs:179`, `Core/Fields/CustomFields.cs:40`, `Cli/Completion/CompletionEngine.cs:85`) | skipped (cosmetic) |
| S3 | Runtime async (`<Features>runtime-async=on</Features>`) | `doc:runtime` | Not on by default for net11.0 (I checked the effective `Features` property). This is a perf change, and the repo has no benchmark to give before/after numbers | skipped (perf, no numbers); see Q6 |
| S4 | IDE0410 (labeled `break`/`continue` instead of flags or `goto`) | `doc:cs15` | 0 `goto` or flag-break sites found. On SDK 11.0.101 the rule fired neither in the build nor in `dotnet format` on a test case, so enabling it in `.editorconfig` would enforce nothing | skipped |
| S5 | `JsonNamingPolicy.PascalCase`, `GetTypeInfo<T>()`, `TryGetTypeInfo<T>()` | `skill:stj` | 0 custom naming policies and 0 `GetTypeInfo(typeof(T))` casts | not applicable |
| S6 | `LeftJoin` / `RightJoin` / `FullJoin` | `doc:libs` | The 3 `DefaultIfEmpty` uses are aggregates, not joins | not applicable |
| S7 | C# 15 union types | `doc:cs15` | Possible fit: `FormulaEvaluator`'s `object?` values (3 `_ => throw` conversions). But it is a large refactor of engine code that `engineering-decisions.md` covers | skipped; see Q5 |
| S8 | New CA rules | `doc:sdk` | `AnalysisLevel=latest-recommended` already resolves to `EffectiveAnalysisLevel` 11.0, and the build is clean at 0 warnings | nothing to do |
| S9 | Polyfills, shims, and packages the BCL now covers | `skill:migrate` (NU1510) | No polyfills or `#if NET` blocks. No NU1510. `Microsoft.Bcl.Cryptography` is still needed (see Phase 1) | nothing to do |

## Questions for the owner

- **Q1 (M2b, public API):** May Core's `Recurrence`, `FilterNode`, `FormulaNode` and
  `ProjectCommand` become `closed`? It means no subtypes outside Project27.Core, and the spec
  calls it a possible breaking change for consumers.
- **Q2 (M3, bug):** Should `p27 whoami` / `login` start showing display names that it currently
  drops for some tokens?
- **Q3 (M5):** Does anything outside the repo read `/openapi/v1.json`? If not, should it move to 3.2?
- **Q4:** `Directory.Packages.props` still has `Microsoft.Extensions.Hosting`, but no project
  references it (Mcp gets it from the `Microsoft.AspNetCore.App` framework). Should it be
  removed? I didn't propose it as an item because no .NET 11 doc covers it.
- **Q5:** Union types for formula values (S7). Is that worth an epic of its own?
- **Q6:** Do you want runtime async (S3) assessed? It needs a benchmark first, for example
  timing the Postgres smoke script or a BenchmarkDotNet project for scheduling.
- **Q7:** `Project27.Core.csproj` repeats `TargetFramework`, `ImplicitUsings` and `Nullable` from
  `Directory.Build.props`, which is what caused the "Core sets net10.0 itself" gotcha. Should those
  lines be removed? It's not .NET 11 specific, so it's not a catalog item.
- **Q8:** Nothing tests the Postgres store, neither the suite nor CI. Phase 1 checked it by hand
  (see the Phase 1 PR). Do you want a CI job with a Postgres service?

## Plan once approved

There will be one branch per item or group (`upgrade/net11-m1-process`, `upgrade/net11-m2-closed`,
…) and one commit per item. Each commit gets a build (0 warnings) and the full test suite.
`dotnet format` has no fixes for these items, so every edit is made by hand. The status column
above will be updated to done / skipped as each item lands.
