using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NAudio.Wave;
using VoiceControl;

// Only the Layout executable supplies WAVs in place of a physical input. The desktop
// still builds the vocabulary, starts each new worker, matches transcripts and renders rows.
static class ConsoleReplay
{
    const string Folder = "tests/profile-switch";
    record Sample(string File, Expected Expected);
    record Expected(string Command);
    static readonly Sample[] Samples = LoadBatch();

    static Sample[] LoadBatch()
    {
        var clips = File.ReadLines(Path.Combine(Folder, "samples.jsonl"))
            .Select(line => JsonSerializer.Deserialize<Sample>(line, JsonSerializerOptions.Web)!).ToArray();
        var pauses = clips.Where(s => s.Expected.Command == "pause").ToArray();
        // End with a separate run of three short commands, alternating voices.
        return [.. clips, pauses[0], pauses[1], pauses[0]];
    }

    public static async Task Feed(ListeningProcess.Options options, string path, Action<string, string> send)
    {
        if (!options.Sample) throw new Exception("Console replay requires Sample mode.");
        using var gate = new SpeechGate();
        await using var decoder = IDecoder.Open(SpeechModel.Catalog[0], path, options.Vocabulary, false);
        var segmenter = new Segmenter();
        foreach (var sample in Samples)
        {
            using var wav = new WaveFileReader(Path.Combine(Folder, sample.File));
            var input = wav.ToSampleProvider();
            // Keep the live gate and segmenter state across clips. Space onsets at least two seconds apart.
            int minimum = (int)Math.Ceiling(32000d / SpeechGate.Block);
            for (int frames = 0, pad = 0; frames < minimum || pad < 14; frames++)
            {
                var block = new float[SpeechGate.Block];
                if (input.Read(block, 0, block.Length) == 0) pad++;
                if (segmenter.Push(block, gate.Probability(block)) is { } clip)
                    send("heard", await decoder.Decode(clip, default));
            }
        }
        send("status", "Replayed on " + (options.Microphone?.Name ?? "default"));
    }

    public static void Run(Settings settings, string path)
    {
        if (!File.Exists(Path.Combine(path, "am", "final.mdl"))) throw new DirectoryNotFoundException(path);
        Environment.SetEnvironmentVariable("VOICECONTROL_LAYOUT_STUB", "1");
        Environment.SetEnvironmentVariable("VOICECONTROL_CONSOLE_REPLAY", path);
        string marker = Path.Combine(SpeechModel.Catalog[0].Location, "am", "final.mdl");
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        File.WriteAllText(marker, "");
        settings.SampleMode = true;
        // Exercise every starter, including the normally inactive commands.
        settings.Current.Enabled.UnionWith(settings.Scripts.Select(s => s.Id));
        settings.Save();
        var window = new MainWindow(settings, true);
        window.Show();
        void WaitFor(Func<bool> done)
        {
            if (!SpinWait.SpinUntil(() => { Dispatcher.UIThread.RunJobs(); return done(); }, 30000))
                throw new TimeoutException(window.Status.Text);
        }
        void Verify(string profile, string source)
        {
            WaitFor(() => window.Status.Text == "Replayed on " + source || window.ListenButton.Content as string == "Retry listening");
            if (window.LogRows.Children.Count != Samples.Length || !settings.SampleMode ||
                window.ConsoleProfile.SelectedItem as string != profile || settings.Current.Name != profile ||
                window.ProfilePicker.SelectedIndex != settings.Active || window.BindingProfile.SelectedIndex != settings.Active)
                throw new Exception($"Wrong replay context or missing clips for {profile}. {window.Status.Text}");
            var expected = settings.Scripts.Where(s => profile == "Gaming" || s.Name is "Pause" or "Take Screenshot").ToArray();
            if (!window.ConsolePhrases.Children.Cast<Border>().Select(tag => ((TextBlock)tag.Child!).Text)
                .SequenceEqual(expected.Select(s => s.Pattern))) throw new Exception("Incorrect displayed vocabulary.");
            int matches = 0;
            for (int i = 0; i < Samples.Length; i++)
            {
                var row = (Grid)((Border)window.LogRows.Children[Samples.Length - 1 - i]).Child!;
                var command = row.Children.OfType<TextBlock>().Single(c => Grid.GetColumn(c) == 2).Text;
                var script = expected.SingleOrDefault(s => s.FileName == Samples[i].Expected.Command + ".lua");
                if (script == null ? !command!.StartsWith("No match") : command != script.Name + "\n" + script.Pattern)
                    throw new Exception($"{profile} / {Samples[i].File} produced {command}");
                if (script != null) matches++;
            }
            Console.WriteLine($"{profile}, {source}: {matches} matched, {Samples.Length - matches} correctly rejected.");
            window.ClearLog.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void SwitchInput(int index)
        {
            window.MicButton.Flyout!.ShowAt(window.MicButton);
            WaitFor(() => window.InputPicker.IsEnabled && window.InputPicker.ItemCount == 3);
            window.InputPicker.SelectedIndex = index;
            window.UseInput.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Verify("Gaming", "default");
        window.ConsoleProfile.SelectedIndex = 1;
        Verify("Desktop", "default");
        SwitchInput(2);
        Verify("Desktop", "USB headset");
        window.ReloadButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Verify("Desktop", "USB headset");
        window.Close();
        WaitFor(() => !window.IsVisible);
        settings = Settings.Load();
        if (!settings.SampleMode || settings.Current.Name != "Desktop") throw new Exception("Startup changed the session.");
        window = new MainWindow(settings, true);
        window.Show();
        Verify("Desktop", "USB headset");
        window.ConsoleProfile.SelectedIndex = 0;
        Verify("Gaming", "USB headset");
        SwitchInput(0);
        Verify("Gaming", "default");
        window.Close();
        WaitFor(() => !window.IsVisible);
    }
}
