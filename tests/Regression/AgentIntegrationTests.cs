using VoiceControl;
using Xunit;

namespace Regression;

public class AgentIntegrationTests : IsolatedTest
{
    readonly Settings settings = Settings.Defaults();
    string PathIn(string file) => Path.Combine(settings.ScriptDirectory, file);

    public AgentIntegrationTests()
    {
        settings.ScriptDirectory = Path.Combine(Home, "Agent's scripts & profiles");
        settings.Files.Initialize(settings);
    }

    [Fact]
    public void StartupRefreshesBeginnerInstructionsForBothAgents()
    {
        File.WriteAllText(PathIn("AGENTS.md"), "# Writing VoiceControl scripts\nOld guide");
        Settings.Load();
        var guide = File.ReadAllText(PathIn("AGENTS.md"));
        Assert.Contains("Which game would you like to control with your voice?", guide);
        Assert.Contains("commands specific to that game", guide);
        Assert.Contains("Wait for their choice before editing", guide);
        Assert.Contains("Would you like to add another command", guide);
        Assert.Contains("Console → Sample mode", guide);
        Assert.Equal("@AGENTS.md", File.ReadAllText(PathIn("CLAUDE.md")).Trim());
    }

    [Fact]
    public void GuideImportIsSeededWithoutReplacingCustomInstructions()
    {
        Assert.Equal("@AGENTS.md", File.ReadAllText(PathIn("CLAUDE.md")).Trim());
        File.WriteAllText(PathIn("CLAUDE.md"), "Custom rules");
        Settings.Load();
        Assert.Equal("Custom rules", File.ReadAllText(PathIn("CLAUDE.md")));
        Assert.Contains("Restart to apply", File.ReadAllText(PathIn("AGENTS.md")));
    }

    [Fact]
    public void DetectsSelectionScriptAndProfileEditsButIgnoresGeneratedFilesAndFormatting()
    {
        var files = settings.Files;
        File.WriteAllText(PathIn("profiles/unused.json"), "not registered");
        File.WriteAllText(PathIn(AgentTools.ResultFile), "{}");
        File.WriteAllText(PathIn("quick-save.lua.tmp"), "temporary");
        var index = PathIn("profiles.json");
        string original = File.ReadAllText(index);
        File.AppendAllText(index, "  ");
        Assert.False(files.HasChanges(settings));
        File.WriteAllText(index, original.Replace("\"activeProfile\": \"Gaming\"", "\"activeProfile\": \"Desktop\""));
        Assert.True(files.HasChanges(settings));
        Assert.Equal("Gaming", settings.Current.Name);
        File.WriteAllText(index, original);
        string script = PathIn("quick-save.lua");
        File.Move(script, script + ".old");
        Assert.True(files.HasChanges(settings));
        File.Move(script + ".old", script);
        Assert.False(files.HasChanges(settings));
        File.AppendAllText(script, "\ntap('F6')");
        Assert.True(files.HasChanges(settings));
        Assert.DoesNotContain("F6", settings.Scripts[0].Lua);
    }

    [Theory]
    [InlineData("script.LUA", true)]
    [InlineData("profiles.json", true)]
    [InlineData("profiles/desktop.json", true)]
    [InlineData("profiles/desktop.json.tmp", false)]
    [InlineData("profiles/stash/test.json", false)]
    [InlineData("agent-request.json", false)]
    [InlineData("app-state.json", false)]
    [InlineData("agent-result.json", false)]
    [InlineData("other/test.lua", false)]
    public void FilterOnlyLibraryPaths(string path, bool relevant) =>
        Assert.Equal(relevant, ScriptFiles.IsLibraryPath(path.Replace('/', Path.DirectorySeparatorChar)));

    [Theory]
    [InlineData("codex")]
    [InlineData("claude")]
    public void ResolvesAbsoluteCliAndPassesFolderSeparately(string name)
    {
        var agent = name == "codex" ? CodingAgent.Codex : CodingAgent.Claude;
        string folder = Directory.CreateDirectory(Path.Combine(Home, "CLI's folder")).FullName;
        Assert.Null(AgentLauncher.Locate(agent, [folder]));
        string path = Path.Combine(folder, name + (OperatingSystem.IsWindows() ? ".cmd" : ""));
        File.WriteAllText(path, "");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserExecute);
        Assert.Equal(path, AgentLauncher.Locate(agent, [folder]));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            var start = AgentLauncher.Terminal(settings.ScriptDirectory, path);
            Assert.Equal(settings.ScriptDirectory, start.WorkingDirectory);
            Assert.True(Path.IsPathFullyQualified(start.FileName));
            Assert.Equal(OperatingSystem.IsWindows() ? "& '" + path.Replace("'", "''") + "'" : path,
                start.ArgumentList.Last());
        }
    }
}
