using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace VoiceControl;

public partial class MainWindow : Window
{
    readonly Settings settings;
    SpeechModel Model => SpeechModel.Catalog.First(m => m.Id == settings.ModelId);
    ScriptEntry selected = null!;
    CancellationTokenSource? listening, download, benchmarking, dryRun;
    readonly Dictionary<string, bool> devices = [];
    Task worker = Task.CompletedTask;
    bool paused, refreshing, closed;
    FileSystemWatcher? agentWatcher;
    int agentRevision;
    int fileRevision;
    bool checking, restarting;
    static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));

    public MainWindow() : this(Settings.Load(), true) { }
    public MainWindow(Settings library, bool autoListen = false)
    {
        settings = library;
        InitializeComponent();
        ApplyChanges.Click += async (_, _) => await RestartForChanges();
        SetupOverlay();
        SetupMicrophone();
        SetupBindings();
        SetupAgents();
        LeadingWords.IsChecked = settings.AllowLeadingWords;
        LeadingWords.IsCheckedChanged += (_, _) =>
        {
            settings.AllowLeadingWords = LeadingWords.IsChecked == true;
            PlanText.Text = "";
            Persist();
        };
        ImportZip.Click += async (_, _) => await ImportProfile();
        ScriptsNav.Click += (_, _) => Page(0);
        ProfilesNav.Click += (_, _) => Page(1);
        ModelsNav.Click += (_, _) => Page(2);
        CurrentModel.Click += (_, _) => Page(2);
        GuideNav.Click += (_, _) => Page(3);
        ConsoleNav.Click += (_, _) => { ModePicker.SelectedIndex = 1; Page(4); };
        ClearLog.Click += (_, _) => { LogRows.Children.Clear(); EmptyLog.IsVisible = true; };
        var consoleHelp = ConsoleHelp.Text;
        VerboseLog.IsCheckedChanged += (_, _) =>
        {
            try
            {
                if (VerboseLog.IsChecked == true)
                {
                    DiagnosticLog.Start();
                    ConsoleHelp.Text = "Sample mode · Diagnostics saved locally until exit. No audio or transcripts. Lua stays off.";
                }
                else
                {
                    DiagnosticLog.Stop();
                    ConsoleHelp.Text = consoleHelp;
                }
                if (listening != null) Restart();
            }
            catch (Exception ex)
            {
                VerboseLog.IsChecked = false;
                ConsoleHelp.Text = "Cannot enable diagnostics. " + ex.Message;
            }
        };
        OpenLogs.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(DiagnosticLog.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(DiagnosticLog.Folder)
                    { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { Report(ex.Message); }
        };
        FolderButton.Click += (_, _) => OpenLocation(settings.ScriptDirectory);
        ReloadButton.Click += (_, _) =>
        {
            if (Draft() != selected && ReloadButton.Content as string != "Discard & reload")
            {
                ReloadButton.Content = "Discard & reload";
                Notice("Reloading will discard the unsaved editor changes. Click again to confirm.");
                return;
            }
            try
            {
                if (settings.FolderUnavailable) settings.Files.Initialize(settings);
                else settings.Files.Reload(settings);
                LibraryChanged();
            }
            catch (Exception ex) { Notice(ex.Message); }
        };
        ChangeFolder.Click += async (_, _) =>
        {
            if (Draft() != selected) { Report("Save or discard your script edits first."); return; }
            try
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    { Title = "Choose a VoiceControl scripts folder", AllowMultiple = false });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is not string path) return;
                settings.Files.ChangeFolder(settings, path);
                LibraryChanged();
                Page(0);
            }
            catch (Exception ex) { Report(ex.Message); }
        };
        ExampleButton.Click += (_, _) =>
        {
            Page(0);
            if (!SaveChanges()) return;
            var example = Settings.SlotExample();
            SelectScript(example);
            selected = new ScriptEntry(example.Id, "", "", "");
        };
        ListenButton.Click += (_, _) =>
        {
            if (benchmarking != null) { benchmarking.Cancel(); return; }
            if (download != null) { download.Cancel(); return; }
            if (!Model.Installed) { Page(2); return; }
            paused = listening != null;
            Restart();
        };
        ModePicker.SelectedIndex = settings.SampleMode ? 1 : settings.Preview ? 0 : 2;
        ModePicker.SelectionChanged += (_, _) =>
        {
            settings.SampleMode = ModePicker.SelectedIndex == 1;
            settings.Preview = ModePicker.SelectedIndex != 2;
            if (settings.SampleMode) Page(4);
            else if (ConsolePage.IsVisible) Page(0);
            Persist();
        };
        foreach (var picker in new[] { ProfilePicker, ConsoleProfile })
        {
            picker.SelectionChanged += (_, _) =>
            {
                if (!refreshing && picker.SelectedIndex >= 0) SelectProfile(picker.SelectedIndex);
            };
        }
        NewButton.Click += (_, _) =>
        {
            if (!SaveChanges()) return;
            SelectScript(new ScriptEntry(Guid.NewGuid(), "", "", ""));
            ScriptName.Focus();
        };
        SaveButton.Click += (_, _) => SaveChanges(true);
        TestButton.Click += async (_, _) => await Test();
        DeleteButton.Click += (_, _) =>
        {
            if (!settings.Scripts.Contains(selected)) { SelectScript(FirstOrBlank()); return; }
            if (DeleteButton.Content as string != "Confirm delete")
            {
                DeleteButton.Content = "Confirm delete";
                PlanText.Text = "Delete this shared script from every profile?";
                return;
            }
            try { settings.Files.Delete(selected); }
            catch (Exception ex) { Notice(ex.Message); return; }
            settings.Scripts.Remove(selected);
            foreach (var profile in settings.Profiles) profile.Enabled.Remove(selected.Id);
            SelectScript(FirstOrBlank());
            Persist();
        };
        AddProfile.Click += (_, _) =>
        {
            try { ProfileEditor.Create(settings, ProfileName.Text ?? ""); }
            catch (Exception ex) { ArchiveMessage(ex.Message); return; }
            ProfileName.Clear();
            ProfilesEdited(true);
            Page(0);
        };
        foreach (var item in new (string Call, string Help)[] {
            ("tap(\"Down\", 2)", "Press twice. Omit the count for a single press."),
            ("delay(300)", "Wait for the given number of milliseconds."),
            ("hold(\"Space\", 700)", "Hold, then release the key automatically."),
            ("chord(\"Ctrl\", \"Shift\", \"S\")", "Press together and release in reverse order."),
            ("screenshot()", "Save a timestamped PNG of the screen to your Desktop."),
            ("lock_windows()", "Lock the Windows session and stop the sequence."),
            ("run(\"notepad.exe\", \"notes.txt\")", "Launch a program with separate arguments. Requires permission."),
            ("for i = 1, 3 do tap(\"A\") end", "Repeat a group of actions with a loop.") })
        {
            var line = new StackPanel { Spacing = 4 };
            line.Children.Add(new TextBlock { Text = item.Call, Classes = { "mono" } });
            line.Children.Add(new TextBlock { Text = item.Help, Classes = { "sub" } });
            Reference.Children.Add(line);
        }
        RefreshProfiles();
        SelectScript(FirstOrBlank());
        Notice(settings.ScriptWarnings);
        Page(SpeechModel.AnyInstalled ? (settings.SampleMode ? 4 : 0) : 2);
        Opened += (_, _) =>
        {
            var screen = Screens.ScreenFromWindow(this);
            if (screen != null && (screen.WorkingArea.Height / screen.Scaling < Height + 45 ||
                screen.WorkingArea.Width / screen.Scaling < Width))
                WindowState = WindowState.Maximized;
            if (autoListen) Restart();
            else { paused = true; Restart(); }
            WatchAgents();
        };
        Closing += async (_, e) =>
        {
            if (closed) return;
            closed = true;
            overlay?.Close();
            DiagnosticLog.Write("window closing");
            agentWatcher?.Dispose();
            inputScan?.Cancel();
            dryRun?.Cancel();
            listening?.Cancel();
            download?.Cancel();
            benchmarking?.Cancel();
            if (!worker.IsCompleted)
            {
                e.Cancel = true;
                IsEnabled = false;
                await worker;
                Dispatcher.UIThread.Post(Close);
            }
            DiagnosticLog.Stop();
        };
    }

    void Page(int index)
    {
        Control[] pages = [Library, ProfilesPage, ModelsPage, GuidePage, ConsolePage, BindingsPage, AgentsPage];
        DiagnosticLog.Write($"page={pages[index].Name}");
        Button[] nav = [ScriptsNav, ProfilesNav, ModelsNav, GuideNav, ConsoleNav, BindingsNav, AgentsNav];
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i].IsVisible = index == i;
            nav[i].Classes.Set("selected", index == i);
        }
        if (index == 2) RefreshModels();
        UpdateListenButtonVisibility();
        if (index == 1) RefreshProfiles();
        if (index == 5 && !HasBindingDraft()) EditBinding(currentBinding ?? settings.Bindings.FirstOrDefault());
        if (index == 6) RefreshAgentsPage();
    }

    ScriptEntry FirstOrBlank() => settings.Scripts.FirstOrDefault() ?? new(Guid.NewGuid(), "", "", "");

    void Notice(string text)
    {
        FileNotice.Text = text;
        FileNotice.IsVisible = text != "";
    }

    async Task ProcessRequest(object sender)
    {
        if (closed || agentWatcher != sender) return;
        int revision = ++agentRevision;
        do
        {
            await Task.Delay(350);
            if (closed || agentWatcher != sender || agentRevision != revision) return;
        } while (checking);
        checking = true;
        try
        {
            var result = await AgentTools.Respond(settings, () => !closed && !restarting && Draft() == selected &&
                !HasBindingDraft() && benchmarking == null && download == null && dryRun == null);
            if (result.Applied)
            {
                LibraryChanged();
                Report($"Reloaded scripts and profiles  ·  {settings.Current.Name}");
            }
        }
        catch (Exception ex) { Notice(ex.Message); }
        finally { checking = false; }
    }

    void WatchAgents()
    {
        ApplyChanges.IsVisible = false;
        if (agentWatcher?.Path == settings.ScriptDirectory)
        {
            _ = CheckLibrary(agentWatcher);
            return;
        }
        agentWatcher?.Dispose();
        agentWatcher = null;
        if (!Directory.Exists(settings.ScriptDirectory)) return;
        try
        {
            var watcher = agentWatcher = new FileSystemWatcher(settings.ScriptDirectory)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName
            };
            void Schedule(object sender, FileSystemEventArgs e)
            {
                if (e.ChangeType != WatcherChangeTypes.Deleted && e.Name == AgentTools.RequestFile)
                    Dispatcher.UIThread.Post(() => _ = ProcessRequest(sender));
                if (ScriptFiles.IsLibraryPath(e.Name) ||
                    e is RenamedEventArgs rename && ScriptFiles.IsLibraryPath(rename.OldName))
                    Dispatcher.UIThread.Post(() => _ = CheckLibrary(sender));
            }
            watcher.Created += Schedule;
            watcher.Changed += Schedule;
            watcher.Renamed += Schedule;
            watcher.Deleted += Schedule;
            watcher.Error += (sender, error) => Dispatcher.UIThread.Post(() => { _ = CheckLibrary(sender); });
            watcher.EnableRaisingEvents = true;
            if (settings.LibraryLoaded) _ = CheckLibrary(watcher);
        }
        catch (Exception ex) { Notice("Folder monitoring unavailable. Use Reload. " + ex.Message); }
    }

    async Task CheckLibrary(object sender)
    {
        if (closed || sender != agentWatcher) return;
        int revision = ++fileRevision;
        await Task.Delay(400);
        if (closed || sender != agentWatcher || revision != fileRevision) return;
        var snapshot = settings.CopyLibrary();
        bool changed;
        try { changed = await Task.Run(() => snapshot.Files.HasChanges(snapshot)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            changed = true; // Missing or incomplete files must pass validation before restart.
        }
        if (!closed && sender == agentWatcher && revision == fileRevision)
            ApplyChanges.IsVisible = changed;
    }

    async Task RestartForChanges()
    {
        if (closed || restarting) return;
        if (Draft() != selected) { Report("Save or discard pending edits in Scripts first."); return; }
        if (HasBindingDraft()) { Report("Save or discard pending edits in Bindings first."); return; }
        if (checking || download != null || benchmarking != null || dryRun != null)
        {
            Report("Wait for the current operation to finish, then retry.");
            return;
        }
        restarting = true;
        IsEnabled = false;
        try
        {
            var snapshot = settings.CopyLibrary();
            await Task.Run(() =>
            {
                var files = snapshot.Files;
                var candidate = files.ReadLibrary(snapshot, true);
                files.VerifyUnchanged(candidate);
            });
            if (closed) return;
            App.StartReplacement(paused);
            Close();
        }
        catch (Exception ex)
        {
            restarting = false;
            IsEnabled = true;
            Report("Restart blocked. " + ex.Message);
        }
    }

    void LibraryChanged()
    {
        editingProfile = null;
        currentBinding = settings.Bindings.FirstOrDefault(b => b.Name == currentBinding?.Name);
        if (BindingsPage.IsVisible) EditBinding(currentBinding ?? settings.Bindings.FirstOrDefault());
        RefreshProfiles();
        SelectScript(settings.Scripts.FirstOrDefault(s => s.Id == selected.Id) ?? FirstOrBlank());
        Notice(settings.ScriptWarnings);
        if (settings.ScriptWarnings == "") PlanText.Text = $"Loaded {settings.Scripts.Count} scripts.";
        WatchAgents();
        Restart();
    }

    ScriptEntry[]? displayedCommands;

    void RefreshConsolePhrases(ScriptEntry[] active)
    {
        if (displayedCommands != null && displayedCommands.SequenceEqual(active)) return;
        displayedCommands = active;
        PhraseCount.Text = $"Enabled commands ({active.Length})";
        NoPhrases.IsVisible = active.Length == 0;
        PhraseScroll.IsVisible = active.Length > 0;
        ConsolePhrases.Children.Clear();
        foreach (var entry in active)
        {
            var tag = new Border
            {
                Background = Brush("#203B3E"), CornerRadius = new(6), Padding = new Thickness(10, 6),
                Margin = new Thickness(0, 3, 7, 3),
                Child = new TextBlock { Text = entry.Pattern, Foreground = Brush("#91E9D5"),
                    FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 405 }
            };
            ToolTip.SetTip(tag, entry.Name + "\n" + entry.Pattern);
            ConsolePhrases.Children.Add(tag);
        }
        PhraseScroll.ScrollToHome();
    }

    internal void LogRecognition(Recognition result)
    {
        if (!settings.SampleMode) return;
        if (result.Match is { } hitForOverlay) ShowMatch(hitForOverlay);
        var row = new Grid { ColumnDefinitions = new("124,4*,4*,2*"), Margin = new Thickness(14,12) };
        void Cell(int column, string text, string color)
        {
            var cell = new TextBlock { Text = text, Classes = { "mono" }, Foreground = Brush(color),
                FontSize = 13, Margin = new Thickness(0,0,9,0) };
            Grid.SetColumn(cell, column);
            row.Children.Add(cell);
        }
        var profile = new TextBlock { Text = settings.Current.Name, Classes = { "sub" },
            TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
        ToolTip.SetTip(profile, profile.Text);
        row.Children.Add(new StackPanel { Margin = new Thickness(0,0,9,0), Spacing = 2, Children =
        {
            new TextBlock { Text = result.Time.ToLocalTime().ToString("HH:mm:ss.fff"), FontSize = 13,
                Classes = { "mono" }, Foreground = Brush("#C5D0E0") }, profile
        } });
        bool unknown = result.Text == "[unk]";
        Cell(1, unknown ? "Unrecognized speech" : string.IsNullOrWhiteSpace(result.Text) ? "—" : result.Text, "#F1F4FA");
        if (result.Match is { } hit) Cell(2, hit.Script.Name + "\n" + hit.Script.Pattern, "#81E7CD");
        else Cell(2, result.Rejection ?? (unknown ? "No match in this profile" : "No match"), "#F6BD8E");
        Cell(3, result.Arguments, "#C3B4FF");
        LogRows.Children.Insert(0, new Border { Child = row, BorderThickness = new Thickness(0,0,0,1),
            BorderBrush = Brush("#222C3A") });
        if (LogRows.Children.Count > 150) LogRows.Children.RemoveAt(150);
        EmptyLog.IsVisible = false;
        LogScroll.ScrollToHome();
        DiagnosticLog.Write($"console rows={LogRows.Children.Count} rejected={result.Rejection != null}");
    }

    void Report(string message)
    {
        Status.Text = message;
        ToolTip.SetTip(Status, message);
    }

    void Persist()
    {
        try { settings.Save(); Restart(); }
        catch (Exception ex) { listening?.Cancel(); Report(ex.Message); }
    }

    // On the model picker itself there is no need for a second "Choose model" link.
    void UpdateListenButtonVisibility() =>
        ListenButton.IsVisible = !ModelsPage.IsVisible || download != null || benchmarking != null || Model.Installed;

    void Restart()
    {
        if (closed) return;
        DiagnosticLog.Write($"configure model={Model.Id} gpu={settings.Gpu} sample={settings.SampleMode} preview={settings.Preview} paused={paused} active={settings.Current.Enabled.Count} benchmarking={benchmarking != null} downloading={download != null}");
        listening?.Cancel();
        listening = null;
        var active = settings.Scripts.Where(s => settings.Current.Enabled.Contains(s.Id)).ToArray();
        RefreshConsolePhrases(active);
        CurrentModel.Content = Model.Installed ? Model.Title + (settings.Gpu ? " · GPU" : " · CPU") : "No model";
        UpdateListenButtonVisibility();
        Dot.Fill = Brush("#8190A5");
        if (benchmarking != null) { ListenButton.Content = "Cancel test"; return; }
        ListenButton.Content = download != null ? "Cancel download" : Model.Installed ? "Start listening" : "Choose model";
        if (download != null) return;
        if (!Model.Installed) { Report("Choose a local model to start listening."); return; }
        if (paused) { Report("Listening paused"); return; }
        if (settings.FolderUnavailable) { Report(settings.ScriptWarnings); return; }
        if (settings.Current.Enabled.Count == 0 && !settings.SampleMode) { Report("Enable a script in this profile to listen."); return; }

        var commands = new CommandSet(active, settings.AllowLeadingWords);
        var source = listening = new CancellationTokenSource();
        var previous = worker;
        var model = Model;
        bool gpu = settings.Gpu;
        bool preview = settings.Preview;
        bool sample = settings.SampleMode;
        var microphone = settings.Microphone;
        var bindings = settings.ResolveBindings();
        void Post(Action update) => Dispatcher.UIThread.Post(() =>
        {
            if (!closed && listening == source) update();
        });
        Report($"Loading {model.Title}…");
        ListenButton.Content = "Pause listening";
        worker = Task.Run(async () =>
        {
            try
            {
                await previous;
                source.Token.ThrowIfCancellationRequested();
                await new Listener().Listen(model, gpu, commands, text => Post(() =>
                {
                    Dot.Fill = Brush("#81E7CD");
                    Report(text);
                }), sample ? null : async (hit, token) =>
                {
                    var steps = Macros.Plan(hit, token, bindings);
                    if (preview)
                    {
                        Post(() => ShowMatch(hit));
                        var plan = Macros.Describe(steps);
                        Post(() => Report("Preview  ·  " + plan));
                    }
                    else
                    {
                        // Capture before the notification can appear in the picture.
                        var execution = Macros.Execute(steps, token);
                        Post(() => ShowMatch(hit));
                        await execution;
                    }
                }, source.Token, sample ? result => Post(() => LogRecognition(result)) : null, microphone);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            catch (Exception ex)
            {
                DiagnosticLog.Failure("listener", ex);
                Post(() =>
                {
                    listening = null;
                    Dot.Fill = Brush("#F6AD76");
                    ListenButton.Content = "Retry listening";
                    Report(ex.Message);
                });
            }
            finally
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (listening == source) listening = null;
                    source.Dispose();
                });
            }
        });
    }

    void SelectProfile(int index)
    {
        if (index == settings.Active) return;
        int previous = settings.Active;
        settings.Active = index;
        try { settings.Save(); }
        catch (Exception ex)
        {
            settings.Active = previous;
            RefreshProfiles();
            Report(ex.Message);
            return;
        }
        RefreshProfiles();
        RefreshScripts();
        PlanText.Text = "";
        Restart();
    }

    static Border Row(string title, string subtitle, Control action, StackPanel? details = null)
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
        var copy = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        copy.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        copy.Children.Add(new TextBlock { Text = subtitle, Classes = { "sub" } });
        grid.Children.Add(copy);
        Grid.SetColumn(action, 1);
        action.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(action);
        details?.Children.Add(grid);
        return new Border { Child = (Control?)details ?? grid, Classes = { "panel" } };
    }

    void RefreshProfiles()
    {
        FolderPath.Text = settings.ScriptDirectory;
        refreshing = true;
        var names = settings.Profiles.Select(p => p.Name).ToList();
        foreach (var picker in new[] { ProfilePicker, BindingProfile, ConsoleProfile })
        {
            picker.ItemsSource = names;
            picker.SelectedIndex = settings.Active;
        }
        refreshing = false;
        ProfileRows.Children.Clear();
        foreach (var profile in settings.Profiles)
        {
            bool current = profile == settings.Current;
            var use = new Button { Content = current ? "Active" : "Activate", IsEnabled = !current };
            use.Click += (_, _) => { SelectProfile(settings.Profiles.IndexOf(profile)); Page(0); };
            var export = new Button { Content = "Export ZIP" };
            export.Click += async (_, _) => await ExportProfile(profile);
            var clone = new Button { Content = "Clone", IsEnabled = !settings.FolderUnavailable };
            var delete = new Button { Content = "Delete", Foreground = Brush("#FFB3A9"),
                IsEnabled = settings.Profiles.Count > 1 && !settings.FolderUnavailable };
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { clone, delete, export, use } };
            var actions = new StackPanel { Spacing = 12 };
            string count = profile.Enabled.Count == 1 ? "1 active script" : $"{profile.Enabled.Count} active scripts";
            var panel = Row(profile.Name, count, controls, actions);
            clone.Click += (_, _) => EditProfileRow(profile, actions, controls, false);
            delete.Click += (_, _) => EditProfileRow(profile, actions, controls, true);
            ProfileRows.Children.Add(panel);
        }
    }

    void ProfilesEdited(bool activeChanged)
    {
        currentBinding = settings.Bindings.FirstOrDefault(b => b.Name == currentBinding?.Name);
        RefreshProfiles();
        if (!activeChanged) return;
        PlanText.Text = "";
        RefreshScripts();
        Restart();
    }

    void EditProfileRow(Profile profile, StackPanel row, StackPanel controls, bool deleting)
    {
        bool active = profile == settings.Current;
        string suggestion = profile.Name + " copy";
        for (int i = 2; settings.Profiles.Any(p => p.Name.Equals(suggestion, StringComparison.OrdinalIgnoreCase)); i++)
            suggestion = $"{profile.Name} copy {i}";
        var name = new TextBox { Text = suggestion, Watermark = "New profile name", IsVisible = !deleting };
        var confirm = new Button { Content = deleting ? "Confirm delete" : "Create copy", Classes = { "primary" } };
        var cancel = new Button { Content = "Cancel" };
        string message = deleting ? "Delete this profile and its overrides? Shared scripts will stay." :
            "Copy enabled scripts and binding overrides. The active profile will stay selected.";
        if (deleting && active)
            message += $" Listening will pause and {settings.Profiles.First(p => p != profile).Name} will be selected.";
        var info = new TextBlock { Text = message, Classes = { "sub" } };
        var editor = new StackPanel { Spacing = 8, Children = { info, name,
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { confirm, cancel } } } };
        controls.IsVisible = false;
        row.Children.Add(editor);
        cancel.Click += (_, _) => { row.Children.Remove(editor); controls.IsVisible = true; };
        confirm.Click += (_, _) =>
        {
            string? warning = null;
            try
            {
                if (deleting) warning = ProfileEditor.Delete(settings, profile);
                else ProfileEditor.Create(settings, name.Text ?? "", profile);
            }
            catch (Exception ex) { info.Text = ex.Message; return; }
            if (deleting && active) paused = true;
            ProfilesEdited(deleting && active);
            ArchiveMessage(warning ?? (deleting ? $"Deleted {profile.Name}." : $"Created {settings.Profiles[^1].Name}."));
        };
        if (!deleting) { name.Focus(); name.SelectAll(); }
        Dispatcher.UIThread.Post(() => confirm.BringIntoView(), DispatcherPriority.Loaded);
    }

    void RefreshModels()
    {
        bool firstModel = !SpeechModel.AnyInstalled;
        ModelsHeading.Text = firstModel ? "Choose your first speech model" : "Local speech models";
        FirstModelHelp.IsVisible = firstModel;
        BenchmarkHelp.IsVisible = !firstModel;
        ModelRows.Children.Clear();
        foreach (var model in SpeechModel.Catalog)
        {
            bool recommended = firstModel && model == SpeechModel.Recommended;
            bool gpu = devices.GetValueOrDefault(model.Id, Model == model && settings.Gpu);
            bool current = Model == model && model.Installed && gpu == settings.Gpu;
            bool ready = download == null && benchmarking == null;
            var use = new Button { Content = current ? "Selected" : model.Installed ? "Use model" : "Download & use",
                IsEnabled = !current && ready, MinWidth = 100 };
            var device = new ComboBox
            {
                ItemsSource = model.IsVosk ? new[] { "CPU only" } : new[] { "CPU", OperatingSystem.IsMacOS() ? "GPU · Metal" : "GPU · Vulkan" },
                SelectedIndex = gpu ? 1 : 0, MinWidth = 111, IsEnabled = ready && !model.IsVosk
            };
            device.SelectionChanged += (_, _) =>
            {
                if (device.SelectedIndex < 0) return;
                gpu = devices[model.Id] = device.SelectedIndex == 1;
                current = Model == model && model.Installed && gpu == settings.Gpu;
                use.Content = current ? "Selected" : model.Installed ? "Use model" : "Download & use";
                use.IsEnabled = !current && ready;
                use.Classes.Set("primary", !current && (!firstModel || recommended));
            };
            var test = new Button { Content = "Benchmark", IsEnabled = ready && model.Installed };
            test.Click += async (_, _) => await RunBenchmark(model, gpu);
            if (!current && (!firstModel || recommended)) use.Classes.Add("primary");
            use.Click += async (_, _) =>
            {
                if (!model.Installed)
                {
                    using var cancel = download = new CancellationTokenSource();
                    DownloadProgress.Value = 0;
                    DownloadProgress.IsVisible = true;
                    Restart();
                    RefreshModels();
                    Report("Downloading " + model.Title + "…");
                    try
                    {
                        await model.Install(new Progress<double>(p => DownloadProgress.Value = p), cancel.Token);
                    }
                    catch (Exception ex)
                    {
                        download = null;
                        Restart();
                        Report(cancel.IsCancellationRequested ? "Download cancelled." : ex.Message);
                        return;
                    }
                    finally
                    {
                        download = null;
                        DownloadProgress.IsVisible = false;
                        RefreshModels();
                    }
                }
                if (closed) return;
                settings.ModelId = model.Id;
                settings.Gpu = gpu;
                paused = false;
                RefreshModels();
                Persist();
                Page(settings.SampleMode ? 4 : 0);
            };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            actions.Children.Add(device);
            if (!firstModel) actions.Children.Add(test);
            actions.Children.Add(use);
            var panel = new StackPanel { Spacing = 10 };
            var row = Row(recommended ? $"Start with {model.Title}" : model.Title, model.Detail, actions);
            if (recommended) row.Classes.Add("recommended");
            panel.Children.Add(row);
            bool header = false;
            foreach (var key in new[] { Benchmark.ResultKey(model, false), Benchmark.ResultKey(model, true) })
            {
                if (!settings.Benchmarks.TryGetValue(key, out var r)) continue;
                if (!header)
                    panel.Children.Add(MetricRow(true, "Mode", "Per clip", "Matched", "CPU", "RAM", "GPU", "VRAM", "Shared"));
                header = true;
                static string MiB(double? n) => n.HasValue ? $"{n:N0} MiB" : "n/a";
                panel.Children.Add(MetricRow(false, r.Gpu ? "GPU" : "CPU", $"{r.Milliseconds:N0} ms",
                    $"{r.Correct}/{r.Count}", $"{r.CpuPercent:F1}%", MiB(r.RamMiB),
                    r.GpuPercent.HasValue ? $"{r.GpuPercent:F1}%" : "n/a", MiB(r.VramMiB), MiB(r.SharedMiB)));
            }
            ModelRows.Children.Add(panel);
        }
    }

    static Grid MetricRow(bool labels, params string[] cells)
    {
        var grid = new Grid { ColumnDefinitions = new("65,*,*,*,*,*,*,*"), Margin = new Thickness(15,0) };
        for (int i = 0; i < cells.Length; i++)
        {
            var value = new TextBlock { Text = cells[i], FontSize = 13, Foreground = Brush(labels ? "#A7B5C9" : "#91EACF") };
            Grid.SetColumn(value, i);
            grid.Children.Add(value);
        }
        return grid;
    }

    async Task RunBenchmark(SpeechModel model, bool gpu)
    {
        if (closed || benchmarking != null || download != null) return;
        using var cancel = benchmarking = new CancellationTokenSource();
        DiagnosticLog.Write($"benchmark start model={model.Id} gpu={gpu}");
        string title = model.Title + (gpu ? " on GPU" : " on CPU");
        string? failure = null;
        try
        {
            BenchmarkNotice.IsVisible = false;
            Restart();
            RefreshModels();
            Report("Testing " + title + "… Listening paused.");
            await worker;
            cancel.Token.ThrowIfCancellationRequested();
            var result = await Benchmark.Run(model, gpu, cancel.Token, new Progress<int>(pass =>
            {
                DiagnosticLog.Write($"benchmark batch={pass}");
                if (benchmarking == cancel) Report($"Testing {title}  ·  {pass}/{Benchmark.Passes} batches complete");
            }));
            DiagnosticLog.Write($"benchmark end count={result.Count} correct={result.Correct} meanMs={result.Milliseconds:F1} ramMiB={result.RamMiB:F1}");
            settings.Benchmarks[Benchmark.ResultKey(model, gpu)] = result;
            settings.Save();
        }
        catch (OperationCanceledException) { DiagnosticLog.Write("benchmark cancelled"); failure = "Benchmark cancelled."; }
        catch (Exception ex) { DiagnosticLog.Failure("benchmark", ex); failure = ex.Message; }
        finally
        {
            benchmarking = null;
            if (!closed)
            {
                RefreshModels();
                Restart();
                if (failure != null)
                {
                    BenchmarkNotice.Text = $"{title} · {failure}";
                    BenchmarkNotice.IsVisible = true;
                }
            }
        }
    }

    void RefreshScripts()
    {
        Rows.Children.Clear();
        var active = settings.Current.Enabled;
        ActiveCount.Text = $"{active.Count} enabled";
        foreach (var script in settings.Scripts)
        {
            var grid = new Grid { ColumnDefinitions = new("*,Auto") };
            var title = new StackPanel { Spacing = 5 };
            title.Children.Add(new TextBlock { Text = script.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            title.Children.Add(new TextBlock { Text = script.Pattern, Classes = { "sub" } });
            var choose = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, Padding = new Thickness(12,13) };
            choose.Click += (_, _) => { if (SaveChanges()) SelectScript(script); };
            var enabled = new ToggleSwitch { IsChecked = active.Contains(script.Id), OnContent = null, OffContent = null,
                VerticalAlignment = VerticalAlignment.Center, MinWidth = 0, Margin = new Thickness(0,0,9,0) };
            ToolTip.SetTip(enabled, "Enable " + script.Name + " in " + settings.Current.Name);
            enabled.IsCheckedChanged += (_, _) =>
            {
                if (enabled.IsChecked == true)
                {
                    active.Add(script.Id);
                    try { _ = new CommandSet(settings.Scripts.Where(s => active.Contains(s.Id))); }
                    catch (Exception ex) { active.Remove(script.Id); enabled.IsChecked = false; Report(ex.Message); return; }
                }
                else active.Remove(script.Id);
                ActiveCount.Text = $"{active.Count} enabled";
                Persist();
            };
            Grid.SetColumn(enabled, 1);
            grid.Children.Add(choose);
            grid.Children.Add(enabled);
            bool current = selected.Id == script.Id;
            Rows.Children.Add(new Border { Background = Brush(current ? "#203B3E" : "#1B2330"), CornerRadius = new(8),
                BorderBrush = Brush(current ? "#528B83" : "#1B2330"), BorderThickness = new(1), Child = grid });
        }
    }

    void SelectScript(ScriptEntry entry)
    {
        dryRun?.Cancel();
        dryRun = null;
        TestButton.Content = "Dry run";
        selected = entry;
        ReloadButton.Content = "Reload";
        Notice(settings.ScriptWarnings);
        SaveButton.IsEnabled = !settings.FolderUnavailable;
        ScriptName.Text = entry.Name;
        Phrase.Text = entry.Pattern;
        Lua.Text = entry.Lua;
        AllowRun.IsChecked = entry.AllowRun;
        bool isNew = !settings.Scripts.Contains(entry);
        DeleteButton.Content = isNew ? "Cancel" : "Delete";
        DeleteButton.IsEnabled = !settings.FolderUnavailable && (isNew || settings.Scripts.Count > 1);
        TestPhrase.Text = System.Text.RegularExpressions.Regex.Replace(entry.Pattern, @"\{[a-zA-Z0-9_]+(?::(\d+)-(\d+))?\}",
            m => m.Groups[1].Success ? Math.Clamp(5, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)).ToString() : "5");
        PlanText.Text = "";
        RefreshScripts();
    }

    ScriptEntry Draft() => selected with { Name = ScriptName.Text?.Trim() ?? "", Pattern = Phrase.Text?.Trim() ?? "",
        Lua = Lua.Text ?? "", AllowRun = AllowRun.IsChecked == true };

    bool SaveChanges(bool explicitSave = false)
    {
        var draft = Draft();
        if (!explicitSave && draft == selected) return true;
        try
        {
            if (draft.Name == "" || string.IsNullOrWhiteSpace(draft.Lua))
                throw new FormatException("Enter a name and a Lua script.");
            _ = new CommandSet([draft]);
            Macros.Validate(draft.Lua);
            var proposed = settings.Scripts.ToList();
            int index = proposed.FindIndex(s => s.Id == draft.Id);
            if (index < 0) proposed.Add(draft);
            else proposed[index] = draft;
            foreach (var p in settings.Profiles)
                _ = new CommandSet(proposed.Where(s => p.Enabled.Contains(s.Id)));
            draft = settings.Files.Save(draft, index < 0 ? null : selected);
            proposed[index < 0 ? proposed.Count - 1 : index] = draft;
            settings.Scripts = proposed;
            settings.Save();
            SelectScript(draft);
            PlanText.Text = index < 0 ? "Saved. Switch on the script to activate it." : "Saved across all profiles.";
            Restart();
            return true;
        }
        catch (Exception ex) { PlanText.Text = ex.Message; return false; }
    }

    async Task Test()
    {
        if (dryRun != null) { dryRun.Cancel(); return; }
        using var cancel = dryRun = new CancellationTokenSource();
        TestButton.Content = "Cancel";
        PlanText.Text = "Checking actions…";
        try
        {
            var hit = new CommandSet([Draft()], settings.AllowLeadingWords).Match(TestPhrase.Text ?? "");
            var bindings = settings.ResolveBindings();
            var message = hit == null ? "No match. Check the whole phrase and number range."
                : await Task.Run(() => Macros.Describe(Macros.Plan(hit, cancel.Token, bindings)));
            if (dryRun == cancel) PlanText.Text = message;
        }
        catch (Exception ex)
        {
            if (dryRun == cancel) PlanText.Text = cancel.IsCancellationRequested ? "Dry run cancelled." : ex.Message;
        }
        finally
        {
            if (dryRun == cancel) { dryRun = null; TestButton.Content = "Dry run"; }
        }
    }
}
