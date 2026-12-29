# Building and changing SF Content Explorer

C# on .NET 10 with [Avalonia](https://avaloniaui.net/) for the window, so one code base runs on Windows and Linux.

## What you need

- The .NET SDK version that `global.json` names (10.0.405).
- Python 3.11 or later, for the scripts in `tools/`.
- On Linux, for the window tests: `fontconfig` and a font such as `fonts-dejavu-core`.

## Layout

| Folder | What it holds |
|---|---|
| `src/ContentExplorer.Core` | Everything that isn't the window: opening load orders, the record index, filter, compare, export, the mod model, settings, logging and the command line. |
| `src/ContentExplorer.App` | The window (exe `sf-content-explorer`) and the `export` command. |
| `src/ContentExplorer.Launcher` | The small terminal helper for Windows, `sf-content-explorer.com`. |
| `src/ContentExplorer.Coverage` | A tool that measures how much of each record type is decoded. |
| `src/SfModCheck.Snapshot` | Builds sf-mod-check's reading code from `vendor/`. |
| `vendor/sf-mod-check` | A copy of sf-mod-check files. Never edit them here: fix sf-mod-check, release it, then run `python -I tools/update_snapshot.py --repo <sf-mod-check clone> --tag v0.36.0` with the new tag. A copy of an unreleased commit takes `--commit` and `--note` in place of `--tag`. The copy of 0.41.0 has a shorter `NOTICE` and one changed comment, which `sf-mod-check.files.json` names. After a refresh, `ShippedWordTests` says when they have to be changed again. |
| `tests` | Tests, including window tests that need no screen, and stand-ins for the outside programs. |

## Build and test

```
dotnet test ContentExplorer.slnx
dotnet run --project src/ContentExplorer.App -- --version
```

The Tools menu's tests use a made-up tool, `tests/PmtToolStandIn`. Environment variables change what it does:
`PMT_STANDIN` (its answer to `commands --json`: `old`, `much`, `wait` or the path of a list), `PMT_STANDIN_RUN` (what
goes wrong in a run: `code`, `flood` or `wait`; or `console`, which prints accented letters as the console does),
`PMT_STANDIN_PRINT` (a file to print), `PMT_STANDIN_MADE` (a folder of files to write to `--out`) and
`PMT_STANDIN_STARTS` (a file that gets a line for each start).

Warnings are errors, and packages are pinned with lock files (`packages.lock.json`). The tests use made-up plugins,
so they need no game files.

On a Windows PC with WSL, `tools/wsl_test.sh` copies the source into WSL and runs the tests there with a .NET 10 SDK in
`~/.dotnet`.

CI (`.github/workflows/ci.yml`) restores with `--locked-mode` and runs the tests on Windows and Ubuntu, with the SDK
that `global.json` names. After a change of that SDK or of a package, update the lock files and commit them:

```
dotnet restore ContentExplorer.slnx --force-evaluate
```

## Making the packages

On Windows, with Visual Studio 2022 Build Tools ("Desktop development with C++", for the terminal helper):

```
python -I tools/test_make_beta_zip.py
python -I tools/test_readme_html.py
python -I tools/make_beta_zip.py
```

The last command makes `README.html` from `README.md` (`tools/readme_html.py`, which stops at Markdown it doesn't
know), and puts the Windows zip, the Linux `.tar.gz` and their checksum file in `dist/`. The Linux menu entry
and `install.sh` are in `packaging/linux/`. `python -I tools/make_icon.py` (needs Pillow) draws the icon files again.

The last command also searches both packages for the name that nothing we ship may hold. Search the source zip with
`python -I tools/make_beta_zip.py --check <source zip>`.

After you add or remove a package, update the list of libraries in `NOTICE` and the license texts in `licenses/`. The
first command fails when a package of the program isn't named there.

## Rules the code keeps

- It never writes to a plugin, a mod or the game's Data folder.
- A file that is recognized as the game's own is never exported. README.md lists what can't be recognized.
- The window's room goes to rows. `SpaceTests` lays it out at 1920 by 1040 and fails below 40 whole rows in the record
  view, or when menus, search, headings and status take more than 15% of the height.
- No cell or row has a color of its own. A state has a mark, and a word for it in a tooltip or beside it.
- Each part of the window has a color, from the tables in `Tints.cs`. `TintTests` measures the texts and marks of the
  main window and its dialogs, dark and light, and fails below 4.5 to 1 for a text and 3 to 1 for a mark.
- A web page, the log file, and the settings folder open outside the program only after a click.
- Outside programs are started only from a path the user picked, with arguments passed as a list.
- Every step and failure of the window and of an export is logged. `--verbose` prints the log too.
