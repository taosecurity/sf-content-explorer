"""Builds the packages in dist/:
  - SFContentExplorer-<version>-win-x64.zip: sf-content-explorer.exe, sf-content-explorer.com (the terminal
    helper) and the documents, at the top of the zip (no folder inside)
  - SFContentExplorer-<version>-linux-x64.tar.gz: sf-content-explorer, install.sh, its menu entry, its icons and
    the documents, in a folder named like the archive
  - SFContentExplorer-<version>-SHA256SUMS: the SHA-256 of both, in the sha256sum format

Run on Windows, from anywhere:  python -I tools\\make_beta_zip.py
The version and the product name come from Directory.Build.props. Each program is published self-contained (no .NET
needed to run it) as one file, and nothing is trimmed, because Mutagen uses reflection. The restore is locked, so a
publish can't change a lock file.
The terminal helper is built with Native AOT, which needs Visual Studio 2022 Build Tools with "Desktop development
with C++". Before zipping, the script checks that the helper starts the program and passes its exit code back.
Add --no-build to package what is already in dist/publish-*.

README.html, the page that Help, Read Me opens, is made from README.md by readme_html.py and goes into both packages.

Both packages are then searched for the name of one other plugin editor, which nothing we ship may hold. The search
unpacks the files inside each program, because they are compressed there. `--check <file>...` searches other archives,
such as the source zip.
Adapted from BejView's tools/make_beta_zip.py.
"""
import hashlib
import io
import os
import re
import shutil
import subprocess
import sys
import tarfile
import time
import zipfile
import zlib
from pathlib import Path

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import readme_html  # noqa: E402

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
COMMAND = "sf-content-explorer"
REPO = "https://github.com/taosecurity/sf-content-explorer"
# The documents in every package. README.md links to them, and NOTICE points to the copy of sf-mod-check's NOTICE.
DOCS = ("README.md", "AGENTS.md", "CHANGELOG.md", "DEVELOPMENT.md", "PRIVACY.md", "SECURITY.md", "LICENSE", "NOTICE",
        "docs/window.png", "docs/compare.png",  # the pictures in README.md
        "vendor/sf-mod-check/NOTICE",
        # The license texts that NOTICE names, for the libraries in the programs.
        "licenses/ANGLE-LICENSE.txt", "licenses/MIT.txt", "licenses/SkiaSharp-HarfBuzzSharp-LICENSE.txt",
        "licenses/SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt", "licenses/dotnet-LICENSE.txt",
        "licenses/dotnet-THIRD-PARTY-NOTICES.txt")
VS_INSTALLER = os.path.join(os.environ.get("ProgramFiles(x86)", r"C:\Program Files (x86)"), "Microsoft Visual Studio",
                            "Installer")

# The search words are built from pieces, so this file doesn't match itself. The second pattern is UTF-16.
_WORDS = [start + "edit" for start in ("x", "sf1", "tes4", "tes5", "fo3", "fnv", "fo4", "fo76", "sse")]
WORD = re.compile("|".join(_WORDS).encode(), re.I)
WORD_UTF16 = re.compile(b"|".join(b"".join(re.escape(c.encode()) + rb"\x00" for c in w) for w in _WORDS), re.I)
# The license credit: this whole file, and one line at the head of each table (also inside the reading code's library).
NOTICE_PATH = "vendor/sf-mod-check/NOTICE"
CREDIT_FILES = ("data/engine-forms.txt", "data/field-priorities.txt", "SfModCheck.Snapshot.dll")
CREDIT_END = b"MPL-2.0; see NOTICE."
# Marks a .NET single-file program. The 8 bytes before it say where the list of the files inside starts.
BUNDLE_SIGNATURE = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")


