using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.ML.OnnxRuntime;
using PortAudioSharp;

namespace VoiceControl;

// Silero v5 uses 32 ms blocks at 16 kHz, the previous 64 samples and recurrent state.
public sealed class SpeechGate : IDisposable
{
    public const int Block = 512;
    readonly InferenceSession session;
    readonly RunOptions run = new();
    readonly float[] input = new float[64 + Block], state = new float[256];
    readonly OrtValue[] values;
    readonly string[] inputNames = ["input", "state", "sr"], outputNames = ["output", "stateN"];

    public SpeechGate()
    {
        using var options = new SessionOptions { InterOpNumThreads = 1, IntraOpNumThreads = 1 };
        session = new(Path.Combine(AppContext.BaseDirectory, "Assets", "silero.onnx"), options);
        values = [OrtValue.CreateTensorValueFromMemory(input, [1, input.Length]),
            OrtValue.CreateTensorValueFromMemory(state, [2, 1, 128]),
            OrtValue.CreateTensorValueFromMemory(new long[] { 16000 }, Array.Empty<long>())];
    }

    public float Probability(float[] frame)
    {
        frame.CopyTo(input, 64);
        using var outputs = session.Run(run, inputNames, values, outputNames);
        outputs[1].GetTensorDataAsSpan<float>().CopyTo(state);
        frame.AsSpan(Block - 64).CopyTo(input);
        return outputs[0].GetTensorDataAsSpan<float>()[0];
    }
    public void Reset() { Array.Clear(input); Array.Clear(state); }
    public void Dispose()
    {
        foreach (var value in values) value.Dispose();
        session.Dispose();
        run.Dispose();
    }
}

public sealed class Segmenter
{
    public event Action? TooLong;
    // Keep 160 ms of pre-roll. Count the limit from first to last detected speech.
    const int Pre = 5, End = 10, Max = 16000 * 5, Block = SpeechGate.Block;
    readonly Queue<float[]> history = new();
    readonly List<float> audio = new(Max + (Pre + End) * Block);
    int frames, silence;
    bool discarding;
    public void Discard()
    {
        audio.Clear();
        history.Clear();
        silence = frames = 0;
        discarding = true;
    }

    public float[]? Push(float[] frame, float probability)
    {
        bool speech = probability >= (frames == 0 ? .55f : .35f);
        silence = speech ? 0 : silence + 1;
        if (discarding)
        {
            if (silence >= End) discarding = false;
            return null;
        }
        if (frames == 0)
        {
            if (!speech)
            {
                if (history.Count == Pre) history.Dequeue();
                history.Enqueue(frame);
                return null;
            }
            while (history.TryDequeue(out var previous)) audio.AddRange(previous);
        }
        frames++;
        audio.AddRange(frame);
        if ((frames - silence) * Block > Max) { Discard(); TooLong?.Invoke(); return null; }
        if (silence < End) return null;
        int spoken = frames - silence;
        frames = 0;
        // Prefer speech over padding for clips close to the limit.
        int skip = Math.Max(0, audio.Count - (spoken + End) * Block - (Max - spoken * Block));
        var clip = spoken < 3 ? null : audio.GetRange(skip, Math.Min(Max, audio.Count - skip)).ToArray();
        audio.Clear();
        return clip;
    }
}

public sealed record Recognition(DateTimeOffset Time, string Text, Invocation? Match, string? Rejection = null)
{
    public string Arguments => Match == null || Match.Arguments.Count == 0 ? "—"
        : string.Join(", ", Match.Arguments.Select(pair => $"{pair.Key} = {pair.Value}"));
}

