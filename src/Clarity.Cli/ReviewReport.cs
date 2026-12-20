using System.Net;
using System.Text;

namespace Clarity;

internal enum Exposure { NotApplicable, Hidden, Public, Unknown }
internal enum Area { Production, Test, Unknown }

internal sealed record Declaration(string Key, string Name, string Content, string? Signature, string SignatureText,
    Exposure Exposure, int? Complexity, string? Family, int Line, int Start);

internal sealed record Evidence(Declaration? Previous, Declaration? Current, string OldPath, string NewPath)
{
    internal string Name => (Current ?? Previous)!.Name;
    internal string Action => Previous is null ? "Added" : Current is null ? "Removed" : "Changed";
    internal string Locations => Previous is null ? $"{NewPath}:{Current!.Line}" :
        Current is null ? $"{OldPath}:{Previous.Line}" : $"{OldPath}:{Previous.Line} -> {NewPath}:{Current.Line}";
    internal bool ExposureUncertain => Previous?.Exposure == Exposure.Unknown || Current?.Exposure == Exposure.Unknown;
    internal string? SurfaceChange
    {
        get
        {
            if (ExposureUncertain) return null;
            bool oldPublic = Previous?.Exposure == Exposure.Public, newPublic = Current?.Exposure == Exposure.Public;
            if (oldPublic != newPublic) return newPublic ? "added" : "removed";
            return oldPublic && Previous!.Signature != Current!.Signature ? "changed" : null;
        }
    }
    internal int? ComplexityDelta => Previous?.Complexity is int oldValue && Current?.Complexity is int newValue
        ? newValue - oldValue : null;

    internal IEnumerable<string> Detail()
    {
        yield return $"{Action}: {Name} [{Locations}]";
        if (ExposureUncertain)
            yield return "  External accessibility uncertain (not counted as public surface).";
        else if (SurfaceChange is not null)
            yield return $"  Effective public surface {SurfaceChange} (source-level)";
        else if (Previous?.Exposure != Exposure.NotApplicable && Current?.Exposure != Exposure.NotApplicable)
            yield return $"  Public visibility: {Previous?.Exposure.ToString() ?? "absent"} -> {Current?.Exposure.ToString() ?? "absent"}";

        if (Previous?.SignatureText is string before) yield return $"    - {before}";
        if (Current?.SignatureText is string after) yield return $"    + {after}";
        if (Previous?.Complexity is not null || Current?.Complexity is not null)
        {
            string oldComplexity = Previous?.Complexity?.ToString() ?? "absent";
            string newComplexity = Current?.Complexity?.ToString() ?? "absent";
            string delta = ComplexityDelta is int value ? $" ({value:+0;-0;0})" : "";
            yield return $"  Method complexity proxy: {oldComplexity} -> {newComplexity}{delta}";
        }
    }
}

internal sealed record Correlation(Evidence Removed, Evidence Added)
{
    internal string Summary
    {
        get
        {
            string result = $"{Removed.Name} -> {Added.Name} [{Removed.OldPath}:{Removed.Previous!.Line} -> {Added.NewPath}:{Added.Current!.Line}]";
            if (Removed.Previous.Complexity is int oldValue && Added.Current.Complexity is int newValue && oldValue != newValue)
                result += $"; complexity proxy {oldValue} -> {newValue} ({newValue - oldValue:+0;-0;0})";
            return result;
        }
    }
}

internal sealed class FileReview(Change change, bool csharp, Area area)
{
    internal Change Change { get; } = change;
    internal bool Csharp { get; } = csharp;
    internal List<Evidence> Evidence { get; } = [];
    internal List<Correlation> Correlations { get; } = [];
    internal List<string> Warnings { get; } = [];
    internal string Path => Change.OldPath == Change.NewPath ? Change.NewPath : $"{Change.OldPath} -> {Change.NewPath}";
    internal Area Area { get; } = area;

    internal static Area Classify(string path, IReadOnlyList<string> projects)
    {
        string[] segments = path.Split('/');
        bool Has(string value) => segments.Any(s => s.Equals(value, StringComparison.OrdinalIgnoreCase));
        static bool TestName(string name) =>
            name.Equals("test", StringComparison.OrdinalIgnoreCase) || name.Equals("tests", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".Test", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase);
        if (segments.Any(TestName) || segments[^1].EndsWith("Tests.cs", StringComparison.OrdinalIgnoreCase))
            return Area.Test;

        // A committed project below the repository root is evidence for a likely project area.
        // Do not assume its compile items, and use only the nearest containing project directory.
        var candidates = projects.Select(p => (Path: p, Directory: p[..(p.LastIndexOf('/') + 1)]))
            .Where(p => path.StartsWith(p.Directory, StringComparison.Ordinal))
            .OrderByDescending(p => p.Directory.Length).ToList();
        if (candidates.Count != 0)
        {
            var nearest = candidates.Where(p => p.Directory == candidates[0].Directory)
                .Select(p => TestName(System.IO.Path.GetFileNameWithoutExtension(p.Path)) ? Area.Test : Area.Production)
                .Distinct().ToList();
            return nearest.Count == 1 ? nearest[0] : Area.Unknown;
        }

        return Has("src") || Has("source") ? Area.Production : Area.Unknown;
    }

