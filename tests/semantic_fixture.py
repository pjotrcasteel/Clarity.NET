"""Negative/positive binding fixture; no real repository data."""
import html
import pathlib
import subprocess
import sys
import tempfile

tool = pathlib.Path(sys.argv[1]).resolve()

with tempfile.TemporaryDirectory() as temp:
    repo = pathlib.Path(temp)
    def call(*args):
        return subprocess.check_output(args, cwd=repo, encoding="utf-8")
    def put(path, text):
        p = repo / path
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, encoding="utf-8")
    call("git", "init", "-b", "main")
    call("git", "config", "user.name", "Fixture")
    call("git", "config", "user.email", "fixture@example.invalid")
    put("Core/Core.csproj", "<Project/>")
    put("Core/Service.cs", "public class Service { public void Run() {} private void Step() {} private void Step(int x) {} }")
    put("Core/Caller.cs", "public class Caller { public void Execute() => new Service().Run(); }")
    call("git", "add", "-A")
    call("git", "commit", "-m", "baseline")
    call("git", "switch", "-c", "change")
    put("Core/Service.cs", 'public class Service { public void Run() { Step(1); Missing("<script>"); } private void Step() {} private void Step(int x) {} }')
    call("git", "add", "-A")
    call("git", "commit", "-m", "change")
    report = repo / "evidence.html"
    call(str(tool), "review", "--against", "main", "--html", str(report))
    raw = report.read_text(encoding="utf-8")
    text = html.unescape(raw)
    assert "Caller.Execute()" in text and "Service.Run()" in text, text
    assert "Service.Step(int)" in text and "unresolved" in text and "Missing" in text, text
    assert "<script>" not in raw and "&lt;script&gt;" in raw, raw
    print("Semantic binding and unresolved-site fixtures passed.")
