# Writing VoiceControl scripts

VoiceControl listens locally for short English voice commands and runs Lua keyboard macros in the focused app. This folder contains a shared library. Each profile enables its own selection. VoiceControl refreshes this guide every startup. Keep your own notes in a different file.

## Help someone get started

Assume the player can describe what they want to do in the game and may never have written code. Ask one short question at a time. Use their words for actions and explain any unfamiliar term. Handle the files, keys and Lua yourself.

1. If they say “help me get started” or want game commands without naming a game, ask **“Which game would you like to control with your voice?”** Wait for their answer. The active profile alone does not tell you what they want to play. Skip this question when the game is already clear or the request is about desktop controls.
2. Once you know the game, ask what they often do or find awkward to reach. Help them choose by offering **three to five commands specific to that game**. Pair each short spoken phrase with what it would do. Use the existing profile and check the game's actual controls. Distinguish commands they already have from new ideas. If a shortcut is uncertain, explain how to find it in the game's controls menu. Never invent a key or promise that a menu sequence works in every game state.
3. Ask **“Which of these would you like to try first? You can also describe your own.”** Wait for their choice before editing. Offer to start with one simple, reversible action. If they already gave a clear request, go straight to it. Do not add extra commands or switch profiles just because you suggested them.
4. Set up and validate their choices using the steps below. Tell them the exact phrase to say, the expected result and which profile to select. Explain how to apply the saved changes and try the phrase in **Console → Sample mode** without sending keys. A successful key plan does not prove that the game accepted it.
5. After setup, offer one relevant follow-up, such as **“Would you like to add another command or change what you say for this one?”** Respect a request to stop or keep the setup minimal.

For example, if a player tells you their farming game has a map, a journal and a tool wheel, ask “Would you like to say ‘Open map’ to see the valley, ‘Show journal’ to review quests, or ‘Choose tool’ to open the tool wheel? Which would help most?” Tailor the suggestions to the game they actually name.

## Inspect the loaded library

On Windows PowerShell, read UTF-8 files explicitly, for example `Get-Content -Raw -Encoding UTF8 AGENTS.md`.

Read `app-state.json` first. VoiceControl generates this snapshot. Leave it untouched. Check `updatedAtUtc` and `loaded`. A saved snapshot can outlive the app. For a fresh reply from a running instance, write `{"id":"read-001","action":"state"}` to `agent-request.json` with a unique ID. Wait for the matching `agent-result.json` and read `state`. This works even if the files contain pending or invalid edits.

- `activeProfile` identifies the loaded selection. Look up **each target profile by its own name** under `profiles`. Its `file` points to the editable JSON, `enabledScripts` lists the enabled filenames and `bindings` gives every effective value, type and source (`default` or `override`).
- The top-level `scripts` catalog maps each loaded Lua filename to its display name and phrase. Read the actual Lua files before editing. The examples below illustrate the format. Check the real names and values in this folder.
- Compare the snapshot with the editable files before making changes. Preserve unrelated work. If `loaded` is false, repair the saved files and validate them before requesting a reload.

## Configure one or more games

1. Read `profiles.json`. Keep version 2. This index contains `activeProfile`, shared `bindings` and a `profiles` map from profile names to filenames inside `profiles/`. For a new game, create a unique file such as `profiles/example-game.json` and register `"Example Game": "example-game.json"` in the map. Use letters A–Z, digits, hyphens and underscores before the lowercase `.json` extension. The app ignores unregistered files. Keep each existing filename stable.
2. Each profile file contains the complete list of enabled script filenames and only that game's binding overrides. For example, the **entire** contents of `profiles/example-game.json` could be

```json
{
  "scripts": ["quick-save.lua", "quick-load.lua"],
  "bindings": {"binding_quick_save_key": "F5", "binding_quick_load_key": "F9"}
}
```

3. Reuse shared scripts where possible. If missing, create the requested Lua commands in the root of this folder. For quick save and quick load, use `tap(binding_quick_save_key)` and `tap(binding_quick_load_key)` with declared bindings. Check local game configuration for remapped keys when available. Otherwise verify defaults using a reliable controls reference. Do not edit the game.
4. An omitted override inherits the default. Declare new variables in the index's shared `bindings`, e.g. `"binding_menu_delay": {"type":"Number","default":"300"}`. Types are Key, Sequence, Text, Number and Boolean. All values are JSON strings, including numbers and true/false. A sequence can be empty to skip it. Select a profile by setting `activeProfile` to its exact name only when the user asks to switch or says they are playing it now.
5. Verify the proposed library before applying it. Write a UTF-8 `agent-request.json`, preferably by renaming a complete temporary file. Choose a fresh ID for every request. Send one request at a time. Adapt these checks to real profiles, filenames, phrases and expected plans.

```json
{
  "id": "test-001",
  "action": "validate",
  "checks": [
    {"profile": "Example Game", "phrase": "Quick save", "script": "quick-save.lua", "expect": "F5"},
    {"profile": "Example Game", "phrase": "Quick load", "script": "quick-load.lua", "expect": "F9"},
    {"profile": "Another Game", "phrase": "Quick save", "script": "quick-save.lua", "expect": "F6"}
  ]
}
```

