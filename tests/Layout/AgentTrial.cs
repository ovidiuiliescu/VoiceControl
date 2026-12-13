using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System.Text.Json.Nodes;
using VoiceControl;

// An isolated agent can edit this library while the real window and watcher are running.
static class AgentTrial
{
    public static void Run(Settings initial, string mode)
    {
        bool replacement = mode == "--restart-paused";
        string id = Path.GetFileName(Settings.Home);
        if (!Guid.TryParseExact(id, "N", out _)) throw new Exception("Expected an isolated layout directory.");
        using var mutex = new Mutex(false, "VoiceControl-Trial-" + id);
        if (!App.Acquire(mutex, replacement)) throw new Exception("Restart handoff timed out.");
        string result = Path.Combine(Settings.Home, "restarted.txt");
        try
        {
            if (replacement)
            {
                var saved = Settings.Load();
                var restarted = new MainWindow(saved);
                restarted.Show();
                Dispatcher.UIThread.RunJobs();
                var set = new CommandSet(saved.Scripts.Where(s => saved.Current.Enabled.Contains(s.Id)));
                if (!saved.SampleMode || saved.Current.Name != "Star Orchard" || saved.Current.Enabled.Count != 2 ||
                    saved.ResolveBindings()["binding_star_map_key"] as string != "F8" ||
                    set.Match("open star map") == null || set.Match("quick save") == null || set.Match("pause") != null ||
                    restarted.FindControl<ComboBox>("ProfilePicker")!.SelectedItem as string != "Star Orchard")
                    throw new Exception("Incorrect library after restart.");
                restarted.Close();
                File.WriteAllText(result, $"PID {Environment.ProcessId} loaded Star Orchard with F8 in Sample mode.");
                return;
            }
            initial.SampleMode = true;
            initial.Files.Initialize(initial);
            var window = new MainWindow(initial);
            window.Show();
            var restart = window.FindControl<Button>("ApplyChanges")!;
            Console.WriteLine($"Ready in {initial.ScriptDirectory} (PID {Environment.ProcessId})");
            bool automated = mode == "--restart-test";
            if (automated) ExerciseEdits(initial, window, restart);
            var deadline = DateTime.UtcNow.AddSeconds(automated ? 10 : 900);
            var response = Path.Combine(initial.ScriptDirectory, AgentTools.ResultFile);
            while (DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                if (!restart.IsVisible || !File.Exists(response)) { Thread.Sleep(40); continue; }
                var reply = JsonNode.Parse(File.ReadAllText(response))!;
                if ((bool?)reply["ok"] == true && (string?)reply["activeProfile"] == "Star Orchard" &&
                    reply["checks"]?.AsArray().Count >= 2)
                {
                    if (initial.Current.Name != "Gaming") throw new Exception("Edits applied without consent.");
                    Console.WriteLine("Changes detected, still on Gaming. Clicking restart.");
                    restart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return !window.IsVisible; }, 10000))
                        throw new Exception(window.FindControl<TextBlock>("Status")!.Text);
                    break;
                }
                Thread.Sleep(50);
            }
            if (window.IsVisible) throw new TimeoutException("Timed out waiting for an agent.");
        }
        finally { mutex.ReleaseMutex(); }
        if (!SpinWait.SpinUntil(() => File.Exists(result), 30000)) throw new Exception("Replacement failed.");
        Console.WriteLine(File.ReadAllText(result));
    }

    static void ExerciseEdits(Settings settings, MainWindow window, Button restart)
    {
        string FileIn(string name) => Path.Combine(settings.ScriptDirectory, name);
        void WaitFor(Func<bool> done)
        {
            if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return done(); }, 5000))
                throw new TimeoutException("Watcher did not reach expected state.");
        }
        settings.Bindings[0].Overrides["Desktop"] = "F6";
        settings.Save();
        File.WriteAllText(FileIn("profiles/draft.json"), "{}");
        File.WriteAllText(FileIn("notes.txt"), "ignore");
        if (SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return restart.IsVisible; }, 750))
            throw new Exception("Local saves or unregistered drafts triggered a restart.");

        var desktop = FileIn("profiles/desktop.json");
        var original = File.ReadAllText(desktop);
        File.WriteAllText(desktop, "{");
        WaitFor(() => restart.IsVisible);
        restart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => window.IsEnabled && window.Status.Text!.StartsWith("Restart blocked"));
        File.WriteAllText(desktop, original);
        WaitFor(() => !restart.IsVisible);
        File.WriteAllText(desktop, original.Replace("F6", "F7"));
        WaitFor(() => restart.IsVisible);
        File.WriteAllText(desktop, original);
        WaitFor(() => !restart.IsVisible);
        File.WriteAllText(FileIn("open-star-map.lua"), "-- @name Open star map\n-- @phrase Open star map\ntap(binding_star_map_key)");
        WaitFor(() => restart.IsVisible);
        var editor = window.FindControl<TextBox>("Lua")!;
        var saved = editor.Text;
        editor.Text += "\n-- unsaved";
        restart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!window.Status.Text!.Contains("pending edits")) throw new Exception("Draft guard failed.");
        editor.Text = saved;
        window.BindingsNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.DefaultValue.Text = "F4";
        window.AgentsNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        restart.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!window.Status.Text!.Contains("Bindings")) throw new Exception("Hidden binding draft guard failed.");
        window.BindingsNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (window.DefaultValue.Text != "F4") throw new Exception("Binding draft was lost.");
        window.DefaultValue.Text = "F5";

        var index = JsonNode.Parse(File.ReadAllText(FileIn("profiles.json")))!;
        index["activeProfile"] = "Star Orchard";
        index["bindings"]!["binding_star_map_key"] = JsonNode.Parse("""{"type":"Key","default":"M"}""");
        index["profiles"]!["Star Orchard"] = "star-orchard.json";
        File.WriteAllText(FileIn("profiles/star-orchard.json"), """
            {"scripts":["quick-save.lua","open-star-map.lua"],"bindings":{"binding_star_map_key":"F8"}}
            """);
        File.WriteAllText(FileIn("index.tmp"), index.ToJsonString());
        File.Move(FileIn("index.tmp"), FileIn("profiles.json"), true);
        File.WriteAllText(FileIn(AgentTools.RequestFile), """
            {"id":"restart","action":"validate","checks":[{"phrase":"quick save","expect":"F5"},{"phrase":"open star map","expect":"F8"}]}
            """);
    }
}
