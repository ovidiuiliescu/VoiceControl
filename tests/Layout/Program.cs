using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VoiceControl;
using System.Text.Json;

// Exercise the real child process boundary without loading a model or opening a device.
if (args is ["--microphones"] && Environment.GetEnvironmentVariable("VOICECONTROL_LAYOUT_STUB") == "1")
{
    InputDevice[] sources = [new(0, new("Built-in", "Test"), true), new(4, new("USB headset", "Test"), false)];
    Console.WriteLine(JsonSerializer.Serialize(sources));
    return;
}
if (args is ["--listen"] && Environment.GetEnvironmentVariable("VOICECONTROL_LAYOUT_STUB") == "1")
{
    var config = JsonSerializer.Deserialize<ListeningProcess.Options>(Console.ReadLine()!)!;
    void Send(string kind, string value) =>
        Console.WriteLine(JsonSerializer.Serialize(new ListeningProcess.Message(kind, value)));
    if (Environment.GetEnvironmentVariable("VOICECONTROL_CONSOLE_REPLAY") is { } replayModel)
    {
        await ConsoleReplay.Feed(config, replayModel, Send);
        while (Console.ReadLine() != null) { }
        return;
    }
    if (!config.Sample)
    {
        Send("heard", "quick load");
        if (Console.ReadLine() != "ready") throw new Exception("Expected acknowledgement.");
        Send("heard", "quick save");
        while (Console.ReadLine() != null) { }
        return;
    }
    if (config.Microphone == null)
    {
        Send("status", "Listening · system microphone");
        while (Console.ReadLine() != null) { }
        return;
    }
    if (config.Microphone != new Microphone("USB headset", "Test") ||
        !config.Verbose || !config.Vocabulary.Contains("quick save")) throw new Exception("Invalid listener configuration");
    Send("status", "Listening · test microphone");
    Send("heard", "private transcript quick save");
    if (!File.Exists(Path.Combine(Settings.Home, "retry")))
    {
        File.WriteAllText(Path.Combine(Settings.Home, "retry"), "1");
        Environment.ExitCode = 97;
        return;
    }
    Send("heard", "private second phrase");
    Environment.ExitCode = 98;
    return;
}
if (args.FirstOrDefault() is "--benchmark" or "--verify-library" or "--listen" or "--microphones") { App.Main(args); return; }
if (args is ["--check-source", var inputIndex])
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
    var devices = await ListeningProcess.ListInputs(timeout.Token);
    var selected = devices.Single(d => d.Index == int.Parse(inputIndex)).Source;
    bool ready = false;
    try
    {
        await new Listener().Listen(SpeechModel.Catalog[0], false, new CommandSet([]), text =>
        {
            if (!text.StartsWith("Listening") || !text.EndsWith(selected.Name)) return;
            ready = true;
            timeout.Cancel();
        }, null, timeout.Token, _ => { }, selected);
    }
    catch (OperationCanceledException) when (ready) { }
    if (!ready) throw new Exception("Selected device did not open.");
    Console.WriteLine($"Selected {selected.Host} input opened and closed in Sample mode.");
    return;
}
var scratch = args is ["--restart-paused"] ? Environment.GetEnvironmentVariable("VOICECONTROL_HOME")! :
    Path.GetFullPath(Path.Combine("bin", "layout", Guid.NewGuid().ToString("N")));
