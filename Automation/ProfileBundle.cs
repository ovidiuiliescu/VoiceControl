using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VoiceControl;

// Retain the exact source of each file for stale-write detection and to avoid
// reformatting unrelated agent edits. Only the index can register a profile.
internal sealed class ProfileBundle(ProfileDocument document, Dictionary<string, string> names,
    Dictionary<string, string> raw)
{
    internal const string Index = "profiles.json";
    const string DirectoryName = "profiles";
    sealed record Manifest(int Version, string ActiveProfile, Dictionary<string, ProfileDocument.BindingSpec> Bindings,
        Dictionary<string, string> Profiles);

    internal ProfileDocument Document { get; } = document;
    internal Dictionary<string, string> Names { get; } = names;
    readonly Dictionary<string, string> files = raw;
    internal string Digest { get; } = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(raw)));
    internal string RelativePath(string name) => $"{DirectoryName}/{Names[name]}";

    internal bool SameConfiguration(ProfileBundle? other) => other != null &&
        (Digest == other.Digest || (Names.SequenceEqual(other.Names) && Json(Document) == Json(other.Document)));

    // Called only for an explicit UI deletion, after the new index has been published.
    internal void DeleteUnregisteredFile(string folder, string name)
    {
        string path = Path.Combine(ProfileDirectory(folder), Names[name]);
        if (Read(folder).Names.Values.Contains(Names[name], StringComparer.OrdinalIgnoreCase) ||
            ReadFile(path) != files[RelativePath(name)])
            throw new IOException("The profile file changed during deletion.");
        File.Delete(path);
    }
    static string Json<T>(T value) => JsonSerializer.Serialize(value, ProfileDocument.Options) + "\n";
    static bool Reserved(string stem) => Regex.IsMatch(stem, "^(con|prn|aux|nul|com[0-9]|lpt[0-9])$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static string ProfileDirectory(string folder)
    {
        string path = Path.Combine(folder, DirectoryName);
        if (new DirectoryInfo(path).LinkTarget != null)
            throw new InvalidDataException("The profiles directory cannot be a symbolic link.");
        return path;
    }

    static string ReadFile(string path)
    {
        if (new FileInfo(path).LinkTarget != null) throw new InvalidDataException($"Use a regular file for {Path.GetFileName(path)}.");
        if (!File.Exists(path)) throw new InvalidDataException($"Missing {Path.GetFileName(path)}.");
        return File.ReadAllText(path, new UTF8Encoding(false, true));
    }

    internal static ProfileBundle Read(string folder)
    {
        string current = Index;
        try
        {
            string json = ReadFile(Path.Combine(folder, Index));
            var sources = new Dictionary<string, string> { [Index] = json };
            using var root = JsonDocument.Parse(json);
            if (root.RootElement.ValueKind != JsonValueKind.Object ||
                !root.RootElement.TryGetProperty("version", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number))
                throw new JsonException("Missing or invalid version.");
            if (number == 1)
                return new(JsonSerializer.Deserialize<ProfileDocument>(json, ProfileDocument.Options)!, [], sources);
            if (number != 2) throw new JsonException("Expected version 1 or 2.");
            var index = JsonSerializer.Deserialize<Manifest>(json, ProfileDocument.Options)!;
            var profiles = new Dictionary<string, ProfileDocument.ProfileSpec>();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string directory = ProfileDirectory(folder);
            foreach (var (name, file) in index.Profiles)
            {
                current = $"{Index} / {name}";
                if (file == null || !Regex.IsMatch(file, @"\A[a-zA-Z0-9_-]+\.json\z") ||
                    Reserved(Path.GetFileNameWithoutExtension(file)) || !used.Add(file))
                    throw new JsonException($"Invalid or repeated profile filename '{file}'.");
                current = $"{DirectoryName}/{file}";
                string text = ReadFile(Path.Combine(directory, file));
                sources.Add(current, text);
                profiles.Add(name, JsonSerializer.Deserialize<ProfileDocument.ProfileSpec>(text, ProfileDocument.Options)
                    ?? throw new JsonException("Expected a profile object."));
            }
            return new(new ProfileDocument(2, index.ActiveProfile, index.Bindings, profiles), index.Profiles, sources);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
        {
            throw new InvalidDataException($"{current} — {ex.Message}", ex);
        }
    }

    internal static ProfileBundle Save(ScriptFiles library, Settings settings)
    {
        var previous = settings.ProfileSource;
        string folder = library.Folder;
        string directory = ProfileDirectory(folder);
        var doc = ProfileDocument.From(settings);
        var filenames = new Dictionary<string, string>();
        var taken = new HashSet<string>(previous?.Names.Values ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var desired = new Dictionary<string, string>();
        foreach (var (name, profile) in doc.Profiles)
        {
            string? filename = previous?.Names.GetValueOrDefault(name);
            if (filename == null)
            {
                string stem = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
                if (stem == "" || Reserved(stem)) stem = "profile";
                if (stem.Length > 80) stem = stem[..80];
                filename = stem + ".json";
                for (int i = 2; !taken.Add(filename) || Path.Exists(Path.Combine(directory, filename)); i++)
                    filename = $"{stem}-{i}.json";
            }
            filenames.Add(name, filename);
            string relative = $"{DirectoryName}/{filename}";
            bool unchanged = previous?.Document.Version == 2 &&
                previous.Document.Profiles.TryGetValue(name, out var old) &&
                old.Scripts.ToHashSet().SetEquals(profile.Scripts) &&
                old.Bindings.Count == profile.Bindings.Count &&
                old.Bindings.All(pair => profile.Bindings.GetValueOrDefault(pair.Key) == pair.Value);
            desired.Add(relative, unchanged ? previous!.files[relative] : Json(profile));
        }
        var index = new Manifest(2, doc.ActiveProfile, doc.Bindings, filenames);
        var next = new Dictionary<string, string> { [Index] = previous?.Document.Version == 2 &&
            Json(index) == Json(new Manifest(2, previous.Document.ActiveProfile, previous.Document.Bindings, previous.Names))
                ? previous.files[Index] : Json(index) };
        foreach (var pair in desired) next.Add(pair.Key, pair.Value);
        var updated = new ProfileBundle(doc, filenames, next);
        if (updated.Digest == previous?.Digest) return previous;

        var indexPath = Path.Combine(folder, Index);
        if (previous == null ? Path.Exists(indexPath) : !File.Exists(indexPath) || Read(folder).Digest != previous.Digest)
            throw new IOException("Profile files changed on disk. Reload before changing profiles or bindings.");

        Directory.CreateDirectory(directory);
        if (previous?.Document.Version == 1)
        {
            string backup = indexPath + ".v1.bak";
            if (!File.Exists(backup)) library.Write(backup, previous.files[Index], false);
            else if (ReadFile(backup) != previous.files[Index])
                library.Write(indexPath + $".{Guid.NewGuid():N}.v1.bak", previous.files[Index], false);
        }

        // Publish the index last. Restore earlier writes on failure, but never undo a newer edit.
        var written = new Stack<(string Path, string? Before, string After)>();
        try
        {
            foreach (var (file, content) in desired.Append(new KeyValuePair<string, string>(Index, next[Index])))
            {
                string? old = previous?.files.GetValueOrDefault(file);
                if (content == old) continue;
                string path = Path.Combine(folder, file);
                if (old != null && ReadFile(path) != old) throw new IOException($"{file} changed during save.");
                library.Write(path, content, old != null);
                written.Push((path, old, content));
            }
        }
        catch
        {
            foreach (var item in written)
            {
                if (!File.Exists(item.Path) || ReadFile(item.Path) != item.After) continue;
                if (item.Before == null) File.Delete(item.Path);
                else library.Write(item.Path, item.Before, true);
            }
            throw;
        }
        return updated;
    }
}
