using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Styling;
using Velopack;
using System.Diagnostics;

namespace VoiceControl;

public sealed class App : Application
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is ["--microphones"])
        {
            Environment.ExitCode = Microphones.Worker();
            return;
        }
        if (args is ["--listen"])
        {
            Environment.ExitCode = ListeningProcess.Worker();
            return;
        }
        if (args is ["--verify-library", var directory])
        {
            try
            {
                var scratch = Settings.Defaults();
                scratch.ScriptDirectory = Path.GetFullPath(directory);
                scratch.Scripts.Clear();
                var result = AgentTools.Respond(scratch, () => false, offline: true).GetAwaiter().GetResult();
                if (!result.Ok) Environment.ExitCode = 1;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
            return;
        }
        if (args is ["--benchmark", var id, var device])
        {
            Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            try
            {
                var model = SpeechModel.Catalog.Single(m => m.Id == id);
                var result = Benchmark.Measure(model, model.Location, device == "gpu",
                    pass => Console.WriteLine($"batch {pass}")).GetAwaiter().GetResult();
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(result));
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
            return;
        }
        VelopackApp.Build().Run();
        using var instance = new Mutex(false, "VoiceControl-91697de6");
        if (!Acquire(instance, args is ["--restart" or "--restart-paused"])) return;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                DiagnosticLog.Failure("desktop unhandled", ex);
        };
        try { AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args); }
        finally { instance.ReleaseMutex(); }
    }

    internal static bool Acquire(Mutex instance, bool restarting)
    {
        try { return instance.WaitOne(restarting ? 30000 : 0); }
        catch (AbandonedMutexException) { return true; }
    }

    internal static void StartReplacement(bool paused)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add(paused ? "--restart-paused" : "--restart");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not restart VoiceControl.");
    }

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(Settings.Load(), desktop.Args is not ["--restart-paused"]);
        base.OnFrameworkInitializationCompleted();
    }
}