def bundle_entries(data: bytes) -> list[tuple[str, bytes]]:
    """The files inside a .NET single-file program, unpacked. Empty when data isn't such a program."""
    at = data.find(BUNDLE_SIGNATURE)
    if at < 8:
        return []
    offset = int.from_bytes(data[at - 8:at], "little")
    if not 0 < offset < len(data):
        return []
    b = io.BytesIO(data)
    b.seek(offset)

    def number(size: int) -> int:
        return int.from_bytes(b.read(size), "little")

    def text() -> str:
        length = shift = 0
        while True:
            c = number(1)
            length |= (c & 127) << shift
            shift += 7
            if c < 128:
                return b.read(length).decode("utf-8")

    major, _, count = number(4), number(4), number(4)
    text()  # the bundle's ID
    if major >= 2:
        b.read(40)  # where the two .json files are, and the flags
    entries = []
    for _ in range(count):
        start, size = number(8), number(8)
        packed = number(8) if major >= 6 else 0
        number(1)  # the kind of file
        name = text()
        body = data[start:start + (packed or size)]
        if packed:
            body = zlib.decompress(body, -15)
        if len(body) != size:
            raise SystemExit(f"RESULT: STOPPED ({name} inside a program couldn't be unpacked, so it wasn't searched)")
        entries.append((name, body))
    return entries


def parts_of(name: str, data: bytes):
    """A file, and every file packed inside it: a program's, and a zip's or a NuGet package's."""
    yield name, data
    inner = bundle_entries(data)
    if name.rsplit("/", 1)[-1] in (COMMAND, COMMAND + ".exe") and not inner:
        raise SystemExit(f"RESULT: STOPPED ({name} couldn't be unpacked, so what is inside it wasn't searched)")
    if name.lower().endswith((".zip", ".nupkg")):
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            inner = [(n, z.read(n)) for n in z.namelist() if not n.endswith("/")]
    for child, body in inner:
        yield from parts_of(f"{name} > {child}", body)


def archive_files(path: str):
    if path.endswith(".tar.gz"):
        with tarfile.open(path) as t:
            for member in t:
                if member.isfile():
                    yield member.name, t.extractfile(member).read()
    else:
        with zipfile.ZipFile(path) as z:
            for name in z.namelist():
                if not name.endswith("/"):
                    yield name, z.read(name)


def word_hits(part: str, data: bytes) -> tuple[list[str], int]:
    """The mentions in one file, and how many runs of letters only happen to spell a search word."""
    found, chance = [], 0
    if WORD.search(part.encode("utf-8")):
        found.append(f"{part}: its name")
    if part.endswith(NOTICE_PATH):
        return found, chance
    for pattern, width in ((WORD, 1), (WORD_UTF16, 2)):
        for m in pattern.finditer(data):
            before = data[max(0, m.start() - width):m.start()]
            # A small x right after a letter is the end of another word, followed by one that starts with "ed".
            if before[:1].isalpha() and (width == 1 or before[1:] == b"\x00") and data[m.start():m.start() + 1] == b"x":
                chance += 1
                continue
            start = data.rfind(b"\n", 0, m.start()) + 1
            end = data.find(b"\n", m.end())
            line = data[start:end if end >= 0 else len(data)].rstrip(b"\r")
            if part.endswith(CREDIT_FILES) and line.startswith(b"# ") and line.endswith(CREDIT_END):
                continue
            around = data[max(0, m.start() - 50):m.end() + 50]
            if width == 2:
                around = around.replace(b"\x00", b"")
            found.append(f"{part}: {re.sub(rb'[^ -~]', b'.', around).decode('ascii')}")
    return found, chance


def search(path: str) -> None:
    """Stops, naming each place, when an archive names the other plugin editor."""
    found, chance, files = [], 0, 0
    for name, data in archive_files(path):
        for part, body in parts_of(name, data):
            hits, runs = word_hits(part, body)
            found += hits
            chance += runs
            files += 1
    if found:
        print("\n".join(found))
        raise SystemExit(f"RESULT: STOPPED ({os.path.basename(path)} names the other plugin editor in {len(found)} "
                         "place(s), listed above: don't hand it over)")
    print(f"searched {os.path.basename(path)}: {files} files, packed ones included, no mention beyond the license "
          f"credit ({chance} runs of letters inside other words)")


