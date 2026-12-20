using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Clarity;

// Deliberately bounded source context: no MSBuild, restore, generators or execution.
internal sealed record SourceSymbol(string Key, string Name, string FullName, string? Location, Area Area);
internal sealed record SemanticSite(string Side, SourceSymbol From, SourceSymbol? To, string Kind, string Text, string Location);
internal sealed record ConditionSite(string Text, string Location);
internal sealed record SemanticBody(string Side, SourceSymbol Symbol, Evidence Evidence, string Contract,
    List<ConditionSite> Conditions, List<SemanticSite> Sites, bool SingleCall);

internal sealed class SemanticReview
{
    internal List<SemanticBody> Bodies { get; } = [];
    internal List<SemanticSite> Relationships { get; } = [];
    internal List<string> Notes { get; } = [];
    internal string Summary => $"Semantic evidence: {Bodies.Count} changed method snapshots, {Relationships.Count} resolved source relationship sites, {Bodies.Sum(b => b.Sites.Count(s => s.To is null))} unresolved sites; {Notes.Count} context notes.";

    internal static SemanticReview Analyze(List<FileReview> files, string baseline, string head)
    {
        var report = new SemanticReview();
        if (!files.Any(f => f.Evidence.Any(e => e.Previous?.Complexity is not null || e.Current?.Complexity is not null)))
            return report;
        foreach (var (side, revision) in new[] { ("Before", baseline), ("After", head) })
        {
            try { new Snapshot(report, files, side, revision).Run(); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or DecoderFallbackException or ArgumentException)
            { report.Notes.Add($"{side}: semantic context unavailable: {ex.Message}"); }
        }
        return report;
    }

    sealed class Snapshot(SemanticReview report, List<FileReview> files, string side, string revision)
    {
        const int MaxProjects = 12, MaxFiles = 400, MaxSites = 20000, MaxBytes = 16 * 1024 * 1024;
        readonly Dictionary<string, CSharpCompilation?> compilations = new(StringComparer.Ordinal);
        readonly Dictionary<string, SourceSymbol> symbols = new(StringComparer.Ordinal);
        readonly Dictionary<(string Path, int Start), Evidence> changed = [];
        readonly Dictionary<string, Area> changedAreas = new(StringComparer.Ordinal);
        List<TreeFile> tree = [];
        string[] projects = [];
        int fileCount, byteCount, siteCount;
        bool siteLimit;

        void Note(string message)
        {
            string note = $"{side}: {message}";
            if (!report.Notes.Contains(note, StringComparer.Ordinal)) report.Notes.Add(note);
        }

