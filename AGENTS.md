# VoiceControl

VoiceControl is a cross-platform .NET desktop utility for hands-free game controls. It turns short, local speech commands into user-defined Lua actions. Keep it responsive alongside a running game.

- Keep voice processing on the device. Never upload audio or record the microphone to disk by default.
- Accept only complete, unambiguous commands from the active profile. Keep the five-second ceiling, numeric bounds, cancellation, and explicit process permission intact.
- Use native libraries behind small interfaces when they improve performance. Keep platform-specific input separate from the UI.
- Exercise changes with the regression suite and replay tests. Isolate both the app data and scripts directories. Tests should never inject real input or launch user programs.
- Keep the wiki in docs/wiki current when architecture or consequential decisions change. Put sample metadata, commands for running tests and operational details in the relevant README.
- Keep model downloads, machine-specific paths, personal recordings and release binaries out of source control. Include deliberate test fixtures with transcripts and expected outcomes.
- Keep sample recognition free of Lua evaluation. Keep exported profiles limited to their enabled scripts and effective binding values. Do not import program-launch grants.
- Lua files, the profiles.json index and its referenced profiles/*.json files are the editing interface. Generate app-state.json from the loaded library. Keep agent verification free of live actions and resolve each check against its target profile. Keep permissions and listening mode local. Update Assets/ScriptGuide.md alongside Lua API or folder protocol changes. This template is separate from the repository's contributor instructions.
