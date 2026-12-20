"""Synthetic owner workflow: no real product, employer or repository data."""
import pathlib
import html as html_parser
import subprocess
import sys
import tempfile

tool = pathlib.Path(sys.argv[1]).resolve()

def call(repo, *args):
    return subprocess.check_output(args, cwd=repo, text=True, encoding="utf-8")

def put(repo, path, source):
    file = repo / path
    file.parent.mkdir(parents=True, exist_ok=True)
    file.write_text(source, encoding="utf-8")

def commit(repo, message):
    call(repo, "git", "add", "-A")
    call(repo, "git", "commit", "-m", message)

with tempfile.TemporaryDirectory() as temp:
    repo = pathlib.Path(temp)
    call(repo, "git", "init", "-b", "main")
    call(repo, "git", "config", "user.name", "Synthetic Fixture")
    call(repo, "git", "config", "user.email", "fixture@example.invalid")
    call(repo, "git", "config", "core.autocrlf", "false")
    put(repo, "Acme.Runtime/Application/Session.cs", "public class Session { private Coordinator coordinator = new Coordinator(1); public void Start() => coordinator.Begin(true, false, false); }")
    put(repo, "Acme.Runtime/Transactions/Transaction.cs", "public class Transaction { private Coordinator coordinator = new Coordinator(1); public void Release() => coordinator.Commit(true, false); }")
    put(repo, "Acme.Runtime/Transactions/Coordinator.cs", """internal class Coordinator {
    public Coordinator(int id) {}
    public void Begin(bool x, bool y, bool z) { if (x) {}; if (y) {}; if (z) {}; }
    public void Commit(bool x, bool y) { if (x) {}; if (y) {}; }
    public void Overload(int x) {}
    public void Overload(string x) {}
}""")
    put(repo, "Acme.Runtime.Tests/TransactionTests.cs", "public class TransactionTests { public void Helper() { new Session().Start(); } public void Fake() { new Transaction().Release(); } public void Existing() { new Transaction().Release(); } }")
    put(repo, "Acme.Runtime/Acme.Runtime.csproj", "<Project/>")
    put(repo, "Acme.Runtime.Tests/Acme.Runtime.Tests.csproj", '<Project><ItemGroup><ProjectReference Include="../Acme.Runtime/Acme.Runtime.csproj" /></ItemGroup></Project>')
    commit(repo, "Baseline")
    call(repo, "git", "switch", "-c", "experiment")
    put(repo, "Acme.Runtime/Application/Session.cs", "public class Session { private Coordinator coordinator = new Coordinator(1, true); public void Start() => coordinator.Begin(true, false, false, false); public void BeginRoot() => coordinator.Begin(true, false, false, true); }")
    put(repo, "Acme.Runtime/Transactions/Transaction.cs", "public class Transaction { private Coordinator coordinator = new Coordinator(1, true); public void Release() { coordinator.Commit(true, false); } public object GetHandle() => new object(); }")
    put(repo, "Acme.Runtime/Transactions/Coordinator.cs", """internal class Coordinator {
    private bool rollbackOnly;
    private bool confirmation;
    public Coordinator(int id, bool independent) {}
    public void Begin(bool x, bool y, bool z, bool independent) { if (x && y) {}; if (y || z) {}; if (z && independent) {}; }
    public void Commit(bool x, bool y) { if (x && y) { rollbackOnly = true; }; if (y || x) { DisposeResource(); confirmation = true; }; }
    private void DisposeResource() {}
    public void Overload(long x) {}
    public void Overload(string x) {}
}""")
    put(repo, "Acme.Runtime.Tests/TransactionTests.cs", "public class TransactionTests { public void Helper() { new Session().BeginRoot(); } public void Fake() { new Transaction().GetHandle(); } public void Existing() { new Transaction().Release(); } " +
        " ".join(f"public void Scenario{i}() {{ new Session().BeginRoot(); new Transaction().Release(); }}" for i in range(1, 8)) + " }")
    put(repo, "Acme.Runtime/Acme.Runtime.csproj", "<Project><PropertyGroup/></Project>")
    put(repo, "README.md", "Example change")
    commit(repo, "Transaction-shaped change")

    output = pathlib.Path(sys.argv[2]).resolve() if len(sys.argv) > 2 else repo / "preview"
    output.mkdir(parents=True, exist_ok=True)
    html = output / "clarity-review.html"
    summary = call(repo, str(tool), "review", "--against", "main", "--html", str(html))
    (output / "clarity-summary.txt").write_text(summary, encoding="utf-8")
    assert len(summary.splitlines()) <= 24, summary
    assert "Likely production: 3 files;" in summary and "effective public surface: 2 added, 0 changed, 0 removed" in summary, summary
    assert "Likely test: 1 file; 9 tracked changes (7 added, 2 changed, 0 removed); excluded from production API totals" in summary, summary
    assert "Session.BeginRoot()" in summary and "Transaction.GetHandle()" in summary, summary
    assert "complexity +2: Coordinator.Commit" in summary, summary
    assert "Possible signature changes (inference" in summary and "complexity proxy 4 -> 7 (+3)" in summary, summary
    assert "Coordinator.Overload" not in summary and "Scenario" not in summary and "0 -> 1" not in summary, summary
    report = html.read_text(encoding="utf-8")
    assert "Scenario7" in report and "Coordinator.Overload" in report and "Method complexity proxy: 1 -&gt; 1 (0)" in report
    decoded = html_parser.unescape(report)
    assert "Implementation groups" in decoded and "After call: BeginRoot → Begin" in decoded, report
    assert "Condition syntax in Commit" in report and "DisposeResource" in report, report
    assert "Associated likely test callers (reference, not execution)" in report and "Scenario1" in report and "Existing" in report, report
    assert "Expand source evidence" in report and "Semantic context and unresolved coverage" in report, report
    assert "Coordinator.Coordinator(int)" in report and "Coordinator.Coordinator(int, bool)" in report
    print(f"Transaction fixture passed; summary has {len(summary.splitlines())} lines; HTML has {len(report)} characters.")
    if len(sys.argv) > 3:
        previous = call(repo, str(pathlib.Path(sys.argv[3]).resolve()), "review", "--against", "main")
        (output / "alpha1-summary.txt").write_text(previous, encoding="utf-8")
        print(f"Alpha.1 on identical committed fixture: {len(previous.splitlines())} lines.")
