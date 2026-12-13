# VoiceControl architecture

The desktop process owns profile selection, command matching and action execution. A supervised local process handles microphone capture and recognition with one selected speech model. Network access is needed for model installation only. No account or inference service is involved.

## Decision record

- **.NET and Avalonia** share the desktop UI and command logic across platforms. Native libraries handle audio, inference and input. Bundle their platform-specific binaries in a self-contained release for each target.
- **Detect speech before decoding.** A small, continuously running Silero VAD gates higher-cost recognition. Keep one selected recognizer warm and bound pending work. Drop an overlong utterance through its following silence so a fragment cannot trigger a command.
- **Separate recognition from permission to execute.** Vosk's phrase list can bias unfamiliar speech toward a valid command. Include plausible alternatives and unknown words in its vocabulary. Range-check numbers independently of the engine. The default matcher accepts the longest complete template ending at the last word. Leading speech can include negations. Strict mode requires the full transcript. Use the same setting for the console, dry runs and live listening.
- **One script library.** Profiles reference scripts by stable ID. A profile changes which commands are eligible without forking their source. Stop in-flight actions when changing the active configuration.
- **Replayable tests.** Store the transcript separately from the expected action. A recognizer can transcribe a negative example perfectly and still cause a false trigger if the matcher accepts a substring. See the [fixture format](../../tests/voice-samples/README.md).

## Runtime boundaries

PortAudio supplies 16 kHz mono frames to a bounded queue. Silero VAD runs on CPU through ONNX Runtime. A separate task decodes completed speech. Discarding incomplete audio on queue overflow avoids treating a fragment as a command. Vosk uses a vocabulary compiled from the active profile. Whisper.net hosts whisper.cpp with independent utterances and a CPU or GPU context.

Input discovery runs on demand in a short-lived process so a stalled audio driver cannot freeze the desktop. PortAudio device indexes can change between runs. The local preference stores a driver name, input name and occurrence for identical names, or follows the system default. The listener resolves the choice at capture startup and reports a missing device instead of silently using another microphone. Device selection stays outside scripts, agent snapshots and portable profiles.

Native capture and recognition can exit outside managed exception handling. Keep both in the same child process so audio stays there. Private standard streams carry the model selection, vocabulary, transcripts, control messages and status. Only the desktop has the active scripts and bindings. For preview and live use, the worker waits for acknowledgement after each transcript and discards clips queued during an action. Closing the pipe stops capture. On unexpected exit the desktop discards the interrupted session and retries once, with a cooldown to avoid restart loops.

Optional session diagnostics keep separate bounded logs for the two processes. Use structured lifecycle events, resource counts, timings, exit codes and error types. Keep microphone data, transcript text, device names, user-defined values, raw native diagnostics and exception messages out of these files. Avoid disk I/O in the real-time audio callback.

The listener owns the decoder and awaits asynchronous disposal before another listener or benchmark starts. Cancelling Whisper's transcript enumeration can return while native inference is still running. Wait for the processor to finish before releasing the model factory.

Sample mode routes recognition events directly to an in-memory console. It never supplies an action callback to the listener. Preview and live modes use the same MoonSharp interpreter. The interpreter yields batches of actions and checks cancellation between slices. This keeps long loops responsive without a duration or step limit. Live actions can have effects before a later step fails. Native input is isolated in the keyboard adapter. Program launches require a per-script grant and use separate arguments. The restricted interpreter is intended for user-authored scripts, not as a security boundary for hostile code.

Screen capture is a dedicated live action. Lua can request one screenshot at a time. The platform adapter selects a display and writes a new PNG to the OS Desktop folder. Lua cannot select a path or read pixels. No shell, clipboard, background polling or program-launch grant is involved. The bundled script captures before its own recognition overlay appears.

The optional overlay is a non-activating desktop window driven by successful matches in all three modes. It displays the expanded matched phrase and arguments without exposing preceding conversation. It reports recognition independently of Lua execution and never changes the input target. Visibility, placement, size and duration are device preferences. Preview and actual matches share the same rendering and timing logic.

## Library and portability

The user-selected scripts folder holds the authoritative Lua source. The first two comment lines contain the name and trigger. Initial migration writes embedded scripts to disk. A filename maps to a stable local ID, and a digest protects against stale editor writes and revokes launch permission after external edits. Reload is explicit so incomplete edits do not change a running profile. The startup guide contains stable instructions. The generated state snapshot carries the changing configuration.

Each listener uses a snapshot of the active profile's typed globals. Shared defaults and per-profile overrides let one script work in several games. A sequence is parsed as data containing key names, chords and waits. It cannot supply executable Lua.

The scripts folder is a trusted configuration interface. The version 2 index in `profiles.json` owns the selection, shared binding definitions and an ordered map of names to files under `profiles/`. Each file holds the profile's enabled scripts and overrides. Explicit registration preserves profile order and keeps backups and drafts out of the library. Migration retains a version 1 backup and publishes the index after writing the profiles. The synchronized digest covers the index and all referenced files. Invalid configuration blocks startup listening until repaired.

The Agents tab starts an installed CLI only on a user click. The scripts folder is the working directory. VoiceControl supplies instructions and a configuration snapshot. Agents operate separately from the speech pipeline and keep their own credentials and permission controls.

The desktop coalesces filesystem events and compares saved scripts and registered profiles with the loaded library off the UI thread. File notifications alone never apply edits or execute Lua. Explicit restart validates the library before handing off to another process. The replacement waits on the desktop's single-instance mutex until the previous listener and window have shut down. Agent requests have a separate debounce so a burst of file writes cannot suppress a validation request.

`app-state.json` represents the last loaded library. It exposes the script catalog and each profile's resolved bindings, including whether each value came from an override. The live state request works without reading proposed edits. Validation reads those edits separately and resolves checks against their named profiles without switching the active game. Permissions, execution mode and machine-specific settings remain local.

An agent can submit a request to check a detached copy of the library, including the combined vocabulary of every profile. Explicit phrase checks use the real matcher and Lua planner with a short cancellation deadline. This path has no action executor. The running app can apply a checked snapshot on its UI thread after checking for changed files, pending edits and active operations. A response distinguishes validation from application. Startup and manual reload read the folder separately so configuration remains usable without an agent. The folder cannot grant process permissions or change the execution mode.

Local clones copy script references and explicit binding overrides. Inherited values keep following the shared defaults. The UI publishes the updated index before deleting an unregistered profile file and checks for external edits before removal. Removing the active profile pauses listening so the next profile cannot unexpectedly execute commands.

Starter migrations are versioned in the local library cache. An upgrade can install a new bundled script once while respecting files, bindings and commands already owned by the user. Later starts preserve deliberate deletions and disabled commands.

Profile ZIPs contain a versioned manifest and numbered Lua files. Export freezes effective values for the chosen profile. Import reads known entries directly, checks command collisions and binding types, then creates an inactive profile with fresh local permissions. Existing defaults and profile names are preserved. Identical unprivileged scripts may be shared. Model binaries, microphone data, local paths from settings and program-launch grants stay outside the archive.

Model downloads are staged under a unique temporary directory and verified against a pinned SHA-256 digest before installation. Keep models separate from the application binaries so updating the app does not replace the user's models or profiles.

[Benchmark design and measurement limits](Benchmarks.md)