Environment.SetEnvironmentVariable("VOICECONTROL_HOME", scratch);
if (args is ["--overlay-smoke"])
{
    AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().SetupWithoutStarting();
    OverlaySmoke.Run();
    return;
}
AppBuilder.Configure<App>().UseSkia().WithInterFont()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();
var settings = Settings.Defaults();
settings.ScriptDirectory = Path.Combine(scratch, "Scripts");
if (args is ["--watch-trial" or "--restart-test" or "--restart-paused"])
{
    AgentTrial.Run(settings, args[0]);
    return;
}
if (args is ["--check-migration", var sourceFolder])
{
    // Work on a private copy and never evaluate the source library's Lua.
    string copy = Directory.CreateDirectory(settings.ScriptDirectory).FullName;
    string index = Path.Combine(copy, "profiles.json");
    File.Copy(Path.Combine(sourceFolder, "profiles.json"), index);
    foreach (var scriptFile in Directory.EnumerateFiles(sourceFolder, "*.lua"))
        File.Copy(scriptFile, Path.Combine(copy, Path.GetFileName(scriptFile)));
    var before = ProfileBundle.Read(copy).Document;
    if (before.Version != 1) throw new Exception("Supply a v1 library.");
    settings.Scripts.Clear();
    settings.Files.Initialize(settings);
    var restoredCopy = Settings.Load();
    var after = ProfileDocument.From(restoredCopy);
    if (restoredCopy.FolderUnavailable || after.ActiveProfile != before.ActiveProfile ||
        !before.Bindings.SequenceEqual(after.Bindings) || !before.Profiles.Keys.SequenceEqual(after.Profiles.Keys) ||
        File.ReadAllText(index + ".v1.bak") != File.ReadAllText(Path.Combine(sourceFolder, "profiles.json")))
        throw new Exception("Migration changed the index or backup.");
    foreach (var (name, spec) in before.Profiles)
    {
        var saved = after.Profiles[name];
        if (!spec.Scripts.Order().SequenceEqual(saved.Scripts.Order()) ||
            !spec.Bindings.OrderBy(b => b.Key).SequenceEqual(saved.Bindings.OrderBy(b => b.Key)))
            throw new Exception("Profile differs after migration.");
    }
    Console.WriteLine($"Verified migrated copy and backup for {after.Profiles.Count} profiles, {after.Bindings.Count} bindings and {restoredCopy.Scripts.Count} scripts.");
    return;
}
if (args is ["--agent-trial", var trial])
{
    settings.ScriptDirectory = Path.GetFullPath(trial);
    if (Directory.Exists(settings.ScriptDirectory)) throw new IOException("Use a new empty trial directory.");
    settings.SampleMode = true;
    settings.Scripts.RemoveRange(0, 2);
    settings.Profiles[0].Enabled.Clear();
    settings.Files.Initialize(settings);
    var instance = new MainWindow(settings);
    instance.Show();
    Console.WriteLine($"Ready in {settings.ScriptDirectory}");
    var end = DateTime.UtcNow.AddMinutes(15);
    do
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(50);
    } while (settings.Current.Name != "Dishonored" && DateTime.UtcNow < end);
    instance.Close();
    if (settings.Current.Name != "Dishonored" || settings.Current.Enabled.Count != 2)
        throw new Exception("Trial did not apply the requested profile.");
    Console.WriteLine("Dishonored activated in isolated library with two scripts.");
    return;
}
settings.Files.Initialize(settings);
if (Directory.GetFiles(settings.ScriptDirectory, "*.lua").Length != 6 ||
    File.ReadAllText(Path.Combine(scratch, "library.json")).Contains("tap("))
    throw new Exception("Expected six external scripts.");
