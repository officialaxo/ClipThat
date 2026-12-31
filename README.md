<p align="center"><img src="assets/logo.png" width="96" alt="ClipThat logo"></p>
<h1 align="center">ClipThat</h1>
<p align="center">A free, open source clipping app for Windows that keeps your clips on your PC.</p>

ClipThat waits in the tray, starts recording when a game opens and stops when it closes. Press a key or say "Clip that" to save what just happened. There is no account, no ads, no watermark and no paid version.

![Settings](docs/images/settings.png)

## Download

1. Open [Releases](../../releases/latest) and download `ClipThat-Setup-<version>.exe`.
2. Run it. It installs for your user only, needs no administrator, and includes everything it needs.

Windows may show "Windows protected your PC", because the installer has no paid signing certificate. To check your download first, compare its SHA-256 with the one listed next to the file on the release page:

```powershell
Get-FileHash .\ClipThat-Setup-1.0.0.exe
```

You need 64-bit Windows 10 version 2004 or newer, and a graphics card that can encode H.264 video.

## What it does

- **Quick Clips.** Saves the last 15 seconds to 10 minutes, with up to four keys for different lengths.
- **Full sessions.** Saves the whole game when you close it, if you played for at least a minute. Quick Clips and bookmarks work along the way.
- **"Clip that".** Optional, and off until you turn it on. The phrase is recognized on your PC and your voice is never sent anywhere.
- **Separate sound tracks.** The game, your microphone and any app you add each get their own track and volume.
- **Only the game is recorded.** If you switch to another window, the clip shows a cover instead of your screen.
- **An editor.** Cut, add text and sounds, hide parts of the screen, zoom, change speed or make a vertical video.
- **Sharing.** Copy a clip small enough for Discord, drag it into another program, or create a temporary link.
- **Settings per game**, a storage limit, favorites, search and themes.

## What it costs in FPS

In three games, recording cost **between 0% and 5%** of the FPS.

![FPS lost while recording with ClipThat](docs/images/fps-clipthat.svg)

LTT Labs measured other recorders in August 2026. The two tests used different PCs, games and settings, so compare the size of the cost and not the exact numbers.

![FPS lost while recording, next to other recorders](docs/images/fps-compared.svg)

All numbers, the method and what they can't tell you are in [docs/PERFORMANCE.md](docs/PERFORMANCE.md).

## Compared with others

| | ClipThat | Medal (free) | ShadowPlay | OBS Studio |
|---|---|---|---|---|
| Price | Free | Free, with a paid Premium | Free | Free |
| Open source | Yes | No | No | Yes |
| Ads | None | Shown | - | None |
| Watermark or outro on clips | None | Yes, removable with Premium | - | None |
| Save what just happened | 15 s to 10 min | 15 s to 10 min | Up to 20 min | Replay Buffer, set up by hand |
| Full sessions | Yes | Yes | Yes | Yes |
| Voice phrase | Yes | Yes | No | No |
| Separate sound tracks | Yes | Yes | - | Yes, set up by hand |
| Built-in editor | Yes | Yes | Trimming | No |
| Automatic highlights | **No** | Yes | No | No |
| Cloud storage and permanent links | **No** | Yes | No | No |
| Phone app | **No** | Yes | No | No |
| Live streaming | **No** | No | - | Yes |

The Medal column, and most of the ShadowPlay and OBS columns, come from Medal's own pages, read in December 2026: [Medal and ShadowPlay](https://medal.tv/compare/medal-vs-shadowplay), [Medal and OBS](https://medal.tv/compare/medal-vs-obs), [Premium](https://support.medal.tv/support/solutions/articles/48001218475-medal-premium-faq). A dash means it wasn't checked. Names belong to their owners, and this project has no connection to them.

## Good to know

- **It is new.** It has been tested on one PC so far, and not with every brand of graphics card. Reports of what works and what doesn't are very welcome.
- Small overlays and pop-ups above the game show up in the clip.
- Some games give no picture in exclusive fullscreen. ClipThat tells you, and borderless or windowed mode usually solves it.
- ClipThat never goes inside a game or changes it, but no program can promise what every anti-cheat will do.
- Links are kept by [Litterbox](https://litterbox.catbox.moe), a free file host, for 3 days at most.

## Privacy

ClipThat goes online for two things only:

- **Updates.** An installed copy asks GitHub once a day for the newest version. Like any website, GitHub sees your IP address. ClipThat sends nothing about you or your PC. You choose when to install, and can turn the check off under Settings, General. A copy you built yourself never asks.
- **Links.** When you create a link, that clip is uploaded to Litterbox under a neutral name. Nothing is uploaded otherwise.

Settings and a log stay in `%LOCALAPPDATA%\ClipThat`. The log has the names and folders of your games in it, so look through it before you share it.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Then run this in the project folder:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

ClipThat is then in `dist`. Start `ClipThat.exe`. The installer, the tests and how the code is organized are in [docs/BUILDING.md](docs/BUILDING.md), and publishing a new version is in [docs/RELEASING.md](docs/RELEASING.md).

## License

[MIT](LICENSE). Parts made by others keep their own licenses, listed in [lib/THIRD-PARTY.txt](lib/THIRD-PARTY.txt).
