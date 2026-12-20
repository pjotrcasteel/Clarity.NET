# Clarity.NET

Make AI-assisted software easier for humans to understand, review and maintain.

## First experiment: 0.1.0-alpha.3

Clarity compares a .NET pull request's committed C# sources to a Git baseline and reports changed declarations, source-level effective public visibility and basic method complexity deltas with file and line evidence. No AI, project compilation, or external analysis service is required.

Requires Git and .NET 10. Download the candidate package and matching SHA-256/revision files from the verified PR workflow artifact, or use the package provided by the orchestrator. Extract into a directory named `packages`.

From the directory containing `packages`, verify the package hash first:

```powershell
$packages = (Resolve-Path .\packages).Path
Get-FileHash "$packages\Clarity.Cli.0.1.0-alpha.3.nupkg" -Algorithm SHA256
```

Compare the displayed hash with SHA256SUMS.txt before continuing. Install into a unique temporary directory using only the verified local package source:

```powershell
$toolPath = Join-Path $env:TEMP ("clarity-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $toolPath | Out-Null
$config = Join-Path $toolPath "NuGet.Config"
'<configuration><packageSources><clear/></packageSources></configuration>' | Set-Content -Encoding utf8 $config
dotnet tool install Clarity.Cli --tool-path $toolPath --version 0.1.0-alpha.3 --configfile $config --add-source $packages
cd C:\path\to\your\repository
& (Join-Path $toolPath "clarity.exe") review --against main
$report = Join-Path $toolPath "clarity-review.html"
& (Join-Path $toolPath "clarity.exe") review --against main --html $report
Invoke-Item $report
dotnet tool uninstall Clarity.Cli --tool-path $toolPath
```

The default terminal report shows compact counts and up to five review signals plus up to five possible signature-change correlations. Add `--details` to print all evidence; `--html <new-path>` creates the same report as a standalone HTML file with expandable evidence by file. The report never overwrites an existing file; choose a different path for another run. HTML includes local source-derived signatures and paths; keep it private if the repository is private. No network service is used.

For another candidate, repeat with its exact version and SHA-256 in a fresh temporary directory.

The report compares the unique merge base of the selected ref and HEAD with committed HEAD. This excludes changes only on the baseline and all staged, unstaged and untracked changes; dirty working trees are explicitly flagged. Both comparison commits are printed. Git-detected renames, additions and deletions are included. Other file types are listed but not analysed.

**Limits:** syntax plus bounded Roslyn source binding, not a semantic/behavioural equivalence test or a compatibility guarantee. The HTML starts with implementation groups connected by observed same-snapshot source call, construction and field/property reference relationships; entry candidates and signature correlations are inferences. Associated likely test callers are references, not test execution. Conditions are syntax evidence, not proof of control-flow outcomes. Method contracts and all source locations are in expanded evidence. A one-call method may be a simplification question, not a defect. Binding uses committed nearest-project sources and literal unconditional ProjectReference paths, runtime reference assemblies and an approximation of literal implicit-usings settings; no MSBuild evaluation, package restore, generated source, target framework, conditional symbols or compile-item evaluation. Source relationships are conditional on this approximation; missing/ambiguous references and omitted contexts are unknown, not proof of absence. Per revision budgets: 12 projects, 400 files, 16 MiB source, 512 KB per file and 20,000 invocation/member sites. Semantic coverage is separately reported; existing syntax exit codes remain unchanged. Review of unchanged callers is limited to loaded contexts.  Likely test files are inferred from test/tests path segments, .Test/.Tests directories, *Tests.cs filenames, or the nearest containing committed project directory with a test-named .csproj. A nearest non-root committed .csproj location otherwise suggests likely production; mixed test/non-test project names at the same nearest directory are unclassified. Without project evidence, src/source paths suggest production; everything else (including baseline-to-HEAD classification changes) is unclassified. Root-level project files alone do not classify the entire repository. This is not compile-item or test discovery; committed project file locations are used without executing or evaluating projects. Production counts exclude test and unclassified files. Tracked changes include imports, not only declarations. Public visibility is inferred from access modifiers and containing types; hidden containers are excluded. Protected access, omitted partial accessibility and unresolved interface declarations are marked uncertain when relevant, not counted as public surface. Only changed files are analysed: other partial declarations, compilation and external derivability are not resolved. A unique method family removed/added within one file is a possible signature change, not a confirmed match; overload ambiguities and cross-file moves are not correlated. Raw evidence retains separate additions/removals. Priority ordering is a heuristic based on visible surface and complexity increases, not a defect or business-impact claim. Method complexity is 1 plus the number of selected decision syntax nodes (including nested function decisions); abstract/bodyless methods are 0. Imports are tracked; comments, trivia and non-declaration code such as assembly attributes are outside the analysis. Conditional/directive-bearing files, syntax errors, unsupported encoding/modes, ambiguous identities and top-level statements are reported as incomplete. Exit codes: 0 means the stated analysis completed; 1 means invalid usage or fatal Git/input error; 2 means incomplete C# analysis. A zero exit code does not establish correctness.

To build and smoke-test a local candidate from a clean checkout, run `python tests/candidate.py <exact-commit-sha>` (.NET 10 and Python 3 required). This packs the tool, records its revision/checksum, installs to a temporary directory, runs Git fixtures and uninstalls it.

See [BACKLOG.md](BACKLOG.md) for the acceptance experiment.

## How we work

Small, independently useful increments; local-first analysis; no mandatory AI provider; concise evidence-backed documentation. The product owner tests each candidate and determines what happens next.

Three roles support this workflow:

- [Orchestrator](agents/orchestrator.md): clarify value, scope and delivery.
- [Builder](agents/builder.md): implement, test and package.
- [Independent reviewer](agents/reviewer.md): challenge changes and verify evidence.

See [AGENTS.md](AGENTS.md) for the working agreement and [CHANGELOG.md](CHANGELOG.md) for release history.

MIT licensed. The project is independent of EngineeringOS and any AI provider.
