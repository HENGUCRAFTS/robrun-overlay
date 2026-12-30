# ROB RUN Overlay

A free, lightweight tool to keep track of all the important stuff in the Steam game ROB RUN. Open source.

- **Item cards.** Hover an item and a card appears beside the game's own box. For keys it shows which safe or room they open, what to bring and what is inside.
- **Weed farm timer.** Starts by itself when you harvest and counts down to the next one, with your plants and boosts taken into account.
- **Session money.** What you earned, what you spent and how much that is per hour. After a crash you can carry on with the last session.
- **Collections.** Items from the sets you are collecting light up gold, so you do not sell them by mistake. A shopping list on screen shows what is still missing. Point at an item in your Collection Table and it fills itself in.

## Install

1. Download **[RobRunOverlay-win-Setup.exe](https://github.com/HENGUCRAFTS/robrun-overlay/releases/latest)** from the latest release.
2. Run it. Windows may say "Windows protected your PC", because the program is not signed. Click **More info**, then **Run anyway**.
3. Start the overlay, then start the game. Set the game to **borderless windowed**: nothing can draw on top of exclusive fullscreen.

It needs 64-bit Windows 10 (version 2004) or newer, and the game in English.

It looks for new versions by itself and installs them the next time it starts. You can turn that off in its settings.

| Keys | What they do |
|---|---|
| Ctrl+Shift+O | Open the settings |
| Ctrl+Shift+F | Restart the farm timer by hand, if it missed a harvest |
| Ctrl+Shift+L | Show or hide the collection list |
| Ctrl+Shift+H | Hide or show the overlay |

## How it works, and what it stays away from

It takes pictures of your screen, reads the text with the text recognition built into Windows, and draws its own see-through window on top. It does not read the game's memory, change its files or look at its network traffic, and it sends no input to the game.

Besides the screen it uses three things from Windows: where the game's window is, where your mouse is, and whether you just clicked or pressed E or one of its own shortcuts. A click or E tells it that you may have sold or bought something, or that a different item is under your mouse.

You can check that here:

- [`Core/Ocr.cs`](src/RobRunOverlay/Core/Ocr.cs) takes the pictures and reads the text.
- [`Core/Native.cs`](src/RobRunOverlay/Core/Native.cs) lists every Windows function it calls directly.
- [`Core/Engine.cs`](src/RobRunOverlay/Core/Engine.cs) decides when to look and what to do with it.
- [`Core/Updater.cs`](src/RobRunOverlay/Core/Updater.cs) looks for updates here on GitHub. That is the only thing it goes online for.

What it learns is saved on your own PC, in `%APPDATA%\RobRunOverlay`.

It is still a third-party tool that the game's makers have not approved. Using it is your own choice and at your own risk.

## Build it yourself

You need Windows and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet build src/RobRunOverlay -c Release
```

The program ends up in `src/RobRunOverlay/bin/Release`. Useful switches:

- `RobRunOverlay.exe --selftest` runs the tests and writes `selftest.txt` next to the program. Tests that need game screenshots are skipped, because those are not included here.
- `RobRunOverlay.exe --test shot.png X Y outDir` reads one of your own screenshots, with the mouse at X, Y, and writes down what it saw.

If you share your own version, set `UpdateRepo` in `RobRunOverlay.csproj` to your own repository. Otherwise your copies would update themselves to this one.

## Found a problem?

[Open an issue](https://github.com/HENGUCRAFTS/robrun-overlay/issues). A screenshot of the item and its game box helps a lot. Cover player names first.

## Licence and credits

The code is under the [MIT licence](LICENSE): use it, change it and share it, with no guarantees.

This is a fan project. It is not made by or connected to Kefir. ROB RUN, its item names and its pictures belong to Kefir, and the licence does not cover them. No files from the game are included.

Key and room facts were gathered from public fan guides, and the collection sets from [metaforge.app](https://metaforge.app/rob-run/collections). Installing and updating is done by [Velopack](https://velopack.io).
