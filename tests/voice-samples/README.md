# Voice fixtures

Each line of [samples.jsonl](samples.jsonl) is one UTF-8 JSON object. The path is relative to the manifest. Each WAV contains one utterance in mono, signed 16-bit PCM at 16 kHz. Keep leading and trailing silence short. Use a unique speaker alias and a separate file for each take.

```json
{"file":"speaker-a/save-5.wav","source":"human","speaker":"speaker-a","language":"en-US","transcript":"Save to slot five.","expected":{"command":"save-to-slot","args":{"slot":5}}}
{"file":"speaker-a/no.wav","source":"human","speaker":"speaker-a","language":"en-US","transcript":"Don't save to slot five.","expected":null}
```

The transcript describes what was said. The expectation describes what the app should do. Use null for rejections, including clips over five seconds. The initial benchmark enables only the English save command for slots 1 through 10. Extend the comparator when adding a new command type.

## Fixture sources and regeneration

The 46 synthetic WAVs use the [public-domain Bryce and LJSpeech medium voices](https://brycebeattie.com/files/tts/) with local Piper synthesis. See the [audio license and model cards](Voice-Samples-LICENSE.txt). Only the two `save-5.wav` clips and their license ship with the app. No speech synthesis tools or voice weights are required to run the app or tests.

To regenerate these clips, run the following in a disposable Python 3.12 environment from the repository root.

```sh
python -m pip install piper-tts==1.3.0 onnxruntime==1.22.1 numpy==2.2.6 scipy==1.15.3
python tests/voice-samples/generate.py
```

The [generator](generate.py) downloads two pinned voice models and checks their SHA-256 hashes in `bin/tts`. Synthesis uses the local manifests in order. It shortens long pauses in the over-five-second examples so that they exercise the speech limit as single utterances. Compare the output under `bin/tts/generated` with the corresponding paths under `tests` before copying it over. Generation can vary by platform. Rerun `./test.ps1 -Speech` after replacing fixtures and update the benchmark key if either bundled WAV changes.

Synthetic clips test repeatability. Measure real-world performance separately on held-out recordings, including background speech, game audio and easily confused numbers. Only contribute recordings intended for repository distribution and document their permissions. For private recordings, place another manifest and its WAVs outside the checkout and pass its path as the second argument.

## Vocabulary experiment

Extract [Vosk Small English 0.15](https://alphacephei.com/vosk/models/vosk-model-small-en-us-0.15.zip) outside the source tree. Run from the repository root with .NET 10.

```sh
dotnet run -c Release --project tests/VoiceComparison -- /path/to/vosk-model-small-en-us-0.15
```

This standalone experiment compares open transcription, restricted vocabulary and expanded vocabulary on the same input. It uses whole WAVs, skips clips over five seconds, and exits nonzero on any expanded-vocabulary mismatch. The other modes are diagnostic. It never uses the microphone or executes actions.

## Application replay

```sh
dotnet run -c Release --project tests/Replay -- /path/to/vosk-model-small-en-us-0.15
dotnet run -c Release --project tests/Replay -- /path/to/tiny.en.bin /path/to/fixture-directory
```

Replay uses the application's speech gate, segmentation, CPU decoder and matcher. The optional second argument is a directory containing samples.jsonl. Pass `cpu` or `gpu` instead to time the two bundled benchmark clips. Running without arguments tests templates, duration boundaries and Lua plans without external models. The separate `--download-small` and `--check-device` options install the small model and briefly open the default microphone respectively.

The original slot fixtures exercise strict matching so that negated commands remain negatives. To test the default leading-words setting, pass `tests/leading-words` as the second argument. These clips use the same two offline English voices to exercise “This is quick save” and the one-word “Pause” with the Gaming profile's vocabulary.

Run `dotnet run -c Release --project tests/Layout -- /path/to/vosk-model-small-en-us-0.15 --console-replay` to test Console through profile changes, simulated microphone changes, library reload and a fresh window loaded from disk. [The profile-switch manifest](../profile-switch/samples.jsonl) uses Bryce and LJSpeech for all six starter phrases and reuses the Pause recordings. Each expected command is a Lua filename without its extension. The isolated Gaming profile enables all six for this test. Desktop enables Pause and Take Screenshot and must reject the rest.

The test replays the ten recordings followed by three more Pause utterances about two seconds apart. The worker keeps the speech gate and segmenter running between utterances and uses the vocabulary supplied by the app. It checks the visible phrases and each result in Sample mode. No physical input or output device is needed and the lock and close scripts never run.

Pass `--console-stress` after the Vosk model directory to repeat short phrases, truncated clips, deterministic noise and silence through the decoder with all starter commands. The headless Layout suite also simulates unexpected listener exits, verifies that Console survives, checks the retry limit and exercises preview acknowledgements. With `-Gpu -Microphone` and Vosk Small in the test cache, the integration suite deliberately stops its own Vosk worker and waits for a new listener before switching to Whisper.

For Whisper cancellation tests, use `dotnet run -c Release --project tests/Replay -- /path/to/tiny.en.bin --interrupt`. This interrupts a prerecorded decode at several points on CPU and GPU. On a Vulkan-capable machine with a microphone, `dotnet run -c Release --project tests/Layout -- /path/to/tiny.en.bin --listener-benchmark` also exercises the Models page in sample mode, cancels a benchmark and verifies listening resumes after CPU and GPU runs.
