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
    return call(cwd, [str(tool), "review", "--against", "main"], expected)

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
    put(repo, "Interface.cs", "public interface IExample { internal int Hidden(); int Visible(); }")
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
    put(repo, "Interface.cs", "public interface IExample { internal long Hidden(); long Visible(); }")
    put(repo, "notes.md", "Not analysed")
    commit(repo, "Feature")
    out = review(repo)
    assert "Changed: Demo.Engine.Calculate(int)" in out and "Engine.cs:3" in out, out
    assert "Method complexity proxy: 1 -> 3 (+2)" in out, out
    assert "Declared public/protected surface changed" in out and "public long Calculate" in out, out
    assert "Changed: Demo.Engine.Count" in out and "Removed: RemovedType.Gone()" in out, out
    assert "Added: NewType.AddedMethod()" in out and "Old name.cs -> New name.cs" in out, out
    assert "Other (not analysed): A notes.md" in out and "Stable" not in out, out
    # Field-like events are distinct contract declarations in both directions.
    assert "Changed: Signals.ToEvent" in out and "Changed: Signals.ToField" in out, out
    assert "- public System . Action ToEvent" in out and "+ public event System . Action ToEvent" in out, out
    assert "- public event System . Action ToField" in out and "+ public System . Action ToField" in out, out
    # Explicitly internal interface members are not implicit public members.
    assert "Changed: IExample.Hidden()" in out and "Changed: IExample.Visible()" in out, out
    assert "internal int Hidden" not in out and "internal long Hidden" not in out, out
    assert "- int Visible" in out and "+ long Visible" in out, out
    put(repo, "untracked.cs", "INVALID!!!")
    put(repo, "Engine.cs", "INVALID!!!")
    git(repo, "add", "Engine.cs")
    dirty = review(repo)
    assert "local changes exist and are NOT included" in dirty and "Demo.Engine.Calculate(int)" in dirty, dirty
    git(repo, "reset", "--hard", "HEAD")
    (repo / "untracked.cs").unlink()

    # malformed syntax, conditional code, ambiguity and binary input cannot pass as complete
    put(repo, "Malformed.cs", "class {")
    put(repo, "Conditional.cs", "#if FEATURE\npublic class Hidden {}\n#endif\n")
    put(repo, "Ambiguous.cs", "class A { void M() {} void M() {} }")
    (repo / "Binary.cs").write_bytes(b"\x00\x01")
    commit(repo, "Unsupported input")
    bad = review(repo, 2)
    assert "INCOMPLETE: Malformed.cs:" in bad and "directives in Conditional.cs" in bad, bad
    assert "ambiguous declaration identity" in bad and "Binary or unsupported source encoding" in bad, bad

    # Ref names are data, not options, and nonexistent baselines fail.
    assert "Error:" in call(repo, [str(tool), "review", "--against", "--help"], 1)
    assert "Usage:" in call(repo, [str(tool), "review"], 1)
    print("All CLI integration fixtures passed.")
