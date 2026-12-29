# Changelog

## 0.1.2 (2026-12-29)

### What's new

This is the first public release. SF Content Explorer shows what is inside Starfield plugins and mods, on Windows and Linux. It only reads, and it never changes a plugin, a mod, or the game. It is an early version, and nobody has tried it on a real Linux PC with the game yet.

### Example

This example lists the misc items of a made-up mod and its patch. The `Plugin` column is the plugin whose copy of the record wins.

    > sf-content-explorer export type:MISC --plugin MyPatch.esm --csv
    FormID,EditorID,Name,Type,Plugin
    000801:MyMod.esm,MyMod_Trinket,Lucky Trinket,MISC,MyPatch.esm
    000802:MyMod.esm,MyMod_LostCoin,Lost Coin,MISC,MyMod.esm
    RESULT: EXPORTED 2 records in 2 s

### What it does

- **It opens what you have.** Open your load order, a `Plugins.txt`, a Mod Organizer 2 folder, plugin files, a Spriggit folder, a mod's download, or a mod's folder.
- **It finds records.** Filter every record by name, type, or FormID, or search inside their fields.
- **It compares copies.** Each plugin that has the record gets its own column, and marks show what changed.
- **It follows links.** See which records point at the open one, and click a link to go there.
- **It shows a mod's files.** You see which records name a file, which copy wins, and what the triage found.
- **It exports.** Save records as text, JSON, or CSV, and save a mod's own files. Records can be exported from the command line too.
- **It runs your other tools.** Add them in **Settings, Outside programs**. The program asks before a run that can write in your folders.

### Not yet

- **Common Tasks, Why?, and Help say "Coming soon!".** Their places in the window are ready.
- **The README lists the other limits.** See "What it can't do yet" there.

### Thanks

This program could not exist without Richard's Public Modding Tools. You can find them at <https://taosecurity.github.io/#tools>.
