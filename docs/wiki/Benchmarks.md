# Device benchmarks

The Models page tests a selected model and device in a fresh worker process. Pause the live listener and release its model before starting that worker. This isolates process measurements from UI rendering, any previously loaded recognition backend and the last model's native memory pools. Restore the user's prior listening state afterwards.

## Workload

Load the model, decode one warm-up clip, then replay both bundled recordings of “Save to slot five” ten times each. The benchmark uses the same slot template and decoder as normal recognition. The average is elapsed time divided by 20. Decode time excludes microphone capture, the end-of-speech pause, startup and Lua execution. The worker never sends input.

This is sustained recognition load. Idle listening primarily runs the speech detector. Match counts describe this fixed workload only. Use the [larger replay suite](../../tests/voice-samples/README.md) to assess false triggers, different slots and speech segmentation.

## Counters

- CPU is process CPU time divided by elapsed time and logical processor count. RAM is the highest sampled working set during the timed run.
- Windows PDH reports the worker's busiest GPU engine at each sample. Report the mean of those percentages and peak dedicated and shared GPU memory. Sample about every 100 ms. A brief peak can fall between samples.
- Shared GPU allocations can use system memory. Keep the memory columns separate. A missing process instance or unsupported platform yields an unavailable reading.
- Results are local to the device and persist by model, backend and recording set. Changing either bundled clip requires a new result key because speech duration affects decode time. Older measurements remain in settings and are excluded from the current comparison. Repeat measurements after changing drivers, power mode or competing workloads.
