namespace VoiceControl;

internal static class ProfileEditor
{
    static Settings Draft(Settings settings)
    {
        if (settings.FolderUnavailable || !settings.LibraryLoaded)
            throw new InvalidOperationException("Reconnect the scripts folder before editing profiles.");
        var copy = settings.CopyLibrary();
        copy.Profiles = [.. settings.Profiles];
        copy.Bindings = settings.Bindings.Select(b => b with { Overrides = new(b.Overrides) }).ToList();
        return copy;
    }

    public static void Create(Settings settings, string name, Profile? source = null)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Any(char.IsControl) ||
            settings.Profiles.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Enter a distinct profile name.");
        var next = Draft(settings);
        var profile = new Profile(name, []);
        if (source != null)
        {
            if (!settings.Profiles.Contains(source)) throw new InvalidOperationException("Select a current profile.");
            profile.Enabled.UnionWith(source.Enabled);
            foreach (var binding in next.Bindings)
                if (binding.Overrides.TryGetValue(source.Name, out var value)) binding.Overrides[name] = value;
        }
        next.Profiles.Add(profile);
        if (source == null) next.Active = next.Profiles.Count - 1;
        settings.Files.Commit(settings, next);
    }

    public static string? Delete(Settings settings, Profile profile)
    {
        var next = Draft(settings);
        if (next.Profiles.Count <= 1) throw new InvalidOperationException("Keep at least one profile.");
        if (!next.Profiles.Remove(profile)) throw new InvalidOperationException("Select a current profile.");
        next.Active = Math.Max(0, next.Profiles.IndexOf(settings.Current));
        foreach (var binding in next.Bindings) binding.Overrides.Remove(profile.Name);
        var prior = settings.ProfileSource!;
        settings.Files.Commit(settings, next);
        try { prior.DeleteUnregisteredFile(settings.ScriptDirectory, profile.Name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return $"Profile removed. Could not delete {prior.RelativePath(profile.Name)}. {ex.Message}";
        }
        return null;
    }
}
