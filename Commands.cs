using System.Text.Json;
using System.Text.RegularExpressions;

namespace VoiceControl;

public sealed record ScriptEntry(Guid Id, string Name, string Pattern, string Lua, bool AllowRun = false,
    string? FileName = null, string? Digest = null);
public sealed record Profile(string Name, HashSet<Guid> Enabled);

public sealed class Settings
{
    public static string Home => Environment.GetEnvironmentVariable("VOICECONTROL_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceControlData");
    static string FileName => Path.Combine(Home, "library.json");
    public string ScriptDirectory { get; set; } = ScriptFiles.DefaultFolder;
    [System.Text.Json.Serialization.JsonIgnore]
    public ScriptFiles Files => new(ScriptDirectory);
    public string ModelId { get; set; } = SpeechModel.Recommended.Id;
    public bool Gpu { get; set; }
    public Microphone? Microphone { get; set; }
    public Dictionary<string, BenchmarkResult> Benchmarks { get; set; } = [];
    public List<ScriptBinding> Bindings { get; set; } = ScriptBinding.Defaults();
    public Dictionary<string, object> ResolveBindings() =>
        Bindings.ToDictionary(b => b.Name, b => b.Parse(b.Value(Current.Name)));
    public List<ScriptEntry> Scripts { get; set; } = [];
    public int StarterVersion { get; set; }
    public List<Profile> Profiles { get; set; } = [];
    public int Active { get; set; }
    public bool Preview { get; set; } = true;
    public bool SampleMode { get; set; }
    public bool ShowOverlay { get; set; }
    public OverlayCorner OverlayCorner { get; set; } = OverlayCorner.TopRight;
    public int OverlaySizePercent { get; set => field = Math.Clamp(value, 75, 200); } = 100;
    public double OverlayDurationSeconds { get; set => field = Math.Clamp(value, 1, 15); } = 4;
    public bool AllowLeadingWords { get; set; } = true;
    public string? ProfileDigest { get; set; }
    internal ProfileBundle? ProfileSource { get; set; }
    internal bool LibraryLoaded { get; set; }
    internal Settings CopyLibrary()
    {
        var copy = (Settings)MemberwiseClone();
        copy.Profiles = Profiles.Select(p => new Profile(p.Name, [.. p.Enabled])).ToList();
        copy.Scripts = [.. Scripts];
        return copy;
    }

    internal void Adopt(Settings copy)
    {
        ScriptDirectory = copy.ScriptDirectory;
        Profiles = copy.Profiles;
        Active = copy.Active;
        Bindings = copy.Bindings;
        Scripts = copy.Scripts;
        StarterVersion = copy.StarterVersion;
        ScriptWarnings = copy.ScriptWarnings;
        ProfileDigest = copy.ProfileDigest;
        ProfileSource = copy.ProfileSource;
        LibraryLoaded = true;
        FolderUnavailable = false;
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public string ScriptWarnings { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public Profile Current => Profiles[Active];

    public static Settings Load()
    {
        var settings = File.Exists(FileName) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName))! : Defaults();
        try { settings.Files.Initialize(settings); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            settings.ScriptWarnings = $"Cannot access scripts. Change the folder under Profiles or reload. {ex.Message}";
            settings.FolderUnavailable = true;
            if (Directory.Exists(settings.ScriptDirectory)) settings.Files.PublishState(settings);
        }
        return settings;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool FolderUnavailable { get; set; }

    public static ScriptEntry SlotExample() => new(Guid.NewGuid(), "Save game", "Save to slot {slot:1-10}", """
            sequence(binding_open_save_menu)
            tap("Down", args.slot - 1)
            tap("Enter")
            sequence(binding_close_save_menu)
            """);

    internal static ScriptEntry PauseScript() => new(Guid.NewGuid(), "Pause", "Pause", "tap(binding_pause_key)");
    internal static ScriptEntry ScreenshotScript() => new(Guid.NewGuid(), "Take Screenshot", "Take screenshot", "screenshot()");
    internal const int CurrentStarters = 2;

    public static Settings Defaults()
    {
        var save = new ScriptEntry(Guid.NewGuid(), "Quick Save", "Quick save", "tap(binding_quick_save_key)");
        var load = new ScriptEntry(Guid.NewGuid(), "Quick Load", "Quick load", "tap(binding_quick_load_key)");
        var quit = new ScriptEntry(Guid.NewGuid(), "Terminate this app", "Terminate this app", """
            if platform == "Windows" then
                chord("Alt", "F4")
            elseif platform == "macOS" then
                chord("Meta", "Q")
            elseif platform == "Linux" then
                chord("Alt", "F4")
            end
            """);
        var device = new ScriptEntry(Guid.NewGuid(), "Lock this device", "Lock this device", """
            if platform == "Windows" then
                lock_windows()
            elseif platform == "macOS" then
                chord("Ctrl", "Meta", "Q")
            elseif platform == "Linux" then
                chord("Meta", "L")
            end
            """);
        var pause = PauseScript();
        var screenshot = ScreenshotScript();
        return new Settings { StarterVersion = CurrentStarters, Scripts = [save, load, quit, device, pause, screenshot],
            Profiles = [new("Gaming", [save.Id, load.Id, pause.Id, screenshot.Id]), new("Desktop", [pause.Id, screenshot.Id])] };
    }

    public void Save()
    {
        Directory.CreateDirectory(Home);
        if (LibraryLoaded && !FolderUnavailable) Files.SyncProfiles(this);
        var temp = FileName + ".tmp";
        var metadata = (Settings)MemberwiseClone();
        metadata.Scripts = Scripts.Select(s => s.FileName == null ? s : s with { Lua = "" }).ToList();
        File.WriteAllText(temp, JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FileName, true);
        if (LibraryLoaded && !FolderUnavailable) Files.PublishState(this);
    }
}

public sealed record Invocation(ScriptEntry Script, Dictionary<string, int> Arguments, string? Phrase = null);

public sealed class CommandSet
{
    static readonly Regex Placeholder = new(@"^\{([a-z][a-z0-9_]*)(?::([0-9]{1,2})-([0-9]{1,2}))?\}$");
    readonly Dictionary<string, Invocation> phrases = [];
    readonly bool allowLeadingWords;
    public HashSet<string> Vocabulary { get; } = ["[unk]"];