var guide = Path.Combine(settings.ScriptDirectory, "AGENTS.md");
File.WriteAllText(guide, "outdated");
settings = Settings.Load();
if (!File.ReadAllText(guide).Contains("lock_windows()")) throw new Exception("Guide not refreshed.");
if (args is [var voskDirectory, "--console-replay"])
{
    ConsoleReplay.Run(settings, Path.GetFullPath(voskDirectory));
    return;
}
if (args is [var pathToModel, "--listener-benchmark"])
{
    var model = SpeechModel.Catalog.Single(m => m.Id == Path.GetFileName(pathToModel));
    Directory.CreateDirectory(Path.GetDirectoryName(model.Location)!);
    File.Copy(pathToModel, model.Location);
    settings.SampleMode = true;
    var initial = SpeechModel.Catalog[0];
    var initialSource = Path.GetFullPath(Path.Combine("bin", "test-data", "models", initial.Id));
    if (Directory.Exists(initialSource))
    {
        foreach (var file in Directory.EnumerateFiles(initialSource, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(initial.Location, Path.GetRelativePath(initialSource, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
    else settings.ModelId = model.Id;
    var desktop = new MainWindow(settings, true);
    desktop.Show();
    void PumpUntil(Func<bool> done)
    {
        if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return done(); }, 90000))
            throw new TimeoutException(desktop.FindControl<TextBlock>("Status")!.Text);
    }
    bool Listening() => desktop.FindControl<TextBlock>("Status")!.Text?.StartsWith("Listening") == true;
    PumpUntil(Listening);
    if (settings.ModelId != model.Id)
    {
        desktop.FindControl<CheckBox>("VerboseLog")!.IsChecked = true;
        PumpUntil(Listening);
        string trace = Path.Combine(DiagnosticLog.Folder, "desktop.log");
        string ChildId()
        {
            using var reader = new StreamReader(File.Open(trace, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            return reader.ReadToEnd().Split('\n').Last(line => line.Contains("started listener=")).Split("listener=")[1].Split(' ')[0];
        }
        string first = ChildId();
        using (var testChild = System.Diagnostics.Process.GetProcessById(int.Parse(first)))
        {
            if (testChild.HasExited || testChild.MainModule!.FileName != Environment.ProcessPath)
                throw new Exception("Unexpected listener process");
            testChild.Kill();
        }
        PumpUntil(() => Listening() && desktop.FindControl<StackPanel>("LogRows")!.Children.Count > 0 && ChildId() != first);
        if (!desktop.IsVisible || !settings.SampleMode || desktop.FindControl<StackPanel>("LogRows")!.Children.Count == 0)
            throw new Exception("Lost console after listener interruption");
        Console.WriteLine("Recovered from forced Vosk worker exit with Console still open.");
        Console.WriteLine("Switching from Vosk to " + model.Title);
        desktop.FindControl<Button>("ModelsNav")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        desktop.FindControl<StackPanel>("ModelRows")!.GetVisualDescendants().OfType<Button>()
            .First(b => b.IsEnabled && b.Content as string == "Use model")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        PumpUntil(Listening);
    }
    Console.WriteLine("Listening with " + model.Title);
    desktop.FindControl<Button>("ModelsNav")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    foreach (var (gpu, cancel) in new[] { (false, true), (false, false), (true, false) })
    {
        Control Row() => desktop.FindControl<StackPanel>("ModelRows")!.Children[Array.IndexOf(SpeechModel.Catalog, model)];
        if (gpu)
        {
            Row().GetVisualDescendants().OfType<ComboBox>().First(c => c.IsEnabled).SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
        }
        Console.WriteLine(cancel ? "Starting cancellation test" : "Starting benchmark");
        Row().GetVisualDescendants().OfType<Button>().First(b => b.IsEnabled && b.Content as string == "Benchmark")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (cancel)
        {
            PumpUntil(() => desktop.FindControl<TextBlock>("Status")!.Text?.Contains("batches complete") == true);
            desktop.FindControl<Button>("ListenButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        PumpUntil(Listening);
        Console.WriteLine("Resumed listening.");
        if (cancel)
        {
            if (settings.Benchmarks.Count != 0 || !desktop.FindControl<TextBlock>("BenchmarkNotice")!.IsVisible)
                throw new Exception("Cancellation failed.");
            continue;
        }
        var result = settings.Benchmarks[Benchmark.ResultKey(model, gpu)];
        if (result.Count != 20 || result.Correct != 20 || result.Gpu != gpu) throw new Exception("Invalid benchmark result: " + result);
        Console.WriteLine(result);
    }
    desktop.Close();
    PumpUntil(() => !desktop.IsVisible);
    return;
}
bool screenshots = args is ["--screenshots"];
if (args.Length == 0 || screenshots)
{
    var picker = new MainWindow(settings);
    picker.Show();
    Dispatcher.UIThread.RunJobs();
    if (picker.Icon is null || picker.BrandLogo.Child is not Canvas { Children.Count: 2 })
        throw new InvalidOperationException("VoiceControl window or header icon missing.");
    var downloads = picker.ModelRows.GetVisualDescendants().OfType<Button>()
        .Where(b => b.Content as string == "Download & use" && b.IsEnabled).ToArray();
    if (!picker.ModelsPage.IsVisible || !picker.ModelsNav.Classes.Contains("selected") ||
        picker.ListenButton.IsVisible || !picker.FirstModelHelp.IsVisible || picker.BenchmarkHelp.IsVisible ||
        downloads.Length != SpeechModel.Catalog.Length ||
        downloads.Count(b => b.Classes.Contains("primary")) != 1 || !downloads[0].Classes.Contains("primary") ||
        !picker.ModelRows.Children[0].GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.Text == "Start with Vosk Small") || Directory.Exists(Path.Combine(scratch, "models")))
        throw new Exception("Expected a Vosk Small recommendation and no automatic downloads.");
    if (screenshots) Directory.CreateDirectory("docs/screenshots");
    Render(picker, screenshots ? "docs/screenshots/models.png" : "bin/first-model.png");
    picker.Width = 760;
    picker.Height = 460;
    Render(picker, "bin/first-model-small.png");
    picker.ScriptsNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    if (!picker.Library.IsVisible || !picker.ListenButton.IsVisible) throw new Exception("Model selection trapped navigation.");
    picker.ListenButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    if (!picker.ModelsPage.IsVisible) throw new Exception("Choose model did not return to Models.");
    picker.Close();
}
if (screenshots)
{
    var slot = settings.Files.Save(Settings.SlotExample(), null);
    settings.Scripts.Insert(0, slot);
    settings.Current.Enabled.Add(slot.Id);
    settings.Bindings.First(b => b.Name == "binding_quick_save_key").Overrides["Gaming"] = "F6";
    settings.OverlaySizePercent = 150;
    // Display the installed model controls without downloading a model or opening a device.
    var acoustic = Directory.CreateDirectory(Path.Combine(SpeechModel.Catalog[0].Location, "am"));
    File.WriteAllText(Path.Combine(acoustic.FullName, "final.mdl"), "");
}
else if (args.Length != 0)
{
    var model = SpeechModel.Catalog.Single(m => m.Id == Path.GetFileName(args[0]));
    Directory.CreateDirectory(Path.GetDirectoryName(model.Location)!);
    if (model.IsVosk) throw new ArgumentException("Supply a Whisper model file for this optional check.");
    File.Copy(args[0], model.Location);
    foreach (bool gpu in new[] { false, true })
    {
        var result = Task.Run(() => Benchmark.Run(model, gpu, CancellationToken.None)).GetAwaiter().GetResult();
        Console.WriteLine(result);
        if (result.Count != 20 || result.Correct != 20 || result.Gpu != gpu) throw new Exception("Invalid benchmark batch or device.");
        settings.Benchmarks[Benchmark.ResultKey(model, gpu)] = result;
    }
}
var window = new MainWindow(settings);
window.Show();
// Exercise the real request watcher, dispatcher, editor guard and selection refresh.
void VerifyAgentReload()
{
    var file = Path.Combine(settings.ScriptDirectory, "profiles.json");
    var original = File.ReadAllText(file);
    var doc = System.Text.Json.Nodes.JsonNode.Parse(original)!;
    doc["activeProfile"] = "Dishonored";
    doc["profiles"]!["Dishonored"] = "dishonored.json";
    File.WriteAllText(Path.Combine(settings.ScriptDirectory, "profiles", "dishonored.json"), """
        {"scripts":["quick-save.lua","quick-load.lua"],"bindings":{"binding_quick_save_key":"F5","binding_quick_load_key":"F9"}}
        """);
    File.WriteAllText(file, doc.ToJsonString());
    void Send(string action, string expected, bool ok = true)
    {
        var id = Guid.NewGuid().ToString();
        var request = new AgentRequest(id, action, null, [new("quick save", "quick-save.lua", "F5", "Gaming"),
            new("quick load", "quick-load.lua", "F9")]);
        var temp = file + ".tmp";
        File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(request));
        File.Move(temp, Path.Combine(settings.ScriptDirectory, AgentTools.RequestFile), true);
        var response = Path.Combine(settings.ScriptDirectory, AgentTools.ResultFile);
        if (!SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return File.Exists(response) && File.ReadAllText(response).Contains(id);
        }, 10000)) throw new TimeoutException("Agent request unanswered: " + action);
        var result = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(response))!;
        var state = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(settings.ScriptDirectory, AgentTools.StateFile)))!;
        if ((string?)state["activeProfile"] != expected || (bool)result["ok"]! != ok || (bool)result["applied"]! != (ok && action == "reload") ||
            settings.Current.Name != expected || window.FindControl<ComboBox>("ProfilePicker")!.SelectedIndex != settings.Active ||
            window.ConsoleProfile.SelectedIndex != settings.Active || window.ConsolePhrases.Children.Count != settings.Current.Enabled.Count)
            throw new Exception("Agent request failed: " + result);
    }
    Send("validate", "Gaming");
    var editor = window.FindControl<TextBox>("Lua")!;
    string? saved = editor.Text;
    editor.Text += "\n-- pending";
    Send("reload", "Gaming", false);
    editor.Text = saved;
    Send("reload", "Dishonored");
    File.WriteAllText(file, original);
    Send("reload", "Gaming");
    Console.WriteLine("Agent file watcher, validation, draft guard and reload passed.");
}
void ButtonClick(string id)
{
    var button = window.FindControl<Button>(id)!;
    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    if (id == "TestButton" && !SpinWait.SpinUntil(() =>
        { Dispatcher.UIThread.RunJobs(); return button.Content as string == "Dry run"; }, 5000))
        throw new TimeoutException("Dry run did not complete.");
}
void Capture(string file, int width, int height)
{
    window.Width = width;
    window.Height = height;
    Render(window, Path.Combine("bin", file + ".png"));
}
static void Render(Window target, string path)
{
    Dispatcher.UIThread.RunJobs();
    target.UpdateLayout();
    using var image = new RenderTargetBitmap(new((int)target.Width, (int)target.Height));
    image.Render(target);
    image.Save(path);
}
if (screenshots)
{
    var folder = Directory.CreateDirectory(Path.Combine("docs", "screenshots"));
    void SaveShot(string name, Window? target = null) =>
        Render(target ?? window, Path.Combine(folder.FullName, name + ".png"));
    const string phrase = "save to slot five";
    window.FindControl<TextBox>("TestPhrase")!.Text = phrase;
    ButtonClick("TestButton");
    window.Height = 854;
    SaveShot("scripts");
    window.Height = 754;
    ButtonClick("BindingsNav");
    SaveShot("bindings");
    ButtonClick("ProfilesNav");
    ProfileAction(0, "Clone");
    window.Height = 670;
    SaveShot("profiles");
    ProfileAction(0, "Cancel");
    window.Height = 754;
    ButtonClick("GuideNav");
    window.Height = 1060;
    SaveShot("lua-guide");
    window.Height = 754;
    ButtonClick("ConsoleNav");
    var commands = new CommandSet(settings.Scripts.Where(s => settings.Current.Enabled.Contains(s.Id)));
    var time = new DateTime(2026, 1, 1, 14, 32, 0, DateTimeKind.Local);
    foreach (var text in new[] { "quick save", "let's try that again", "pause", "quick load" })
    {
        time = time.AddMilliseconds(4321);
        window.LogRecognition(new(time, text, commands.Match(text)));
    }
    window.OverlayToggle.IsChecked = true;
    const string spoken = "please " + phrase;
    window.LogRecognition(new(time.AddSeconds(5), spoken, commands.Match(spoken)));
    if (window.CurrentOverlay is not { Arguments: "slot = 5" } card) throw new Exception("Missing sample command.");
    SaveShot("overlay", card);
    SaveShot("console");
    ButtonClick("AgentsNav");
    window.AgentFolder.Text = "Documents/VoiceControlScripts";
    File.AppendAllText(Path.Combine(settings.ScriptDirectory, "quick-load.lua"), "\n-- Edited in the scripts folder");
    if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return window.ApplyChanges.IsVisible; }, 5000))
        throw new Exception("External changes were not detected.");
    SaveShot("agents");
    window.Close();
    return;
}
VerifyAgentReload();
ButtonClick("AgentsNav");
window.UpdateLayout();
if (!window.AgentsPage.IsVisible || window.AgentFolder.Text != settings.ScriptDirectory ||
    window.LaunchCodex.TranslatePoint(default, window)?.X >= window.LaunchClaude.TranslatePoint(default, window)?.X ||
    window.AgentPrompts.Children.Count < 4 ||
    !window.AgentPrompts.Children[0].GetVisualDescendants().OfType<TextBlock>()
        .Any(t => t.Text?.Contains("which game I play") == true)) throw new Exception("Incomplete agent launch page.");
