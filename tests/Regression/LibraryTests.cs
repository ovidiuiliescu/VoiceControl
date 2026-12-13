using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoiceControl;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Regression;

public abstract class IsolatedTest : IDisposable
{
    readonly string? prior = Environment.GetEnvironmentVariable("VOICECONTROL_HOME");
    protected readonly string Home = Directory.CreateTempSubdirectory("VoiceControl-").FullName;

    protected IsolatedTest() => Environment.SetEnvironmentVariable("VOICECONTROL_HOME", Home);
    public void Dispose()
    {
        Environment.SetEnvironmentVariable("VOICECONTROL_HOME", prior);
        Directory.Delete(Home, true);
    }
}

public class LibraryTests : IsolatedTest
{
    readonly Settings live = Settings.Defaults();
    string FileIn(string name) => Path.Combine(live.ScriptDirectory, name);
    string Profiles => FileIn("profiles.json");
    string ProfilePath(string file) => FileIn(Path.Combine("profiles", file));
    JsonNode State() => JsonNode.Parse(File.ReadAllText(FileIn(AgentTools.StateFile)))!;
    JsonNode Document() => JsonNode.Parse(File.ReadAllText(Profiles))!;
    void Edit(Action<JsonNode> edit)
    {
        var doc = Document();
        var index = doc["profiles"]!.AsObject();
        var profiles = new JsonObject();
        foreach (var (name, file) in index)
            profiles[name] = JsonNode.Parse(File.ReadAllText(ProfilePath((string)file!)));
        doc["profiles"] = profiles;
        edit(doc);
        foreach (var (name, profile) in profiles)
        {
            index[name] ??= name.ToLowerInvariant() + ".json";
            File.WriteAllText(ProfilePath((string)index[name]!), profile!.ToJsonString());
        }
        doc["profiles"] = index;
        File.WriteAllText(Profiles, doc.ToJsonString());
    }

    public LibraryTests()
    {
        live.ScriptDirectory = Path.Combine(Home, "Scripts");
        live.Files.Initialize(live);
    }

    [Fact]
    public async Task ScreenshotPreviewAndAgentChecksDoNotCapture()
    {
        var result = await Request(checks: [new("take screenshot", "take-screenshot.lua", "Save screenshot to Desktop", "Gaming"),
            new("please take screenshot", "take-screenshot.lua", "Save screenshot to Desktop", "Desktop")]);
        Assert.True((bool)result["ok"]!, result.ToString());
        var script = live.Scripts.Single(s => s.FileName == "take-screenshot.lua");
        Assert.False(script.AllowRun);
        Assert.IsType<Screenshot>(Assert.Single(Macros.Plan(new(script, []))));
        Assert.Throws<MoonSharp.Interpreter.ScriptRuntimeException>(() =>
            Macros.Plan(new(script with { Lua = "screenshot('elsewhere')" }, [])).ToList());
    }

    [Fact]
    public void ScreenshotWritesDistinctPngFilesAndHonorsCancellation()
    {
        string desktop = Path.Combine(Home, "Desktop");
        using var cancel = new CancellationTokenSource();
        SkiaSharp.SKBitmap Capture()
        {
            var bitmap = new SkiaSharp.SKBitmap(24, 16);
            bitmap.Erase(SkiaSharp.SKColors.Coral);
            return bitmap;
        }
        string first = ScreenCapture.Save(desktop, Capture, cancel.Token);
        string second = ScreenCapture.Save(desktop, Capture, cancel.Token);
        Assert.NotEqual(first, second);
        Assert.StartsWith(Path.Combine(desktop, "VoiceControl "), first);
        Assert.EndsWith(".png", first);
        using var png = SkiaSharp.SKBitmap.Decode(first);
        Assert.Equal((24, 16), (png.Width, png.Height));
        Assert.Equal(SkiaSharp.SKColors.Coral, png.GetPixel(0, 0));
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            ScreenCapture.Save(desktop, () => throw new Exception("Unexpected capture"), cancel.Token));
        Assert.Equal(2, Directory.GetFiles(desktop).Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("take-screenshot.lua")]
    [InlineData("existing.lua")]
    public void ScreenshotUpgradeIsOnceOnlyAndPreservesExistingCommands(string? custom)
    {
        var original = live.Scripts.Single(s => s.FileName == "take-screenshot.lua");
        live.Files.Delete(original);
        live.Scripts.Remove(original);
        foreach (var profile in live.Profiles) profile.Enabled.Remove(original.Id);
        live.Profiles.Add(new("Custom", []));
        live.StarterVersion = 1;
        live.Save();
        const string userScript = "-- @name My capture\n-- @phrase Take screenshot\ntap('F12')";
        if (custom != null) File.WriteAllText(FileIn(custom), userScript);
        var saved = Settings.Load();
        var script = Assert.Single(saved.Scripts, s => s.Pattern == "Take screenshot");
        Assert.Empty(saved.Profiles.Last().Enabled);
        if (custom == null)
        {
            Assert.All(saved.Profiles.Take(2), p => Assert.Contains(script.Id, p.Enabled));
            saved.Files.Delete(script);
            saved.Scripts.Remove(script);
            foreach (var profile in saved.Profiles) profile.Enabled.Remove(script.Id);
            saved.Save();
            Assert.DoesNotContain(Settings.Load().Scripts, s => s.Pattern == "Take screenshot");
        }
        else
        {
            Assert.Equal(userScript, File.ReadAllText(FileIn(custom)));
            Assert.All(saved.Profiles, p => Assert.DoesNotContain(script.Id, p.Enabled));
        }
    }

