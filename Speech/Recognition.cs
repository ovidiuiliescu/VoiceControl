using System.Text.Json;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace VoiceControl;

public interface IDecoder : IAsyncDisposable
{
    Task<string> Decode(float[] samples, CancellationToken token);

    static IDecoder Open(SpeechModel model, string path, CommandSet commands, bool gpu = false) =>
        Open(model, path, commands.Vocabulary, gpu);

    internal static IDecoder Open(SpeechModel model, string path, IReadOnlyCollection<string> vocabulary, bool gpu) =>
        model.IsVosk ? new VoskDecoder(path, vocabulary) : new WhisperDecoder(path, gpu);
}

sealed class VoskDecoder : IDecoder
{
    readonly Vosk.Model model;
    readonly Vosk.VoskRecognizer recognizer;
    public VoskDecoder(string path, IReadOnlyCollection<string> vocabulary)
    {
        Vosk.Vosk.SetLogLevel(-1);
        model = new(path);
        try
        {
            recognizer = vocabulary.Count == 1
                ? new(model, 16000)
                : new(model, 16000, JsonSerializer.Serialize(vocabulary));
        }
        catch { model.Dispose(); throw; }
    }

    public Task<string> Decode(float[] samples, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pcm = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++)
            pcm[i] = (short)(Math.Clamp(samples[i], -1, 1) * 32767);
        recognizer.Reset();
        recognizer.AcceptWaveform(pcm, pcm.Length);
        using var result = JsonDocument.Parse(recognizer.FinalResult());
        return Task.FromResult(result.RootElement.GetProperty("text").GetString() ?? "");
    }

    public ValueTask DisposeAsync()
    {
        recognizer.Dispose();
        model.Dispose();
        return ValueTask.CompletedTask;
    }
}

sealed class WhisperDecoder : IDecoder
{
    readonly WhisperFactory factory;
    readonly WhisperProcessor processor;
    public WhisperDecoder(string path, bool gpu)
    {
        // The native runtime is fixed after first use. Both modes can use the Vulkan
        // build, but the context must explicitly opt in to accelerated processing.
        RuntimeOptions.RuntimeLibraryOrder = OperatingSystem.IsMacOS() ? [RuntimeLibrary.Cpu]
            : [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu];
        var options = WhisperFactoryOptions.Default;
        options.UseGpu = gpu;
        factory = WhisperFactory.FromPath(path, options);
        try
        {
            if (gpu && !OperatingSystem.IsMacOS() && RuntimeOptions.LoadedLibrary != RuntimeLibrary.Vulkan)
                throw new InvalidOperationException("Vulkan unavailable. Select CPU or update your graphics driver.");
            processor = factory.CreateBuilder().WithLanguage("en").WithThreads(2)
                .WithNoContext().WithSingleSegment().WithTemperature(0).Build();
        }
        catch { factory.Dispose(); throw; }
    }

    public async Task<string> Decode(float[] samples, CancellationToken token)
    {
        var segments = new List<string>();
        await foreach (var segment in processor.ProcessAsync(samples, token))
            segments.Add(segment.Text.Trim());
        return string.Join(" ", segments);
    }

    public async ValueTask DisposeAsync()
    {
        // Cancelling the transcript enumerator can return before the native decode has stopped.
        // The model must stay alive until the processor has joined that work.
        await processor.DisposeAsync().ConfigureAwait(false);
        factory.Dispose();
    }
}