Capture("agents-small", 760, 480);
ButtonClick("ScriptsNav");
ButtonClick("GuideNav");
ButtonClick("ExampleButton");
ButtonClick("TestButton");
if (!window.FindControl<TextBlock>("PlanText")!.Text!.Contains("Escape")) throw new Exception("Dry run failed.");
ButtonClick("DeleteButton");
window.FindControl<TextBox>("TestPhrase")!.Text = "this is quick save";
ButtonClick("TestButton");
if (window.FindControl<TextBlock>("PlanText")!.Text != "F5") throw new Exception("Quick Save failed.");
ButtonClick("ProfilesNav");
void ProfileAction(int index, string caption)
{
    Dispatcher.UIThread.RunJobs();
    window.UpdateLayout();
    var row = window.FindControl<StackPanel>("ProfileRows")!.Children[index];
    var action = row.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == caption);
    if (!action.IsEffectivelyEnabled || !action.IsEffectivelyVisible) throw new Exception($"Unavailable: {caption}");
    action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
window.Width = 854;
window.Height = 480;
ProfileAction(1, "Clone");
Capture("clone-profile", 854, 480);
ProfileAction(1, "Create copy");
var cloned = Settings.Load();
if (cloned.Profiles.Count != 3 || cloned.Current.Name != "Gaming" ||
    cloned.Bindings.Single(b => b.Name == "binding_pause_key").Value("Desktop copy") != "Pause")
    throw new Exception("Profile clone lost a binding or switched profiles.");
