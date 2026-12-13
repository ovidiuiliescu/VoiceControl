using System.Text.Json;
using System.Text.Json.Serialization;

namespace VoiceControl;

// In-memory profile configuration. Version 1 stored this shape directly in profiles.json.
internal sealed record ProfileDocument(
    int Version, string ActiveProfile, Dictionary<string, ProfileDocument.BindingSpec> Bindings,
    Dictionary<string, ProfileDocument.ProfileSpec> Profiles)
{
    internal sealed record BindingSpec(VariableType Type, string Default);
    internal sealed record ProfileSpec(string[] Scripts, Dictionary<string, string> Bindings);

    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    internal static ProfileDocument From(Settings settings)
    {
        var bindings = settings.Bindings.ToDictionary(b => b.Name, b => new BindingSpec(b.Kind, b.Default));
        var profiles = settings.Profiles.ToDictionary(p => p.Name, p => new ProfileSpec(
            settings.Scripts.Where(s => p.Enabled.Contains(s.Id)).Select(s => s.FileName!).ToArray(),
            settings.Bindings.Where(b => b.Overrides.ContainsKey(p.Name)).ToDictionary(b => b.Name, b => b.Value(p.Name))));
        return new ProfileDocument(2, settings.Current.Name, bindings, profiles);
    }

    internal void Apply(Settings candidate)
    {
        try
        {
            var files = candidate.Scripts.ToDictionary(s => s.FileName!);
            var definitions = new Dictionary<string, ScriptBinding>();
            foreach (var (name, spec) in Bindings)
            {
                if (spec == null) throw new FormatException($"Missing binding definition for {name}.");
                var binding = new ScriptBinding(name, spec.Type, spec.Default, []);
                try { binding.Validate(); }
                catch (Exception ex) { throw new FormatException($"{name}: {ex.Message}", ex); }
                definitions.Add(name, binding);
            }
            List<Profile> profiles = [];
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, spec) in Profiles)
            {
                if (name.Length == 0 || name != name.Trim() || name.Any(char.IsControl) || !names.Add(name) || spec == null)
                    throw new FormatException($"Invalid or repeated profile name '{name}'.");
                var enabled = new HashSet<Guid>();
                foreach (string file in spec.Scripts)
                {
                    if (file == null || !files.TryGetValue(file, out var item))
                        throw new FormatException($"{name}: missing or invalid script '{file}'.");
                    if (!enabled.Add(item.Id)) throw new FormatException($"{name}: repeated script '{file}'.");
                }
                foreach (var (key, value) in spec.Bindings)
                {
                    if (value == null || !definitions.TryGetValue(key, out var binding))
                        throw new FormatException($"{name}: unknown binding or missing value '{key}'.");
                    try { binding.Parse(value); }
                    catch (Exception ex) { throw new FormatException($"{name} / {key}: {ex.Message}", ex); }
                    binding.Overrides.Add(name, value);
                }
                try { _ = new CommandSet(candidate.Scripts.Where(s => enabled.Contains(s.Id))); }
                catch (FormatException ex) { throw new FormatException($"{name}: {ex.Message}", ex); }
                profiles.Add(new(name, enabled));
            }
            int active = profiles.FindIndex(p => p.Name == ActiveProfile);
            if (active < 0) throw new FormatException($"Unknown activeProfile '{ActiveProfile}'.");
            candidate.Profiles = profiles;
            candidate.Bindings = definitions.Values.ToList();
            candidate.Active = active;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            throw new InvalidDataException($"profiles.json — {ex.Message}", ex);
        }
    }
}
