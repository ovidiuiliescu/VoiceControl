# Testing VoiceControl

Run these commands from the repository root with PowerShell and the .NET 10 SDK. See the [architecture wiki](../docs/wiki/Home.md) for the boundaries between recognition, matching and execution.

## Regression suite

Run `./test.ps1` with PowerShell and .NET 10. After package restore the default suite needs no model, microphone or network. It runs `dotnet test VoiceControl.sln -c Release`, the Replay checks and the headless Layout workflows. Tests use isolated data, simulated model downloads, real bundled benchmark clips and a test decoder. Layout screenshots go under `bin`.

## Windows installer

Run `./pack.ps1`, then `./tests/Installer.ps1` in 64-bit PowerShell on a Windows test account with the Visual C++ 2022 x64 runtime and the Vosk Small test cache already present. The opt-in test installs the unsigned setup file silently into a unique directory, temporarily creates real user shortcuts and an uninstall entry, checks them, runs the installed Vosk benchmark and uninstalls. It refuses to overwrite an existing installation or shortcuts. Logs and isolated test data remain under `bin/setup-test-*`. It does not exercise interactive dialogs, prerequisite installation or upgrades.

With VoiceControl closed, add `-CheckWindow` to open the installed desktop app paused in Sample mode. This also verifies loading an isolated profile and closing the main window cleanly.

## Speech and hardware

Run `./test.ps1 -DownloadModels` for Vosk Small and Whisper Tiny in the test cache, then `./test.ps1 -Speech` to reuse them. You can also specify `-VoskPath` and `-WhisperPath`. Add `-Gpu` for Whisper interruption and benchmark tests with acceleration. Add `-Microphone` to open the default microphone. Combining both also tests model switching and listening recovery after benchmark cancellation. No test injects keys or runs a Lua-requested program.

To replay speech, pass the extracted Vosk directory or a Whisper model file named as in the catalog to `tests/Replay`. See [voice samples](voice-samples/README.md).

For an optional hardware check, set `VOICECONTROL_HOME` to the isolated test directory with Vosk Small installed. Run `dotnet run -c Release --project tests/Layout -- --microphones` to list inputs. Pass `--check-source INDEX` instead to open that input in Sample mode and immediately close it. The default tests simulate device discovery and switching.

## Agent edits and restart

The default suite also runs `--restart-test` with an isolated library and a second headless process. For a real agent trial, run `dotnet run -c Release --project tests/Layout -- --watch-trial`. Point an agent at the printed folder. Ask it to create and select Star Orchard with only Quick Save (F5) and Open star map (new Key binding `binding_star_map_key`, default M, override F8). Have it validate both phrases in a single request without reloading. The test clicks restart and verifies the replacement process loads that profile in Sample mode.

## Screenshots and overlay

Run `dotnet run -c Release --project tests/Layout -- --screenshots` from the repository root to refresh the README images in `docs/screenshots`. This renders the app with an isolated example profile and simulated transcripts, without using the microphone.

Run `dotnet run -c Release --project tests/Layout -- --overlay-smoke` on an interactive desktop for a visible overlay test. Leave focus unchanged during the test. On Windows it checks rendering, pointer passthrough and foreground focus.
