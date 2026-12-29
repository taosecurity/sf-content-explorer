# SF Content Explorer security

## What the program promises

These points say what the program does and doesn't do on your computer.

- **It only reads your mods and the game.** It refuses to export into the game's Data folder, over a plugin, or over its
  own settings, log, and load order files. It doesn't export a file that it recognizes as the game's own. That includes
  a texture from a mod's archive with the same picture data as the game's.
- **It makes no network connections.** It sends and downloads nothing itself and has no self-update. A program you add
  and run may use the network on its own terms.
- **It opens a web page only when you click it.** The addresses in the **About** and **Credits** windows are fixed in
  the program and open in your browser. **Read Me** opens the `README.html` that came with the program there, and that
  page loads nothing from the internet. **Open the log file** and **Open the settings folder** open them in the program
  your system uses for them.
- **It runs only programs you picked.** They are sf-mod-check, Spriggit, and the tools you add, in Settings. Each is run
  by its full path, with arguments passed one by one and never through a shell. On Windows only an `.exe` is started.
  Adding or finding a tool doesn't start it. A report that a tool made opens in your browser, only when you click for
  it.
- **Finding tools goes by file name only.** It can't tell a real tool from another program with the same name, so tick
  only the ones you put there yourself.
- **It asks before a run that can write.** Cleaning asks before it writes. A clean preview starts when you click it and
  changes no plugin. Spriggit asks before each run. Clicking a tool's entry in the **Tools** menu starts the tool at
  once to ask for its list of commands. **Run** then starts a command that the list says only reads without a question.
  It asks before a command that can write, and before every run with arguments you typed. **Cancel** is the default of
  each question.
- **It takes a tool's word for what it does.** A tool you add runs with your rights. If its list says that a command
  only reads and the command writes, SF Content Explorer can't know. Add only tools you trust.
- **It checks the output places of the list's commands.** None can be in the game's Data folder. A file must be new and
  not directly beside an open plugin, and a folder must be empty. The program can't check the places in arguments you
  type.
- **A plugin's contents are only shown.** They are never run.
- **A mod download is unpacked by sf-mod-check's guarded unpacker.** It goes into a temp folder.
- **Text from files is cleaned.** That happens before it goes to the terminal or the log, so a name can't send control
  codes.

## Reporting a problem

Report a security problem privately, through the repo's [Report a
vulnerability](https://github.com/taosecurity/sf-content-explorer/security/advisories/new) page. Report any other
problem on the [Issues page](https://github.com/taosecurity/sf-content-explorer/issues). Give the version
(`sf-content-explorer --version`) and attach the newest log. Look through the log first, because it can hold names of
your mods and folders. A damaged file that makes the program slow or stop is a bug worth reporting.

Only the newest version gets fixes.