    internal IEnumerable<string> Details()
    {
        if (!Csharp)
        {
            yield return $"Other (not analysed): {Change.Status} {Path}";
            yield break;
        }
        yield return $"{Change.Status} {Path} ({ReviewReport.AreaLabel(Area)})";
        foreach (var warning in Warnings) yield return $"  INCOMPLETE: {warning}";
        foreach (var item in Evidence)
            foreach (var line in item.Detail()) yield return $"  {line}";
        foreach (var correlation in Correlations)
            yield return $"  Possible signature change (inference; verify): {correlation.Summary}";
        if (Evidence.Count == 0) yield return "  No tracked declaration token changes; other source differences may still matter.";
    }
}

internal sealed class ReviewReport(string head, string baseline, string reference, string target, bool dirty)
{
    internal List<FileReview> Files { get; } = [];
    internal SemanticReview Semantics { get; set; } = new();
    internal int Incomplete => Files.Count(f => f.Warnings.Count != 0);

    internal static string AreaLabel(Area area) => area switch
    {
        Area.Production => "Likely production",
        Area.Test => "Likely test",
        _ => "Unclassified"
    };

    internal IEnumerable<string> Header()
    {
        yield return $"Comparison: committed HEAD {head} against merge base {baseline} (ref {reference} at {target}).";
        yield return "Scope: C# syntax and bounded Roslyn source binding; no project build or behavioural proof. Local edits excluded.";
        if (dirty) yield return "Warning: local changes exist and are NOT included.";
        yield return "Area classification uses paths and committed project locations; not compile-item or test discovery.";
    }

    internal string Counts() =>
        $"{Files.Count(f => f.Csharp)} C# changes inspected, {Incomplete} incomplete; {Files.Count(f => !f.Csharp)} other changes excluded.";

    internal IEnumerable<string> Areas()
    {
        foreach (var area in Enum.GetValues<Area>())
        {
            var files = Files.Where(f => f.Csharp && f.Area == area).ToList();
            var all = files.SelectMany(f => f.Evidence).ToList();
            string line = $"{AreaLabel(area)}: {files.Count} {(files.Count == 1 ? "file" : "files")}; {all.Count} tracked changes ({all.Count(e => e.Action == "Added")} added, {all.Count(e => e.Action == "Changed")} changed, {all.Count(e => e.Action == "Removed")} removed)";
            line += area == Area.Test ? "; excluded from production API totals" :
                $"; effective public surface: {all.Count(e => e.SurfaceChange == "added")} added, {all.Count(e => e.SurfaceChange == "changed")} changed, {all.Count(e => e.SurfaceChange == "removed")} removed";
            yield return line;
        }
    }

    internal IEnumerable<string> Priorities()
    {
        var relevant = Files.Where(f => f.Csharp && f.Area != Area.Test).ToList();
        var candidates = relevant.SelectMany(f => f.Evidence.Select(e => (File: f, Item: e)))
            .Where(x => x.Item.SurfaceChange is not null || x.Item.ComplexityDelta > 0)
            .OrderBy(x => x.File.Area == Area.Production ? 0 : 1)
            .ThenBy(x => x.Item.SurfaceChange == "removed" || x.Item.SurfaceChange == "changed" ? 0 : x.Item.SurfaceChange == "added" ? 1 : 2)
            .ThenByDescending(x => x.Item.ComplexityDelta ?? 0)
            .ToList();
        foreach (var x in candidates.Take(5))
        {
            var e = x.Item;
            var signals = new List<string>();
            if (e.SurfaceChange is not null) signals.Add($"public surface {e.SurfaceChange}");
            if (e.ComplexityDelta > 0) signals.Add($"complexity +{e.ComplexityDelta}");
            yield return $"{AreaLabel(x.File.Area)} — {string.Join("; ", signals)}: {e.Name} [{e.Locations}]";
        }
        if (candidates.Count > 5) yield return $"{candidates.Count - 5} more signals in details.";
        if (candidates.Count == 0) yield return "No prioritized public-surface or complexity-increase signals; inspect other changes as needed.";
    }

