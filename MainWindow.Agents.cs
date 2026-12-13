using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using System.Diagnostics;

namespace VoiceControl;

public partial class MainWindow
{
    void OpenLocation(string location)
    {
        try { Process.Start(new ProcessStartInfo(location) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Report(ex.Message); }
    }

    void SetupAgents()
    {
        AgentsNav.Click += (_, _) => Page(6);
        OpenAgentFolder.Click += (_, _) => OpenLocation(settings.ScriptDirectory);
        RefreshAgents.Click += (_, _) => RefreshAgentsPage();
        CodexDocs.Click += (_, _) => OpenLocation("https://developers.openai.com/codex/cli/");
        ClaudeDocs.Click += (_, _) => OpenLocation("https://code.claude.com/docs/en/quickstart");
        LaunchCodex.Click += (_, _) => StartAgent(CodingAgent.Codex);
        LaunchClaude.Click += (_, _) => StartAgent(CodingAgent.Claude);
        foreach (var prompt in new[]
        {
            "I’m new to VoiceControl. Ask me which game I play, suggest useful voice commands for it and help me set up the ones I choose.",
            "Create and select a profile for Star Orchard. Enable only Quick Save (F5) and Quick Load (F9). Reuse existing scripts.",
            "Change Quick Save to F6 in Gaming only. Show me which key the other profiles will use.",
            "Add ‘Open star map’ to Star Orchard. Create a key binding with default M and override it to F8 in this profile."
        })
        {
            var copy = new Button { Content = "Copy", VerticalAlignment = VerticalAlignment.Center };
            copy.Click += async (_, _) =>
            {
                try
                {
                    if (Clipboard == null) throw new InvalidOperationException("Clipboard unavailable.");
                    await Clipboard.SetTextAsync("Read AGENTS.md and app-state.json. " + prompt +
                        " Validate any edits, report the key plans and explain how to test them in Sample mode. Leave changes for me to apply. Do not reload or send keys.");
                    AgentMessage("Copied with instructions to validate the plans and wait for you to apply the changes.");
                }
                catch (Exception ex) { AgentMessage(ex.Message); }
            };
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 14 };
            row.Children.Add(new TextBlock { Text = prompt, TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);
            AgentPrompts.Children.Add(new Border { Classes = { "panel" }, Padding = new Thickness(15, 10), Child = row });
        }
    }

    void AgentMessage(string text)
    {
        AgentNotice.Text = text;
        AgentNotice.IsVisible = true;
    }

    void RefreshAgentsPage()
    {
        AgentFolder.Text = settings.ScriptDirectory;
        AgentNotice.IsVisible = false;
        foreach (var (agent, status, button) in new[] {
            (CodingAgent.Codex, CodexStatus, LaunchCodex), (CodingAgent.Claude, ClaudeStatus, LaunchClaude) })
        {
            try
            {
                var path = AgentLauncher.Locate(agent);
                button.IsEnabled = path != null && Directory.Exists(settings.ScriptDirectory);
                status.Text = path == null ? "CLI not found" : "Installed";
                status.Foreground = Brush(path == null ? "#F6BD8E" : "#81E7CD");
                ToolTip.SetTip(status, path ?? "Install the CLI and check again. PATH changes may require restarting VoiceControl.");
            }
            catch (Exception ex) { button.IsEnabled = false; AgentMessage(ex.Message); }
        }
    }

    void StartAgent(CodingAgent agent)
    {
        try
        {
            AgentLauncher.Launch(agent, settings.ScriptDirectory);
            AgentMessage($"Starting {agent} in the scripts folder. Continue in the terminal.");
        }
        catch (Exception ex) { AgentMessage(ex.Message); }
    }
}
