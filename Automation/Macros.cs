using System.Diagnostics;
using MoonSharp.Interpreter;

namespace VoiceControl;

public abstract record Step;
public sealed record Keys(string[] Names, long Hold) : Step;
public sealed record Wait(long Milliseconds) : Step;
public sealed record Launch(string Program, string[] Arguments) : Step;
public sealed record LockWindows : Step;
public sealed record Screenshot : Step;

public static class Macros
{
    static Script Sandbox() => new(CoreModules.Basic | CoreModules.Math | CoreModules.String | CoreModules.Table);
    public static void Validate(string source) => Sandbox().LoadString(source);

    public static IEnumerable<Step> Plan(Invocation command, CancellationToken token = default,
        IReadOnlyDictionary<string, object>? bindings = null)
    {
        var script = Sandbox();
        foreach (var (name, value) in bindings ?? ScriptBinding.Defaults().ToDictionary(b => b.Name, b => b.Parse(b.Default)))
            script.Globals[name] = value;
        script.Globals["platform"] = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
        var args = new Table(script);
        foreach (var (key, value) in command.Arguments) args[key] = value;
        script.Globals["args"] = args;
        List<(Step Action, long Count)> batch = [];
        void Press(string[] names, long ms, long count = 1)
        {
            Keyboard.ValidateChord(names);
            batch.Add((new Keys(names, ms), count));
        }
        static long Number(DynValue value, int min)
        {
            if (value.Type != DataType.Number || value.Number < min || value.Number % 1 != 0 || value.Number >= long.MaxValue)
                throw new ScriptRuntimeException($"Expected a whole number of at least {min}.");
            return (long)value.Number;
        }
        static string Text(DynValue value) => value.Type == DataType.String && value.String.Length <= 4096
            ? value.String : throw new ScriptRuntimeException("Expected a short string.");
        void Register(string name, Action<CallbackArguments> function) =>
            script.Globals[name] = DynValue.NewCallback((_, a) => { function(a); return DynValue.Nil; });

        Register("tap", a =>
        {
            var key = Text(a[0]);
            Press([key], 50, a.Count == 1 ? 1 : Number(a[1], 0));
        });
        Register("delay", a => batch.Add((new Wait(Number(a[0], 0)), 1)));
        Register("hold", a => Press([Text(a[0])], Number(a[1], 1)));
        Register("chord", a => Press(Enumerable.Range(0, a.Count).Select(i => Text(a[i])).ToArray(), 50));
        Register("sequence", a =>
        {
            if (a[0].Type != DataType.String) throw new ScriptRuntimeException("Expected a sequence binding.");
            foreach (var step in ScriptBinding.Sequence(a[0].String))
            {
                token.ThrowIfCancellationRequested();
                batch.Add((step, 1));
            }
        });
        Register("screenshot", a =>
        {
            if (a.Count != 0) throw new ScriptRuntimeException("screenshot() saves to the Desktop and takes no arguments.");
            batch.Add((new Screenshot(), 1));
        });
        Register("lock_windows", _ =>
        {
            if (!OperatingSystem.IsWindows()) throw new ScriptRuntimeException("lock_windows requires Windows.");
            batch.Add((new LockWindows(), 1));
        });
        Register("run", a =>
        {
            if (!command.Script.AllowRun) throw new ScriptRuntimeException("Enable program launch for this script first.");
            if (a.Count is < 1 or > 32) throw new ScriptRuntimeException("Specify a program and up to 31 arguments.");
            batch.Add((new Launch(Text(a[0]), Enumerable.Range(1, a.Count - 1).Select(i => Text(a[i])).ToArray()), 1));
        });

        var coroutine = script.CreateCoroutine(script.LoadString(command.Script.Lua)).Coroutine;
        // Yield regularly even for compute-only loops. Only one slice of actions is buffered.
        coroutine.AutoYieldCounter = 8192;
        do
        {
            token.ThrowIfCancellationRequested();
            coroutine.Resume();
            foreach (var (action, count) in batch)
                for (long i = 0; i < count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    yield return action;
                    if (action is LockWindows) yield break;
                }
            batch.Clear();
        } while (coroutine.State != CoroutineState.Dead);
    }

    public static string Describe(IEnumerable<Step> steps)
    {
        var preview = new List<string>();
        long count = 0;
        foreach (var step in steps)
        {
            count++;
            if (count <= 256) preview.Add(DescribeStep(step));
        }
        if (count > preview.Count) preview.Add($"… {count:N0} actions in total");
        return string.Join("  →  ", preview);
    }

    static string DescribeStep(Step s) => s switch
    {
        Keys k => string.Join("+", k.Names) + (k.Hold == 50 ? "" : $" ({k.Hold} ms)"),
        Wait w => $"{w.Milliseconds} ms",
        LockWindows => "Lock Windows session",
        Screenshot => "Save screenshot to Desktop",
        Launch launch => $"Run {launch.Program} {string.Join(" ", launch.Arguments)}",
        _ => ""
    };

    static async Task Delay(long ms, CancellationToken token)
    {
        while (ms > 0)
        {
            int part = (int)Math.Min(int.MaxValue, ms);
            await Task.Delay(part, token);
            ms -= part;
        }
    }

    public static async Task Execute(IEnumerable<Step> steps, CancellationToken token)
    {
        Keyboard? keyboard = null;
        try
        {
            foreach (var step in steps)
            {
                token.ThrowIfCancellationRequested();
                switch (step)
                {
                    case Screenshot:
                        ScreenCapture.SaveToDesktop(token);
                        break;
                    case LockWindows:
                        Keyboard.LockSession();
                        return;
                    case Wait delay:
                        await Delay(delay.Milliseconds, token);
                        break;
                    case Launch launch:
                        var info = new ProcessStartInfo(launch.Program) { UseShellExecute = false };
                        foreach (var argument in launch.Arguments) info.ArgumentList.Add(argument);
                        Process.Start(info)?.Dispose();
                        break;
                    case Keys keys:
                        keyboard ??= new Keyboard();
                        int pressed = 0;
                        try
                        {
                            foreach (string key in keys.Names)
                            {
                                token.ThrowIfCancellationRequested();
                                keyboard!.Send(key, true);
                                pressed++;
                            }
                            await Delay(keys.Hold, token);
                        }
                        finally
                        {
                            while (pressed > 0) keyboard!.Send(keys.Names[--pressed], false);
                        }
                        await Task.Delay(60, token);
                        break;
                }
            }
        }
        finally { keyboard?.Dispose(); }
    }
}