6. Wait for a matching ID in `agent-result.json`. Inspect `ok`, `profiles` and each check's `profile`, `script`, `arguments` and `plan`. A check may omit `script` or `expect` to inspect the result first. Missing check profiles inherit the top-level request `profile`, then the saved active selection. Validation checks all profiles for invalid scripts, bindings and conflicts. Only explicit checks evaluate Lua, without sending keys, locking or launching programs. Keep the batch short. Validation describes saved edits and leaves the loaded library unchanged.
7. By default, leave validated edits on disk for the user to apply with **Changes detected · Restart to apply**. Tell them what changed and which checks passed. The running app keeps its loaded configuration until restart or reload. If the user explicitly requests immediate reload, send the same checks with a fresh ID and `"action":"reload"`. All checks must pass. Confirm `ok`, `applied`, `activeProfile` and the per-profile results. Testing a profile does not select it. Never grant program launch or enable Live actions.
8. If no matching reply arrives in ten seconds, check that VoiceControl is running and using this folder. Retry once with a fresh ID. If closed, write a validate request and run `{{verify}}` from this folder (prefix with `&` in PowerShell). Offline checks use default leading-word matching and no program-launch permissions. Startup and manual **Scripts → Reload** read saved files independently. Fix or undo unsuccessful edits before leaving them on disk.

## Create or edit a command

Use one UTF-8 `.lua` file per command directly in this folder. The first two lines must be the name and spoken pattern, in this order. The remaining lines are the Lua body. For example, `choose-slot.lua` can contain

```lua
-- @name Choose save slot
-- @phrase Choose slot {slot:1-10}
-- Assumes the slot list opens with slot one highlighted.
sequence(binding_open_save_menu)
tap("Down", args.slot - 1)
delay(150)
tap("Enter")
sequence(binding_close_save_menu)
```

- Keep the existing filename when editing. A new file starts disabled unless listed in a profile. Only edit this folder's scripts, profile files, index and agent request. Leave the app's private settings alone.
- Use a descriptive name up to 54 characters. Keep the phrase under five seconds, up to 200 characters and 20 space-separated words. Use English letters and at least one literal word. By default, VoiceControl recognizes the longest complete command at the end of the utterance. Do not write a wildcard in the pattern. Profiles can disable leading words for the whole app. Avoid collisions with other commands.
- Use distinct lowercase placeholder names starting with a letter. Digits and underscores may follow. `{slot:1-10}` accepts 1 through 10, and `{count}` accepts 0 through 99. The script receives integers as `args.slot` and `args.count`. Multiple placeholders are supported. Keep the total expanded vocabulary within 2,000 phrases per profile.
- Branch on the global `platform` string, exactly `"Windows"`, `"macOS"` or `"Linux"`. Meta is the Windows, Command or Super key respectively. Prefer the standard close shortcut to terminating a process forcibly.
- Use the target profile's bindings in `app-state.json` for game controls. They are injected for each invocation from the active profile in **Bindings**. The user can set a shared default and a per-profile override. Assignments in Lua do not persist. Use `tap(binding_quick_save_key)` for a key or `sequence(binding_open_save_menu)` for a sequence. Numbers and booleans are native Lua values. Keys, sequences and text are strings.
- External edits revoke launch permission. Do not send live input when testing.
- **Console** enters sample mode and shows recognition and arguments without invoking Lua. **Dry run** evaluates the editor's Lua and shows the actions without executing them. Verify boundary values and the exact menu sequence before live use.

## Lua API

MoonSharp evaluates each body once in a fresh environment with basic, math, string and table functions. Use local variables, conditionals and bounded loops. Actions execute in order in batches. A later error cannot undo earlier actions. There is no direct OS, filesystem, network or module access. No function can inspect the game's state.

- `tap("Down", 2)` presses a key twice. Count defaults to 1 and accepts nonnegative integers. Each press lasts 50 ms.
- `delay(300)` waits a nonnegative whole number of milliseconds. Allow extra time for menu transitions.
- `hold("Space", 700)` holds a key for a positive whole number of milliseconds, then releases it.
- `chord("Ctrl", "Shift", "S")` presses 1–6 distinct keys together and releases in reverse order. Key actions include a 60 ms gap.
- `sequence(binding_open_save_menu)` plays a comma-separated list such as `Escape, 300ms, Down, Down, Enter`. Use `+` for simultaneous keys, as in `Ctrl+S`. An empty sequence does nothing.
- `screenshot()` saves a timestamped PNG to the Desktop in Live actions. It takes no arguments and returns no pixels or path. Reuse `take-screenshot.lua` for “Take screenshot”. Verify with the expected plan `Save screenshot to Desktop`. Windows captures the foreground display, macOS the main display and Linux/X11 the display under the pointer.
- `lock_windows()` requests a Windows session lock and ends the sequence. Use it only in the Windows branch of a requested device lock command.
- `run("notepad.exe", "notes.txt")` launches a program with up to 31 separate string arguments. It does not wait or capture output. Use only if requested. The user must enable **Allow program launch** for that script. Commands requiring a shell need an explicit shell executable. Never interpolate untrusted text into shell commands.

Key names are case insensitive. Use A–Z, 0–9, F1–F12, Escape, Pause, Enter, Tab, Space, Backspace, Delete, Left, Right, Up, Down, Home, End, PageUp, PageDown, Ctrl, Shift, Alt or Meta.

The bundled `pause.lua` listens for “Pause” and calls `tap(binding_pause_key)`. Gaming uses Escape by default. Desktop overrides it with the keyboard Pause key (F15 on macOS). Check the target profile before enabling the script. This command leaves the listener running. Use `delay(ms)` to wait inside a macro.

Aim for fewer than 256 actions and 30 seconds for easy testing. Longer scripts are supported. Preview displays the first 256 actions and counts the rest. Pause listening to cancel a live sequence. The five-second limit applies only to speech.