    public CommandSet(IEnumerable<ScriptEntry> entries, bool allowLeadingWords = true)
    {
        this.allowLeadingWords = allowLeadingWords;
        foreach (var script in entries)
        {
            var words = script.Pattern.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length is 0 or > 20 || !words.Any(w => Regex.IsMatch(w, "^[a-z]+$")))
                throw new FormatException("Use a short English phrase with at least one literal word.");
            Expand(script, words, 0, "", new());
        }
    }

    static readonly string[] Small = "zero one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen".Split();
    static readonly string[] Tens = "zero ten twenty thirty forty fifty sixty seventy eighty ninety".Split();
    static string Number(int n) => n < 20 ? Small[n] : Tens[n / 10] + (n % 10 == 0 ? "" : " " + Small[n % 10]);

    void Expand(ScriptEntry script, string[] words, int i, string prefix, Dictionary<string, int> args)
    {
        if (i == words.Length)
        {
            var phrase = prefix.Trim();
            if (!phrases.TryAdd(phrase, new(script, new(args), phrase)))
                throw new FormatException($"Two active commands match “{phrase}”.");
            if (phrases.Count > 2000) throw new FormatException("Narrow the number ranges to at most 2,000 phrases.");
            Vocabulary.Add(phrase);
            Vocabulary.Add("do not " + phrase);
            return;
        }
        var word = words[i];
        if (Regex.IsMatch(word, "^[a-z]+$"))
        {
            Expand(script, words, i + 1, prefix + word + " ", args);
            return;
        }
        var m = Placeholder.Match(word);
        if (!m.Success) throw new FormatException("Use English words and placeholders such as {slot:1-10}.");
        var key = m.Groups[1].Value;
        int min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        int max = m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 99;
        if (min > max || !args.TryAdd(key, 0)) throw new FormatException("Use distinct names and increasing ranges within 0–99.");
        for (int n = min; n <= max; n++)
        {
            args[key] = n;
            Expand(script, words, i + 1, prefix + Number(n) + " ", args);
        }
        args.Remove(key);
        // Give the decoder an alternative to forcing adjacent out-of-range numbers into the allowed set.
        foreach (int n in new[] { min - 1, max + 1, max + 2 })
            if (n is >= 0 and <= 99) Vocabulary.Add(prefix + Number(n));
    }

    public Invocation? Match(string text)
    {
        var clean = Regex.Replace(text.Trim().ToLowerInvariant().TrimEnd('.', '!', '?'), @"\s+", " ");
        clean = Regex.Replace(clean, @"\b[0-9]{1,2}\b", m => Number(int.Parse(m.Value)));
        if (phrases.TryGetValue(clean, out var exact) || !allowLeadingWords) return exact;
        // Prefer the longest complete command at the end, including any numeric arguments.
        for (int i = clean.IndexOf(' '); i >= 0; i = clean.IndexOf(' ', i + 1))
            if (phrases.TryGetValue(clean[(i + 1)..], out var match)) return match;
        return null;
    }
}