    [Fact]
    public async Task BundledPauseResolvesPerProfileWithoutSendingKeys()
    {
        Assert.Contains("tap(binding_pause_key)", File.ReadAllText(FileIn("pause.lua")));
        var result = await Request(checks: [new("pause", "pause.lua", "Escape", "Gaming"),
            new("please pause", "pause.lua", "Pause", "Desktop")]);
        Assert.True((bool)result["ok"]!, result.ToString());
        var down = Keyboard.WindowsInput("PAUSE", true);
        Assert.Equal(0x13, down.VirtualKey);
        Assert.Equal(0, down.Scan);
        Assert.Equal(0u, down.Flags);
        Assert.Equal(2u, Keyboard.WindowsInput("Pause", false).Flags);
    }

    void RemovePause(int version)
    {
        var pause = live.Scripts.Single(s => s.Name == "Pause");
        live.Files.Delete(pause);
        live.Scripts.Remove(pause);
        foreach (var profile in live.Profiles) profile.Enabled.Remove(pause.Id);
        live.Bindings.RemoveAll(b => b.Name == "binding_pause_key");
        live.StarterVersion = version;
        live.Save();
    }

    [Fact]
    public void UpgradeAddsPauseOnceAndLeavesCustomProfilesAlone()
    {
        live.Bindings[0].Overrides["Gaming"] = "F6";
        live.Profiles.Add(new("Custom", [live.Scripts[0].Id]));
        live.Active = 2;
        RemovePause(0);
        var upgraded = Settings.Load();
        Assert.False(upgraded.FolderUnavailable, upgraded.ScriptWarnings);
        Assert.Equal("Custom", upgraded.Current.Name);
        Assert.Single(upgraded.Current.Enabled);
        Assert.Equal("F6", upgraded.Bindings[0].Value("Gaming"));
        var pause = upgraded.Scripts.Single(s => s.Name == "Pause");
        Assert.All(upgraded.Profiles.Take(2), p => Assert.Contains(pause.Id, p.Enabled));
        Assert.Equal("Pause", upgraded.Bindings.Single(b => b.Name == "binding_pause_key").Value("Desktop"));
        upgraded.Profiles[0].Enabled.Remove(pause.Id);
        upgraded.Save();
        Assert.DoesNotContain(pause.Id, Settings.Load().Profiles[0].Enabled);
        live.Adopt(upgraded);
        RemovePause(1);
        Assert.DoesNotContain(Settings.Load().Scripts, s => s.Name == "Pause");
    }

    [Fact]
    public void UpgradeNeverEnablesOrOverwritesUserPause()
    {
        RemovePause(0);
        const string custom = "-- @name My pause\n-- @phrase Pause\ntap('F7')";
        File.WriteAllText(FileIn("pause.lua"), custom);
        var saved = Settings.Load();
        Assert.Equal(custom, File.ReadAllText(FileIn("pause.lua")));
        var script = Assert.Single(saved.Scripts, s => s.Pattern == "Pause");
        Assert.All(saved.Profiles, p => Assert.DoesNotContain(script.Id, p.Enabled));
    }

