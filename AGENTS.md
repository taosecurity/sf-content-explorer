# SF Content Explorer: instructions for AI assistants

These steps let an assistant use SF Content Explorer for a person. It is an unofficial tool for the game Starfield. It
reads plugins and mods, and never changes them.

## 1. What it is for

Use it to look at records across plugins. You can list them with a filter and export them as text, JSON, or CSV. Or open
the window, where the person can compare copies, look at a mod's files, export a mod's own files (textures too), and run
their other modding tools from the **Tools** menu. This tool only reads, so use another one to change a plugin. To check
a plugin for errors or to clean it, use sf-mod-check. It is one of Richard's Public Modding Tools, which this tool is
built on. The list of them, with what each one does, is at <https://taosecurity.github.io/#tools>.

## 2. Prerequisites

Check these points before the first command.

- **It runs on Windows x64 and Linux x64.** The download carries its own .NET runtime. On Linux the window needs system
  libraries such as fontconfig and X11. When one is missing, the program names it and its package and exits 5.
- **The window needs a desktop session.** `export`, `paths`, `--help`, and `--version` don't.
- **A filter or export over plugins reads them from disk.** For a whole load order give the game's Data folder.
- **On Linux there is no usual game folder.** Give `--data` with `--plugins` or `--mo2` (never both), or `--plugin` with
  the files. In the window, opening a Spriggit folder and exporting a mod's files need `--data` too.

## 3. Install

Unpack the Windows zip or the Linux `.tar.gz` into an empty folder. That is the whole install. On Linux
`./install.sh` also adds the program to the app menu if the person wants that.

The folder isn't on the `PATH`, so call the program by its full path, which ends in `sf-content-explorer.com` on Windows
and in `sf-content-explorer` on Linux. Give each plugin, `Plugins.txt`, and the `--out` file by its full path too. Put
the `--out` file in a folder that holds no plugins. The game's Data folder is refused, and so is the plugin's own folder
when no Data folder is known. A plugin name inside a query, as in `000801:MyMod.esm`, never gets a folder. To stay
short, the commands below leave the folders out. On Windows never call `sf-content-explorer.exe` for terminal commands.
The `.com` helper beside it waits for the answer and passes the exit code back.

## 4. Prove the install works

```
sf-content-explorer --version
```

It prints `sf-content-explorer 0.1.2` and exits 0.

## 5. Common tasks

```
sf-content-explorer export "Bej*" --csv --out mine.csv      every record whose EditorID starts with Bej
sf-content-explorer export 000801:MyMod.esm --json          one record, as JSON
sf-content-explorer export "type:MISC" --plugin MyPatch.esm --csv
sf-content-explorer export "MyMod*" --plugins Plugins.txt --data "D:\Games\Starfield\Data"
sf-content-explorer export "MyMod*" --mo2 "D:\MO2" --profile Default
sf-content-explorer paths
sf-content-explorer --help
```

With none of `--plugins`, `--mo2`, or `--plugin`, the game's own `Plugins.txt` is used. `--plugin` opens that plugin
and its masters only, and can be given more than once. `--masters-dir` names one more folder to look for masters.

## 6. Inputs and outputs

These points say where the output goes and what it looks like.

- **The records go to standard output, or to the `--out` file.** The `Opening...` lines, the `note:` and `problem:`
  lines, and the `RESULT: ...` line go to standard error. The `RESULT` line is the last one unless you add `--verbose`.
  Bad options print an error and no `RESULT` line.
- **`--out` refuses some places.** They are a plugin or other mod file name, the game's Data folder, the settings file,
  the log, the load order's `Plugins.txt`, and a folder that doesn't exist.
- **CSV is written for a spreadsheet.** A cell that starts with `=`, `+`, `-`, or `@` gets an apostrophe in front, and a
  line break is written as `\r\n` or `\n`. A load order's FormID is written `0x...`, or as number:plugin with
  `--plugin`.

## 7. Exit codes

| Code | Meaning |
|---|---|
| 0 | OK |
| 1 | stopped with an error, or by the user |
| 2 | bad arguments, or the plugins can't be opened |
| 3 | export: no record matches |
| 4 | export: written, but some records aren't in it in full (they are listed on standard error) |
| 5 | the terminal helper couldn't find or start the program, or on Linux a system library is missing |

## 8. The log

Each run of the window or of `export` writes every step to a new file, such as
`sf-content-explorer-2026-12-23_104556.log`, in the folder that `sf-content-explorer paths` prints. No log is cut or
deleted. `--verbose` prints the log too. `--log FILE.log` writes it to another file. The name must end in `.log`, and
the file must be outside the game's Data folder. It must be new or empty, or an earlier log of this program, which is
added to. Anything else is refused with exit code 2. In the window, **Help, Open the log file** opens the log of that run.

## 9. Limits

Keep these points in mind when you use the program for a person.

- **The program itself is read-only.** It never changes a plugin, a mod, or the game. A tool run from the **Tools** menu
  does what that tool does.
- **The window finds one field of an open record.** Tell the person to press Ctrl+F and type its name or value.
- **Some work is in the window only.** Examples are comparing copies, searching inside fields, exporting a mod's files,
  and the **Tools** menu. No command-line command does them. To run a tool without the window, call the tool itself.
- **Game files must not be passed along or published.** The program refuses to export the game's own files, and can't
  recognize every one.
- **The program sends nothing over the internet.** Spriggit, an optional outside program the person picks, connects to
  download its packages. A web address in **About** or **Credits** opens in the browser when the person clicks it.
- **Clean and Spriggit ask the person first.** Don't try to drive them without the person. **Clean preview** starts at
  once, and changes no plugin.
- **The Tools menu asks before a run that can write.** Opening a tool there runs `<tool> commands --json`. A command its
  list says only reads starts when **Run** is clicked. One that can write, and any run with typed arguments, asks the
  person first. Leave that answer to them.
