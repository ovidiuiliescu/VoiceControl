using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.Wave;

namespace VoiceControl;

public sealed record BenchmarkResult(bool Gpu, double Milliseconds, int Correct, int Count,
    double CpuPercent, double RamMiB, double? GpuPercent, double? VramMiB, double? SharedMiB);

public static class Benchmark
{
    public const int Passes = 10;

    // Keep measurements from different sets of recordings separate.
    public static string ResultKey(SpeechModel model, bool gpu) =>
        $"{model.Id}/{(gpu ? "gpu" : "cpu")}/bryce-ljspeech-v1";

    public static async Task<BenchmarkResult> Run(SpeechModel model, bool gpu, CancellationToken token,
        IProgress<int>? progress = null)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8
        };
        if (Path.GetFileNameWithoutExtension(info.FileName) == "dotnet")
            info.ArgumentList.Add(typeof(App).Assembly.Location);
        info.ArgumentList.Add("--benchmark");
        info.ArgumentList.Add(model.Id);
        info.ArgumentList.Add(gpu ? "gpu" : "cpu");
        using var process = Process.Start(info)!;
        DiagnosticLog.Write($"benchmark worker={process.Id}");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        using var shutdown = timeout.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
        });
        var stderr = process.StandardError.ReadToEndAsync();
        string result = "";
        while (await process.StandardOutput.ReadLineAsync() is string line)
        {
            if (line.StartsWith("batch ") && int.TryParse(line.AsSpan(6), out int pass)) progress?.Report(pass);
            else if (!string.IsNullOrWhiteSpace(line)) result = line.Trim();
        }
        await process.WaitForExitAsync();
        DiagnosticLog.Write($"benchmark worker={process.Id} exit=0x{process.ExitCode:X8}");
        token.ThrowIfCancellationRequested();
        if (timeout.IsCancellationRequested) throw new TimeoutException("Benchmark timed out.");
        if (process.ExitCode != 0 || result == "")
            throw new InvalidOperationException((await stderr).Split('\n').LastOrDefault(s => !string.IsNullOrWhiteSpace(s))
                ?? $"Benchmark worker exited with code 0x{process.ExitCode:X8}. Check the model and graphics driver.");
        return JsonSerializer.Deserialize<BenchmarkResult>(result) ?? throw new InvalidDataException("Invalid result.");
    }

    public static async Task<BenchmarkResult> Measure(SpeechModel model, string path, bool gpu, Action<int>? progress = null)
    {
        if (gpu && model.IsVosk) throw new NotSupportedException("Vosk supports CPU only.");
        var commands = new CommandSet([Settings.SlotExample()]);
        await using var decoder = IDecoder.Open(model, path, commands, gpu);
        return await Measure(decoder, commands, gpu, progress);
    }

    internal static async Task<BenchmarkResult> Measure(IDecoder decoder, CommandSet commands, bool gpu, Action<int>? progress)
    {
        var clips = new[] { "bryce", "ljspeech" }.Select(name =>
        {
            using var wav = new WaveFileReader(Path.Combine(AppContext.BaseDirectory, "Assets", name + ".wav"));
            var samples = new float[wav.SampleCount];
            wav.ToSampleProvider().Read(samples, 0, samples.Length);
            return samples;
        }).ToArray();
        await decoder.Decode(clips[0], CancellationToken.None);
        using var self = Process.GetCurrentProcess();
        using var meter = new GpuMeter();
        long peak = self.WorkingSet64;
        var start = self.TotalProcessorTime;
        var elapsed = Stopwatch.StartNew();
        using var done = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            try
            {
                while (await timer.WaitForNextTickAsync(done.Token))
                {
                    self.Refresh();
                    peak = Math.Max(peak, self.WorkingSet64);
                    meter.Sample();
                }
            }
            catch (OperationCanceledException) { }
        });
        int count = 0, correct = 0;
        try
        {
            for (int pass = 1; pass <= Passes; pass++)
            {
                foreach (var clip in clips)
                {
                    string text = await decoder.Decode(clip, CancellationToken.None);
                    if (commands.Match(text)?.Arguments["slot"] == 5) correct++;
                    count++;
                }
                progress?.Invoke(pass);
            }
        }
        finally
        {
            elapsed.Stop();
            done.Cancel();
            await sampler;
        }
        self.Refresh();
        var cpu = (self.TotalProcessorTime - start).TotalSeconds / elapsed.Elapsed.TotalSeconds / Environment.ProcessorCount;
        peak = Math.Max(peak, self.WorkingSet64);
        return new(gpu, elapsed.Elapsed.TotalMilliseconds / count, correct, count,
            cpu * 100, peak / 1048576d, meter.Usage, meter.Dedicated, meter.Shared);
    }
}

// Read only this worker's WDDM counters. Missing counter sets are unknown, never estimated as zero.
sealed class GpuMeter : IDisposable
{
    const uint DoubleFormat = 0x200;
    readonly string prefix = $"pid_{Environment.ProcessId}_";
    readonly nint query, engine, dedicated, shared;
    double? vram, sharedRam;
    int samples;
    double total;

    public GpuMeter()
    {
        if (!OperatingSystem.IsWindows() || PdhOpenQueryW(null, 0, out query) != 0) return;
        PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out engine);
        PdhAddEnglishCounterW(query, @"\GPU Process Memory(*)\Dedicated Usage", 0, out dedicated);
        PdhAddEnglishCounterW(query, @"\GPU Process Memory(*)\Shared Usage", 0, out shared);
        PdhCollectQueryData(query);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CounterItem { public nint Name; public uint Status; public double Value; }

    double? Read(nint counter, bool max)
    {
        if (counter == 0) return null;
        uint size = 0;
        PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref size, out _, 0);
        if (size == 0) return null;
        var data = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, DoubleFormat, ref size, out var count, data) != 0) return null;
            double? result = null;
            for (int i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<CounterItem>(data + i * Marshal.SizeOf<CounterItem>());
                if (item.Status > 1 || Marshal.PtrToStringUni(item.Name)?.StartsWith(prefix, StringComparison.Ordinal) != true) continue;
                result = max ? Math.Max(result ?? 0, item.Value) : (result ?? 0) + item.Value;
            }
            return result;
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    public void Sample()
    {
        if (query == 0 || PdhCollectQueryData(query) != 0) return;
        if (Read(engine, true) is double usage) { total += usage; samples++; }
        if (Read(dedicated, false) is double d) vram = Math.Max(vram ?? 0, d);
        if (Read(shared, false) is double s) sharedRam = Math.Max(sharedRam ?? 0, s);
    }

    public double? Usage => samples == 0 ? null : total / samples;
    public double? Dedicated => vram / 1048576;
    public double? Shared => sharedRam / 1048576;
    public void Dispose() { if (query != 0) PdhCloseQuery(query); }

    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? src, nint user, out nint query);
    [DllImport("pdh", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(nint query, string path, nint user, out nint counter);
    [DllImport("pdh")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh")] static extern uint PdhCloseQuery(nint query);
    [DllImport("pdh")] static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint size, out uint count, nint buffer);
}