public sealed class Listener
{
    public static Task Dispatch(Recognition result, Action<Recognition>? sample,
        Func<Invocation, CancellationToken, Task>? execute, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sample != null)
        {
            sample(result);
            return Task.CompletedTask;
        }
        return result.Match is { } hit && execute != null ? execute(hit, token) : Task.CompletedTask;
    }

    public Task Listen(SpeechModel model, bool gpu, CommandSet commands, Action<string> status,
        Func<Invocation, CancellationToken, Task>? execute, CancellationToken token, Action<Recognition>? sample = null,
        Microphone? microphone = null)
        => ListeningProcess.Run(model, gpu, commands, status, execute, token, sample, microphone);

    internal static async Task CaptureAudio(SpeechModel model, bool gpu, string[] vocabulary, Action<string> status,
        Func<string, Task> transcript, CancellationToken token, Action<string>? rejection, Microphone? microphone)
    {
        await using var decoder = IDecoder.Open(model, model.Location, vocabulary, gpu);
        DiagnosticLog.Health("decoder opened");
        using var gate = new SpeechGate();
        DiagnosticLog.Write("speech gate opened");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var frames = Channel.CreateBounded<float[]>(32);
        var clips = Channel.CreateBounded<float[]>(rejection == null ? 1 : 5);
        int overflow = 0;
        PortAudio.Initialize();
        try
        {
            int device = Microphones.Resolve(microphone);
            var info = PortAudio.GetDeviceInfo(device);
            var parameters = new StreamParameters { device = device, channelCount = 1,
                sampleFormat = SampleFormat.Float32, suggestedLatency = info.defaultLowInputLatency };
            long lastFrame = Stopwatch.GetTimestamp();
            StreamCallbackResult Read(IntPtr input, IntPtr output, uint count, ref StreamCallbackTimeInfo time,
                StreamCallbackFlags flags, IntPtr data)
            {
                if (input == IntPtr.Zero || count != SpeechGate.Block || flags != 0)
                {
                    Interlocked.Exchange(ref overflow, 1);
                    return StreamCallbackResult.Continue;
                }
                Volatile.Write(ref lastFrame, Stopwatch.GetTimestamp());
                var block = new float[SpeechGate.Block];
                Marshal.Copy(input, block, 0, block.Length);
                if (!frames.Writer.TryWrite(block)) Interlocked.Exchange(ref overflow, 1);
                return StreamCallbackResult.Continue;
            }
            using var stream = new PortAudioSharp.Stream(parameters, null, 16000, SpeechGate.Block,
                StreamFlags.NoFlag, Read, null);
            stream.Start();
            // Some drivers simply stop invoking the callback when an input is unplugged.
            Volatile.Write(ref lastFrame, Stopwatch.GetTimestamp());
            using var watchdog = new Timer(_ =>
            {
                if (Stopwatch.GetElapsedTime(Volatile.Read(ref lastFrame)).TotalSeconds > 6)
                    frames.Writer.TryComplete(new InvalidOperationException(
                        "Microphone stopped responding. Reconnect it or select another input under Microphone."));
            }, null, 3000, 3000);
            DiagnosticLog.Write($"mic started deviceIndex={device} rate=16000 block={SpeechGate.Block}");
            status($"Listening  ·  {info.name}");
            var segmenter = new Segmenter();
            segmenter.TooLong += () =>
            {
                DiagnosticLog.Write("rejected over five seconds");
                rejection?.Invoke("Over five seconds");
            };
            async Task Capture()
            {
                long health = Stopwatch.GetTimestamp();
                int received = 0, speech = 0, dropped = 0;
                await foreach (var block in frames.Reader.ReadAllAsync(stop.Token))
                {
                    if (Interlocked.Exchange(ref overflow, 0) != 0)
                    {
                        while (frames.Reader.TryRead(out _)) { }
                        dropped++;
                        DiagnosticLog.Write("audio discontinuity, discarding through silence");
                        segmenter.Discard();
                        gate.Reset();
                        continue;
                    }
                    var probability = gate.Probability(block);
                    if (DiagnosticLog.Enabled)
                    {
                        received++;
                        if (probability >= .55f) speech++;
                        if (Stopwatch.GetElapsedTime(health).TotalSeconds >= 5)
                        {
                            DiagnosticLog.Health($"capture frames={received} voiced={speech} discontinuities={dropped} queued={clips.Reader.Count}");
                            received = speech = dropped = 0;
                            health = Stopwatch.GetTimestamp();
                        }
                    }
                    var clip = segmenter.Push(block, probability);
                    if (clip != null && !clips.Writer.TryWrite(clip))
                    {
                        DiagnosticLog.Write("clip dropped, decoder busy");
                        rejection?.Invoke("Decoder busy");
                    }
                }
            }
            async Task Recognize()
            {
                int count = 0;
                await foreach (var clip in clips.Reader.ReadAllAsync(stop.Token))
                {
                    DiagnosticLog.Write($"decode start id={++count} samples={clip.Length}");
                    var start = Stopwatch.GetTimestamp();
                    var text = await decoder.Decode(clip, stop.Token);
                    DiagnosticLog.Write($"decode end id={count} ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1} empty={string.IsNullOrWhiteSpace(text)}");
                    stop.Token.ThrowIfCancellationRequested();
                    await transcript(text);
                    // Do not play back commands queued during a long macro.
                    if (rejection == null) while (clips.Reader.TryRead(out _)) { }
                }
            }
            var capture = Task.Run(Capture);
            var recognize = Task.Run(Recognize);
            await Task.WhenAny(capture, recognize);
            stop.Cancel();
            await Task.WhenAll(capture, recognize);
        }
        finally
        {
            DiagnosticLog.Write("terminating microphone");
            PortAudio.Terminate();
        }
    }
}