ProfileAction(2, "Activate");
ButtonClick("ProfilesNav");
ProfileAction(2, "Delete");
ProfileAction(2, "Cancel");
if (Settings.Load().Current.Name != "Desktop copy") throw new Exception("Cancelled deletion applied.");
ProfileAction(2, "Delete");
ProfileAction(2, "Confirm delete");
if (Settings.Load().Profiles.Count != 2 || settings.Current.Name != "Gaming" ||
    window.FindControl<ComboBox>("BindingProfile")!.SelectedIndex != 0)
    throw new Exception("Active profile deletion did not refresh selection.");
window.FindControl<CheckBox>("LeadingWords")!.IsChecked = false;
if (Settings.Load().AllowLeadingWords) throw new Exception("Strict matching preference not saved.");
ButtonClick("ScriptsNav");
ButtonClick("TestButton");
if (!window.FindControl<TextBlock>("PlanText")!.Text!.StartsWith("No match")) throw new Exception("Strict matching failed.");
window.FindControl<CheckBox>("LeadingWords")!.IsChecked = true;
ButtonClick("TestButton");
Capture("desktop", 1060, 754);
Capture("handheld", 854, 480);
ButtonClick("BindingsNav");
window.FindControl<CheckBox>("CustomToggle")!.IsChecked = true;
window.FindControl<TextBox>("CustomValue")!.Text = "F6";
ButtonClick("SaveBinding");
Capture("bindings", 970, 690);
ButtonClick("ScriptsNav");
ButtonClick("TestButton");
if (window.FindControl<TextBlock>("PlanText")!.Text != "F6") throw new Exception("Profile override not used.");
ButtonClick("BindingsNav");
window.FindControl<ComboBox>("BindingProfile")!.SelectedIndex = 1;
ButtonClick("ScriptsNav");
ButtonClick("TestButton");
if (window.FindControl<TextBlock>("PlanText")!.Text != "F5") throw new Exception("Override leaked into desktop.");
window.FindControl<ComboBox>("ProfilePicker")!.SelectedIndex = 0;
var shared = new MemoryStream();
ProfileArchive.Export(settings, settings.Current, shared);
shared.Position = 0;
var imported = ProfileArchive.Import(settings, shared);
if (imported.Name != "Gaming (2)" || imported.Enabled.Count != 4 || settings.Current.Name != "Gaming"
    || settings.Bindings.First().Value(imported.Name) != "F6") throw new Exception("Import failed.");
