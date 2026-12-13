using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VoiceControl;

public static class ProfileArchive
{
    sealed record Value(string Name, VariableType Kind, string Data);
    sealed record Manifest(int Version, string Profile, Value[] Bindings, string[] Scripts);
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static void Export(Settings settings, Profile profile, Stream destination)
    {
        if (settings.FolderUnavailable) throw new IOException("Reconnect the scripts folder before exporting.");
        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        var values = settings.Bindings.Select(b => new Value(b.Name, b.Kind, b.Value(profile.Name))).ToArray();
        List<string> paths = [];
        foreach (var script in settings.Scripts.Where(s => profile.Enabled.Contains(s.Id)))
        {
            string path = $"scripts/{paths.Count + 1:D4}.lua";
            paths.Add(path);
            using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
            writer.Write(ScriptFiles.Format(script));
        }
        using var json = zip.CreateEntry("manifest.json").Open();
        JsonSerializer.Serialize(json, new Manifest(1, profile.Name, values, paths.ToArray()), Options);
    }

    public static Profile Import(Settings settings, Stream source)
    {
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        Stream Open(string name) => zip.GetEntry(name)?.Open() ?? throw new InvalidDataException($"Missing {name}.");
        using var json = Open("manifest.json");
        var data = JsonSerializer.Deserialize<Manifest>(json, Options);
        if (data is not { Version: 1, Profile.Length: > 0, Scripts: not null, Bindings: not null } ||
            string.IsNullOrWhiteSpace(data.Profile) || data.Profile.Any(char.IsControl))
            throw new InvalidDataException("This is not a supported VoiceControl profile.");

        string name = data.Profile.Trim();
        for (int i = 2; settings.Profiles.Any(p => string.Equals(name, p.Name, StringComparison.OrdinalIgnoreCase)); i++)
            name = $"{data.Profile.Trim()} ({i})";
        var profile = new Profile(name, []);
        var bindings = settings.Bindings.ToList();
        var seen = new HashSet<string>();
        foreach (var value in data.Bindings)
        {
            if (value is not { Name: not null, Data: not null } || !seen.Add(value.Name))
                throw new InvalidDataException("Missing or repeated binding in profile.");
            int index = bindings.FindIndex(b => b.Name == value.Name);
            var prior = index < 0 ? new ScriptBinding(value.Name, value.Kind, value.Data, []) : bindings[index];
            if (prior.Kind != value.Kind) throw new InvalidDataException($"{value.Name} already has a different type.");
            var next = prior with { Overrides = new(prior.Overrides) { [name] = value.Data } };
            next.Validate();
            if (index < 0) bindings.Add(next);
            else bindings[index] = next;
        }

        // Parse archive entries in memory. Never extract paths supplied by the ZIP.
        List<ScriptEntry> imports = [];
        for (int i = 0; i < data.Scripts.Length; i++)
        {
            string path = $"scripts/{i + 1:D4}.lua";
            if (data.Scripts[i] != path) throw new InvalidDataException("Unexpected script path.");
            using var reader = new StreamReader(Open(path), new UTF8Encoding(false, true));
            var item = ScriptFiles.Parse(reader.ReadToEnd());
            Macros.Validate(item.Lua);
            imports.Add(item);
        }
        _ = new CommandSet(imports);

        var previousBindings = settings.Bindings;
        var written = new List<ScriptEntry>();
        try
        {
            foreach (var item in imports)
            {
                var same = settings.Scripts.FirstOrDefault(s => !s.AllowRun &&
                    s.Name == item.Name && s.Pattern == item.Pattern && s.Lua == item.Lua);
                if (same != null) { profile.Enabled.Add(same.Id); continue; }
                var entry = settings.Files.Save(item, null);
                written.Add(entry);
                profile.Enabled.Add(entry.Id);
            }
            settings.Scripts.AddRange(written);
            settings.Bindings = bindings;
            settings.Profiles.Add(profile);
            settings.Save();
            return profile;
        }
        catch
        {
            settings.Bindings = previousBindings;
            settings.Profiles.Remove(profile);
            foreach (var script in written)
            {
                settings.Scripts.Remove(script);
                settings.Files.Delete(script);
            }
            throw;
        }
    }
}
