# What recording costs

## ClipThat

Average FPS lost compared with ClipThat not recording, in percent. The ± is how much the result varied between rounds.

| Game | Standard | Full session | Light |
|---|---|---|---|
| Minecraft with shaders and mods | 4.9 ±3.3 | 3.6 ±0.8 | 0.4 ±2.3 |
| Roblox | 3.9 ±3.6 | 2.9 ±1.5 | 2.6 ±1.9 |
| Garry's Mod, at an FPS limit | 0.0 ±0.1 | 0.0 ±0.1 | 0.0 ±0.0 |

- **Standard:** Quick Clip, 1080p, 60 FPS, high quality.
- **Full session:** the game's own resolution, 60 FPS, high quality, listening for "Clip that".
- **Light:** Quick Clip, 720p, 30 FPS, low quality.

### How it was measured

The player stood still in one place. Every 10 seconds the recording changed between off and the three settings, in a changing order, for 6 rounds. The first 3.5 seconds after each change were left out. [PresentMon](https://github.com/GameTechDev/PresentMon) wrote down the time of every frame, and each setting was compared with "off" in the same round.

The tool is in [tests/FpsCheck](../tests/FpsCheck), so you can repeat it.

### What this can't tell you

- It was one PC. A weaker one can lose more.
- Differences smaller than the ± mean nothing. In Roblox the three settings can't be told apart.
- Standing still is not the same as playing.
- The slowest 1% of frames varied too much to give an honest number.
- Garry's Mod ran at an FPS limit the PC reached easily, so there was power to spare. That is why it lost nothing.

## Other recorders

LTT Labs measured these in [Your Screen Recorder Wants to Steal Your Frames!](https://www.lttlabs.com/articles/2026/08/24/your-screen-recorder-wants-to-steal-your-frames) (August 24, 2026). Average FPS lost over three games, in percent:

| Recorder | NVIDIA 1080p | NVIDIA 1440p | AMD 1080p | AMD 1440p |
|---|---|---|---|---|
| Xbox Game Bar | about 1 | about 1 | about 1 | about 1 |
| Steam Recording | 3 | 3 | 3 to 5 | 3 to 5 |
| NVIDIA ShadowPlay | 3 | 3 | - | - |
| AMD ReLive | - | - | 4 | 7 |
| OBS | 5 | 19 | 13 | 17 |
| Streamlabs | 11 | 19 | 18 | 20 |

- LTT Labs wrote that Game Bar often lost about 1 FPS, which is about 1% here.
- They had problems with one game in OBS at 1440p on NVIDIA. The other two games lost 6% and 7%.
- They used Cyberpunk 2077, F1 24 and Red Dead Redemption 2, and about 6 Mbps in most programs. ClipThat's Standard setting uses much more than that at 1080p.

**This is not a head to head test.** The PCs, games and settings were different, so it can't say which recorder is faster. It only suggests that ClipThat's cost is in the same range as most of them.

Medal wasn't in that test, and no careful measurement of it was found, so there is no number for it here.