    [Fact]
    public void CloneAndDeleteKeepInheritedDefaultsAndSharedFiles()
    {
        var desktop = live.Profiles[1];
        ProfileEditor.Create(live, "Work", desktop);
        Assert.Equal("Gaming", live.Current.Name);
        var work = live.Profiles.Last();
        Assert.True(work.Enabled.SetEquals(desktop.Enabled));
        Assert.NotSame(work.Enabled, desktop.Enabled);
        Assert.Equal("Pause", live.Bindings.Single(b => b.Name == "binding_pause_key").Overrides["Work"]);
        Assert.False(live.Bindings[0].Overrides.ContainsKey("Work"));
        Assert.Throws<ArgumentException>(() => ProfileEditor.Create(live, " work ", desktop));
        live.Active = 2;
        live.Save();
        Assert.Null(ProfileEditor.Delete(live, desktop));
        Assert.Equal("Work", Settings.Load().Current.Name);
        Assert.False(File.Exists(ProfilePath("desktop.json")));
        Assert.Null(ProfileEditor.Delete(live, work));
        Assert.Equal("Gaming", Settings.Load().Current.Name);
        Assert.Null(State()["profiles"]!["Work"]);
        Assert.All(live.Bindings, b => Assert.Empty(b.Overrides));
        Assert.True(File.Exists(FileIn("pause.lua")));
        Assert.Throws<InvalidOperationException>(() => ProfileEditor.Delete(live, live.Current));
    }

    [Fact]
    public void ProfileEditsRespectConcurrentFileChanges()
    {
        var desktop = live.Profiles[1];
        File.AppendAllText(ProfilePath("desktop.json"), " ");
        Assert.Throws<IOException>(() => ProfileEditor.Delete(live, desktop));
        Assert.Throws<IOException>(() => ProfileEditor.Create(live, "Work", desktop));
        Assert.Equal(2, live.Profiles.Count);
        Assert.EndsWith(" ", File.ReadAllText(ProfilePath("desktop.json")));
        Assert.False(File.Exists(ProfilePath("work.json")));
    }

    async Task<JsonNode> Request(string action = "validate", AgentCheck[]? checks = null,
        string? profile = null, Func<bool>? ready = null, bool offline = false)
    {
        string id = Guid.NewGuid().ToString();
        File.WriteAllText(FileIn(AgentTools.RequestFile), JsonSerializer.Serialize(new AgentRequest(id, action, profile, checks)));
        var status = await AgentTools.Respond(live, ready ?? (() => true), offline);
        var result = JsonNode.Parse(File.ReadAllText(FileIn(AgentTools.ResultFile)))!;
        Assert.Equal(id, (string?)result["id"]);
        Assert.Equal(status.Ok, (bool)result["ok"]!);
        Assert.Equal(status.Applied, (bool)result["applied"]!);
        return result;
    }

