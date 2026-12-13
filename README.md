<p align="center"><img src="Assets/VoiceControl.svg" width="80" alt=""></p>
<h1 align="center">VoiceControl</h1>

<p align="center">
  <strong>Hands-free game controls with offline speech recognition.</strong><br>
  Say “Quick save” and VoiceControl presses your game’s save key.<br>
  Fully configurable voice commands with parameters, powered by Lua scripts.
</p>

<p align="center">
  <a href="docs/screenshots/quick-save-in-game.png"><img src="docs/screenshots/quick-save-in-game.png" width="100%" alt="VoiceControl’s live overlay shows “quick save” in the upper right as the game confirms “Game saved.”"></a>
</p>

<p align="center">
  <a href="#quick-start">Quick start</a> ·
  <a href="#save-to-slot-five">Lua example</a> ·
  <a href="#screenshots">Screenshots</a> ·
  <a href="docs/Guide.md">User guide</a> ·
  <a href="#build-and-test">Build and test</a>
</p>

VoiceControl listens for short English commands while you play, even when minimized. Each game can have its own commands and key bindings. Download a speech model once and recognition runs locally. Microphone audio stays in memory on your device.

## Quick start

**Windows x64** · [Download VoiceControl Setup](https://github.com/ovidiuiliescu/VoiceControl/releases/latest/download/VoiceControl-Setup.exe) or [read the release notes](https://github.com/ovidiuiliescu/VoiceControl/releases/latest). The installer is unsigned. Windows may show a publisher warning.

**From source** · Run `dotnet run --project VoiceControl.csproj` from the repository root with the **.NET 10 SDK**.

1. **Pick a model.** VoiceControl opens **Models** when you have no speech models installed. Choose **Download & use** next to **Start with Vosk Small** and allow microphone access. Use **Microphone** in the bottom bar to choose a headset or another input.
2. **Try “Quick save”.** Open **Console**, choose **Gaming** under **Active profile** and wait for **Listening**. If paused, select **Start listening**. Speak for up to five seconds. In **Sample mode** you’ll see the match without running any Lua.
3. **Check the keys.** Select **Preview only** in the bottom bar and say the command again. The default quick save key is <kbd>F5</kbd>. Change it in **Bindings** if your game uses a different key.
4. **Play.** Choose **Live actions**, focus the game and try the command on a disposable save. Use **Pause listening** to stop listening or cancel a running macro.

> [!IMPORTANT]
> By default, VoiceControl accepts words before a command. Both “please quick save” and “don’t quick save” can trigger Quick Save. For exact phrases, turn off **Profiles → Allow words before commands in all profiles**.

[![Recognition console with the Gaming profile, enabled commands, transcripts, a rejected phrase and slot number 5](docs/screenshots/console.png)](docs/screenshots/console.png)

**Say “Take screenshot”** in Gaming or Desktop to save a timestamped PNG to your Desktop in **Live actions**. Sample mode and Preview only leave your screen untouched. Switch to Gaming for Quick Save and Quick Load. The console above also shows the optional Save game script below.

## Save to slot five

Open **Lua guide → Create a Save to slot draft**. The phrase `Save to slot {slot:1-10}` turns the spoken number “five” into `args.slot = 5`.

```lua
sequence(binding_open_save_menu)
tap("Down", args.slot - 1)
tap("Enter")
sequence(binding_close_save_menu)
```

If the menu opens on slot one, four presses of <kbd>↓</kbd> take you to slot five. Set the opening and closing sequences in **Bindings**. In the script editor, type `save to slot five` and select **Dry run** to check every key and delay. Save the script and enable it for your game.

Turn on **Overlay** in the bottom bar to see the matched phrase and slot number while playing. Choose the screen corner, size and how long the message stays visible.

<p align="center">
  <a href="docs/screenshots/overlay.png"><img src="docs/screenshots/overlay.png" width="513" alt="In-game overlay showing the matched command Save game and the argument slot = 5 in Sample mode"></a>
</p>

## Screenshots

Select any screenshot to see it at full size.

| Scripts | Lua guide |
| :--- | :--- |
| [![Script editor showing a dry run of Save to slot five](docs/screenshots/scripts.png)](docs/screenshots/scripts.png) | [![Lua guide with the slot draft, key names and examples of delays, chords and loops](docs/screenshots/lua-guide.png)](docs/screenshots/lua-guide.png) |
| Write a phrase and preview the keys it will send. | Start with a working example or look up a function. |

### One set of scripts, different keys for each game

Clone **Gaming** in **Profiles**, name the copy after your game and activate it. In **Bindings**, override `binding_quick_save_key` for that game. The same script can now press <kbd>F6</kbd> in one game and <kbd>F5</kbd> in another.

| Profiles | Bindings |
| :--- | :--- |
| [![Cloning the Gaming profile alongside Desktop](docs/screenshots/profiles.png)](docs/screenshots/profiles.png) | [![Quick Save set to F6 for Gaming while the shared default stays F5](docs/screenshots/bindings.png)](docs/screenshots/bindings.png) |
| Export enabled scripts and their binding values as a ZIP. | Override a single key or a whole menu sequence. |

### Models and coding agents

| Models | Agents |
| :--- | :--- |
| [![First launch with Vosk Small highlighted and three alternative speech models](docs/screenshots/models.png)](docs/screenshots/models.png) | [![Codex and Claude launchers, example prompts and the restart notice](docs/screenshots/agents.png)](docs/screenshots/agents.png) |
| Compare Vosk on CPU with Whisper on CPU or a supported GPU. | Launch Codex CLI or Claude Code in your scripts folder. |

**Choosing a model?** Start with Vosk Small. To compare performance on your machine, select a device and press **Benchmark**. After warm-up, each of two clips runs ten times. Compare average decode time, CPU use, peak RAM and available GPU and VRAM readings. [How the benchmark works](docs/wiki/Benchmarks.md)

**Prefer help setting up a game?** In **Sample mode**, open **Agents** and launch an installed assistant. Try this prompt.

> Ask me which game I play and suggest three useful voice commands. Set up the ones I choose in a new profile, check the key sequences and show me the results before I apply anything.

Review the edits, then select **Changes detected · Restart to apply**. External coding agents may send files to their providers. [Agent setup and permissions](docs/Guide.md#set-up-a-game-with-a-coding-agent)

## Build and test

VoiceControl uses .NET 10 and Avalonia. Run these commands from the repository root with PowerShell.

| Task | Command |
| --- | --- |
| Run from source | `dotnet run --project VoiceControl.csproj` |
| Run isolated regression, replay and UI tests | `./test.ps1` |
| Build the Windows x64 installer | `./pack.ps1` |

The Windows build produces `Releases/VoiceControl-Setup.exe`. The unsigned installer includes .NET and may download the Microsoft VC++ runtime if needed. Before redistributing a build, review the [Windows runtime inventory](docs/WindowsRuntime.md).

**Platform support** · Windows x64 uses SendInput. Linux x64 needs X11 and libXtst for key injection. Wayland supports preview only. macOS needs microphone and Accessibility permissions. Linux and macOS builds still need native testing before distribution.

## License

VoiceControl’s original code, starter scripts and documentation use the [Apache License 2.0](LICENSE). The [synthetic test recordings](tests/voice-samples/Voice-Samples-LICENSE.txt) are available under CC0 1.0. Bundled libraries, fonts and speech models retain [their own licenses](THIRD-PARTY-NOTICES.txt). See the [Windows runtime source links](docs/WindowsRuntime.md) for the GCC and MinGW components.

[User guide](docs/Guide.md) · [Troubleshooting](docs/Guide.md#diagnosing-a-listening-problem) · [Lua and agent reference](Assets/ScriptGuide.md) · [Test guide](tests/README.md) · [Voice samples](tests/voice-samples/README.md) · [Architecture](docs/wiki/Home.md)