def prop(name: str) -> str:
    with open(os.path.join(ROOT, "Directory.Build.props"), encoding="utf-8") as f:
        m = re.search(f"<{name}>([^<]+)</{name}>", f.read())
    if not m:
        raise SystemExit(f"Directory.Build.props has no <{name}>.")
    return m.group(1)


def package_name() -> str:
    """What every package's name starts with: the product's name without spaces, and the version."""
    return f"{prop('Product').replace(' ', '')}-{prop('Version')}"


def out_dir(*parts: str) -> str:
    return os.path.join(ROOT, "dist", *parts)


def run(cmd: list[str], env: dict) -> None:
    print(">", " ".join(cmd), flush=True)
    r = subprocess.run(cmd, cwd=ROOT, env=env)
    if r.returncode:
        raise SystemExit(f"failed (exit {r.returncode}): {' '.join(cmd)}")


def build() -> None:
    env = dict(os.environ)
    if not os.path.isfile(os.path.join(VS_INSTALLER, "vswhere.exe")):
        raise SystemExit(f"vswhere.exe not found in {VS_INSTALLER}. Install Visual Studio 2022 Build Tools "
                         "with 'Desktop development with C++' (Native AOT needs its linker).")
    env["PATH"] = VS_INSTALLER + os.pathsep + env.get("PATH", "")
    for name in ("publish-win-x64", "publish-launcher", "publish-linux-x64"):
        shutil.rmtree(out_dir(name), ignore_errors=True)
    common = ["-c", "Release", "-p:DebugType=none", "-p:RestoreLockedMode=true"]
    single_file = ["--self-contained", "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
                   "-p:EnableCompressionInSingleFile=true"]
    app = "src/ContentExplorer.App/ContentExplorer.App.csproj"
    run(["dotnet", "publish", app, "-r", "win-x64", *common, *single_file, "-o", out_dir("publish-win-x64")], env)
    run(["dotnet", "publish", "src/ContentExplorer.Launcher/ContentExplorer.Launcher.csproj", "-r", "win-x64", *common,
         "-o", out_dir("publish-launcher")], env)
    run(["dotnet", "publish", app, "-r", "linux-x64", *common, *single_file, "-o", out_dir("publish-linux-x64")], env)


def make_page() -> str:
    """README.html, which Help, Read Me opens: README.md as one page with its pictures."""
    path = out_dir("README.html")
    os.makedirs(out_dir(), exist_ok=True)
    try:
        made = readme_html.page(Path(ROOT, "README.md"), REPO, prop("Version"))
    except readme_html.Stop as e:
        raise SystemExit(f"README.md: {e}")
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(made)
    return path


def doc_files() -> list[tuple[str, str]]:
    return [(out_dir("README.html"), "README.html"), *[(os.path.join(ROOT, *d.split("/")), d) for d in DOCS]]


def linux_files() -> list[tuple[str, str, int]]:
    """What the Linux package holds beside the program and the documents."""
    packaging = os.path.join(ROOT, "packaging", "linux")
    icons = os.path.join(packaging, "icons", "hicolor")
    return [(os.path.join(packaging, "install.sh"), "install.sh", 0o755),
            (os.path.join(packaging, COMMAND + ".desktop"), COMMAND + ".desktop", 0o644),
            *[(os.path.join(icons, size, "apps", COMMAND + ".png"), f"icons/hicolor/{size}/apps/{COMMAND}.png", 0o644)
              for size in sorted(os.listdir(icons))]]


def require(files: list[tuple]) -> None:
    for entry in files:
        if not os.path.isfile(entry[0]):
            raise SystemExit(f"missing: {entry[0]} (build first: run without --no-build)")


