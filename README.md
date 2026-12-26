# Fortnite Bot Tracker

A Windows app that shows whether the players you eliminate in Fortnite, and the ones who eliminate you, are bots or humans.

- **During the match** it reads the elimination banner from the screen and puts BOT, HUMAN or NOT SURE beside the name. It compares the name with a list of known bot names, so this is a best guess.
- **After the match** it reads the replay Fortnite saved and corrects the list. The replay says who was a bot, including players shown as "Anonymous".
- It keeps all-time totals and your K/D against humans.

It never connects to the game, reads its memory or changes its files. It uses only screen pixels, the list of running programs and finished replay files.

## Install

1. Download `Fortnite.Bot.Tracker.Setup.exe` from [Releases](../../releases/latest), or build it yourself (below), and run it. It installs for the current user and needs no administrator rights.
2. Open **Fortnite Bot Tracker** from the Start menu.

Needs 64-bit Windows with a text recognition language installed (made and tested on Windows 11), and the [.NET 10 Runtime](https://dotnet.microsoft.com/download) to read replays. Replay recording must be on in Fortnite's settings.

Match history stays on your PC in `%LOCALAPPDATA%\Fortnite Bot Tracker`. To remove the app, use Windows Settings > Apps > Installed apps.

## Build

Needs the .NET 10 SDK. Run:

```
"Build setup.cmd"
```

| Folder | What it is |
|---|---|
| `live` | The app: screen reading, in-game label, window |
| `tracker` | The replay reader, using [FortniteReplayReader](https://www.nuget.org/packages/FortniteReplayReader) |
| `setup` | Installer, icon and the list of known bot names |

The libraries it includes are listed in [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

Not affiliated with Epic Games.
