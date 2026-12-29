"""Refreshes vendor/sf-mod-check from a released version of sf-mod-check.

    python -I tools/update_snapshot.py --repo <sf-mod-check clone> --tag v0.36.0

A build that needs a copy of an unreleased commit names it and says what it is:

    python -I tools/update_snapshot.py --repo <clone> --commit <sha> --note "0.39.0 with wording changes"

The script that makes a data table (data/gen) isn't needed to run anything, so it is left out. So are the files that
only the private clone has.

It reads the files from the clone's git history (never its working tree), checks each one against git's own hash,
replaces vendor/sf-mod-check with them, and writes vendor/sf-mod-check.files.json: the version, the commit and each
file's SHA-256. SnapshotTests checks that list, so an edit to a copied file fails the tests.
Exit 0 = done, 1 = stopped (nothing replaced).
"""
import argparse
import hashlib
import io
import json
import shutil
import subprocess
import sys
import tarfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
FOLDER = ROOT / "vendor" / "sf-mod-check"
LIST = ROOT / "vendor" / "sf-mod-check.files.json"
TAKEN = ["LICENSE", "NOTICE", "data", "src"]
# Paths that start with one of these are not copied.
LEFT_OUT = ("data/gen/", "data/compare-xdump-", "data/scene-alias-quirks.txt", "src/packages.lock.json")


def git(repo, *args):
    done = subprocess.run(["git", "-C", str(repo), *args], capture_output=True)
    if done.returncode != 0:
        raise SystemExit(f"RESULT: STOPPED (git {args[0]} failed in {repo}: {done.stderr.decode('utf-8', 'replace').strip()})")
    return done.stdout


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser(description="Refresh vendor/sf-mod-check from a released version.")
    ap.add_argument("--repo", required=True, help="a clone of github.com/taosecurity/sf-mod-check")
    what = ap.add_mutually_exclusive_group(required=True)
    what.add_argument("--tag", help="the released version's tag, for example v0.36.0")
    what.add_argument("--commit", help="a commit that has no release tag; needs --note")
    ap.add_argument("--note", help="with --commit: what the copy is, for the recorded list")
    a = ap.parse_args()
    if bool(a.commit) != bool(a.note):
        ap.error("--commit and --note go together")

    if a.tag:
        ref = f"refs/tags/{a.tag}"
        if not git(a.repo, "for-each-ref", ref).strip():
            raise SystemExit(f"RESULT: STOPPED ({a.repo} has no {a.tag}: check the name, or fetch the clone; nothing was replaced)")
    else:
        ref = a.commit
    name = a.tag or a.commit
    commit = git(a.repo, "rev-parse", "--verify", f"{ref}^{{commit}}").decode().strip()
    want = {}
    for line in git(a.repo, "ls-tree", "-r", "-z", commit, "--", *TAKEN).decode("utf-8").split("\0"):
        if line:
            meta, path = line.split("\t", 1)
            if not path.startswith(LEFT_OUT):
                want[path] = meta.split()[2]

    files = {}
    with tarfile.open(fileobj=io.BytesIO(git(a.repo, "-c", "core.autocrlf=false", "archive", "--format=tar", commit, *TAKEN))) as tar:
        for member in tar:
            if member.isfile() and not member.name.startswith(LEFT_OUT):
                files[member.name] = tar.extractfile(member).read()
    for path, blob in want.items():
        data = files.get(path)
        if data is None or hashlib.sha1(b"blob %d\0" % len(data) + data).hexdigest() != blob:
            raise SystemExit(f"RESULT: STOPPED ({path} doesn't match {name}'s own copy; nothing was replaced)")
    if set(files) != set(want):
        raise SystemExit(f"RESULT: STOPPED (the archive and {name} list different files; nothing was replaced)")

    if FOLDER.exists():
        shutil.rmtree(FOLDER)
    for path, data in files.items():
        target = FOLDER / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
    listing = {
        "source": "https://github.com/taosecurity/sf-mod-check",
        **({"tag": a.tag} if a.tag else {"released": False, "note": a.note}),
        "commit": commit,
        "files": {p: hashlib.sha256(files[p]).hexdigest() for p in sorted(files)},
    }
    LIST.write_text(json.dumps(listing, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"RESULT: OK, {len(files)} files from sf-mod-check {name} ({commit[:7]})")


if __name__ == "__main__":
    main()
