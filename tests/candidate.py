"""Pack candidate from this checkout, install in isolation and execute integration fixtures."""
import hashlib
import pathlib
import subprocess
import sys
import tempfile

root = pathlib.Path(__file__).resolve().parents[1]
revision = sys.argv[1]
def git(*args):
    return subprocess.check_output(["git", *args], cwd=root, text=True).strip()
if git("rev-parse", "HEAD") != revision or git("status", "--porcelain"):
    raise SystemExit("Candidate requires a clean checkout at the supplied exact commit.")
packages = root / "artifacts" / "packages"
packages.mkdir(parents=True, exist_ok=True)
def run(*args):
    subprocess.run(args, cwd=root, check=True)

run("dotnet", "pack", "src/Clarity.Cli", "-c", "Release", "-o", str(packages),
    "-p:RepositoryCommit=" + revision, "-p:SourceRevisionId=" + revision)
package = packages / "Clarity.Cli.0.1.0-alpha.3.nupkg"
digest = hashlib.sha256(package.read_bytes()).hexdigest()
(packages / "SHA256SUMS.txt").write_text(f"{digest}  {package.name}\n", encoding="utf-8")
(packages / "REVISION.txt").write_text(revision + "\n", encoding="utf-8")
with tempfile.TemporaryDirectory() as tmp:
    location = pathlib.Path(tmp)
    config = location / "NuGet.Config"
    config.write_text("<configuration><packageSources><clear/></packageSources></configuration>", encoding="utf-8")
    run("dotnet", "tool", "install", "Clarity.Cli", "--version", "0.1.0-alpha.3", "--tool-path", str(location),
        "--configfile", str(config), "--add-source", str(packages))
    tool = location / ("clarity.exe" if sys.platform == "win32" else "clarity")
    run(sys.executable, str(root / "tests" / "smoke.py"), str(tool))
    run(sys.executable, str(root / "tests" / "semantic_fixture.py"), str(tool))
    run(sys.executable, str(root / "tests" / "transaction_fixture.py"), str(tool), str(packages / "preview"))
    run("dotnet", "tool", "uninstall", "Clarity.Cli", "--tool-path", str(location))
print(f"Candidate revision: {revision}\nSHA-256: {digest}")