    [Fact]
    public void UpgradeKeepsV1BackupAndSeparatesProfilesWithoutOverwritingExistingFiles()
    {
        live.Profiles.Add(new("Game / one", [live.Scripts[0].Id]));
        live.Profiles.Add(new("Game : one", [live.Scripts[1].Id]));
        live.Active = 2;
        live.Bindings[0].Overrides["Game / one"] = "F6";
        string legacy = JsonSerializer.Serialize(ProfileDocument.From(live) with { Version = 1 }, ProfileDocument.Options);
        string previous = File.ReadAllText(ProfilePath("gaming.json"));
        File.WriteAllText(Profiles, legacy);
        var saved = Settings.Load();
        Assert.False(saved.FolderUnavailable, saved.ScriptWarnings);
        Assert.Equal(legacy, File.ReadAllText(Profiles + ".v1.bak"));
        Assert.Equal(previous, File.ReadAllText(ProfilePath("gaming.json")));
        var index = Document();
        Assert.Equal(2, (int)index["version"]!);
        var files = index["profiles"]!.AsObject().Select(pair => (string)pair.Value!).ToArray();
        Assert.Equal(4, files.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(files, f => Assert.True(File.Exists(ProfilePath(f))));
        Assert.Equal("Game / one", saved.Current.Name);
        Assert.Equal("F6", saved.ResolveBindings()["binding_quick_save_key"]);
        var again = Settings.Load();
        Assert.Equal(saved.ProfileDigest, again.ProfileDigest);
        Assert.Equal("Game / one", again.Current.Name);
        Assert.Equal(legacy, File.ReadAllText(Profiles + ".v1.bak"));
    }

    [Fact]
    public async Task StateDistinguishesLiveFromDraftAndChecksAllProfilesBeforeApplying()
    {
        const string key = "binding_quick_save_key";
        string gaming = ProfilePath("gaming.json"), desktop = ProfilePath("desktop.json");
        string original = File.ReadAllText(gaming);
        File.WriteAllText(desktop, """
            {"scripts":["quick-save.lua"],"bindings":{"binding_quick_save_key":"F6"}}
            """);
        AgentCheck[] checks = [new("quick save", Expect: "F5", Profile: "Gaming"),
            new("quick save", Expect: "F6", Profile: "Desktop")];
        var preview = await Request(checks: checks);
        Assert.True((bool)preview["ok"]!, preview.ToString());
        Assert.Equal("Desktop", (string?)preview["checks"]![1]!["profile"]);
        Assert.Equal("F6", (string?)preview["profiles"]!["Desktop"]!["bindings"]![key]!["value"]);
        var current = (await Request("state"))["state"]!;
        Assert.True((bool)current["loaded"]!);
        Assert.Equal(6, current["scripts"]!.AsObject().Count);
        Assert.Equal(2, current["profiles"]!["Desktop"]!["enabledScripts"]!.AsArray().Count);
        Assert.Equal("F5", (string?)current["profiles"]!["Desktop"]!["bindings"]![key]!["value"]);
        Assert.DoesNotContain("allowRun", current.ToJsonString());
        Assert.DoesNotContain("tap(", current.ToJsonString());
        Assert.DoesNotContain("sampleMode", current.ToJsonString());
        var failed = await Request("reload", [checks[0] with { Expect = "F8" }, checks[1] with { Expect = "F7" }]);
        Assert.False((bool)failed["applied"]!);
        Assert.Contains("Gaming", (string?)failed["error"]);
        Assert.Contains("Desktop", (string?)failed["error"]);
        Assert.True(live.Profiles[1].Enabled.SetEquals(live.Scripts.Where(s => s.Name is "Pause" or "Take Screenshot").Select(s => s.Id)));
        Assert.Equal(2, State()["profiles"]!["Desktop"]!["enabledScripts"]!.AsArray().Count);
        var applied = await Request("reload", checks);
        Assert.True((bool)applied["applied"]!, applied.ToString());
        Assert.Equal("Gaming", live.Current.Name);
        var profiles = State()["profiles"]!;
        Assert.Equal("profiles/desktop.json", (string?)profiles["Desktop"]!["file"]);
        Assert.Equal("override", (string?)profiles["Desktop"]!["bindings"]![key]!["source"]);
        Assert.Equal("default", (string?)profiles["Gaming"]!["bindings"]![key]!["source"]);
        Assert.Equal("F6", (string?)profiles["Desktop"]!["bindings"]![key]!["value"]);
        Assert.Equal(original, File.ReadAllText(gaming));
        Assert.Equal("F6", Settings.Load().Bindings[0].Value("Desktop"));
        Assert.False((bool)(await Request("state", offline: true))["ok"]!);
    }

    [Fact]
    public async Task UiChangesAreScopedAndStateTracksTheSelection()
    {
        string gaming = ProfilePath("gaming.json");
        const string custom = """{"scripts":["quick-load.lua","quick-save.lua"],"bindings":{}}""";
        File.WriteAllText(gaming, custom);
        Assert.True((bool)(await Request("reload"))["applied"]!);
        live.Active = 1;
        live.Bindings[0].Overrides["Desktop"] = "F3";
        live.Save();
        Assert.Equal(custom, File.ReadAllText(gaming));
        Assert.Equal("Desktop", (string?)State()["activeProfile"]);
        Assert.Equal("F3", (string?)State()["profiles"]!["Desktop"]!["bindings"]!["binding_quick_save_key"]!["value"]);
        Assert.Equal("F5", (string?)State()["profiles"]!["Gaming"]!["bindings"]!["binding_quick_save_key"]!["value"]);
        Assert.Equal("Desktop", Settings.Load().Current.Name);
    }

    [Fact]
    public async Task ConcurrentEditOfAnInactiveProfileIsNeverOverwritten()
    {
        string file = ProfilePath("desktop.json");
        var response = await Request("reload", ready: () =>
        {
            File.AppendAllText(file, " ");
            return true;
        });
        Assert.False((bool)response["ok"]!);
        live.Bindings[0].Overrides["Gaming"] = "F8";
        Assert.Throws<IOException>(() => live.Save());
        Assert.EndsWith(" ", File.ReadAllText(file));
        Assert.DoesNotContain("F8", File.ReadAllText(ProfilePath("gaming.json")));
    }

    [Theory]
    [InlineData("../gaming.json")]
    [InlineData("GAMING.json")]
    [InlineData("con.json")]
    [InlineData("missing.json")]
    [InlineData("sub\\profile.json")]
    public async Task InvalidProfileReferencesFailEvenWhenInactive(string filename)
    {
        var doc = Document();
        doc["profiles"]!["Desktop"] = filename;
        File.WriteAllText(Profiles, doc.ToJsonString());
        Assert.False((bool)(await Request("reload"))["ok"]!);
        Assert.Equal("Gaming", live.Current.Name);
        Assert.True(Settings.Load().FolderUnavailable);
        Assert.False((bool)State()["loaded"]!);
    }

    [Fact]
    public async Task StateCanBeRefreshedWhileAProfileIsMalformed()
    {
        File.WriteAllText(ProfilePath("desktop.json"), "{");
        File.WriteAllText(FileIn(AgentTools.StateFile), "{}");
        var state = await Request("state");
        Assert.Equal("Gaming", (string?)state["state"]!["activeProfile"]);
        Assert.Equal("Gaming", (string?)State()["activeProfile"]);
        Assert.Contains("desktop.json", (string?)(await Request("reload"))["error"]);
        Assert.False((bool)(await Request("state", [new("quick save")]))["ok"]!);
    }

    [Fact]
    public async Task ValidateThenApplyTwoCommandsAndPersistWithoutChangingOtherProfiles()
    {
        live.SampleMode = true;
        Edit(doc =>
        {
            doc["activeProfile"] = "Dishonored";
            doc["profiles"]!["Dishonored"] = JsonNode.Parse("""
                {"scripts":["quick-save.lua","quick-load.lua"],"bindings":{"binding_quick_save_key":"F6","binding_quick_load_key":"F9"}}
                """);
        });
        AgentCheck[] checks = [new("please quick save", "quick-save.lua", "F6"), new("quick load", "quick-load.lua", "F9")];
        var preview = await Request(checks: checks);
        Assert.True((bool)preview["ok"]!, preview.ToString());
        Assert.False((bool)preview["applied"]!);
        Assert.Equal("Gaming", live.Current.Name);
        Assert.Equal("F5", live.ResolveBindings()["binding_quick_save_key"]);
        var result = await Request("reload", checks);
        Assert.True((bool)result["applied"]!, result.ToString());
        Assert.Equal(2, result["enabledScripts"]!.AsArray().Count);
        Assert.Equal("Dishonored", live.Current.Name);
        var saved = Settings.Load();
        Assert.Equal("Dishonored", saved.Current.Name);
        Assert.Equal("F6", saved.ResolveBindings()["binding_quick_save_key"]);
        Assert.True(saved.SampleMode && saved.Preview);
        Assert.Equal("F5", saved.Bindings[0].Value("Gaming"));
        Assert.True(saved.Profiles.Single(p => p.Name == "Desktop").Enabled.SetEquals(
            saved.Scripts.Where(s => s.Name is "Pause" or "Take Screenshot").Select(s => s.Id)));
    }

    [Fact]
    public async Task NamedProfileCanCheckTypedGlobalsAndPlaceholderWithoutSwitching()
    {
        File.WriteAllText(FileIn("slot.lua"), """
            -- @name Slot
            -- @phrase Slot {n:1-9}
            if binding_enabled and args.n == binding_number and binding_text == "test" then sequence(binding_keys) end
            """);
        Edit(doc =>
        {
            foreach (var (name, type, value) in new[] { ("enabled","Boolean","true"), ("number","Number","5"),
                ("text","Text","test"), ("keys","Sequence","Ctrl+S, 20ms") })
                doc["bindings"]!["binding_" + name] = new JsonObject { ["type"] = type, ["default"] = value };
            doc["profiles"]!["Desktop"]!["scripts"] = new JsonArray("slot.lua");
        });
        var result = await Request("reload", [new("Slot five", "slot.lua", "Ctrl+S  →  20 ms")], "Desktop");
        Assert.True((bool)result["ok"]!, result.ToString());
        Assert.Equal(5, (int)result["checks"]![0]!["arguments"]!["n"]!);
        Assert.Equal("Gaming", live.Current.Name);
        Assert.DoesNotContain("binding_number", File.ReadAllText(FileIn("AGENTS.md")));
        Assert.Equal("5", (string?)State()["profiles"]!["Desktop"]!["bindings"]!["binding_number"]!["value"]);
    }

    [Theory]
    [InlineData("Quick save", "quick-load.lua", "F5")]
    [InlineData("Quick save", "quick-save.lua", "F7")]
    [InlineData("Quick save later", null, null)]
    [InlineData("Lock this device", null, null)]
    public async Task WrongExpectationCannotApply(string phrase, string? script, string? plan)
    {
        Edit(doc => doc["profiles"]!["Gaming"]!["bindings"]!["binding_quick_load_key"] = "F8");
        var result = await Request("reload", [new(phrase, script, plan)]);
        Assert.False((bool)result["ok"]!);
        Assert.NotNull(result["error"]);
        Assert.Equal("F9", live.ResolveBindings()["binding_quick_load_key"]);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("permission")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("profile")]
    [InlineData("binding")]
    [InlineData("type")]
    [InlineData("key")]
    [InlineData("collision")]
    [InlineData("syntax")]
    public async Task InvalidLibraryLeavesCurrentCommandsIntact(string error)
    {
        string original = JsonSerializer.Serialize(ProfileDocument.From(live));
        Edit(doc =>
        {
            var profile = doc["profiles"]!["Gaming"]!;
            switch (error)
            {
                case "version": doc["version"] = 3; break;
                case "permission": profile["allowRun"] = true; break;
                case "missing": profile["scripts"] = new JsonArray("../quick-save.lua"); break;
                case "duplicate": profile["scripts"]!.AsArray().Add("quick-save.lua"); break;
                case "profile": doc["activeProfile"] = "Unknown"; break;
                case "binding": profile["bindings"]!["binding_unknown"] = "F3"; break;
                case "type": doc["bindings"]!["binding_quick_load_key"]!["type"] = "Invalid"; break;
                case "key": profile["bindings"]!["binding_quick_save_key"] = "NoSuchKey"; break;
                case "collision":
                    File.Copy(FileIn("quick-load.lua"), FileIn("copy.lua"));
                    profile["scripts"]!.AsArray().Add("copy.lua"); break;
                case "syntax": File.AppendAllText(FileIn("quick-save.lua"), "\nif"); break;
            }
        });
        var result = await Request("reload");
        Assert.False((bool)result["ok"]!, result.ToString());
        Assert.Equal(original, JsonSerializer.Serialize(ProfileDocument.From(live)));
    }

    [Fact]
    public async Task RejectBusyOfflineAndConcurrentChanges()
    {
        Edit(doc => doc["activeProfile"] = "Desktop");
        Assert.False((bool)(await Request("reload", ready: () => false))["ok"]!);
        Assert.False((bool)(await Request("reload", offline: true))["ok"]!);
        Assert.True((bool)(await Request(offline: true))["ok"]!);
        Assert.False((bool)(await Request("reload", ready: () =>
        {
            File.AppendAllText(FileIn("quick-save.lua"), "\n-- edited");
            return true;
        }))["ok"]!);
        Assert.Equal("Gaming", live.Current.Name);
        live.Bindings[0].Overrides["Gaming"] = "F4";
        Assert.Throws<IOException>(() => live.Save());
        Assert.Equal("Desktop", (string?)Document()["activeProfile"]);
    }

    [Fact]
    public async Task ExternalEditCannotReuseProgramLaunchGrant()
    {
        live.Scripts[0] = live.Scripts[0] with { AllowRun = true };
        live.Save();
        File.AppendAllText(FileIn("quick-save.lua"), "\nrun('unavailable')");
        var result = await Request("reload", [new("quick save")]);
        Assert.False((bool)result["ok"]!);
        Assert.Contains("quick-save.lua", (string?)result["error"]);
        Assert.Contains("program launch", (string?)result["error"]);
        Assert.True(live.Scripts[0].AllowRun);
        Assert.True((bool)(await Request("reload"))["applied"]!);
        Assert.False(live.Scripts[0].AllowRun);
    }

    [Fact]
    public async Task ExplicitChecksStopInfiniteLuaAndAllowRetry()
    {
        string file = FileIn("quick-save.lua");
        string original = File.ReadAllText(file);
        File.AppendAllText(file, "\nwhile true do end");
        var result = await Request("reload", [new("quick save")]).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.False((bool)result["ok"]!);
        Assert.Contains("exceeded", (string?)result["error"]);
        File.WriteAllText(file, original);
        Assert.True((bool)(await Request(checks: [new("quick save", Expect: "F5")]))["ok"]!);
    }

    [Fact]
    public async Task AgentCannotChangeModeAndRejectedRequestDoesNotPreventRecovery()
    {
        var file = FileIn(AgentTools.RequestFile);
        File.WriteAllText(file, """{"id":"invalid","action":"reload","preview":false}""");
        Assert.Equal((false, false), await AgentTools.Respond(live, () => true));
        Assert.True(live.Preview);
        File.WriteAllText(file, """{"id":"one","id":"two","action":"reload"}""");
        Assert.Equal((false, false), await AgentTools.Respond(live, () => true));
        Assert.True((bool)(await Request("reload"))["applied"]!);
    }

    [Fact]
    public async Task InvalidStartupKeepsGuideAndSupportsRepair()
    {
        var previous = File.ReadAllText(Profiles);
        File.WriteAllText(FileIn("AGENTS.md"), "existing project instructions");
        File.WriteAllText(Profiles, "{");
        Assert.True(Settings.Load().FolderUnavailable);
        Assert.Contains("agent-request.json", File.ReadAllText(FileIn("AGENTS.md")));
        Assert.Equal("existing project instructions", File.ReadAllText(FileIn("AGENTS.md.original")));
        File.WriteAllText(Profiles, previous);
        Assert.True((bool)(await Request("reload"))["ok"]!);
        Assert.False(Settings.Load().FolderUnavailable);
    }

    [Fact]
    public void FolderChangePreservesExistingFilesAndDisablesCollisions()
    {
        string next = Directory.CreateDirectory(Path.Combine(Home, "Another")).FullName;
        string path = Path.Combine(next, "quick-save.lua");
        File.WriteAllText(path, "-- @name Other\n-- @phrase Another save\ntap('F6')");
        live.Files.ChangeFolder(live, next);
        var copy = Settings.Load();
        Assert.Equal(next, copy.ScriptDirectory);
        Assert.Equal(6, copy.Scripts.Count);
        Assert.DoesNotContain(copy.Scripts.Single(s => s.Name == "Other").Id, copy.Current.Enabled);
        Assert.Equal(3, copy.Current.Enabled.Count);
    }

    [Fact]
    public void ZipContainsOnlyEnabledScriptsAndNoPermissions()
    {
        live.Scripts[0] = live.Scripts[0] with { AllowRun = true };
        live.Bindings[0].Overrides["Gaming"] = "F3";
        live.Bindings[0].Overrides["Desktop"] = "F2";
        live.Save();
        using var buffer = new MemoryStream();
        ProfileArchive.Export(live, live.Current, buffer);
        buffer.Position = 0;
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Read, true))
        {
            Assert.Equal(5, zip.Entries.Count);
            using var reader = new StreamReader(zip.GetEntry("manifest.json")!.Open());
            string manifest = reader.ReadToEnd();
            Assert.Contains("F3", manifest);
            Assert.DoesNotContain("F2", manifest);
            Assert.DoesNotContain("AllowRun", manifest);
        }
        buffer.Position = 0;
        Profile imported = ProfileArchive.Import(live, buffer);
        Assert.Equal("Gaming (2)", imported.Name);
        Assert.Equal(4, imported.Enabled.Count);
        Assert.DoesNotContain(live.Scripts.Where(s => imported.Enabled.Contains(s.Id)), s => s.AllowRun);
        Assert.Equal("Gaming", live.Current.Name);
        Assert.Equal("F3", live.Bindings[0].Value(imported.Name));
    }
}
