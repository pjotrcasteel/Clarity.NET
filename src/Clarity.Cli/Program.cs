using System.Diagnostics;
using System.Text;

namespace Clarity;

internal static class Program
{
    internal static readonly UTF8Encoding Utf8 = new(false, true);

    static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine("clarity review --against <git-ref>\nCompare committed HEAD with the merge base of the specified ref. Local edits are excluded.");
            return 0;
        }

        if (args is not ["review", "--against", var reference] || string.IsNullOrWhiteSpace(reference))
        {
            Console.Error.WriteLine("Usage: clarity review --against <git-ref>");
            return 1;
        }

        try
        {
            string head = Git.Text("rev-parse", "--verify", "HEAD").Trim();
            string target = Git.Text("rev-parse", "--verify", "--end-of-options", reference + "^{commit}").Trim();
            string[] bases = Git.Text("merge-base", "--all", target, head).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (bases.Length != 1)
                throw new InvalidOperationException("No unique merge base. Choose a baseline with a single common ancestor.");

            Console.WriteLine($"Comparison: committed HEAD {head} against merge base {bases[0]} (ref {Display(reference)} at {target}).");
            Console.WriteLine("Scope: C# source declarations and method decision counts; no compilation or behavioural proof.");
            Console.WriteLine("Working tree, staging area and untracked files are excluded.");
            if (Git.Bytes("status", "--porcelain=v1", "--untracked-files=normal").Length != 0)
                Console.WriteLine("Warning: local changes exist and are NOT included.");

            var changes = Git.Changes(bases[0], head);
            int inspected = 0, incomplete = 0, other = 0;
            foreach (var change in changes)
            {
                bool oldCsharp = change.OldMode != "000000" && IsCsharp(change.OldPath);
                bool newCsharp = change.NewMode != "000000" && IsCsharp(change.NewPath);
                string path = Display(change.OldPath == change.NewPath ? change.NewPath : $"{change.OldPath} -> {change.NewPath}");
                if (!oldCsharp && !newCsharp)
                {
                    other++;
                    Console.WriteLine($"Other (not analysed): {change.Status} {path}");
                    continue;
                }

                inspected++;
                Console.WriteLine($"\n{change.Status} {path}");
                try
                {
                    string? before = oldCsharp ? Git.Source(change.OldMode, change.OldBlob) : null;
                    string? after = newCsharp ? Git.Source(change.NewMode, change.NewBlob) : null;
                    if (!SourceReview.Report(before, after, change.OldPath, change.NewPath))
                        incomplete++;
                }
                catch (Exception ex) when (ex is InvalidOperationException or DecoderFallbackException)
                {
                    Console.WriteLine($"  INCOMPLETE: {Display(ex.Message)}");
                    incomplete++;
                }
            }

            Console.WriteLine($"\nSummary: {inspected} C# changes inspected, {incomplete} incomplete; {other} other changes excluded.");
            if (incomplete > 0) Console.WriteLine("Analysis incomplete; consult the Git diff for omitted details.");
            return incomplete > 0 ? 2 : 0;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or DecoderFallbackException or IOException)
        {
            Console.Error.WriteLine($"Error: {Display(ex.Message)}");
            return 1;
        }
    }

    static bool IsCsharp(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
    internal static string Display(string text) => string.Concat(text.Select(c => char.IsControl(c) ? $"\\u{(int)c:x4}" : c.ToString()));
}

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
