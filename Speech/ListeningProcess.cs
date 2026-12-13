using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace VoiceControl;

// The microphone, VAD and decoder live together. Only vocabulary goes in and
// recognition events come out. The desktop alone matches commands and runs Lua.
internal static class ListeningProcess
{
    internal record Options(string Model, bool Gpu, string[] Vocabulary, bool Sample, bool Verbose, Microphone? Microphone);
    internal record Message(string Kind, string Value);
    static readonly UTF8Encoding Utf8 = new(false);

    public static int Worker()
    {
        if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        Console.InputEncoding = Console.OutputEncoding = Utf8;
        static void Send(string kind, string value) => Console.WriteLine(JsonSerializer.Serialize(new Message(kind, value)));
        using var stop = new CancellationTokenSource();
        try
        {
            var options = JsonSerializer.Deserialize<Options>(Console.ReadLine() ?? "")!;
            var model = SpeechModel.Catalog.Single(m => m.Id == options.Model);
            if (options.Verbose) DiagnosticLog.Start(listener: true);
            DiagnosticLog.Write($"init model={model.Id} gpu={options.Gpu} sample={options.Sample} vocabulary={options.Vocabulary.Length}");
            // EOF also closes the microphone if the desktop goes away unexpectedly.
            var ready = new SemaphoreSlim(0, 1);
            var reader = new Thread(() =>
            {
                try
                {
                    while (Console.ReadLine() == "ready") ready.Release();
                }
                catch (Exception ex) { DiagnosticLog.Failure("control", ex); }
                finally
                {
                    try { stop.Cancel(); } catch (ObjectDisposedException) { }
                }
            }) { IsBackground = true };
            reader.Start();
            Task Heard(string text)
            {
                Send("heard", text);
                return options.Sample ? Task.CompletedTask : ready.WaitAsync(stop.Token);
            }
            Listener.CaptureAudio(model, options.Gpu, options.Vocabulary, text => Send("status", text), Heard,
                stop.Token, options.Sample ? reason => Send("reject", reason) : null, options.Microphone).GetAwaiter().GetResult();
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 0; }
        catch (Exception ex)
        {
            DiagnosticLog.Failure("capture", ex);
            try { Send("error", ex.Message); } catch (IOException) { }
            return 1;
        }
        finally { DiagnosticLog.Stop(); }
    }

    static ProcessStartInfo StartInfo(string command = "--listen")
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8
        };
        if (Path.GetFileNameWithoutExtension(info.FileName) == "dotnet")
            info.ArgumentList.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
        info.ArgumentList.Add(command);
        return info;
    }

    internal static async Task<InputDevice[]> ListInputs(CancellationToken token)
    {
        using var child = Process.Start(StartInfo("--microphones")) ?? throw new IOException("Cannot list microphones.");
        child.StandardInput.Close();
        var drain = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var output = child.StandardOutput.ReadToEndAsync();
        try
        {
            await child.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);
            await drain;
            if (child.ExitCode != 0) throw new IOException("Cannot list microphones. Check your audio settings.");
            return JsonSerializer.Deserialize<InputDevice[]>(await output) ?? [];
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    public static async Task Run(SpeechModel model, bool gpu, CommandSet commands, Action<string> status,
        Func<Invocation, CancellationToken, Task>? execute, CancellationToken token, Action<Recognition>? sample,
        Microphone? microphone)
    {
        var options = new Options(model.Id, gpu, commands.Vocabulary.ToArray(), sample != null, DiagnosticLog.Enabled, microphone);
        var config = JsonSerializer.Serialize(options);
        long? previousFailure = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            using var child = Process.Start(StartInfo()) ?? throw new InvalidOperationException("Cannot start listener.");
            DiagnosticLog.Write($"started listener={child.Id} model={model.Id} gpu={gpu} sample={options.Sample}");
            // Native libraries can print diagnostics. Drain without storing potentially sensitive text.
            var drain = child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            try
            {
                await child.StandardInput.WriteLineAsync(config).WaitAsync(token);
                while (await child.StandardOutput.ReadLineAsync().WaitAsync(token) is string line)
                {
                    token.ThrowIfCancellationRequested();
                    var message = JsonSerializer.Deserialize<Message>(line) ?? throw new InvalidDataException("Invalid listener response.");
                    switch (message.Kind)
                    {
                        case "status":
                            status(message.Value);
                            DiagnosticLog.Health("listener ready");
                            break;
                        case "error":
                            throw new InvalidOperationException(message.Value);
                        case "reject":
                            sample?.Invoke(new(DateTimeOffset.Now, "", null, message.Value));
                            break;
                        case "heard":
                            var match = commands.Match(message.Value);
                            DiagnosticLog.Write($"recognition matched={match != null} arguments={match?.Arguments.Count ?? 0}");
                            if (sample == null) status((match == null ? "No match  ·  " : "Matched  ·  ") + message.Value);
                            try { await Listener.Dispatch(new(DateTimeOffset.Now, message.Value, match), sample, execute, token); }
                            catch (Exception ex) when (!token.IsCancellationRequested)
                            {
                                DiagnosticLog.Failure("dispatch", ex);
                                status(ex.Message);
                            }
                            // The worker discards queued speech after a macro, as before.
                            if (sample == null) await child.StandardInput.WriteLineAsync("ready");
                            break;
                        default: throw new InvalidDataException("Unknown listener response.");
                    }
                }
            }
            catch (IOException ex) { DiagnosticLog.Failure("pipe", ex); }
            finally
            {
                try { child.StandardInput.Close(); } catch (IOException) { }
                try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
                catch (TimeoutException)
                {
                    DiagnosticLog.Write($"listener={child.Id} shutdown timeout");
                    try { child.Kill(); } catch (InvalidOperationException) { }
                    await child.WaitForExitAsync();
                }
                await drain;
                DiagnosticLog.Write($"listener={child.Id} exit=0x{child.ExitCode:X8} cancelled={token.IsCancellationRequested}");
            }
            token.ThrowIfCancellationRequested();
            string error = $"Listener exited (0x{child.ExitCode:X8}).";
            if (previousFailure is long when && Stopwatch.GetElapsedTime(when) < TimeSpan.FromMinutes(1))
                throw new InvalidOperationException($"{error} Listening paused. Retry or select another model.");
            previousFailure = Stopwatch.GetTimestamp();
            status($"{error} Restarting…");
            sample?.Invoke(new(DateTimeOffset.Now, "", null, "Listener interrupted · restarting"));
            await Task.Delay(750, token);
        }
    }
}
