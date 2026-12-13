# Using VoiceControl

[Quick start](../README.md#quick-start) · [Microphone](#choose-a-microphone) · [Overlay](#show-commands-over-a-game) · [Scripts](#scripts-and-profiles) · [Bindings](#bindings-and-portable-profiles) · [Agents](#set-up-a-game-with-a-coding-agent) · [Models](#model-selection-and-benchmarking) · [Diagnostics](#diagnosing-a-listening-problem)

## Test a command safely

| Mode | What happens when you speak |
| --- | --- |
| **Sample mode** | The Console shows what VoiceControl heard and which command matched. Lua never runs. |
| **Preview only** | VoiceControl evaluates the script and shows the planned actions without sending keys or launching programs. |
| **Live actions** | VoiceControl executes the script. Keys go to the focused window. |

Opening **Console** switches to **Sample mode**. Changing tabs keeps that mode selected. Use the bottom mode picker to change it. The last 150 Console events stay in memory until you clear them or close the app.

Use **Dry run** in the script editor to check a typed phrase against unsaved edits. Before trying **Live actions**, focus the game and use a disposable save. Windows stops further key presses if focus changes mid-sequence. Some games and elevated windows ignore synthetic keys.

## Check which phrases are enabled

The **Active profile** picker on Console changes the profile across the app and stays in Sample mode. **Enabled commands** shows the phrases for that profile, including number ranges. Use **Scripts** to enable or disable commands. Each Console row keeps the profile that was active when the phrase was heard.

Vosk uses a vocabulary built from enabled commands. It can return **Unrecognized speech** for words it cannot identify, including commands from another profile. For example, the default Desktop profile recognizes “Pause” and “Take screenshot” while Gaming also recognizes “Quick save” and “Quick load”. Check the list before changing microphones or models.

## Choose a microphone

Open **Microphone** in the bottom bar, select an input and press **Use microphone**. **System default** uses the operating system's default input when listening starts. A specific choice stays on this device across profiles and restarts. Switching while listening briefly restarts capture. If you paused listening, it stays paused.

Use **Refresh** after connecting a headset. On Windows, **Show all audio drivers** reveals alternative inputs when the same hardware appears through several drivers. If an input cannot capture 16 kHz mono audio, try the named DirectSound input or the system default.

If a selected input is unavailable, reconnect it and retry or choose another input. VoiceControl won't deliberately switch to the default on failure. Devices with identical names on the same driver are numbered in the order reported by the driver. Check the selection if you rearrange identical devices.

## Show commands over a game

Choose **Overlay** in the bottom bar. Select a screen corner and adjust **Size** (75–200%) and **Duration** (1–15 seconds, including the fade). The defaults are 100% and four seconds. **Preview overlay** shows an example with these settings without running Lua. Turn on **Show command overlay** for spoken matches. The overlay starts off. Its settings stay on this device and apply across profiles.

Each match shows the current mode, script name, matched phrase and any numeric arguments on the primary display. Leading conversation is omitted. The card scales to fit the available screen space. A new match replaces the previous one and restarts the timer. At the default duration, the card stays fully visible for 1.5 seconds and fades over 2.5 seconds. Extra time extends the fully visible part. The card confirms recognition only. It cannot verify that the game accepted the action.

On Windows the overlay ignores clicks and leaves keyboard focus in the game. Use windowed or borderless mode if exclusive fullscreen hides the overlay. Other desktop environments may restrict placement or topmost windows.

## Scripts and profiles

All profiles share one library. Enable scripts separately for each profile. New scripts start disabled. Editing a shared script changes it for every profile. Save before closing. Use English words and placeholders such as `{slot:1-10}`. A placeholder without a range accepts 0–99. Access the number as `args.slot` in Lua.

**Profiles → Allow words before commands in all profiles** is on by default. “This is quick save” matches “Quick save”. The longest complete command at the end wins. Extra words after the command prevent a match. Leading words include negations, so “don't quick save” also matches. Turn this off to require the whole phrase. The five-second limit includes the lead-in.

Gaming starts with **Quick Save** (F5), **Quick Load** (F9), **Pause** (Escape) and **Take Screenshot**. Desktop starts with **Take Screenshot** and **Pause** bound to the keyboard Pause key (F15 on macOS). Say “Pause” to send that key to the focused app. VoiceControl keeps listening. Change `binding_pause_key` in **Bindings** for a different shortcut.

Say **“Take screenshot”** in **Live actions** to save a timestamped PNG such as `VoiceControl 2026-12-13 18-22-07-1234567.png` on your Desktop. The bundled script calls `screenshot()` with no arguments. Sample mode, previews, dry runs and agent checks never capture the screen. Anything visible on that display may appear in the picture. Your Desktop may sync to cloud storage through your OS settings.

- Windows captures the display containing the foreground app. Try borderless windowed mode if an exclusive fullscreen game produces a black image.
- macOS captures the main display and may ask for Screen Recording permission.
- Linux captures the display under the pointer in an X11 session with XRandR 1.5. Wayland capture is unavailable.

The 0.8.2 upgrade adds the command once to Gaming and Desktop. It leaves custom profiles and existing commands with the same name, phrase or filename alone. You can turn it off in **Scripts** for each profile.

Upgrading from 0.4 adds Pause once to Gaming and Desktop, leaving custom profiles unchanged. An existing Pause command, `pause.lua` file or `binding_pause_key` binding takes precedence. You can disable or delete the starter script.

Terminate this app and Lock this device start disabled. Terminate requests a normal close of the focused app with Alt+F4 or Command+Q. Lock uses the Windows session API, Control+Command+Q on macOS, or Super+L on Linux. Shortcuts depend on desktop configuration.

### Script files and permissions

**Scripts → Open scripts folder** opens the default Documents/VoiceControlScripts directory or the folder chosen in **Profiles → Change folder**. Give a coding agent that folder. Each startup refreshes its AGENTS.md with the Lua API and instructions for reading, editing and checking the library. Use **Reload** to read agent edits while running. Keep filenames stable to preserve assignments. External edits revoke launch permission. If Documents is cloud-synced, choose a local folder to keep your script files out of that service.

The **Lua guide** lists keys and functions. Use `tap("Down", 2)`, `delay(300)`, `hold("Space", 500)` or `chord("Ctrl", "S")`. A script with **Allow program launch** can call `run("notepad.exe", "notes.txt")`. Terminal commands use explicit programs and arguments, for example `run("cmd.exe", "/c", "dir")` on Windows. The app does not capture output or wait for the launched program. Enable this only for trusted scripts. Anyone audible to the microphone can trigger active commands.

### Longer macros

The five-second maximum applies to speech. For a macro, 256 actions and 30 seconds are suggested targets. Longer sequences run in batches. A later error cannot undo earlier actions. Preview lists the first 256 actions and counts the rest. Use **Cancel** for a dry run or **Pause listening** for a voice macro.

## Bindings and portable profiles

On **Profiles**, choose **Clone**, enter a name and select **Create copy**. The copy starts inactive and shares the Lua files. It has its own enabled scripts and binding overrides. Inherited bindings keep following the shared defaults.

![Cloning the Gaming profile and managing Desktop](screenshots/profiles.png)

**Delete** asks for confirmation, then removes the selected profile file and its overrides. Shared scripts stay in the library. Deleting the active profile pauses listening and selects the first remaining profile. The last profile cannot be deleted.

Set a shared default in **Bindings**, then select a game profile, check its override, enter a value and save. Use `tap(binding_quick_save_key)` for a single key. Use `sequence(binding_open_save_menu)` for sequences such as `Escape, 300ms, Down, Down, Enter`. Sequences accept chords like `Ctrl+S`. Number, boolean and text bindings are also available directly as Lua globals.

Choose **Profiles → Export ZIP** for any profile to package its enabled scripts and all effective binding values. The archive is unencrypted. Review text values and scripts before sharing. **Import profile** creates an inactive profile. Review the imported commands and grant program launch separately if needed. If a binding name has a conflicting type, the import is rejected. Models and external programs are installed separately.

## Set up a game with a coding agent

Save unfinished edits and choose **Sample mode**. Open **Agents** and launch [Codex CLI](https://developers.openai.com/codex/cli/) or [Claude Code](https://code.claude.com/docs/en/quickstart) in the configured scripts folder. Install and sign in to your preferred CLI separately. Choose **Check again** after installation. If the installer changed your PATH, restart VoiceControl. On Linux, use a terminal that supports launching a command, such as GNOME Terminal, Konsole or xterm.

![Agents tab with CLI launchers, example prompts and the restart button](screenshots/agents.png)

**New to voice commands?** Copy the first prompt and paste it into the agent's terminal. You can also type “Help me get started.” The guide asks the agent to find out which game you play, suggest a few phrases for actions in that game and wait for your choices. You don't need to know the keys or write Lua.

If you already know what you want, describe it directly. Each **Copy** button includes instructions to read the folder guide, validate the proposed commands and leave the changes for you to apply. For example, try this request.

> I'm playing Dishonored. Create and select a profile with just Quick Save and Quick Load. Check my game settings for remapped keys, reuse existing scripts and validate both key plans. Show me the results and leave the files for me to apply.

After reviewing the agent's work, choose **Changes detected · Restart to apply** in the status bar. VoiceControl checks the saved files before restarting. Fix errors or save pending edits first. The restart clears Console history and retains the listening mode and paused state. Reverting the edits, a successful manual reload or an explicit agent reload clears the notice.

Voice recognition stays local. External coding agents may send files to their providers. Review their permissions and the changes they make, especially before selecting Live actions. VoiceControl creates a [Claude instructions file](https://code.claude.com/docs/en/memory) importing `AGENTS.md` only when `CLAUDE.md` is absent.

### Files and validation

| File in your scripts folder | Purpose |
|---|---|
| `profiles.json` | Edit the selected profile, shared binding definitions and the mapping of profile names to filenames. |
| `profiles/gaming.json` | Each registered profile has its own file listing enabled Lua filenames and binding overrides. Omitted values inherit the shared defaults. |
| `app-state.json` | Read the last loaded configuration, including all available scripts and each profile's effective values and their sources. The app generates this file. |
| `agent-request.json` and `agent-result.json` | Submit one request at a time and wait for a reply with the matching unique ID. |

The first successful upgrade from version 1 saves the original index as `profiles.json.v1.bak`. Version 2 loads only the profile files registered in the index. Keep the backup until you have verified the migration.

Use the [agent guide](../Assets/ScriptGuide.md) for examples. A `state` request refreshes the snapshot directly from the running app. A `validate` request checks the proposed files without applying them. Each phrase check can target a different profile by name, so one request can verify that the same phrase produces F5 in one game and F6 in another. A `reload` request repeats the checks and applies the library only if they all pass. None of these requests sends keys or launches programs. If the app is closed, the guide includes an offline verification command. A zero exit code means the checks passed.

Saved edits also take effect on startup or manual **Reload** independently of these requests. Fix or revert failed edits. Only give trusted people or tools write access to this folder. It holds scripts, binding values, profile selections and the latest explicit test phrases and plans. These files can sync if your Documents folder uses a cloud service. Keep secrets out of bindings and test requests.

## Model selection and benchmarking

With no speech models installed, VoiceControl opens **Models** and highlights **Vosk Small**. Choose **Download & use** to begin. Nothing downloads automatically. After setup, the app opens **Scripts** or, in Sample mode, **Console**.

Vosk Small and LGraph use CPU recognition with a phrase vocabulary. Whisper Tiny.en and Base.en support CPU or accelerated processing. Choose a device, then **Use model** to change live recognition. **Benchmark** tests the chosen combination without making it active. Download the model first. Results persist locally. See [benchmark methodology](wiki/Benchmarks.md).

Device settings, local script IDs and permissions, a profile cache, model files and measurements live under the platform's local application data directory in `VoiceControlData`. On Windows this is `%LOCALAPPDATA%\VoiceControlData`. Set `VOICECONTROL_HOME` to isolate application data. The scripts and profiles folder is configured independently.

## Diagnosing a listening problem

Open **Console**, check **Verbose log**, and wait for **Listening** before speaking. Console uses Sample mode, so no commands execute. Changing the checkbox briefly restarts an active listener. Logging stays on across tabs until unchecked or the app closes. A new session starts with logging off. **Clear** clears the on-screen history only.

Use **Open logs** to see the local diagnostics, including after a restart. On Windows the default folder is `%LOCALAPPDATA%\VoiceControlData\logs`. The desktop log records model and mode changes, recognition outcomes, console updates, benchmarks, process exits and retries. The listener log records capture health every five seconds, queue drops, rejected clips, decode timing and resource use. Both use UTC timestamps and process IDs. Each file rolls over at about 2 MiB and retains one previous copy.

The logs exclude recordings, spoken text, script bodies, binding values, device names, raw native output and exception messages. They include system versions, error codes, managed method names and speech activity timing. They stay on the device. If a failure happens, note the approximate time and keep both logs. Review them before sharing.

An unexpected listener exit leaves the window open. The app attempts one automatic restart. A second unexpected exit within a minute pauses listening. Use **Retry listening** or select another model. The interrupted clip is discarded.