var agent = Path.Combine(settings.ScriptDirectory, "agent.lua");
File.WriteAllText(agent, "-- @name Test slot\n-- @phrase Save to slot {slot:1-10}\nerror('must not evaluate')");
ButtonClick("ReloadButton");
var added = settings.Scripts.Single(s => s.Name == "Test slot");
if (settings.Current.Enabled.Contains(added.Id)) throw new Exception("New file was activated");
settings.Current.Enabled.Add(added.Id);
ButtonClick("ConsoleNav");
var match = new CommandSet([added]).Match("save to slot five")!;
if (!settings.SampleMode || !window.FindControl<Grid>("ConsolePage")!.IsVisible) throw new Exception("Console mode failed.");
window.OverlayButton.Flyout!.ShowAt(window.OverlayButton);
Dispatcher.UIThread.RunJobs();
window.OverlayToggle.IsChecked = true;
window.CornerPicker.SelectedIndex = (int)OverlayCorner.BottomLeft;
window.OverlaySize.Value = 125;
window.OverlayDuration.Value = 2.5;
window.OverlayButton.Flyout.Hide();
Dispatcher.UIThread.RunJobs();
var preferences = Settings.Load();
if (!preferences.ShowOverlay || preferences.OverlayCorner != OverlayCorner.BottomLeft ||
    preferences.OverlaySizePercent != 125 || preferences.OverlayDurationSeconds != 2.5)
    throw new Exception("Overlay preferences lost.");
Listener.Dispatch(new(DateTimeOffset.Now,"unrelated phrase",null), window.LogRecognition, null, default).GetAwaiter().GetResult();
if (window.CurrentOverlay != null) throw new Exception("Unmatched speech showed an overlay.");
Listener.Dispatch(new(DateTimeOffset.Now,"save to slot five",match), window.LogRecognition,
    (_, _) => throw new Exception("Unexpected action"), default).GetAwaiter().GetResult();
Dispatcher.UIThread.RunJobs();
if (window.CurrentOverlay is not { IsVisible: true, ShowActivated: false, Width: 428, Phrase: "save to slot five", Arguments: "slot = 5" } overlay)
    throw new Exception("Missing command or arguments on overlay.");
Render(overlay, Path.Combine("bin", "overlay.png"));
window.OverlayToggle.IsChecked = false;
if (overlay.IsVisible) throw new Exception("Disabled overlay still visible.");
window.OverlaySize.Value = 75;
window.OverlayDuration.Value = 1;
window.PreviewOverlay.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
if (!overlay.IsVisible || overlay.Width != 257 || settings.ShowOverlay)
    throw new Exception("Preview did not use the requested size or changed the overlay toggle.");
if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return !overlay.IsVisible; }, 1800))
    throw new Exception("Preview did not use the one-second duration.");
Capture("console", 854, 480);
var log = window.FindControl<StackPanel>("LogRows")!;
if (log.Children.Count != 2 || !Settings.Load().SampleMode) throw new Exception("Console did not record two entries.");
string[] ShownPhrases() => window.ConsolePhrases.Children.Cast<Border>()
    .Select(chip => ((TextBlock)chip.Child!).Text!).ToArray();
if (!ShownPhrases().Contains("Save to slot {slot:1-10}")) throw new Exception("Missing placeholder phrase.");
window.ConsoleProfile.SelectedIndex = 1;
if (ShownPhrases() is not ["Pause", "Take screenshot"] || window.ProfilePicker.SelectedIndex != 1 ||
    window.BindingProfile.SelectedIndex != 1 || Settings.Load().Current.Name != "Desktop")
    throw new Exception("Console profile selection was not applied.");
window.LogRecognition(new(DateTimeOffset.Now, "[unk]", null));
Capture("console-desktop", 760, 460);
bool ContainsLabel(Control row, string label) =>
    row.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == label);
if (!ContainsLabel(log.Children[0], "Desktop") || !ContainsLabel(log.Children[0], "Unrecognized speech") ||
    !ContainsLabel(log.Children[1], "Gaming") || !settings.SampleMode)
    throw new Exception("Console history lost its original profile or mode.");
ButtonClick("ScriptsNav");
Dispatcher.UIThread.RunJobs();
var desktopToggles = window.Rows.GetVisualDescendants().OfType<ToggleSwitch>().Where(t => t.IsChecked == true).ToArray();
foreach (var toggle in desktopToggles) toggle.IsChecked = false;
ButtonClick("ConsoleNav");
if (!window.NoPhrases.IsVisible || ShownPhrases().Length != 0) throw new Exception("Missing empty profile hint.");
ButtonClick("ScriptsNav");
foreach (var toggle in desktopToggles) toggle.IsChecked = true;
ButtonClick("ConsoleNav");
if (ShownPhrases() is not ["Pause", "Take screenshot"] || window.NoPhrases.IsVisible) throw new Exception("Console ignored a script toggle.");
window.ConsoleProfile.SelectedIndex = 0;
if (!settings.SampleMode || window.ModePicker.SelectedIndex != 1 || ShownPhrases().Length != 5)
    throw new Exception("Switching back lost the active phrases or Sample mode.");
