# Building ClipThat

Everything it needs is in this repository, except the tools below. There are no NuGet packages to install.

## The app

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then run this in the project folder:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

The result is in `dist`. Start `ClipThat.exe`. If ClipThat is already running from there, quit it from the tray first. This copy uses the .NET on your PC and doesn't look for updates.

## The installer

Install [Inno Setup 7](https://jrsoftware.org/isinfo.php) too, then run:

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

The result is `dist\release\ClipThat-Setup-<version>.exe`, and its SHA-256 is printed. The first time, .NET downloads the runtime it puts inside. If Inno Setup is somewhere unusual, add `-InnoSetup "path\to\ISCC.exe"`.

## The tests

```powershell
dotnet run --project tests\ClipThat.Tests -c Release
```

The other programs in `tests` are tools for checking by hand:

| Tool | Use |
|---|---|
| `FakeGame` | A small stand-in game that flashes and beeps |
| `ClipCheck` | Shows what is really in a clip |
| `EditCheck` | Saves a clip with edits applied |
| `VoiceCheck` | Counts how often the phrase is recognized |
| `ThemeCheck` | Draws the animated themes |
| `FpsCheck` | Measures what recording costs a game |

Set `CLIPTHAT_DATA` to an empty folder before starting ClipThat to try things without touching your own settings.

## How the code is organized

| Folder | Contents |
|---|---|
| `src\ClipThat.Core` | What both programs share: settings, finding games, clip files |
| `src\ClipThat.Engine` | The background program that records. It uses Windows directly, to stay light |
| `src\ClipThat.App` | The window and the editor (WPF). It talks to the engine through a named pipe |
| `installer` | The installer |
| `lib` and `assets` | Parts made by others, the voice model, pictures and sounds |
