using System.Diagnostics;
using System.Text;

namespace Clarity;

internal static class Program
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        const string usage = "Usage: clarity review --against <git-ref> [--details] [--html <new-path>]";
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(usage + "\nCompare committed HEAD with the merge base of the specified ref. Local edits are excluded.");
            return 0;
        }

        if (args.Length < 3 || args[0] != "review" || args[1] != "--against" || string.IsNullOrWhiteSpace(args[2]))
        {
            Console.Error.WriteLine(usage);
            return 1;
        }
        string reference = args[2];
        bool details = false;
        string? htmlPath = null;
        for (int i = 3; i < args.Length; i++)
        {
            if (args[i] == "--details" && !details) details = true;
            else if (args[i] == "--html" && htmlPath is null && i + 1 < args.Length &&
                !string.IsNullOrWhiteSpace(args[i + 1]) && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                htmlPath = args[++i];
            else
            {
                Console.Error.WriteLine(usage);
                return 1;
            }
        }

        try
        {
            string head = Git.Text("rev-parse", "--verify", "HEAD").Trim();
            string target = Git.Text("rev-parse", "--verify", "--end-of-options", reference + "^{commit}").Trim();
            string[] bases = Git.Text("merge-base", "--all", target, head).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (bases.Length != 1)
                throw new InvalidOperationException("No unique merge base. Choose a baseline with a single common ancestor.");

            bool dirty = Git.Bytes("status", "--porcelain=v1", "--untracked-files=normal").Length != 0;
            var report = new ReviewReport(head, bases[0], reference, target, dirty);
            var oldProjects = Git.ProjectFiles(bases[0]);
            var newProjects = Git.ProjectFiles(head);
            foreach (var change in Git.Changes(bases[0], head))
            {
                bool oldCsharp = change.OldMode != "000000" && IsCsharp(change.OldPath);
                bool newCsharp = change.NewMode != "000000" && IsCsharp(change.NewPath);
                Area? oldArea = oldCsharp ? FileReview.Classify(change.OldPath, oldProjects) : null;
                Area? newArea = newCsharp ? FileReview.Classify(change.NewPath, newProjects) : null;
                var area = oldArea.HasValue && newArea.HasValue && oldArea != newArea
                    ? Area.Unknown : newArea ?? oldArea ?? Area.Unknown;
                var file = new FileReview(change, oldCsharp || newCsharp, area);
                report.Files.Add(file);
                if (!file.Csharp) continue;

                try
                {
                    string? before = oldCsharp ? Git.Source(change.OldMode, change.OldBlob) : null;
                    string? after = newCsharp ? Git.Source(change.NewMode, change.NewBlob) : null;
                    SourceReview.Analyze(before, after, file);
                }
                catch (Exception ex) when (ex is InvalidOperationException or DecoderFallbackException)
                {
                    file.Warnings.Add(ex.Message);
                }
            }

            report.Semantics = SemanticReview.Analyze(report.Files, bases[0], head);
            report.WriteTerminal(details);
            if (htmlPath is not null)
            {
                report.WriteHtml(htmlPath);
                Console.WriteLine($"HTML report: {Display(Path.GetFullPath(htmlPath))}");
            }
            return report.Incomplete > 0 ? 2 : 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or DecoderFallbackException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"Error: {Display(ex.Message)}");
            return 1;
        }
    }

    static bool IsCsharp(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
    internal static string Display(string text) => string.Concat(text.Select(c => char.IsControl(c) ? $"\\u{(int)c:x4}" : c.ToString()));
}

internal sealed record TreeFile(string Path, string Mode, string Blob);

internal sealed record Change(string Status, string OldMode, string NewMode, string OldBlob, string NewBlob, string OldPath, string NewPath);

internal static class Git
{
    internal static string Text(params string[] args) => Program.Utf8.GetString(Bytes(args));

    internal static byte[] Bytes(params string[] args)
    {
        var info = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Cannot start Git.");
        using var output = new MemoryStream();
        var copy = process.StandardOutput.BaseStream.CopyToAsync(output);
        var error = process.StandardError.ReadToEndAsync();
        Task.WhenAll(copy, error).GetAwaiter().GetResult();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {args[0]} failed: {error.Result.Trim()}");
        return output.ToArray();
    }

    internal static List<TreeFile> Tree(string revision)
    {
        var result = new List<TreeFile>();
        foreach (var record in Text("ls-tree", "-r", "--full-tree", "-z", revision, "--").Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int tab = record.IndexOf('\t');
            if (tab < 0) throw new InvalidOperationException("Unexpected Git tree record.");
            string[] fields = record[..tab].Split(' ');
            if (fields.Length != 3) throw new InvalidOperationException("Unexpected Git tree metadata.");
            if (fields[1] == "blob") result.Add(new(record[(tab + 1)..], fields[0], fields[2]));
        }
        return result;
    }

    internal static string[] ProjectFiles(string revision) =>
        Text("ls-tree", "-r", "--full-tree", "--name-only", "-z", revision, "--").Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.Contains('/') && p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).ToArray();

    internal static List<Change> Changes(string baseline, string head)
    {
        string[] fields = Text("diff", "--raw", "--no-abbrev", "-z", "--no-ext-diff", "--no-textconv", "--find-renames", baseline, head, "--").Split('\0');
        var result = new List<Change>();
        for (int i = 0; i < fields.Length - 1;)
        {
            var header = fields[i++].Split(' ');
            if (header.Length != 5 || !header[0].StartsWith(':') || i >= fields.Length - 1)
                throw new InvalidOperationException("Unexpected Git diff record.");
            string oldPath = fields[i++], newPath = oldPath;
            if (header[4].StartsWith('R') || header[4].StartsWith('C'))
            {
                if (i >= fields.Length - 1) throw new InvalidOperationException("Truncated rename record.");
                newPath = fields[i++];
            }
            result.Add(new(header[4], header[0][1..], header[1], header[2], header[3], oldPath, newPath));
        }
        return result;
    }

    internal static string Source(string mode, string blob)
    {
        if (mode is not ("100644" or "100755"))
            throw new InvalidOperationException("Unsupported Git file mode (not a regular file).");
        byte[] bytes = Bytes("cat-file", "blob", blob);
        if (bytes.Contains((byte)0))
            throw new InvalidOperationException("Binary or unsupported source encoding; only UTF-8 is supported.");
        return Program.Utf8.GetString(bytes).TrimStart('\uFEFF');
    }
}