for (int i = 0; i < 175; i++) window.LogRecognition(new(DateTimeOffset.Now, "overflow", null));
if (log.Children.Count != 150) throw new Exception("Console row limit failed.");
ButtonClick("ClearLog");
if (log.Children.Count != 0) throw new Exception("Clear failed.");
ButtonClick("ScriptsNav");
if (!settings.SampleMode) throw new Exception("Action mode changed implicitly.");
window.FindControl<ComboBox>("ModePicker")!.SelectedIndex = 0;
File.Delete(agent);
ButtonClick("ReloadButton");
ButtonClick("ModelsNav");
Capture("models", 970, 690);
ButtonClick("ProfilesNav");
Capture("profiles", 970, 690);
ButtonClick("GuideNav");
Capture("guide", 970, 690);
ButtonClick("ScriptsNav");
window.FindControl<ComboBox>("ProfilePicker")!.SelectedIndex = 1;
if (Settings.Load().Current.Name != "Desktop") throw new Exception("Profile not persisted.");
ButtonClick("NewButton");
window.FindControl<TextBox>("ScriptName")!.Text = "Test script";
window.FindControl<TextBox>("Phrase")!.Text = "Test script";
window.FindControl<TextBox>("Lua")!.Text = "tap('X')";
ButtonClick("SaveButton");
if (Settings.Load().Scripts.Count != 7) throw new Exception("Script not saved.");
ButtonClick("DeleteButton");
ButtonClick("DeleteButton");
if (Settings.Load().Scripts.Count != 6) throw new Exception("Script not removed.");
window.Close();
if (args.Length == 0)
{
    Environment.SetEnvironmentVariable("VOICECONTROL_LAYOUT_STUB", "1");
    string sentinel = Path.Combine(SpeechModel.Catalog[0].Location, "am", "final.mdl");
    Directory.CreateDirectory(Path.GetDirectoryName(sentinel)!);
    File.WriteAllText(sentinel, "");
    settings.Active = 0;
    var returning = new MainWindow(settings);
    returning.Show();
    if (!returning.Library.IsVisible || returning.ModelsPage.IsVisible)
        throw new Exception("Installed model should preserve Scripts startup.");
    returning.ModelsNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    if (returning.FirstModelHelp.IsVisible || !returning.BenchmarkHelp.IsVisible ||
        !returning.ListenButton.IsVisible || !returning.ModelRows.GetVisualDescendants().OfType<Button>()
            .Any(b => b.Content as string == "Benchmark" && b.IsEnabled))
        throw new Exception("Installed model still shows first-run controls.");
    returning.Close();
    settings.SampleMode = true;
    var recovery = new MainWindow(settings);
    recovery.Show();
    if (!recovery.ConsolePage.IsVisible || recovery.ModelsPage.IsVisible)
        throw new Exception("Installed model should preserve Sample mode startup.");
    void PickInput(int index)
    {
        recovery.MicButton.Flyout!.ShowAt(recovery.MicButton);
        if (!SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return recovery.InputPicker.IsEnabled && recovery.InputPicker.ItemCount == 3;
        }, 5000)) throw new Exception("Input scan failed. " + recovery.InputHelp.Text);
        recovery.InputPicker.SelectedIndex = index;
        recovery.UseInput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
    PickInput(2);
    if (Settings.Load().Microphone != new Microphone("USB headset", "Test") ||
        recovery.ListenButton.Content as string != "Start listening") throw new Exception("Input selection changed paused state.");
    PickInput(0);
    if (Settings.Load().Microphone != null) throw new Exception("Could not restore the system default.");
    var diagnostic = recovery.FindControl<CheckBox>("VerboseLog")!;
    if (diagnostic.IsChecked == true || Directory.Exists(DiagnosticLog.Folder)) throw new Exception("Logs enabled by default.");
    diagnostic.IsChecked = true;
    var listener = recovery.FindControl<Button>("ListenButton")!;
    listener.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    if (!SpinWait.SpinUntil(() =>
        { Dispatcher.UIThread.RunJobs(); return recovery.Status.Text == "Listening · system microphone"; }, 5000))
        throw new TimeoutException("Default listener did not start.");
    PickInput(2);
    if (!SpinWait.SpinUntil(() =>
        { Dispatcher.UIThread.RunJobs(); return listener.Content as string == "Retry listening"; }, 15000))
        throw new TimeoutException("Repeated listener failures did not stop safely.");
    if (!recovery.IsVisible || recovery.FindControl<StackPanel>("LogRows")!.Children.Count != 4)
        throw new Exception("Expected three transcripts and one recovery notice.");
    diagnostic.IsChecked = false;
    recovery.Close();
    var trace = File.ReadAllText(Path.Combine(DiagnosticLog.Folder, "desktop.log"));
    if (!trace.Contains("exit=0x00000061") || !trace.Contains("exit=0x00000062") ||
        !trace.Contains("matched=True") || trace.Contains("private") || trace.Contains("quick save") ||
        trace.Contains("test microphone") || trace.Contains("USB headset") || DiagnosticLog.Enabled)
        throw new Exception("Incorrect or sensitive diagnostic log.");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var plans = new List<string>();
    var active = new CommandSet(settings.Scripts.Where(s => settings.Current.Enabled.Contains(s.Id)));
    try
    {
        Task.Run(() => new Listener().Listen(SpeechModel.Catalog[0], false, active, _ => { }, async (hit, token) =>
        {
            plans.Add(Macros.Describe(Macros.Plan(hit, token, settings.ResolveBindings())));
            await Task.Delay(20, token);
            if (plans.Count == 2) timeout.Cancel();
        }, timeout.Token)).GetAwaiter().GetResult();
    }
    catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
    if (plans is not ["F9", "F6"]) throw new Exception("Wrong preview plans from listener.");
    Environment.SetEnvironmentVariable("VOICECONTROL_LAYOUT_STUB", null);
    Console.WriteLine("Console recovery, retry limit, diagnostic switch and transcript privacy passed.");
}
var offline = Path.Combine(settings.ScriptDirectory, AgentTools.RequestFile);
var resultFile = Path.Combine(settings.ScriptDirectory, AgentTools.ResultFile);
foreach (string expected in new[] { "F1", "F6" })
{
    File.WriteAllText(offline, System.Text.Json.JsonSerializer.Serialize(
        new AgentRequest(expected, "validate", "Gaming", [new("quick save", Expect: expected),
            new("quick load", Expect: "F9", Profile: "Gaming (2)")])));
    Environment.ExitCode = 0;
    Task.Run(() => App.Main(["--verify-library", settings.ScriptDirectory])).GetAwaiter().GetResult();
    var reply = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(resultFile))!;
    if (Environment.ExitCode != (expected == "F6" ? 0 : 1) || (string?)reply["id"] != expected ||
        (bool)reply["applied"]! || (bool)reply["ok"]! != (expected == "F6"))
        throw new Exception("Offline verification failed: " + reply);
}
var otherFolder = Path.Combine(scratch, "Other");
Directory.CreateDirectory(otherFolder);
var existing = Path.Combine(otherFolder, "quick-load.lua");
File.WriteAllText(existing, "-- @name Load\n-- @phrase Load game\ntap('F7')");
settings.Files.ChangeFolder(settings, otherFolder);
settings = Settings.Load();
if (settings.ScriptDirectory != otherFolder || !File.Exists(Path.Combine(otherFolder, "AGENTS.md"))
    || !File.ReadAllText(existing).Contains("F7") || settings.Profiles[0].Enabled.Count != 3
    || !File.Exists(Path.Combine(scratch, "Scripts", "quick-load.lua"))) throw new Exception("Folder change lost data.");

