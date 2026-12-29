# SF Content Explorer privacy

Effective 2026-12-29.

## The short version

The program collects nothing and sends nothing. What it does happens on your computer.

## What it reads and writes

This is all that the program reads and writes.

- **It reads your plugins, archives, and mods.** It also reads your load order file, the game's INI files, Mod
  Organizer's settings, a Spriggit folder you open, the program files and reports of the tools you set, and the names of
  the files in the folders that it searches for tools. It never changes them.
- **It reads and writes its settings, logs, and a cache.** They are in the folders `sf-content-explorer paths` shows. It writes
  other files only when you ask, in the place you pick. Those are a log you name with `--log`, an export, exported mod
  files, a cleaned copy with its report, or a Spriggit folder. Some actions also use a temp folder, as described below.
- **It keeps a copy of a damaged settings file.** The copy is `settings.json.bad` in the same folder. The program then
  starts with its default settings.
- **The cache holds record links and a list of the game's file names.** Triage can add two more lists. One has the
  EditorIDs of the masters of the mod's plugins. The other has the game's own scenes that one of triage's checks skips.
- **Tools you run write as they do from a terminal.** What they write, and where, is up to them. Their own files, such
  as caches, stay when you remove this program.
- **It unpacks a few of its own libraries.** They go into `%TEMP%\.net\sf-content-explorer` when the program starts, or
  into `~/.net/sf-content-explorer` on Linux.
- **The logs can hold names of your mods and folders.** They record file paths, what the program did, and each tool's
  command line and output. Look before you share one. They stay until you delete them.

## Temp folders

These actions put files in a folder of their own in your system's temp folder. That is `%TEMP%` on Windows, and usually
`/tmp` on Linux.

- **Opening a mod download unpacks the mod there.** The folder is deleted when you close the mod.
- **Opening a Spriggit folder builds its plugin there.** The folder is deleted when you close the plugin.
- **Clean preview makes a cleaned copy of the plugin there.** It compares the two. The folder is deleted when the
  preview is ready.
- **Clean keeps sf-mod-check's temporary files there.** The folder is deleted when the cleaning ends. The cleaned copy
  itself goes to the folder you pick.
- **Triage writes a list of plugins there.** It also copies the mod's plugins there when they are in more than one
  folder. The folder is deleted when triage ends.

The names of these folders start with `content-explorer-`.

The program may also have to repair a plugin in memory before it can read it. If that plugin keeps its texts in
`Strings` files, the program writes the repaired copy to a temp folder whose name starts with `sf-mod-check-read-`. That
folder is deleted when the program ends, or earlier.

A temp folder can stay behind when the program is forced to end, when the window is closed while a mod is still being
read, or when another program holds a file in it. You can delete such a folder when the program isn't running. Spriggit,
a separate program, keeps its packages in the temp folder too, in a folder named `Spriggit`. SF Content Explorer doesn't
remove them.

## The internet

The program itself makes no network connections. A web address in the **About** and **Credits** windows, and in the Read
Me, opens in your browser only when you click it. Your browser then connects to that site.

Spriggit is a separate program that you pick yourself. It downloads its packages from nuget.org or the sources set on
your PC, and for very old versions from github.com. The tools you add to the **Tools** menu are your own programs too,
and may use the network on their own terms. A report that a tool made opens in your browser only when you click for it,
and what that page loads is up to the report.

## Removing it

These steps remove the program and its files.

1. Run `sf-content-explorer paths`. It shows where the settings file, the logs, and the cache are.
2. If you ran `./install.sh` on Linux, run `./install.sh --uninstall` in the program's folder.
3. Delete the program's folder.
4. Delete the folder of the settings file, which holds the logs too, and the cache folder. The cache can pass 200 MB.
5. Delete the `.net` folder above.
