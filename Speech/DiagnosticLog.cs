using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VoiceControl;

// Only structural events and numeric measurements. Never pass recognition text, Lua,
// command values, native stderr, device names, or exception messages to this writer.
internal static class DiagnosticLog
{
    static readonly object Sync = new();
    public static string Folder => Path.Combine(Settings.Home, "logs");
    public const int Limit = 2 * 1024 * 1024;
    static string file = "desktop.log";
    static volatile bool enabled;
    public static bool Enabled => enabled;

    public static void Start(bool listener = false)
    {
        lock (Sync)
        {
            file = listener ? "listener.log" : "desktop.log";
            enabled = true;
            try
            {
                Append($"begin version={typeof(App).Assembly.GetName().Version} os={RuntimeInformation.OSDescription} arch={RuntimeInformation.ProcessArchitecture} runtime={Environment.Version}");
            }
            catch { enabled = false; throw; }
        }
    }

    public static void Stop()
    {
        lock (Sync)
        {
            Write("end");
            enabled = false;
        }
    }

    static void Append(string detail)
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, file);
        if (File.Exists(path) && new FileInfo(path).Length >= Limit)
            File.Move(path, path + ".previous", true);
        File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} pid={Environment.ProcessId} thread={Environment.CurrentManagedThreadId} {detail}\n");
    }

    public static void Write(string detail)
    {
        if (!enabled) return;
        lock (Sync)
        {
            if (!enabled) return;
            try { Append(detail); }
            // A viewer may temporarily hold an exclusive lock. Try again on the next event.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static void Failure(string stage, Exception ex)
    {
        if (!enabled) return;
        IEnumerable<Exception> errors = ex is AggregateException aggregate ? aggregate.Flatten().InnerExceptions : [ex];
        foreach (var error in errors)
        {
            var methods = new StackTrace(error, false).GetFrames().Take(14).Select(f => f.GetMethod())
                .Select(m => $"{m?.DeclaringType?.FullName}.{m?.Name}");
            Write($"{stage} exception={error.GetType().FullName} code=0x{error.HResult:X8} stack={string.Join(" <- ", methods)}");
        }
    }

    public static void Health(string state)
    {
        if (!enabled) return;
        try
        {
            using var self = Process.GetCurrentProcess();
            Write($"{state} workingSet={self.WorkingSet64} managed={GC.GetTotalMemory(false)} cpuMs={self.TotalProcessorTime.TotalMilliseconds:F0} gc={GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}");
        }
        catch (Exception ex) { Failure("health", ex); }
    }
}