// Recreate the legacy embedded library, then migrate and change it externally.
var legacy = Settings.Defaults();
legacy.ScriptDirectory = Path.Combine(scratch, "Upgraded");
var old = Settings.SlotExample() with { AllowRun = true };
legacy.Scripts = [old];
legacy.Profiles = [new Profile("Test", [old.Id])];
legacy.Save();
var migrated = Settings.Load();
var script = migrated.Scripts.Single();
if (script.Lua != old.Lua || !script.AllowRun || !migrated.Current.Enabled.Contains(old.Id))
    throw new Exception("Lost legacy script or profile.");
var path = Path.Combine(migrated.ScriptDirectory, script.FileName!);
File.AppendAllText(path, "\n--" + new string('a', 70000));
try { migrated.Files.Save(script, script); throw new Exception("Stale save accepted."); }
catch (IOException) { }
try { migrated.Files.Delete(script); throw new Exception("Stale delete accepted."); }
catch (IOException) { }
File.WriteAllText(Path.Combine(migrated.ScriptDirectory, "bad.lua"), "-- @name Invalid\n-- @phrase Invalid\nif");
migrated = Settings.Load();
if (migrated.Scripts.Single().Lua.Length < 70000 || migrated.Scripts.Single().AllowRun ||
    !migrated.ScriptWarnings.Contains("bad.lua") || !migrated.Current.Enabled.Contains(old.Id))
    throw new Exception("External file validation failed.");
shared.Position = 0;
var onOtherMachine = ProfileArchive.Import(migrated, shared);
var restored = Settings.Load();
var importedScripts = restored.Scripts.Where(s => onOtherMachine.Enabled.Contains(s.Id)).ToList();
if (importedScripts.Count != 4 || importedScripts.Any(s => s.AllowRun) || restored.Current.Name != "Test" ||
    restored.Bindings.First().Value(onOtherMachine.Name) != "F6" || restored.Bindings.First().Value("Test") != "F5")
    throw new Exception("Cross-library profile import failed.");
shared.Position = 0;
using (var bad = new System.IO.Compression.ZipArchive(shared, System.IO.Compression.ZipArchiveMode.Update, true))
    bad.GetEntry("scripts/0002.lua")!.Delete();
shared.Position = 0;
try { ProfileArchive.Import(restored, shared); throw new Exception("Incomplete archive accepted."); }
catch (InvalidDataException) { }
if (Settings.Load().Profiles.Count != 2) throw new Exception("Partial import persisted.");
Console.WriteLine("Layout, dry run and persistence checks passed.");
