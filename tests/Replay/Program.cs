using System.Text.Json;
using NAudio.Wave;
using VoiceControl;

if (args is ["--listen"]) { App.Main(args); return Environment.ExitCode; }

var save = new ScriptEntry(Guid.NewGuid(), "Save", "Save to slot {slot:1-10}", "");
var commands = new CommandSet([save], allowLeadingWords: false);
void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
}

Check(commands.Match("Save to slot 5.")?.Arguments["slot"] == 5, "numeric slot");
Check(commands.Match("save to slot eleven") == null, "range");
Check(commands.Match("don't save to slot five") == null, "negative");
Check(commands.Match("save to slot five then exit") == null, "suffix");
var settings = Settings.Defaults();
var starters = new CommandSet(settings.Scripts);
Check(settings.AllowLeadingWords && starters.Match("this is quick save")?.Script.Name == "Quick Save", "optional prefix");
Check(starters.Match("don't quick save") != null && starters.Match("quick save later") == null, "end anchored");
Check(starters.Match("notquick save") == null, "word boundary");
Check(new CommandSet([save]).Match("please save to slot five")?.Arguments["slot"] == 5, "prefix and argument");
Check(new CommandSet([save]).Match("please save to slot eleven") == null, "prefix and range");
Check(new CommandSet([.. settings.Scripts, save with { Pattern = "save" }])
    .Match("hey quick save")?.Script.Name == "Quick Save", "longest suffix");
Check(Macros.Describe(Macros.Plan(starters.Match("quick save")!)) == "F5", "quick save");
Check(Macros.Describe(Macros.Plan(starters.Match("quick load")!)) == "F9", "quick load");
Check(Macros.Describe(Macros.Plan(starters.Match("terminate this app")!)) ==
    (OperatingSystem.IsMacOS() ? "Meta+Q" : "Alt+F4"), "quit");
Check(Macros.Describe(Macros.Plan(starters.Match("lock this device")!)) ==
    (OperatingSystem.IsWindows() ? "Lock Windows session" : OperatingSystem.IsMacOS() ? "Ctrl+Meta+Q" : "Meta+L"), "lock");
var saveSet = new CommandSet([Settings.SlotExample()]);
var invocation = saveSet.Match("save to slot five")!;
var plan = Macros.Plan(invocation);
Check(string.Join(" ", plan.OfType<Keys>().SelectMany(k => k.Names)) ==
    "Escape Down Down Enter Down Down Down Down Enter Escape Escape", "save sequence");
Check(Macros.Plan(saveSet.Match("save to slot one")!).OfType<Keys>().Count() == 7, "slot one");
var values = settings.ResolveBindings();
values["binding_open_save_menu"] = "Ctrl+S, 250ms";
values["binding_close_save_menu"] = "";
Check(Macros.Describe(Macros.Plan(saveSet.Match("save to slot one")!, bindings: values)) ==
    "Ctrl+S  →  250 ms  →  Enter", "menu sequence override");
Check(new CommandSet(settings.Scripts.Where(s => settings.Current.Enabled.Contains(s.Id)))
    .Match("terminate this app") == null, "inactive command");
var two = new CommandSet([save with { Pattern = "move {x:1-3} left {y:1-5}" }]);
Check(two.Match("move two left 4")?.Arguments["y"] == 4, "multiple placeholders");
foreach (var code in new[] { "run('test')", "tap('unknown')", "delay(-1)", "os.execute('test')" })
{
    bool blocked = false;
    try { Macros.Plan(new(save with { Lua = code }, [])).ToList(); }
    catch (Exception) { blocked = true; }
    Check(blocked, $"should block {code}");
}
var longMacro = new Invocation(save with { Lua = "for i=1,20000 do delay(60000) end tap('X', 350) hold('Y', 70000)" }, []);
Check(Macros.Plan(longMacro).Count() == 20351, "long macro");
using (var cancel = new CancellationTokenSource(100))
{
    try { Macros.Plan(new(save with { Lua = "while true do end" }, []), cancel.Token).ToList(); throw new Exception("infinite loop"); }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
}
using (var cancel = new CancellationTokenSource(100))
{
    try { await Macros.Execute([new Wait(60000)], cancel.Token); throw new Exception("uncancelled delay"); }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
}
Check(Macros.Plan(new(save with { AllowRun = true, Lua = "run('test', 'hello world')" }, [])).Single()
    is Launch { Program: "test", Arguments: ["hello world"] }, "program arguments");
try { _ = new CommandSet([save, save]); throw new Exception("accepted duplicate"); }
catch (FormatException) { }
var boundary = new Segmenter();
for (int i = 0; i < 180; i++) Check(boundary.Push(new float[512], 1) == null, "long speech");
for (int i = 0; i < 10; i++) Check(boundary.Push(new float[512], 0) == null, "long tail");
for (int i = 0; i < 156; i++) boundary.Push(new float[512], 1);
for (int i = 0; i < 9; i++) boundary.Push(new float[512], 0);
Check(boundary.Push(new float[512], 0) is { Length: 80000 }, "boundary recovery");
Console.WriteLine("Core checks passed.");
if (args.Length == 0) return 0;
if (args[0] is "--download-small" or "--download-tiny")
{
    var download = SpeechModel.Catalog.Single(m => m.Id ==
        (args[0] == "--download-small" ? "vosk-model-small-en-us-0.15" : "tiny.en.bin"));
    await download.Install(new Progress<double>(), CancellationToken.None);
    Console.WriteLine(download.Title + " installed.");
    return 0;
}
if (args[0] == "--check-device")
{
    using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    bool started = false;
    try
    {
        await new Listener().Listen(SpeechModel.Catalog[0], false, saveSet, _ =>
        {
            started = true;
            cancel.Cancel();
        }, (_, _) => throw new Exception("Unexpected action"), cancel.Token);
    }
    catch (OperationCanceledException) when (started) { }
    Check(started, "microphone startup");
    Console.WriteLine("Default input opened and closed.");
    return 0;
}

