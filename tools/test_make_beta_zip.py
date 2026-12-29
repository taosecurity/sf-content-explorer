"""Tests for make_beta_zip.py. Run: python -I tools/test_make_beta_zip.py (no build and no game files needed)."""
import io
import json
import os
import re
import sys
import tarfile
import tempfile
import unittest
import zipfile
import zlib

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import make_beta_zip as pack  # noqa: E402

# Build tools, and files for systems that have no package.
NOT_IN_THE_PROGRAM = {"Avalonia.BuildServices", "Microsoft.NET.ILLink.Tasks", "HarfBuzzSharp.NativeAssets.macOS",
                      "HarfBuzzSharp.NativeAssets.WebAssembly", "SkiaSharp.NativeAssets.macOS",
                      "SkiaSharp.NativeAssets.WebAssembly"}


class PackageTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="pack test ")
        self.addCleanup(self.temp.cleanup)
        self.script = self.file("in/install.sh", b"#!/bin/sh\r\necho hello\r\n")
        self.program = self.file("in/program", b"MZ\r\n\x00")

    def file(self, name: str, data: bytes) -> str:
        path = os.path.join(self.temp.name, *name.split("/"))
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(path, "wb") as f:
            f.write(data)
        return path

    def test_the_tar_marks_programs_and_keeps_scripts_runnable(self):
        out = pack.make_tar(os.path.join(self.temp.name, "a.tar.gz"), "top", [
            (self.program, "program", 0o755), (self.script, "install.sh", 0o755), (self.script, "d/e/NOTICE", 0o644)])
        with tarfile.open(out) as t:
            modes = {m.name: m.mode for m in t.getmembers()}
            self.assertEqual(modes, {"top": 0o755, "top/program": 0o755, "top/install.sh": 0o755, "top/d": 0o755,
                                     "top/d/e": 0o755, "top/d/e/NOTICE": 0o644})
            self.assertEqual(t.extractfile("top/install.sh").read(), b"#!/bin/sh\necho hello\n")
            self.assertEqual(t.extractfile("top/program").read(), b"MZ\r\n\x00")

    def test_the_zip_has_no_folder_around_its_files(self):
        out = pack.make_zip(os.path.join(self.temp.name, "a.zip"), [(self.program, "p.exe"), (self.script, "d/NOTICE")])
        with zipfile.ZipFile(out) as z:
            self.assertEqual(z.namelist(), ["p.exe", "d/NOTICE"])

    def test_the_linux_package_has_the_icon_that_the_menu_entry_names(self):
        files = {name: src for src, name, _ in pack.linux_files()}
        with open(files["sf-content-explorer.desktop"], encoding="utf-8") as f:
            icon = re.search("^Icon=(.+)$", f.read(), re.M).group(1)
        for size in (16, 48, 256):
            with open(files[f"icons/hicolor/{size}x{size}/apps/{icon}.png"], "rb") as f:
                head = f.read(24)
            self.assertEqual((head[:4], int.from_bytes(head[16:20], "big")), (b"\x89PNG", size))

    def test_the_packages_are_named_as_the_readme_says(self):
        self.assertRegex(pack.package_name(), r"^SFContentExplorer-\d+\.\d+\.\d+$")
        with open(os.path.join(pack.ROOT, "README.md"), encoding="utf-8") as f:
            readme = f.read()
        for ending in ("win-x64.zip", "linux-x64.tar.gz"):
            self.assertIn(f"`SFContentExplorer-<version>-{ending}`", readme)

    def test_a_missing_file_is_named(self):
        gone = os.path.join(self.temp.name, "gone.exe")
        with self.assertRaises(SystemExit) as e:
            pack.make_zip(os.path.join(self.temp.name, "a.zip"), [(gone, "gone.exe")])
        self.assertIn(gone, str(e.exception))

    def test_the_checksum_file_is_in_the_sha256sum_format(self):
        path = pack.write_sums(os.path.join(self.temp.name, "SHA256SUMS"), [self.file("abc.zip", b"abc")])
        with open(path, "rb") as f:
            self.assertEqual(f.read(),
                             b"ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad  abc.zip\n")

    def test_every_file_the_readme_links_to_is_packaged(self):
        with open(os.path.join(pack.ROOT, "README.md"), encoding="utf-8") as f:
            linked = {t for t in re.findall(r"\]\(([^)#]+)\)", f.read()) if "://" not in t}
        self.assertTrue(linked)
        self.assertEqual(linked - set(pack.DOCS), set())
        pack.make_page()
        pack.require(pack.doc_files())
        self.assertIn("README.html", [name for _, name in pack.doc_files()])

    def test_every_library_in_the_program_is_named_in_the_notice(self):
        with open(os.path.join(pack.ROOT, "src", "ContentExplorer.App", "packages.lock.json"), encoding="utf-8-sig") as f:
            targets = json.load(f)["dependencies"].values()
        packages = {name for t in targets for name, d in t.items() if d["type"] != "Project"}
        with open(os.path.join(pack.ROOT, "NOTICE"), encoding="utf-8") as f:
            words = set(re.split(r"[\s,;:()]+", f.read()))
        self.assertEqual(sorted(packages - words - NOT_IN_THE_PROGRAM), [])

    def test_every_license_file_the_notice_names_is_packaged(self):
        with open(os.path.join(pack.ROOT, "NOTICE"), encoding="utf-8") as f:
            named = set(re.findall(r"licenses/[\w.-]+\.txt", f.read()))
        folder = os.path.join(pack.ROOT, "licenses")
        there = {"licenses/" + n for n in os.listdir(folder)} if os.path.isdir(folder) else set()
        self.assertTrue(named)
        self.assertEqual(named, there)
        self.assertEqual(named - set(pack.DOCS), set())

    # The searched name is built from pieces: this file ships too.
    NAME = "x" + "Edit"

    def program_with(self, inside: str, body: bytes) -> bytes:
        """A made-up .NET single-file program that holds one compressed file."""
        packer = zlib.compressobj(9, zlib.DEFLATED, -15)
        packed = packer.compress(body) + packer.flush()
        head = b"MZ".ljust(64, b"\0")
        at = len(head)
        start = at + len(packed)
        listing = b"".join(n.to_bytes(4, "little") for n in (6, 0, 1)) + b"\x01i" + bytes(40)
        listing += b"".join(n.to_bytes(8, "little") for n in (at, len(body), len(packed))) + b"\x01"
        listing += bytes([len(inside)]) + inside.encode()
        return head + packed + listing + start.to_bytes(8, "little") + pack.BUNDLE_SIGNATURE

    def archive(self, files: dict) -> str:
        path = os.path.join(self.temp.name, "s.zip")
        with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
            for name, body in files.items():
                z.writestr(name, body)
        return path

    def test_the_search_finds_the_name_in_a_file_packed_inside_a_program(self):
        for text in (f"or {self.NAME}.".encode("utf-16-le"), f"\0get_X{self.NAME[1:]}Count\0".encode()):
            path = self.archive({"sf-content-explorer.exe": self.program_with("BuildKit.dll", text * 3)})
            with self.assertRaises(SystemExit) as e:
                pack.search(path)
            self.assertIn("names the other plugin editor", str(e.exception))

    def test_the_search_knows_the_names_it_has_for_other_games(self):
        for start in ("SF1", "TES4", "TES5", "FO3", "FNV", "FO4", "FO76", "SSE"):
            with self.subTest(start), self.assertRaises(SystemExit):
                pack.search(self.archive({"README.md": f"Use {start}{self.NAME[1:]}."}))

    def test_the_search_looks_inside_a_nuget_package(self):
        inner = io.BytesIO()
        with zipfile.ZipFile(inner, "w", zipfile.ZIP_DEFLATED) as z:
            z.writestr("README.md", f"Use {self.NAME}.")
        with self.assertRaises(SystemExit):
            pack.search(self.archive({"vendor/nuget/a.nupkg": inner.getvalue()}))

    def test_the_search_allows_the_license_credit_and_letters_inside_other_words(self):
        credit = f"# head\n# From {self.NAME}, MPL-2.0; see NOTICE.\n00001C\n".encode()
        library = f"\0Inde{self.NAME[0]}edItem\0".encode() + f"ComboBo{self.NAME[0]}Editable".encode("utf-16-le") + credit
        pack.search(self.archive({
            "vendor/sf-mod-check/NOTICE": f"From {self.NAME}.",
            "vendor/sf-mod-check/data/engine-forms.txt": credit,
            "sf-content-explorer.exe": self.program_with("SfModCheck.Snapshot.dll", library)}))
        with self.assertRaises(SystemExit):
            pack.search(self.archive({"README.md": credit}))

    def test_the_search_stops_at_a_program_it_cannot_unpack(self):
        with self.assertRaises(SystemExit) as e:
            pack.search(self.archive({"sf-content-explorer.exe": b"MZ"}))
        self.assertIn("couldn't be unpacked", str(e.exception))


if __name__ == "__main__":
    unittest.main()
