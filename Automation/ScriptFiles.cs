using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;

namespace VoiceControl;

public sealed class ScriptFiles(string folder)
{
    public static string DefaultFolder
    {
        get
        {
            var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(docs) || docs == home) docs = Path.Combine(home, "Documents");
            return Path.Combine(docs, "VoiceControlScripts");
        }
    }

    public string Folder { get; } = Path.GetFullPath(folder);
    static readonly UTF8Encoding Utf8 = new(false, true);
    static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(text)));

    public void Initialize(Settings settings)
    {
        Directory.CreateDirectory(Folder);

        // First start or upgrade from an embedded-only library. Never replace an agent's file.
        for (int i = 0; i < settings.Scripts.Count; i++)
        {
            var script = settings.Scripts[i];
            if (script.FileName is null) settings.Scripts[i] = Save(script, null);
        }
        WriteGuide();
        var candidate = ReadLibrary(settings, false);
        var original = candidate.ProfileSource;
        List<ScriptEntry> added = [];
        try
        {
            UpgradeStarters(candidate, added);
            Commit(settings, candidate);
        }
        catch
        {
            // Once the index references the script, keep it even if the local cache write failed.
            if (candidate.ProfileSource == original)
                foreach (var script in added) Delete(script);
            throw;
        }
    }

    void UpgradeStarters(Settings candidate, List<ScriptEntry> added)
    {
        if (candidate.StarterVersion >= Settings.CurrentStarters) return;
        if (candidate.StarterVersion < 1)
            Add(Settings.PauseScript(), "pause.lua", ScriptBinding.PauseKey());
        if (candidate.StarterVersion < 2)
            Add(Settings.ScreenshotScript(), "take-screenshot.lua");
        candidate.StarterVersion = Settings.CurrentStarters;

        void Add(ScriptEntry starter, string file, ScriptBinding? binding = null)
        {
            if (File.Exists(Path.Combine(Folder, file)) ||
                candidate.Scripts.Any(s => s.Name.Equals(starter.Name, StringComparison.OrdinalIgnoreCase) ||
                    new CommandSet([s]).Match(starter.Pattern) != null)) return;
            if (binding != null)
            {
                if (candidate.Bindings.Any(b => b.Name == binding.Name)) return;
                if (!candidate.Profiles.Any(p => p.Name == "Desktop")) binding.Overrides.Clear();
                candidate.Bindings.Add(binding);
            }
            var script = Save(starter, null);
            added.Add(script);
            candidate.Scripts.Add(script);
            foreach (var profile in candidate.Profiles.Where(p => p.Name is "Gaming" or "Desktop"))
            {
                try { _ = new CommandSet(candidate.Scripts.Where(s => profile.Enabled.Contains(s.Id))); }
                catch (FormatException) { continue; } // A full vocabulary must remain usable.
                profile.Enabled.Add(script.Id);
            }
        }
    }

    void WriteGuide()
    {
        using var source = typeof(ScriptFiles).Assembly.GetManifestResourceStream("VoiceControl.ScriptGuide")!;
        using var reader = new StreamReader(source);
        var guide = Path.Combine(Folder, "AGENTS.md");
        if (File.Exists(guide) && File.ReadLines(guide).FirstOrDefault() != "# Writing VoiceControl scripts"
            && !File.Exists(guide + ".original"))
            File.Copy(guide, guide + ".original");
        string path = Environment.ProcessPath!;
        string tool = Path.GetFileNameWithoutExtension(path) == "dotnet"
            ? $"\"{path}\" \"{typeof(App).Assembly.Location}\"" : $"\"{path}\"";
        Write(guide, reader.ReadToEnd().Replace("{{verify}}", tool + " --verify-library ."), true);
        string claude = Path.Combine(Folder, "CLAUDE.md");
        if (!Path.Exists(claude)) Write(claude, "@AGENTS.md\n", false);
    }

    public void ChangeFolder(Settings settings, string target)
    {
        var next = new ScriptFiles(target);
        Directory.CreateDirectory(next.Folder);
        var copy = settings.CopyLibrary();
        copy.ScriptDirectory = next.Folder;
        copy.ProfileDigest = null;
        copy.ProfileSource = null;
        foreach (var script in settings.Scripts.Where(s => s.FileName != null))
        {
            string dest = Path.Combine(next.Folder, script.FileName!);
            if (!File.Exists(dest))
            {
                if (!settings.FolderUnavailable) File.Copy(CheckCurrent(script), dest);
            }
            else if (Digest(File.ReadAllText(dest, Utf8)) != script.Digest)
                foreach (var profile in copy.Profiles) profile.Enabled.Remove(script.Id);
        }
        next.Initialize(copy);
        settings.Adopt(copy);
    }

    internal void Write(string path, string content, bool replace)
    {
        var temp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, content, Utf8);
            File.Move(temp, path, replace);
        }
        finally { File.Delete(temp); }
    }

    string ReadPath(string file)
    {
        if (file != Path.GetFileName(file) || !file.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid Lua filename.");
        string path = Path.Combine(Folder, file);
        if (new FileInfo(path).LinkTarget != null)
            throw new InvalidDataException("Use a regular file instead of a link.");
        return path;
    }

    ScriptEntry Read(string file, ScriptEntry? prior)
    {
        var path = ReadPath(file);
        return Parse(File.ReadAllText(path, Utf8), file, prior);
    }

    internal static ScriptEntry Parse(string content, string? file = null, ScriptEntry? prior = null)
    {
        using var input = new StringReader(content);
        string Header(string prefix, int limit)
        {
            string line = input.ReadLine() ?? "";
            var value = line.StartsWith(prefix, StringComparison.Ordinal) ? line[prefix.Length..].Trim() : "";
            if (value.Length == 0 || value.Length > limit)
                throw new FormatException($"Expected {prefix} followed by up to {limit} characters.");
            return value;
        }
        string name = Header("-- @name ", 54);
        string pattern = Header("-- @phrase ", 200);
        string lua = input.ReadToEnd();
        if (string.IsNullOrWhiteSpace(lua)) throw new FormatException("Include a Lua body.");
        var digest = Digest(content);
        return new ScriptEntry(prior?.Id ?? Guid.NewGuid(), name, pattern, lua,
            prior?.AllowRun == true && prior.Digest == digest, file, digest);
    }

    string CheckCurrent(ScriptEntry prior)
    {
        var file = prior.FileName!;
        if (!File.Exists(Path.Combine(Folder, file)) || Read(file, prior).Digest != prior.Digest)
            throw new IOException("This script changed on disk. Reload before editing it.");
        return ReadPath(file);
    }

    public ScriptEntry Save(ScriptEntry entry, ScriptEntry? prior)
    {
        string path;
        if (prior?.FileName != null) path = CheckCurrent(prior);
        else
        {
            string stem = Regex.Replace(entry.Name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            if (stem == "") stem = "script";
            path = Path.Combine(Folder, stem + ".lua");
            if (File.Exists(path)) path = Path.Combine(Folder, $"{stem}-{entry.Id.ToString("N")[..8]}.lua");
        }
        var content = Format(entry);
        Write(path, content, prior?.FileName != null);
        return entry with { FileName = Path.GetFileName(path), Digest = Digest(content) };
    }

    internal static string Format(ScriptEntry entry) => $"-- @name {entry.Name}\n-- @phrase {entry.Pattern}\n{entry.Lua}";

    public void Delete(ScriptEntry entry) => File.Delete(CheckCurrent(entry));

    string ProfilesPath => Path.Combine(Folder, ProfileBundle.Index);

    internal void PublishState(Settings settings)
    {
        try { AgentTools.WriteState(settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            settings.ScriptWarnings += $"\nCould not refresh app-state.json. {ex.Message}";
        }
    }

    internal void VerifyUnchanged(Settings candidate)
    {
        if (ProfileBundle.Read(Folder).Digest != candidate.ProfileDigest ||
            Directory.EnumerateFiles(Folder).Count(f => f.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) != candidate.Scripts.Count)
            throw new IOException("Library changed during verification. Retry with a fresh request.");
        foreach (var script in candidate.Scripts) CheckCurrent(script);
    }

    internal static bool IsLibraryPath(string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return false;
        string? parent = Path.GetDirectoryName(relative);
        if (string.IsNullOrEmpty(parent))
            return relative.Equals(ProfileBundle.Index, StringComparison.OrdinalIgnoreCase) ||
                relative.Equals("profiles", StringComparison.OrdinalIgnoreCase) ||
                relative.EndsWith(".lua", StringComparison.OrdinalIgnoreCase);
        return parent.Equals("profiles", StringComparison.OrdinalIgnoreCase) &&
            relative.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    internal bool HasChanges(Settings snapshot)
    {
        if (!ProfileBundle.Read(Folder).SameConfiguration(snapshot.ProfileSource)) return true;
        var known = snapshot.Scripts.ToDictionary(s => s.FileName!, s => s.Digest);
        foreach (var path in Directory.EnumerateFiles(Folder))
        {
            if (!path.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) continue;
            string file = Path.GetFileName(path);
            if (!known.Remove(file, out var saved) || Digest(File.ReadAllText(ReadPath(file), Utf8)) != saved)
                return true;
        }
        return known.Count != 0;
    }

    internal void SyncProfiles(Settings settings)
    {
        var source = ProfileBundle.Save(this, settings);
        settings.ProfileSource = source;
        settings.ProfileDigest = source.Digest;
    }

    public void Reload(Settings settings)
    {
        var candidate = ReadLibrary(settings, false);
        Commit(settings, candidate);
    }

    internal void Commit(Settings settings, Settings candidate)
    {
        candidate.Save();
        settings.Adopt(candidate);
    }

    internal Settings ReadLibrary(Settings source, bool strict)
    {
        var settings = source.CopyLibrary();
        var order = settings.Scripts.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var known = settings.Scripts.Where(s => s.FileName != null).ToDictionary(s => s.FileName!);
        List<ScriptEntry> loaded = [];
        List<string> errors = [];
        foreach (var path in Directory.EnumerateFiles(Folder).Order(StringComparer.Ordinal))
        {
            if (!path.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) continue;
            var file = Path.GetFileName(path);
            try
            {
                var item = Read(file, known.GetValueOrDefault(file));
                _ = new CommandSet([item]);
                Macros.Validate(item.Lua);
                loaded.Add(item);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException
                or ArgumentException or MoonSharp.Interpreter.InterpreterException)
            {
                errors.Add($"{file} — {ex.Message}");
            }
        }

        settings.Scripts = loaded.OrderBy(s => order.GetValueOrDefault(s.Id, int.MaxValue)).ToList();
        if (strict && errors.Count != 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors));
        if (File.Exists(ProfilesPath))
        {
            var sourceFiles = ProfileBundle.Read(Folder);
            if (strict || sourceFiles.Digest != settings.ProfileDigest) sourceFiles.Document.Apply(settings);
            settings.ProfileSource = sourceFiles;
            settings.ProfileDigest = sourceFiles.Digest;
        }
        else if (strict || settings.ProfileDigest != null) throw new InvalidDataException("Missing profiles.json.");
        // Revalidate the combined vocabulary, preferring unchanged commands on collisions.
        foreach (var profile in settings.Profiles)
        {
            var active = loaded.Where(s => profile.Enabled.Contains(s.Id)).ToList();
            profile.Enabled.Clear();
            try
            {
                _ = new CommandSet(active);
                profile.Enabled.UnionWith(active.Select(s => s.Id));
                continue;
            }
            catch (FormatException) { /* Isolate the conflicting commands below. */ }
            List<ScriptEntry> accepted = [];
            foreach (var entry in active.OrderByDescending(s => known.GetValueOrDefault(s.FileName!)?.Digest == s.Digest))
            {
                try
                {
                    _ = new CommandSet(accepted.Append(entry));
                    accepted.Add(entry);
                    profile.Enabled.Add(entry.Id);
                }
                catch (FormatException ex) { errors.Add($"{entry.FileName} disabled in {profile.Name} — {ex.Message}"); }
            }
        }
        settings.ScriptWarnings = string.Join(Environment.NewLine, errors);
        settings.FolderUnavailable = false;
        settings.LibraryLoaded = true;
        return settings;
    }
}