def check_pair(folder: str, version: str) -> None:
    """The helper must find the program next to it, wait for it, and pass its text and exit codes back."""
    helper = os.path.join(folder, COMMAND + ".com")
    r = subprocess.run([helper, "--version"], capture_output=True, text=True)
    if r.returncode != 0 or r.stdout.strip() != f"{COMMAND} {version}":
        raise SystemExit(f"{helper} --version gave {r.stdout.strip()!r} (exit {r.returncode}).")
    r = subprocess.run([helper, "--no-such-option"], capture_output=True, text=True)
    if r.returncode != 2 or f"{COMMAND}:" not in r.stderr:
        raise SystemExit(f"{helper} --no-such-option returned {r.returncode}, expected 2 with an error line.")
    print(f"checked: the helper prints {COMMAND} {version}, and a bad option returns 2")


def make_zip(out: str, files: list[tuple[str, str]]) -> str:
    """A .zip with each file at its name, with no folder around them: Explorer's "Extract All" already makes one."""
    require(files)
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for src, name in files:
            z.write(src, name)
    return out


def make_tar(out: str, folder: str, files: list[tuple[str, str, int]]) -> str:
    """A .tar.gz of one folder. The modes are set here (Windows has none), and the owner is root (0/0)."""
    require(files)
    now = int(time.time())
    with tarfile.open(out, "w:gz", compresslevel=9) as t:
        made = set()

        def add_dir(path: str) -> None:
            if not path or path in made:
                return
            add_dir(path.rpartition("/")[0])
            d = tarfile.TarInfo(path)
            d.type, d.mode, d.mtime = tarfile.DIRTYPE, 0o755, now
            t.addfile(d)
            made.add(path)

        for src, name, mode in files:
            full = f"{folder}/{name}"
            add_dir(full.rpartition("/")[0])
            with open(src, "rb") as f:
                data = f.read()
            if name.endswith((".sh", ".desktop", ".md", ".txt", "LICENSE", "NOTICE")):
                data = data.replace(b"\r\n", b"\n")  # a script with Windows line endings won't run
            info = tarfile.TarInfo(full)
            info.size, info.mode, info.mtime = len(data), mode, now
            t.addfile(info, io.BytesIO(data))
    return out


def sha256(path: str) -> str:
    with open(path, "rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def write_sums(path: str, outputs: list[str]) -> str:
    """The sha256sum format (hash, two spaces, name; LF), so `sha256sum -c <file>` works."""
    with open(path, "w", encoding="ascii", newline="\n") as f:
        for o in outputs:
            f.write(f"{sha256(o)}  {os.path.basename(o)}\n")
    return path


def main(args: list[str]) -> int:
    if len(args) > 1 and args[0] == "--check":
        for path in args[1:]:
            search(path)
        print("RESULT: OK")
        return 0
    if args not in ([], ["--no-build"]):
        print("usage: make_beta_zip.py [--no-build | --check <archive>...]   (the version comes from Directory.Build.props)")
        return 2
    version = prop("Version")
    base = package_name()
    make_page()
    if not args:
        build()

    windows = [(out_dir("publish-win-x64", COMMAND + ".exe"), COMMAND + ".exe"),
               (out_dir("publish-launcher", "ContentExplorer.Launcher.exe"), COMMAND + ".com"),
               *doc_files()]
    require(windows)
    stage = out_dir(base + "-win-x64")
    shutil.rmtree(stage, ignore_errors=True)
    os.makedirs(stage)
    for src, name in windows[:2]:
        shutil.copy2(src, os.path.join(stage, name))
    check_pair(stage, version)
    zipped = make_zip(out_dir(base + "-win-x64.zip"), windows)

    linux = [(out_dir("publish-linux-x64", COMMAND), COMMAND, 0o755), *linux_files(),
             *[(src, name, 0o644) for src, name in doc_files()]]
    tarred = make_tar(out_dir(base + "-linux-x64.tar.gz"), base + "-linux-x64", linux)

    for package in (zipped, tarred):
        search(package)
    sums = write_sums(out_dir(base + "-SHA256SUMS"), [zipped, tarred])
    for o in (zipped, tarred, sums):
        print(f"wrote {o} ({os.path.getsize(o):,} bytes)")
    print(f"RESULT: BUILT {base} for Windows and Linux")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
