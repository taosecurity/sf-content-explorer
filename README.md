# SF Content Explorer

SF Content Explorer shows you what is inside plugins and mods for the game Starfield. You see every record, how each
plugin's copy of a record differs from the others, and which files a mod ships. The program only reads, and it never
changes a plugin, a mod, or the game. It can also run your other modding tools for you, and it asks first before a run
that can write in your folders.

![The window in its dark colors. On the left are the load order and a filtered list of records. On the right are the fields of the open record.](docs/window.png)

The picture shows the records of Richard's mod Visit the Scaled Citadel, in a load order of 173 plugins.

This program could not exist without [Richard's Public Modding Tools](https://taosecurity.github.io/#tools). Its code
for reading plugins and archives comes from one of them, sf-mod-check, which uses another, BuildKit. The tools check,
build, and test Starfield mods, and anyone can use them. When you want to do more than look, start there.

This is an unofficial tool. Bethesda didn't make or approve it.

This is version 0.1.2 for Windows x64 and Linux x64. Download the package for your system, unpack it into a folder of
its own, and start it.

| System | Package | What to start |
|---|---|---|
| Windows | `SFContentExplorer-<version>-win-x64.zip` | Double-click `sf-content-explorer.exe`. |
| Linux | `SFContentExplorer-<version>-linux-x64.tar.gz` | Run `./sf-content-explorer` in the folder that it unpacks to. |

AI assistants find step-by-step instructions in [AGENTS.md](AGENTS.md).

## Example

This example has a made-up mod, `MyMod.esm`, and a patch, `MyPatch.esm`, that changes one of its items. The commands ran
in the folder that holds the two files.

```
> sf-content-explorer export type:MISC --plugin MyPatch.esm --csv
FormID,EditorID,Name,Type,Plugin
000801:MyMod.esm,MyMod_Trinket,Lucky Trinket,MISC,MyPatch.esm
000802:MyMod.esm,MyMod_LostCoin,Lost Coin,MISC,MyMod.esm
RESULT: EXPORTED 2 records in 2 s
```

The `Plugin` column is the plugin whose copy of the record wins. The window shows the same records, with one column
for each plugin that has the record.

## Install

Each system has its own steps, and the last item is for both.

- **On Windows, unzip and double-click.** Unzip the download into a new folder and double-click
  `sf-content-explorer.exe`. Windows may show "Windows protected your PC", because the program isn't signed. Choose
  **More info**, then **Run anyway**. Keep both `sf-content-explorer` files and `README.html` in one folder. The small
  helper, `sf-content-explorer.com`, is for the terminal.
- **On Linux, unpack and run.** Unpack the `.tar.gz` and run `./sf-content-explorer`. If you want the program in your
  app menu, run `./install.sh`, which copies it to `~/.local/bin` and adds this Read Me and the menu entry with its
  icon. `./install.sh --uninstall` takes all of it out again.
- **The program works in a terminal too.** Open the program's folder and type `.\sf-content-explorer` in PowerShell, or
  `./sf-content-explorer` on Linux, with the command after it. Give each file by its full path, because a bare name like
  `MyPatch.esm` means a file in the folder the terminal is in. The file for `--out` can't be in the game's Data folder,
  so give one in a folder without plugins. The examples here leave out the `.\` or `./` and the folders to stay short.

Each download carries its own .NET runtime, so Windows needs nothing else. On Linux the window uses system libraries
such as fontconfig and X11, which most desktops have. If one is missing, the program names it and the package to
install.

### Where your game is

The program looks for Starfield's plugins in Steam's usual Windows folder,
`C:\Program Files (x86)\Steam\steamapps\common\Starfield\Data`. It reads your load order from the game's `Plugins.txt`,
which Vortex keeps up to date. In these cases you have to tell it more.

- **Your game is on another drive, or from Game Pass.** Start with `--data "<the game's Data folder>"`.
- **You use Mod Organizer 2.** Choose **File, Open a Mod Organizer 2 folder**, or start with
  `--mo2 "<the instance folder>"`.
- **You are on Linux.** Give `--data`, and with it `--plugins` or, for Mod Organizer 2, `--mo2`. A plugin with its
  masters beside it opens with `--plugin` alone. Proton usually keeps the game's `Plugins.txt` under
  `steamapps/compatdata/1716740/pfx/drive_c/users/steamuser/AppData/Local/Starfield/`. This version has not been tried
  with the game on Linux.

## Using the window

The **File** menu opens each of these.

- **It opens a load order.** Pick your own, any `Plugins.txt`, or a Mod Organizer 2 folder or profile.
- **It opens single plugins.** Pick plugin files, and they open with their masters only.
- **It opens a Spriggit folder.** That is a plugin kept as text files.
- **It opens a mod.** Pick a mod download (`.zip`, `.7z`, or `.rar`), a mod's own folder, or the game's own files.

**Exit** is at the bottom of that menu, and Ctrl+Q does the same.

The left pane lists the open plugins and, under them, their records by type. A mod has a second view there, called **Mod
files**. Click **Records** or **Mod files** at the top of the pane to change between them. To list only one plugin's
records, click the plugin under **Plugins** in **Mod files**, then **Show this plugin's records**. The right pane shows
one record or file in tabs.

| Tab | What it shows |
|---|---|
| Record | The fields, with one column per plugin that has the record. A difference has a mark. Hover over it for the words. A wide window also has a legend at the bottom right. **Only differences** hides the other fields and says how many. |
| Raw | Every subrecord in hex. A subrecord the program can't decode is shown as "not decoded". |
| File | A mod file, with its facts, the copy that wins, the records that use it, and triage findings. Click a record to open it. |
| Names files | The files a record names, such as models, scripts, and voice files, and whether each is found, MISSING, NOT LOADED, or not checked. An underlined one is in the open mod, and a click on it shows the file. |
| Referenced by | The records that point at this one. Click one to open it. |

This is the **Record** tab with a weapon that two plugins have. The last plugin wins. A gray value is the same as in the
copy before it. **Only differences** says that 1 of the 141 fields differs.

![The Record tab with one weapon, the Novablast Disruptor. One column has the copy in Starfield.esm, and the other has the copy in SFBGS050.esm, which wins.](docs/compare.png)

The bar at the bottom says where the load order comes from. If something in it is missing or can't be read in full, the
first problem is there too, and **Show** lists them all.

**Common Tasks** (F7), **Why?** (F8), and **Help** (F1) have no content yet and say "Coming soon!".

The **Help** menu also opens this Read Me in your browser. It is in the program's own folder, or on Linux where
`./install.sh` put it. It opens the log file of this run and the settings folder too. **Credits** and **About SF Content
Explorer** are in the same menu. A link in them opens in your browser when you click it.

### Finding a field in a record

Type in **Find a field or value**, or press Ctrl+F first. The box works in the **Record** and **Raw** tabs.

- **A field stays when it holds the text.** The text can be in its name, or in its value in any plugin's copy. A long
  text is searched in its first 2,000 characters. Letter case doesn't matter.
- **The headings above it stay too.** Closed ones open. A heading that holds the text keeps everything under it.
- **The box says how many it found.** A line above the fields says so when nothing holds the text.
- **It works with Only differences.** While that box is checked, the find box looks only in the fields that are shown.
- **In Raw it looks at each subrecord.** It searches the type, the value, and the bytes. Type bytes with spaces, as in
  `DD 08`.
- **The text stays when you open another record.** You can look at one field in many records that way. Esc or **✕**
  clears it.

### References

The first time you use **Referenced by** on a whole load order, the program reads every link, which can take a minute or
more. It keeps them in its cache folder, so later reads are much faster.

### The look

The window is dark. For a light one, uncheck **View, Dark theme**. The main parts of the window have their own colors.
Amber marks a problem, and so do the buttons that show one. No color is the only sign of a problem or a difference,
because a mark or a word says the same.

**View, Fonts and spacing** sets the font of each pane and the space between rows. To change the width of a column or
pane, drag its edge. That works for **Common Tasks** and **Why?** too. **Reset fonts, spacing and widths** puts the
fonts, the spacing, and the saved widths back. Plugin columns that you dragged in the **Record** tab stay. If the
settings can't be saved, the program says so and names the file.

### The filter

Terms are separated by spaces, and a record must pass all of them. Two `type:` terms keep the records of both types, and
`plugin:` terms work the same way. Letter case doesn't matter.

| You type | It matches |
|---|---|
| `laser` | part of the EditorID, name, or FormID |
| `Bej*` | the whole EditorID (`*` and `?` work) |
| `0002B5*` | the whole FormID (hex with at least one digit) |
| `0002B5:Starfield.esm` | the record with this FormKey |
| `/^MyMod_/` | a regular expression on the EditorID |
| `edid:` `name:` `id:` | one field only |
| `type:QUST` `plugin:Foo.esm` | a record type or a plugin |
| `name:"laser rifle"` | quotes keep spaces together |

The boxes beside the filter keep only new records, only overrides, or only the selected plugins. **Saved** keeps filters
to use again. The box below searches inside the fields. It reads every record, so it shows a progress bar and can be
stopped.

Both boxes have a **✕** while they hold text, and Esc clears the one that the cursor is in. In the search box that
clears only the words. **Close results** closes the results.

### Exporting

Use the **Export** menu for the selected records, or all listed records, as text, JSON, or CSV. The export refuses to
write over plugins, into the game's Data folder, or into a mod's own folder.

In a mod's **Mod files** view you can export selected files to an empty folder. The files are in order of their paths.
To pick a whole folder, click its first file and Shift+click its last one. A texture in a texture archive is written as
a `.dds` file with its picture data unchanged, also when it replaces one of the game's textures. A file that the program
recognizes as the game's own is never exported, and that includes a texture whose picture data is the same as the
game's.

### Cleaning, Spriggit, and the Tools menu

Pick your other tools in **Settings, Outside programs**. SF Content Explorer runs only the ones you pick there. Cleaning
and your tools are in the **Tools** menu, and Spriggit is in the **File** and **Export** menus.

- **Cleaning uses sf-mod-check.** **Clean preview** and **Clean** run
  [sf-mod-check](https://github.com/taosecurity/sf-mod-check) 0.38.1 or later. An earlier version can remove a real
  change, so it isn't run. The preview marks records that are the same as in a master (ITMs) and deleted references.
  Cleaning writes a copy and its report into an empty folder that you pick, and your plugin is not changed. A cleaned
  copy of a translated plugin still needs the original's `Strings` files beside it.
- **Spriggit turns a plugin into text files and back.** It needs the .NET SDK and goes on the internet for its packages.
  It keeps them in your temp folder (`Spriggit`), and SF Content Explorer doesn't remove them. It asks before each run
  and names the known faults of Spriggit 0.41.0, so keep the plugin file too.

#### The Tools menu

Each tool you add is an entry in the **Tools** menu. **Add a tool...** opens **Outside programs**. There, **Add...**
picks one program, and **Find tools...** looks for the modding tools by Richard Bejtlich in a folder you pick and on
your `PATH`. Adding or finding a tool doesn't start it. On Windows a tool must be a command-line `.exe`. A script can't
be added, and neither can a program with a window of its own.

Click a tool's entry and the program asks it for its list of commands (`commands --json`). sf-mod-check 0.36.0 or later
has such a list. Each command then has a form, filled in with what is open where it fits, and the command line it makes.
**Copy** takes that line to your own terminal, and **Run** runs it here. The line is for PowerShell on Windows, and for
bash, zsh, or sh on Linux.

- **A command that can write asks first.** The question shows the command line and the places it writes to, and Enter
  picks **Cancel**. Some commands offer **Preview first**. A command that the tool's list says only reads starts at
  once.
- **The program checks the places to write to.** None can be in the game's Data folder or in the open mod's own folder.
  A file must be new and not directly beside an open plugin, and a folder must be empty.
- **The form refuses some texts.** It doesn't take a text that is empty or starts with a dash, because a tool could
  misread it. If the tool's help allows such a text, type the command under **Run with arguments**.
- **Select a plugin for a mod's folder with several.** Pick it in the plugin list and click **Start over** to fill it
  in. Without one, a command such as `find` reads the game's load order.
- **Some commands have no `--mo2` option.** With a Mod Organizer 2 folder open, such a command reads the game's own load
  order. sf-mod-check's `patch check` is one.
- **A download's files are in your temp folder.** For a mod opened from a download, a plugin's path leads to the
  unpacked copy there. That copy is gone when you open something else or close the program, so use such a command line
  before that.
- **Some tools have no form.** A tool without a list, or with a newer list than the program knows, has only **Run with
  arguments**. You type the arguments, with a full path for each file. The program asks every time, and it can't check
  what such a run writes.
- **Last run shows how it went.** It has the newest 2,000 lines, the exit code, and what the code means. **Cancel**
  stops the tool. Records a command lists can be clicked to see them. A report opens in your browser when you click for
  it. A new copy of an open plugin, under the same file name, can be opened beside the original.

A tool you run works as it does from a terminal. It keeps its own files and may use the internet on its own terms.

## Commands

### export

```
sf-content-explorer export QUERY [--json | --csv] [--out FILE] [what to open]
```

`QUERY` is one record's FormKey (`000801:MyMod.esm`) or a filter (`"MyMod* type:MISC"`). Without `--json` or `--csv`
you get text. Text and JSON show what `sf-mod-check find --full` shows of a record, with every line of a long list
unless the record is very big. They leave out a few values that aren't in the record, such as a climate's `PhaseLength`.

In the JSON, `fields` shows a list of the record as a count, and `entries` has every entry of it. Long texts aren't cut
in these two parts, but they are only a summary. Bytes, and a list inside another value, show there as a count. A value
deep inside another one can show as the name of its class. Use the `tree` for the values themselves. When the `tree` is
cut, the result is `INCOMPLETE`, as described below.

```
> sf-content-explorer export 000801:MyMod.esm --plugin MyPatch.esm --out trinket.txt
...
RESULT: EXPORTED 1 record to trinket.txt in 2 s
```

This is the main part of the file.

```
MyMod_Trinket [000801:MyMod.esm] MISC "Lucky Trinket"
  defined in: MyMod.esm
  winner: MyPatch.esm
  tree:
    ...
    Model:
      File: "MyMod\trinket.nif"
    Keywords: (1 entry)
      [0]: MyMod_Keyword [000800:MyMod.esm]
    Value: 75
    Weight: 0.5
```

`--out` refuses a plugin's name.

```
> sf-content-explorer export MyMod* --plugin MyPatch.esm --out MyPatch.esm
RESULT: NOT EXPORTED (--out writes a text file, not a .esm file: give it a name such as records.txt.)
```

In a CSV file, a cell that starts with `=`, `+`, `-`, or `@` gets an apostrophe in front, so a spreadsheet doesn't run
it as a formula. A line break shows as `\r\n` or `\n`. A load order's FormIDs are written `0x00000801`, so a spreadsheet
keeps them as text. With `--plugin` they are written as number:plugin.

A result of `INCOMPLETE` (exit code 4) means the file was written but some records aren't in it in full. The program
names each one. The usual reason is a value that is only bytes and longer than 64 bytes. Its first 64 bytes are written.
It also happens in cases such as these.

- **A name is missing.** It is in none of the plugin's `Strings` files.
- **A record has an unknown component.** Mutagen, the library that reads plugins, doesn't know it. The empty mark of a
  ship from the ship builder (`BGSCustomShipForm`) doesn't count, although a text or JSON export still names it as not
  read.
- **A text has more than 2,000 characters.** The text export and the `tree` of a JSON export have only the first 2,000.
- **A record is very big.** Such a record is cut.

### paths

```
> sf-content-explorer paths
Settings file: C:\Users\<you>\AppData\Roaming\sf-content-explorer\settings.json
Log folder:    C:\Users\<you>\AppData\Roaming\sf-content-explorer\logs (each start of the window and each export writes its own log)
Cache folder:  C:\Users\<you>\AppData\Local\sf-content-explorer (it can be deleted at any time)
```

On Linux they are under `~/.config/sf-content-explorer` and `~/.cache/sf-content-explorer`.

### --version and --help

```
> sf-content-explorer --version
sf-content-explorer 0.1.2
```

`sf-content-explorer --help` lists every option.

### Exit codes

| Code | Meaning |
|---|---|
| 0 | OK |
| 1 | stopped with an error, or by you |
| 2 | bad arguments, or the plugins can't be opened |
| 3 | export: no record matches |
| 4 | export: written, but some records aren't in it in full |
| 5 | the terminal helper couldn't find or start the program, or on Linux a system library is missing |

## What it can't do yet

These are the limits of this version, which works with Starfield only.

- **It has no editing of its own.** The program only reads.
- **The Linux version is new.** Its tests pass on Linux, but nobody has tried it on a real Linux PC with the game yet.
- **Some tools can't be added on Windows.** A tool must be a command-line program, so `.py`, `.cmd`, and `.bat` files
  and programs with a window of their own are refused.
- **A long run isn't kept whole.** The window has only the newest lines of a run's output. Copy the command line and run
  it in a terminal to see all of it.
- **A tool can leave another program running.** The run counts as running until that program ends too, and **Cancel**
  can take as long.
- **A record that only a new copy of a plugin has can't be shown.** A record of the plugin's own that the copy lacks
  isn't marked as removed.
- **Textures in a console archive can't be exported.** Archives that end in `_xbox`, `_ps`, or `_ps5` may store them in
  the console's own layout. The code that reads archives is a copy of sf-mod-check 0.41.0.
- **There are no previews.** Models, textures, and sounds can't be seen or heard here.
- **The compare grid leaves two things unmarked.** They are dropped translations and padding the game doesn't read.
- **A partial form can look as if it removed values.** That happens in the window when the form holds only part of a
  field, such as a model's light layer without its mesh. A text or JSON export names what it leaves out, and the plugin
  that has it.
- **An export shows less than the window in two places.** It doesn't mark a value as "not in the file", and it gives an
  object in a script's property by its FormID only.
- **A mod's folder inside the game's install can't be opened.** Open the mod's download or one plugin instead.
- **Some of the game's files aren't recognized when you export a mod's files.** They are a game file at another place or
  under another name, the game's loose videos, Creation Kit script sources outside `ContentResources.zip`, and files of
  an expansion you don't have. Don't share game files.
- **The winner column leaves out archives the game doesn't load.** A mod's `_xbox` archives are an example. That rule
  comes from how the game's own archives are named, and it wasn't proven by running the game. sf-mod-check 0.36.1 and
  later go by the same rule for `_xbox`, `_ps`, and `_ps5` archives.
- **Mod Organizer 2 profile INI files aren't read.** They can change which archives load.
- **Voice lines of the game's own dialogue aren't looked up.**

## Privacy and removal

The program only reads your plugins and mods. It sends nothing over the internet itself. A link opens in your browser,
and only when you click it. Programs you add and run are separate, and they write and connect as they would on their
own. Game files stay on your PC. See [PRIVACY.md](PRIVACY.md) and [SECURITY.md](SECURITY.md).

These steps remove the program.

1. Run `sf-content-explorer paths`. It shows where the settings file, the logs, and the cache are.
2. If you ran `./install.sh` on Linux, run `./install.sh --uninstall` in the program's folder.
3. Delete the program's folder.
4. Delete the folder of the settings file, which holds the logs too, and the cache folder. The cache can grow past
   200 MB.
5. Delete `%TEMP%\.net\sf-content-explorer`, or `~/.net/sf-content-explorer` on Linux. The program unpacks a few of its
   libraries there when it starts.

## Words used here

| Word | Meaning |
|---|---|
| Plugin | A mod's data file (`.esm`, `.esp`, or `.esl`). It adds or changes records in the game. |
| Master | A plugin that another plugin needs loaded before it. |
| Load order | The order the game loads plugins in. When two change the same record, the one loaded later wins. |
| Record | One thing in a plugin, such as a weapon or a quest. |
| FormID | A record's number. |
| EditorID | A record's readable name. |
| ITM | A record a plugin copies without changing anything. |
| BA2 | Bethesda's archive format. |

## If something goes wrong

Each time you open the window or run an export, the program writes every step to a new log file, such as
`sf-content-explorer-2026-12-23_104556.log`, named for the date and time it started. **Help, Open the log file** opens
the one of this run, and `paths` shows the folder. No log is cut or deleted, so delete the ones you don't need.

Add `--verbose` to see the log in the terminal too, or write it elsewhere with `--log mylog.log`. Give a new file name,
an empty file, or an earlier log of this program, which is added to.

```
> sf-content-explorer export MyMod_Trinket --plugin MyPatch.esm --verbose --out t.txt
... INFO  SF Content Explorer 0.1.2 starting (...)
```

## Building from source

See [DEVELOPMENT.md](DEVELOPMENT.md). Changes are in [CHANGELOG.md](CHANGELOG.md).

## Found a mistake?

Report it on the [Issues page](https://github.com/taosecurity/sf-content-explorer/issues), and attach the newest log.
Look through the log first, because it can hold names of your mods and folders.
Report a security problem privately, as [SECURITY.md](SECURITY.md) says.

## Our own work, and credits

**The window and what it does are our own work.** We wrote the record list, the filter, the search, the comparison of
copies, the exports, and the view of a mod's files. Richard Bejtlich develops the program, and Claude programs it.

**Our Public Modding Tools made this program possible.** It could not exist without the first two below, which are free
and open source. The [list](https://taosecurity.github.io/#tools) has all of our tools.

- **[sf-mod-check](https://github.com/taosecurity/sf-mod-check) reads the plugins and archives.** The program holds a
  copy of its reading code, which also does the triage of a mod. **Clean** runs your own copy of sf-mod-check.
- **[BuildKit](https://github.com/taosecurity/BuildKit) is the library under sf-mod-check.** We made it to build mods.
- **[BejView](https://github.com/taosecurity/BejView) gave us parts of the window code.** It is our viewer for very
  large text files.

**Thank you to the people whose work we build on.** [NOTICE](NOTICE) names every library in the program with its
license, and it leads to the credits for the data in sf-mod-check.

- **[Mutagen](https://github.com/Mutagen-Modding/Mutagen) reads Starfield's records.** Noggog and the Mutagen team make
  it.
- **[Avalonia](https://avaloniaui.net/) draws the window.** The Avalonia project makes it for Windows and Linux.
- **[SharpCompress](https://github.com/adamhathcock/sharpcompress) opens mod downloads.** Adam Hathcock and the
  project's contributors make it.
- **[Spriggit](https://github.com/Mutagen-Modding/Spriggit) keeps plugins as text files.** It comes from the Mutagen
  project too. It isn't in the download, so you pick your own copy.

## License

The license is GPL-3.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE). The source code is at
<https://github.com/taosecurity/sf-content-explorer>. Starfield is a trademark of Bethesda. This program isn't theirs,
and it holds none of their files.