    internal IEnumerable<string> Hints()
    {
        var hints = Files.Where(f => f.Csharp && f.Area != Area.Test)
            .SelectMany(f => f.Correlations.Select(c => (f.Area, Correlation: c)))
            .OrderBy(x => x.Area == Area.Production ? 0 : 1)
            .ThenByDescending(x => (x.Correlation.Added.Current?.Complexity ?? 0) - (x.Correlation.Removed.Previous?.Complexity ?? 0))
            .ToList();
        foreach (var hint in hints.Take(5)) yield return $"{AreaLabel(hint.Area)} — {hint.Correlation.Summary}";
        if (hints.Count > 5) yield return $"{hints.Count - 5} more possible correlations in details.";
        if (hints.Count == 0) yield return "None identified by the unique method-family heuristic.";
    }

    internal IEnumerable<string> Limitations()
    {
        if (Incomplete > 0) yield return $"INCOMPLETE: {Incomplete} C# files have warnings; consult detailed evidence before relying on counts.";
        yield return "External accessibility is source-level; unknown accessibility and test-looking files do not count as production API.";
        yield return "Priorities are review hints, not confirmed defects or measures of business impact.";
    }

    internal void WriteTerminal(bool details)
    {
        void Write(IEnumerable<string> lines)
        {
            foreach (var line in lines) Console.WriteLine(Program.Display(line));
        }
        Write(Header());
        Console.WriteLine($"Summary: {Counts()}");
        Write(Areas());
        Console.WriteLine("\nReview priorities (factual signals, ordered by heuristic):");
        Write(Priorities().Select(s => "  " + s));
        Console.WriteLine("\nPossible signature changes (inference, not confirmed; verify):");
        Write(Hints().Select(s => "  " + s));
        Write(Limitations());
        Console.WriteLine(Program.Display(Semantics.Summary));
        if (details)
        {
            Write(Semantics.Details());
            foreach (var file in Files)
            {
                Console.WriteLine();
                Write(file.Details());
            }
        }
        else Console.WriteLine("Use --details for evidence or --html <path> for an expandable local report.");
    }

    internal void WriteHtml(string path)
    {
        static string Escape(string value) => WebUtility.HtmlEncode(Program.Display(value));
        var html = new StringBuilder("""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Clarity review</title>
            <style>
            body{font:16px/1.5 system-ui,sans-serif;color:#233149;background:#f4f6fa;max-width:1100px;margin:2rem auto;padding:0 1rem}
            h1,h2{line-height:1.2;color:#13294b} section,details{background:#fff;border:1px solid #d5dce7;border-radius:8px;padding:1rem;margin:1rem 0}
            li{margin:.45rem 0;overflow-wrap:anywhere} summary{cursor:pointer;font-weight:600;overflow-wrap:anywhere}
            .group{border-left:4px solid #27726b} h3{margin:.65rem 0;color:#13294b} .fact{border-top:1px solid #d5dce7;padding:.45rem 0;overflow-wrap:anywhere} .muted{color:#4b6175;font-size:.9rem}
            pre{font:14px/1.5 ui-monospace,monospace;white-space:pre-wrap;overflow-wrap:anywhere;background:#f4f6fa;padding:.8rem}
            </style></head><body><main><h1>Clarity review</h1>
            """);
        void Section(string title, IEnumerable<string> lines)
        {
            html.Append("<section><h2>").Append(Escape(title)).Append("</h2><ul>");
            foreach (var line in lines) html.Append("<li>").Append(Escape(line)).Append("</li>");
            html.Append("</ul></section>");
        }

        Section("Summary — " + Counts(), Areas());
        Semantics.WriteHtml(html, Escape);
        Section("Comparison", Header());
        Section("Review priorities (factual signals, ordered by heuristic)", Priorities());
        Section("Possible signature changes (inference, not confirmed; verify)", Hints());
        Section("Limitations", Limitations());
        html.Append("<h2>Detailed evidence</h2>");
        foreach (var file in Files.OrderBy(f => f.Csharp ? (int)f.Area : 3))
        {
            html.Append("<details><summary>").Append(Escape($"{file.Change.Status} {file.Path} — {(file.Csharp ? AreaLabel(file.Area) : "Excluded")}; {file.Evidence.Count} changes, {file.Warnings.Count} warnings"))
                .Append("</summary><pre>");
            foreach (var line in file.Details()) html.Append(Escape(line)).Append('\n');
            html.Append("</pre></details>");
        }
        html.Append("</main></body></html>");
        // Explicit output only; never overwrite existing files.
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(html.ToString());
    }
}
