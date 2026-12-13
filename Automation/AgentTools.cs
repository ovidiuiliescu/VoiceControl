using System.Text.Json;
using System.Text.Json.Serialization;

namespace VoiceControl;

public sealed record AgentCheck(string Phrase, string? Script = null, string? Expect = null, string? Profile = null);
public sealed record AgentRequest(string Id, string Action, string? Profile = null, AgentCheck[]? Checks = null);
public sealed record CheckResult(string Phrase, string Script, Dictionary<string, int> Arguments, string Plan, string Profile);

public static class AgentTools
{
    public const string RequestFile = "agent-request.json";
    public const string ResultFile = "agent-result.json";
    public const string StateFile = "app-state.json";
    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    // Whitelist the public configuration. Do not serialize Settings, Lua or local execution grants.
    static object Profiles(Settings settings) => settings.Profiles.ToDictionary(p => p.Name, p => new
    {
        file = settings.ProfileSource?.Document.Version == 2 ? settings.ProfileSource.RelativePath(p.Name) : null,
        enabledScripts = settings.Scripts.Where(s => p.Enabled.Contains(s.Id)).Select(s => s.FileName),
        bindings = settings.Bindings.ToDictionary(b => b.Name, b => new
        {
            type = b.Kind.ToString(), value = b.Value(p.Name),
            source = b.Overrides.ContainsKey(p.Name) ? "override" : "default"
        })
    });

    internal static object WriteState(Settings settings)
    {
        bool loaded = settings.LibraryLoaded && !settings.FolderUnavailable;
        var state = new
        {
            version = 1, updatedAtUtc = DateTimeOffset.UtcNow, loaded,
            activeProfile = loaded ? settings.Current.Name : null,
            allowLeadingWords = settings.AllowLeadingWords,
            scripts = loaded ? settings.Scripts.ToDictionary(s => s.FileName!, s => new { s.Name, phrase = s.Pattern }) : null,
            profiles = loaded ? Profiles(settings) : null
        };
        var files = settings.Files;
        files.Write(Path.Combine(files.Folder, StateFile), JsonSerializer.Serialize(state, Options) + "\n", true);
        return state;
    }

    static CheckResult[] Check(Settings candidate, Profile fallback, AgentCheck[] checks)
    {
        var contexts = new Dictionary<string, (CommandSet Set, Dictionary<string, object> Values)>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        List<CheckResult> results = [];
        List<string> errors = [];
        foreach (var check in checks)
        {
            if (check == null || string.IsNullOrWhiteSpace(check.Phrase)) throw new FormatException("Supply a phrase for every check.");
            string name = check.Profile ?? fallback.Name;
            string? filename = null;
            try
            {
                limit.Token.ThrowIfCancellationRequested();
                if (!contexts.TryGetValue(name, out var context))
                {
                    var profile = candidate.Profiles.SingleOrDefault(p => p.Name == name)
                        ?? throw new FormatException("Unknown profile.");
                    context = (new CommandSet(candidate.Scripts.Where(s => profile.Enabled.Contains(s.Id)), candidate.AllowLeadingWords),
                        candidate.Bindings.ToDictionary(b => b.Name, b => b.Parse(b.Value(name))));
                    contexts.Add(name, context);
                }
                var hit = context.Set.Match(check.Phrase) ?? throw new FormatException("No match.");
                filename = hit.Script.FileName!;
                if (check.Script != null && check.Script != filename)
                    throw new FormatException($"Matched {filename}, expected {check.Script}.");
                // Planning only. This path has no keyboard, process launcher or lock action.
                var plan = Macros.Describe(Macros.Plan(hit, limit.Token, context.Values));
                if (check.Expect != null && plan != check.Expect)
                    throw new FormatException($"Planned '{plan}', expected '{check.Expect}'.");
                results.Add(new(check.Phrase, filename, hit.Arguments, plan, name));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add($"{name} / {filename ?? check.Phrase} for '{check.Phrase}': {ex.Message}");
            }
        }
        if (errors.Count != 0) throw new FormatException(string.Join("\n", errors));
        return results.ToArray();
    }

    // Always return to the captured UI context for the commit. The validation copy is detached.
    public static async Task<(bool Ok, bool Applied)> Respond(Settings live, Func<bool> canApply, bool offline = false)
    {
        var files = live.Files;
        string request = Path.Combine(files.Folder, RequestFile);
        string response = Path.Combine(files.Folder, ResultFile);
        if (!File.Exists(request)) throw new FileNotFoundException($"Missing {RequestFile}.");
        bool ok = false;
        string? id = null;
        bool applied = false;
        string json;
        string input = File.ReadAllText(request);
        try
        {
            var command = JsonSerializer.Deserialize<AgentRequest>(input, Options)
                ?? throw new InvalidDataException("Expected a JSON request.");
            id = command.Id;
            if (string.IsNullOrWhiteSpace(id) || command.Action is not ("validate" or "reload" or "state"))
                throw new InvalidDataException("Supply a unique id and an action of state, validate or reload.");
            if (offline && command.Action != "validate")
                throw new InvalidOperationException("Offline verification only supports validate. Start VoiceControl to apply the files.");
            if (command.Action == "state")
            {
                if (command.Profile != null || command.Checks is { Length: > 0 })
                    throw new InvalidDataException("Use validate to check saved edits.");
                var state = WriteState(live);
                files.Write(response, JsonSerializer.Serialize(new { id, ok = true, applied, state }, Options), true);
                return (true, false);
            }
            var original = live.CopyLibrary();
            var candidate = await Task.Run(() => files.ReadLibrary(original, true));
            var profile = command.Profile == null ? candidate.Current :
                candidate.Profiles.SingleOrDefault(p => p.Name == command.Profile)
                ?? throw new FormatException($"Unknown profile '{command.Profile}'.");
            var results = await Task.Run(() => Check(candidate, profile, command.Checks ?? []));
            if (command.Action == "reload")
            {
                if (!canApply() || live.ScriptDirectory != original.ScriptDirectory ||
                    live.ProfileDigest != original.ProfileDigest || live.AllowLeadingWords != original.AllowLeadingWords ||
                    !live.Scripts.SequenceEqual(original.Scripts))
                    throw new InvalidOperationException("Library busy or changed. Save any pending edits and retry.");
                if (File.ReadAllText(request) != input) throw new IOException("Request changed during verification.");
                files.VerifyUnchanged(candidate);
                var updated = live.CopyLibrary();
                updated.Adopt(candidate);
                files.Commit(live, updated);
                applied = true;
            }
            var enabled = candidate.Scripts.Where(s => profile.Enabled.Contains(s.Id)).Select(s => s.FileName);
            ok = true;
            json = JsonSerializer.Serialize(new { id, ok, applied, activeProfile = candidate.Current.Name,
                profile = profile.Name, enabledScripts = enabled, profiles = Profiles(candidate), checks = results }, Options);
        }
        catch (Exception ex)
        {
            var error = ex is OperationCanceledException ? "Dry run exceeded three seconds." : ex.Message;
            json = JsonSerializer.Serialize(new { id, ok = false, applied, error }, Options);
        }
        files.Write(response, json, true);
        return (ok, applied);
    }
}
