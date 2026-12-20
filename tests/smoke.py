"""Integration fixtures against the installed clarity executable (no test framework dependency)."""
import pathlib
import subprocess
import sys
import tempfile

tool = pathlib.Path(sys.argv[1]).resolve()

def call(cwd, args, expected=0):
    p = subprocess.run(args, cwd=cwd, text=True, capture_output=True, encoding="utf-8")
    assert p.returncode == expected, (args, p.returncode, p.stdout, p.stderr)
    return p.stdout + p.stderr

def git(cwd, *args):
    return call(cwd, ["git", *args])

def put(cwd, name, content):
    path = cwd / name
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8")

def commit(cwd, message):
    git(cwd, "add", "-A")
    git(cwd, "commit", "-m", message)

def review(cwd, expected=0):
    return call(cwd, [str(tool), "review", "--against", "main", "--details"], expected)

with tempfile.TemporaryDirectory() as tmp:
    repo = pathlib.Path(tmp)
    git(repo, "init", "-b", "main")
    git(repo, "config", "user.name", "Fixture")
    git(repo, "config", "user.email", "fixture@example.invalid")
    git(repo, "config", "core.autocrlf", "false")
    put(repo, "Engine.cs", "namespace Demo;\npublic class Engine {\n public int Calculate(int x) { return x; }\n public int Stable(string x) => x.Length;\n public int Count { get; set; }\n}\n")
    put(repo, "Deleted.cs", "public class RemovedType { public void Gone() {} }\n")
    put(repo, "Old name.cs", "namespace Demo;\npublic class Renamed { public void Keep() {} }\n")
    put(repo, "Signals.cs", "public class Signals { public System.Action ToEvent; public event System.Action ToField; }")
    put(repo, "Interface.cs", "public interface IExample { internal int Hidden(); int Visible(); } public interface ISecond { static ISecond() { } }")
    commit(repo, "Baseline")
    assert "0 C# changes" in review(repo)
    # A later baseline commit should not appear as a feature-side deletion.
    git(repo, "branch", "feature")
    put(repo, "MainOnly.cs", "public class MainOnly {}")
    commit(repo, "Main advances")
    git(repo, "switch", "feature")
    assert "0 C# changes" in review(repo) and "MainOnly" not in review(repo)
    put(repo, "Engine.cs", "namespace Demo;\npublic class Engine {\n public long Calculate(int x) { if (x > 0 && x < 10) return x; return 0; }\n public int Stable(string x) => x.Length;\n public int Count { get; }\n}\n")
    (repo / "Deleted.cs").unlink()
    git(repo, "mv", "Old name.cs", "New name.cs")

    put(repo, "Added.cs", "public class NewType { public void AddedMethod() {} }\n")
    put(repo, "Signals.cs", "public class Signals { public event System.Action ToEvent; public System.Action ToField; }")
    put(repo, "Interface.cs", "public interface IExample { internal long Hidden(); long Visible(); static IExample() { } } public interface ISecond { }")
    put(repo, "notes.md", "Not analysed")
    commit(repo, "Feature")
    out = review(repo)
    assert "Changed: Demo.Engine.Calculate(int)" in out and "Engine.cs:3" in out, out
    assert "Method complexity proxy: 1 -> 3 (+2)" in out, out
    assert "Effective public surface changed" in out and "public long Calculate" in out, out
    assert "Changed: Demo.Engine.Count" in out and "Removed: RemovedType.Gone()" in out, out
    assert "Added: NewType.AddedMethod()" in out and "Old name.cs -> New name.cs" in out, out
    assert "Other (not analysed): A notes.md" in out and "Stable" not in out, out
    # Field-like events are distinct contract declarations in both directions.
    assert "Changed: Signals.ToEvent" in out and "Changed: Signals.ToField" in out, out
    assert "- public System . Action ToEvent" in out and "+ public event System . Action ToEvent" in out, out
    assert "- public event System . Action ToField" in out and "+ public System . Action ToField" in out, out
    # Explicitly internal interface members are not implicit public members.
    assert "Changed: IExample.Hidden()" in out and "Changed: IExample.Visible()" in out, out
    hidden = out.split("Changed: IExample.Hidden()", 1)[1].split("Changed: IExample.Visible()", 1)[0]
    assert "Effective public surface" not in hidden and "internal long Hidden" in hidden, out
    assert "- int Visible" in out and "+ long Visible" in out, out
    # Static interface constructors are implementation details, not implicit public members.
    constructor = out.split("Added: IExample.static IExample()", 1)[1]
    constructor = constructor.split("\n\n", 1)[0]
    assert "Public visibility: absent -> Hidden" in constructor, out
    constructor = out.split("Removed: ISecond.static ISecond()", 1)[1]
    constructor = constructor.split("\n\n", 1)[0]
    assert "Public visibility: Hidden -> absent" in constructor, out
    put(repo, "untracked.cs", "INVALID!!!")
    put(repo, "Engine.cs", "INVALID!!!")
    git(repo, "add", "Engine.cs")
    dirty = review(repo)
    assert "local changes exist and are NOT included" in dirty and "Demo.Engine.Calculate(int)" in dirty, dirty
    git(repo, "reset", "--hard", "HEAD")
    (repo / "untracked.cs").unlink()

    # Effective visibility across containing types; unchanged members can become public.
    put(repo, "src/Visibility.cs", "internal class Outer { public class Nested { public int Get() => 1; } }")
    commit(repo, "Hidden type")
    visibility = review(repo)
    section = visibility.split("A src/Visibility.cs", 1)[1]
    assert "Outer.Nested.Get()" in section and "Effective public surface" not in section, visibility
    # Compare against a baseline with the hidden declarations to prove an accessibility-only change.
    git(repo, "branch", "hidden-base")
    put(repo, "src/Visibility.cs", "public class Outer { public class Nested { public int Get() => 1; } }")
    put(repo, "src/Unsafe&.cs", 'public class Dangerous { public const string Script = "<script>alert(1)</script>"; }')
    commit(repo, "Expose declarations")
    visible = call(repo, [str(tool), "review", "--against", "hidden-base", "--details"])
    assert "Changed: Outer.Nested.Get()" in visible and "Effective public surface added" in visible, visible
    html = repo / "safe-report.html"
    call(repo, [str(tool), "review", "--against", "hidden-base", "--html", str(html)])
    text = html.read_text(encoding="utf-8")
    assert "<details>" in text and "Outer.Nested.Get()" in text and "Unsafe&amp;.cs" in text
    assert "<script>" not in text and "&lt;script&gt;" in text and "&lt;/script&gt;" in text
    assert "Error:" in call(repo, [str(tool), "review", "--against", "hidden-base", "--html", str(html)], 1)
    assert html.read_text(encoding="utf-8") == text
    assert "Usage:" in call(repo, [str(tool), "review", "--against", "main", "--html"], 1)
    html.unlink()

    # Committed project locations supplement path inference; dotted names alone are not evidence.
    git(repo, "branch", "area-base")
    put(repo, "Example.Runtime/Example.Runtime.csproj", "<Project/>")
    put(repo, "Example.Runtime/Application/Handler.cs", "public class Handler {}")
    put(repo, "Example.Runtime/Checks/Checks.Tests.csproj", "<Project/>")
    put(repo, "Example.Runtime/Checks/Fixture.cs", "public class Fixture {}")
    put(repo, "Other.Dotted/WithoutProject.cs", "public class WithoutProject {}")
    put(repo, "Mixed/Runtime.csproj", "<Project/>")
    put(repo, "Mixed/Runtime.Tests.csproj", "<Project/>")
    put(repo, "Mixed/Unknown.cs", "public class Unknown {}")
    commit(repo, "Project layout")
    areas = call(repo, [str(tool), "review", "--against", "area-base", "--details"])
    assert "A Example.Runtime/Application/Handler.cs (Likely production)" in areas, areas
    assert "A Example.Runtime/Checks/Fixture.cs (Likely test)" in areas, areas
    assert "A Other.Dotted/WithoutProject.cs (Unclassified)" in areas, areas
    assert "A Mixed/Unknown.cs (Unclassified)" in areas, areas
    from_subdirectory = call(repo / "Example.Runtime", [str(tool), "review", "--against", "area-base", "--details"])
    assert "A Example.Runtime/Application/Handler.cs (Likely production)" in from_subdirectory, from_subdirectory
    git(repo, "branch", "layout-base")
    git(repo, "mv", "Example.Runtime/Application/Handler.cs", "Other.Dotted/Handler.cs")
    commit(repo, "Cross area rename")
    renamed = call(repo, [str(tool), "review", "--against", "layout-base", "--details"])
    assert "Example.Runtime/Application/Handler.cs -> Other.Dotted/Handler.cs (Unclassified)" in renamed, renamed

    # malformed syntax, conditional code, ambiguity and binary input cannot pass as complete
    put(repo, "Malformed.cs", "class {")
    put(repo, "Conditional.cs", "#if FEATURE\npublic class Hidden {}\n#endif\n")
    put(repo, "src/Uncertain.cs", "partial class Partial { public int Value() => 1; } public class Derived { protected int Method() => 0; }")
    put(repo, "Ambiguous.cs", "class A { void M() {} void M() {} }")
    (repo / "Binary.cs").write_bytes(b"\x00\x01")
    commit(repo, "Unsupported input")
    bad = review(repo, 2)
    assert "INCOMPLETE: Malformed.cs:" in bad and "Directives in Conditional.cs" in bad, bad
    assert "Ambiguous declaration identity" in bad and "Binary or unsupported source encoding" in bad, bad
    assert "External accessibility uncertain: Partial.Value()" in bad and "External accessibility uncertain: Derived.Method()" in bad, bad

    # Ref names are data, not options, and nonexistent baselines fail.
    assert "Error:" in call(repo, [str(tool), "review", "--against", "--help"], 1)
    assert "Usage:" in call(repo, [str(tool), "review"], 1)
    print("All CLI integration fixtures passed.")