var root = args.ElementAtOrDefault(1) ?? "tests/voice-samples";
bool prefixReplay = Path.GetFileName(Path.TrimEndingDirectorySeparator(root)) == "leading-words";
if (prefixReplay) commands = new CommandSet(settings.Scripts.Where(s => settings.Current.Enabled.Contains(s.Id)));
var model = SpeechModel.Catalog.Single(m => m.Id == Path.GetFileName(Path.TrimEndingDirectorySeparator(args[0])));
if (args.ElementAtOrDefault(1) == "--console-stress")
{
    await using var vosk = IDecoder.Open(model, args[0], starters);
    using var wav = new WaveFileReader("tests/leading-words/bryce-quick-save.wav");
    var speech = new float[wav.SampleCount];
    wav.ToSampleProvider().Read(speech, 0, speech.Length);
    int rows = 0;
    var random = new Random(91);
    for (int i = 0; i < 160; i++)
    {
        var noise = new float[(13 + i % 60) * 512];
        for (int n = 0; n < noise.Length; n++) noise[n] = (random.NextSingle() - .5f) * .03f;
        var clip = (i % 5) switch
        {
            0 => speech,
            1 => noise,
            2 => new float[13 * 512],
            3 => speech[..Math.Min(speech.Length, noise.Length)],
            _ => new float[80000]
        };
        if (i % 10 == 0) Console.WriteLine($"Console replay {i}, {clip.Length} samples");
        var text = await vosk.Decode(clip, default);
        await Listener.Dispatch(new(DateTimeOffset.Now, text, starters.Match(text)), _ => rows++,
            (_, _) => throw new Exception("Console evaluated Lua"), default);
        if (i % 17 == 0) { GC.Collect(); GC.WaitForPendingFinalizers(); }
    }
    Check(rows == 160, "console stress");
    Console.WriteLine("Console stress passed.");
    return 0;
}
if (args.ElementAtOrDefault(1) == "--interrupt")
{
    using var wav = new WaveFileReader(Path.Combine(AppContext.BaseDirectory, "Assets", "bryce.wav"));
    var speech = new float[wav.SampleCount];
    wav.ToSampleProvider().Read(speech, 0, speech.Length);
    foreach (var gpu in args.Contains("--cpu-only") ? new[] { false } : new[] { false, true })
    {
        foreach (var delay in new[] { 10, 50, 100, 200 })
        {
            Console.WriteLine($"Interrupting {model.Title}, GPU={gpu} after {delay}ms.");
            await using var running = IDecoder.Open(model, args[0], commands, gpu);
            using var stop = new CancellationTokenSource(delay);
            try { await running.Decode(speech, stop.Token); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }
    return 0;
}
if (args.ElementAtOrDefault(1) is "gpu" or "cpu")
{
    var measurement = await Benchmark.Measure(model, args[0], args[1] == "gpu");
    Console.WriteLine(measurement);
    Check(measurement.Count == 20 && measurement.Correct == 20, "Expected 20 successful benchmark decodes.");
    return 0;
}
using var gate = new SpeechGate();
await using var decoder = IDecoder.Open(model, args[0], commands);
int wrong = 0, missed = 0, falseTriggers = 0, correct = 0, rejected = 0;
foreach (var line in File.ReadLines(Path.Combine(root, "samples.jsonl")))
{
    using var row = JsonDocument.Parse(line);
    var file = row.RootElement.GetProperty("file").GetString()!;
    var expected = row.RootElement.GetProperty("expected");
    string? target = expected.ValueKind == JsonValueKind.Null ? null :
        expected.GetProperty("command").GetString() switch
        {
            "save-to-slot" => $"Save {expected.GetProperty("args").GetProperty("slot").GetInt32()}",
            "quick-save" => "Quick Save",
            "pause" => "Pause",
            _ => throw new InvalidDataException($"Unsupported command in {file}")
        };
    using var wav = new WaveFileReader(Path.Combine(root, file));
    var stream = wav.ToSampleProvider();
    gate.Reset();
    var segmenter = new Segmenter();
    List<string> results = [];
    List<string> heard = [];
    for (int pad = 0; pad < 14;)
    {
        var block = new float[SpeechGate.Block];
        if (stream.Read(block, 0, block.Length) == 0) pad++;
        var clip = segmenter.Push(block, gate.Probability(block));
        if (clip == null) continue;
        var text = await decoder.Decode(clip, CancellationToken.None);
        heard.Add(text);
        await Listener.Dispatch(new(DateTimeOffset.Now, text, commands.Match(text)), result =>
        {
            if (result.Match is { } hit)
                results.Add(hit.Arguments.TryGetValue("slot", out var n) ? $"{hit.Script.Name} {n}" : hit.Script.Name);
        }, (_, _) => throw new Exception("Sample mode called Lua."), default);
    }
    if (target == null && results.Count == 0) { rejected++; continue; }
    if (results.Count == 1 && results[0] == target) { correct++; continue; }
    if (target == null) falseTriggers++;
    else if (results.Count == 0) missed++;
    else wrong++;
    Console.WriteLine($"{file} expected {target ?? "rejection"} heard [{string.Join(" | ", heard)}]");
}
Console.WriteLine($"{model.Title} | correct {correct}, missed {missed}, wrong {wrong}, false triggers {falseTriggers}, rejected {rejected}");
return wrong + missed + falseTriggers == 0 ? 0 : 1;