        string? Project(string path)
        {
            var candidates = projects.Select(p => (Path: p, Dir: Directory(p)))
                .Where(p => path.StartsWith(p.Dir, StringComparison.Ordinal))
                .OrderByDescending(p => p.Dir.Length).ToArray();
            if (candidates.Length == 0) return null;
            return candidates.Count(p => p.Dir == candidates[0].Dir) == 1 ? candidates[0].Path : null;
        }
        static string Directory(string path) => path[..(path.LastIndexOf('/') + 1)];
        static string AssemblyName(string path) => "Snapshot_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..24];
        static string? Key(ISymbol? symbol)
        {
            if (symbol is IMethodSymbol { ReducedFrom: not null } reduced) symbol = reduced.ReducedFrom;
            symbol = symbol?.OriginalDefinition;
            if (symbol?.ContainingAssembly is null || symbol.GetDocumentationCommentId() is not string id) return null;
            return symbol.ContainingAssembly.Name + "|" + id;
        }
        static string Location(SyntaxNode node) => $"{node.SyntaxTree.FilePath}:{node.GetLocation().GetLineSpan().StartLinePosition.Line + 1}";
        static string Compact(SyntaxNode node) => string.Join(" ", node.DescendantTokens().Select(t => t.Text));
        SourceSymbol Source(ISymbol symbol, SyntaxNode node)
        {
            string path = node.SyntaxTree.FilePath;
            return new(Key(symbol)!, symbol is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor }
                    ? symbol.ContainingType.Name : symbol.Name,
                symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat), Location(node),
                changedAreas.GetValueOrDefault(path, FileReview.Classify(path, projects.Where(p => p.Contains('/')).ToArray())));
        }

        internal void Run()
        {
            foreach (var file in files)
                foreach (var evidence in file.Evidence)
                {
                    var declaration = side == "Before" ? evidence.Previous : evidence.Current;
                    if (declaration is null || declaration.Complexity is null) continue;
                    string path = side == "Before" ? evidence.OldPath : evidence.NewPath;
                    changed[(path, declaration.Start)] = evidence;
                    changedAreas[path] = file.Area;
                }
            if (changed.Count == 0) return;
            tree = Git.Tree(revision);
            projects = tree.Where(f => f.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).ToArray();
            foreach (string path in changed.Keys.Select(k => k.Path).Distinct())
            {
                string? project = Project(path);
                if (project is null) Note($"No unique committed project location for {path}; source binding unavailable.");
                else Build(project);
            }

            var contexts = compilations.Values.OfType<CSharpCompilation>().ToList();
            var methods = new List<(SemanticModel Model, BaseMethodDeclarationSyntax Node, IMethodSymbol Method, SourceSymbol Symbol, Evidence? Evidence)>();
            foreach (var comp in contexts)
            {
                foreach (var syntax in comp.SyntaxTrees.Where(t => t.FilePath != "<implicit-usings>"))
                {
                    var model = comp.GetSemanticModel(syntax);
                    foreach (var node in syntax.GetRoot().DescendantNodes().Where(n =>
                        n is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax or VariableDeclaratorSyntax))
                    {
                        var symbol = model.GetDeclaredSymbol(node);
                        if (symbol is not (IMethodSymbol or IFieldSymbol or IPropertySymbol) || Key(symbol) is not string key) continue;
                        var item = Source(symbol, node);
                        if (!symbols.TryAdd(key, item))
                        {
                            Note($"Ambiguous source symbol identity: {item.FullName}; relationship target omitted.");
                            symbols[key] = symbols[key] with { Location = null };
                        }
                        if (node is BaseMethodDeclarationSyntax method && symbol is IMethodSymbol methodSymbol)
                        {
                            changed.TryGetValue((syntax.FilePath, node.SpanStart), out var evidence);
                            methods.Add((model, method, methodSymbol, item, evidence));
                        }
                    }
                }
            }

            var changedKeys = methods.Where(m => m.Evidence is not null).Select(m => m.Symbol.Key).ToHashSet(StringComparer.Ordinal);
            var found = methods.Select(m => (m.Node.SyntaxTree.FilePath, m.Node.SpanStart)).ToHashSet();
            foreach (var expected in changed.Keys)
                if (!found.Contains(expected))
                    Note($"Changed method declaration not bound: {expected.Path} (source offset {expected.Start}).");

            // Prioritize changed methods, then search loaded projects for direct callers.
            foreach (var method in methods.OrderByDescending(m => m.Evidence is not null))
            {
                var sites = new List<SemanticSite>();
                foreach (var node in method.Node.DescendantNodes().Where(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax ||
                    (method.Evidence is not null && n is IdentifierNameSyntax)))
                {
                    if (++siteCount > MaxSites) { siteLimit = true; break; }
                    var symbol = method.Model.GetSymbolInfo(node).Symbol;
                    string kind;
                    if (node is InvocationExpressionSyntax) kind = "Call";
                    else if (node is BaseObjectCreationExpressionSyntax) kind = "Construction";
                    else if (symbol is IFieldSymbol or IPropertySymbol) kind = "Member reference";
                    else continue;
                    string? key = Key(symbol);
                    if (method.Evidence is null && (key is null || !changedKeys.Contains(key))) continue;

                    SourceSymbol? target = null;
                    if (symbol is not null && key is not null &&
                        !method.Model.GetDiagnostics(node.Span).Any(d => d.Severity == DiagnosticSeverity.Error))
                    {
                        target = symbols.GetValueOrDefault(key) ??
                            new SourceSymbol(key, symbol.Name, symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat), null, Area.Unknown);
                    }
                    var site = new SemanticSite(side, method.Symbol, target, kind, Compact(node), Location(node));
                    if (method.Evidence is not null) sites.Add(site);
                    if (target?.Location is not null && symbols.GetValueOrDefault(method.Symbol.Key)?.Location is not null)
                        report.Relationships.Add(site);
                }

                if (method.Evidence is not null)
                {
                    var conditions = method.Node.DescendantNodes().Select(n => n switch
                    {
                        IfStatementSyntax i => i.Condition,
                        WhileStatementSyntax w => w.Condition,
                        DoStatementSyntax d => d.Condition,
                        ForStatementSyntax f => f.Condition,
                        ConditionalExpressionSyntax c => c.Condition,
                        _ => null
                    }).OfType<ExpressionSyntax>().Select(n => new ConditionSite(Compact(n), Location(n))).ToList();
                    bool singleCall = method.Node.ExpressionBody?.Expression is InvocationExpressionSyntax ||
                        method.Node.Body is { Statements: [ExpressionStatementSyntax { Expression: InvocationExpressionSyntax }] or
                        [ReturnStatementSyntax { Expression: InvocationExpressionSyntax }] };
                    string contract = $"{method.Method.DeclaredAccessibility} {method.Method.ReturnType.ToDisplayString()} {method.Symbol.FullName}";
                    report.Bodies.Add(new(side, method.Symbol, method.Evidence, contract, conditions, sites, singleCall));
                }
                if (siteLimit) break;
            }
            if (siteLimit) Note($"Invocation/member scan stopped at {MaxSites} sites; relationship evidence is incomplete.");
        }

        CSharpCompilation? Build(string project)
        {
            if (compilations.TryGetValue(project, out var existing)) return existing;
            if (compilations.Count >= MaxProjects) { Note($"Project limit ({MaxProjects}) reached."); return null; }
            compilations[project] = null;
            try
            {
                var entry = tree.Single(f => f.Path == project);
                if (!int.TryParse(Git.Text("cat-file", "-s", entry.Blob).Trim(), out int projectSize) || projectSize > 256000)
                { Note($"Project file too large: {project}"); return null; }
                using var reader = System.Xml.XmlReader.Create(new StringReader(Git.Source(entry.Mode, entry.Blob)),
                    new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
                var xml = XDocument.Load(reader);
                var references = new List<MetadataReference>();
                string runtime = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;
                foreach (var path in ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(System.IO.Path.PathSeparator))
                    if (System.IO.Path.GetDirectoryName(path) == runtime)
                        references.Add(MetadataReference.CreateFromFile(path));

                if (xml.Descendants().Any(n => n.Name.LocalName is "PackageReference" or "Reference" or "Import" or "Compile"))
                    Note($"{project}: package/assembly references, imports and compile-item rules are not evaluated.");
                foreach (var reference in xml.Descendants().Where(n => n.Name.LocalName == "ProjectReference"))
                {
                    string? declared = (string?)reference.Attribute("Include");
                    string? target = declared is null || reference.HasElements || reference.Attributes().Any(a => a.Name.LocalName != "Include") || reference.AncestorsAndSelf().Any(n => n.Attribute("Condition") is not null)
                        ? null : ResolveProject(project, declared);
                    if (target is null || !projects.Contains(target, StringComparer.Ordinal) || Build(target) is not CSharpCompilation linked)
                        Note($"{project}: unresolved project reference {declared ?? "(missing Include)"}.");
                    else references.Add(linked.ToMetadataReference());
                }

                var sources = new List<SyntaxTree>();
                foreach (var source in tree.Where(f => f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && Project(f.Path) == project)
                    .OrderByDescending(f => changed.Keys.Any(k => k.Path == f.Path)))
                {
                    if (fileCount >= MaxFiles || byteCount >= MaxBytes) { Note($"Context limit reached for {project}; additional source omitted."); break; }
                    if (source.Path.Split('/').Any(s => s is "obj" or "bin")) { Note($"Generated/build path omitted: {source.Path}"); continue; }
                    int size = int.TryParse(Git.Text("cat-file", "-s", source.Blob).Trim(), out int parsed) ? parsed : int.MaxValue;
                    if (size > 512000 || size > MaxBytes - byteCount) { Note($"Source size limit: {source.Path}"); continue; }
                    fileCount++; byteCount += size;
                    try
                    {
                        var syntax = CSharpSyntaxTree.ParseText(Git.Source(source.Mode, source.Blob), new CSharpParseOptions(LanguageVersion.CSharp14), source.Path);
                        if (syntax.GetRoot().DescendantTrivia(descendIntoTrivia: true).Any(t => t.IsDirective))
                            Note($"{source.Path}: directives parsed without project-specific symbols.");
                        sources.Add(syntax);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or DecoderFallbackException)
                    { Note($"{source.Path}: source omitted ({ex.Message})."); }
                }

                if (xml.Descendants().Any(n => n.Name.LocalName == "ImplicitUsings" && n.Value.Trim().Equals("enable", StringComparison.OrdinalIgnoreCase)
                    && !n.AncestorsAndSelf().Any(x => x.Attribute("Condition") is not null)))
                {
                    sources.Add(CSharpSyntaxTree.ParseText("global using System; global using System.Collections.Generic; global using System.Linq; global using System.Threading; global using System.Threading.Tasks; global using System.IO; global using System.Net.Http;", path: "<implicit-usings>"));
                    Note($"{project}: standard implicit usings approximated from literal setting.");
                }
                var compilation = CSharpCompilation.Create(AssemblyName(project), sources, references,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                compilations[project] = compilation;
                if (sources.Count == 0) Note($"{project}: no source loaded.");
                return compilation;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException or IOException or DecoderFallbackException or ArgumentException)
            { Note($"{project}: context unavailable ({ex.Message})."); return null; }
        }

        static string? ResolveProject(string project, string include)
        {
            string path = include.Replace('\\', '/');
            if (path.StartsWith('/') || path.IndexOfAny(['$', '*', '?', ':', ';', '%', '@']) >= 0) return null;
            var parts = Directory(project).Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part == ".") continue;
                if (part == "..") { if (parts.Count == 0) return null; parts.RemoveAt(parts.Count - 1); }
                else parts.Add(part);
            }
            return string.Join("/", parts);
        }
    }

    internal IEnumerable<string> Details()
    {
        yield return Summary;
        foreach (var note in Notes) yield return $"Context: {note}";
        foreach (var body in Bodies)
        {
            yield return $"{body.Side}: {body.Contract} [{body.Symbol.Location}]";
            foreach (var branch in body.Conditions) yield return $"  Condition syntax: {branch.Text} [{branch.Location}]";
            foreach (var site in body.Sites) yield return $"  {site.Kind}: {site.Text} -> {site.To?.FullName ?? "unresolved"} [{site.Location}]";
        }
        foreach (var edge in Relationships) yield return $"{edge.Side} resolved source relationship: {edge.From.FullName} -> {edge.To!.FullName} [{edge.Location}]";
    }

    internal void WriteHtml(StringBuilder html, Func<string, string> escape)
    {
        void Line(string text) => html.Append("<div class=\"fact\">").Append(escape(text)).Append("</div>");
        void Detail(string title, IEnumerable<string> lines)
        {
            html.Append("<details><summary>").Append(escape(title)).Append("</summary><pre>");
            foreach (string line in lines) html.Append(escape(line)).Append('\n');
            html.Append("</pre></details>");
        }
        html.Append("<h2>Implementation groups</h2><p class=\"muted\">Observed source relationships under bounded Roslyn context. Groups are not proof of runtime flow, business intent or test execution.</p>");
        var remaining = Bodies.Select(b => b.Symbol.Key).ToHashSet(StringComparer.Ordinal);
        var links = Relationships.Select(e => (From: e.From.Key, To: e.To!.Key)).Distinct().ToList();
        int group = 0;
        while (remaining.Count > 0)
        {
            string seed = remaining.OrderBy(k => k, StringComparer.Ordinal).First();
            var connected = new HashSet<string>(StringComparer.Ordinal) { seed };
            bool expanded;
            do
            {
                int count = connected.Count;
                foreach (var (from, to) in links)
                    if (connected.Contains(from) || connected.Contains(to)) { connected.Add(from); connected.Add(to); }
                expanded = count != connected.Count;
            } while (expanded);
            remaining.ExceptWith(connected);
            var bodies = Bodies.Where(b => connected.Contains(b.Symbol.Key)).ToList();
            var edges = Relationships.Where(e => connected.Contains(e.From.Key) && connected.Contains(e.To!.Key)).ToList();
            var afterEdges = edges.Where(e => e.Side == "After").ToList();
            var entries = afterEdges.Select(e => e.From).Where(n => n.Area != Area.Test &&
                !afterEdges.Any(e => e.To!.Key == n.Key && e.Kind is "Call" or "Construction")).DistinctBy(n => n.Key).ToList();
            var tests = afterEdges.Where(e => e.From.Area == Area.Test && e.To!.Area != Area.Test).Select(e => e.From).DistinctBy(n => n.Key).ToList();
            IEnumerable<SourceSymbol> titleNodes = entries.Count > 0 ? entries : bodies.Select(b => b.Symbol).DistinctBy(n => n.Key);
            string title = string.Join(", ", titleNodes.Take(3).Select(n => n.Name));
            html.Append(group < 4 ? "<section class=\"group\"><h3>" : "<details class=\"group\"><summary>").Append(escape(title)).Append(group < 4 ? "</h3>" : "</summary>");
            Line($"{bodies.Select(b => b.Evidence).Distinct().Count()} changed method items · {edges.Count} source relationship sites");
            if (entries.Count > 0) Line("Possible entry points (observed graph roots, not proven entry): " + string.Join(", ", entries.Select(n => n.Name)));
            if (tests.Count > 0) Line("Associated likely test callers (reference, not execution): " + string.Join(", ", tests.Select(n => n.Name)));
            foreach (var edge in afterEdges.Where(e => e.From.Area != Area.Test).DistinctBy(e => (e.From.Key, e.To!.Key, e.Kind)).Take(6))
                Line($"After {edge.Kind.ToLowerInvariant()}: {edge.From.Name} → {edge.To!.Name}");
            foreach (var item in bodies.Where(b => b.Symbol.Area != Area.Test).GroupBy(b => b.Symbol.Key).Take(8))
            {
                var old = item.FirstOrDefault(b => b.Side == "Before");
                var current = item.FirstOrDefault(b => b.Side == "After");
                var oldConditions = old?.Conditions.Select(c => c.Text).ToArray() ?? [];
                var newConditions = current?.Conditions.Select(c => c.Text).ToArray() ?? [];
                if (!oldConditions.SequenceEqual(newConditions))
                    Line($"Condition syntax in {item.First().Symbol.Name}: {string.Join("; ", oldConditions.DefaultIfEmpty("(none)"))} → {string.Join("; ", newConditions.DefaultIfEmpty("(none)"))}");
                var oldSites = old?.Sites.Where(s => s.Kind != "Member reference").Select(s => (s.Kind, s.Text, Target: s.To?.Key)).ToHashSet() ?? [];
                var newSites = current?.Sites.Where(s => s.Kind != "Member reference").Select(s => (s.Kind, s.Text, Target: s.To?.Key)).ToHashSet() ?? [];
                foreach (var site in oldSites.Except(newSites).Take(4)) Line($"Before-only site in {item.First().Symbol.Name}: {site.Text} ({(site.Target is null ? "unresolved" : "bound in context")})");
                foreach (var site in newSites.Except(oldSites).Take(4)) Line($"After-only site in {item.First().Symbol.Name}: {site.Text} ({(site.Target is null ? "unresolved" : "bound in context")})");
                if (current is { SingleCall: true, Evidence: { Previous: null } } && current.Sites.Any(s => s.Kind == "Call" && s.To is not null))
                    Line($"Simplification question: added {current.Symbol.Name} has a single call body. Check whether the forwarding boundary is needed; not a defect finding.");
            }
            if (edges.Count == 0) Line("No bound source relationship found in the loaded context; not grouped by filename.");
            Detail("Expand source evidence", bodies.SelectMany(b => new[] { $"{b.Side}: {b.Contract} [{b.Symbol.Location}]" }
                .Concat(b.Conditions.Select(c => $"Condition syntax: {c.Text} [{c.Location}]"))
                .Concat(b.Sites.Select(s => $"{s.Kind}: {s.Text} -> {s.To?.FullName ?? "unresolved"} [{s.Location}]")))
                .Concat(edges.Select(e => $"{e.Side}: {e.From.FullName} -> {e.To!.FullName} [{e.Location}]")));
            html.Append(group < 4 ? "</section>" : "</details>");
            group++;
        }
        if (group == 0) html.Append("<p>No changed method bindings established. Refer to syntax evidence below.</p>");
        Detail("Semantic context and unresolved coverage", new[] { Summary,
            "No MSBuild evaluation; committed nearest-project files and literal project references only. Runtime reference assemblies are an approximation; package references, generated code, target framework, compile-item filters and conditional symbols may be missing.",
            "Resolved source bindings are conditional on this approximation. An unresolved call or missing caller is not evidence that no dependency exists." }.Concat(Notes));
    }
}
