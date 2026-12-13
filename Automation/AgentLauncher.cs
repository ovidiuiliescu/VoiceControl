using System.Diagnostics;

namespace VoiceControl;

internal enum CodingAgent { Codex, Claude }

// Only explicit UI clicks can start a terminal. No executable or argument comes from a script or profile.
internal static class AgentLauncher
{
    static IEnumerable<string> Locations()
    {
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string path = entry.Trim('"');
            if (Path.IsPathFullyQualified(path)) yield return path;
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, ".local", "bin");
        if (OperatingSystem.IsWindows())
        {
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "OpenAI", "Codex", "bin");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
        }
        else
        {
            yield return "/opt/homebrew/bin";
            yield return "/usr/local/bin";
            yield return "/usr/bin";
        }
    }

    static string? Find(string name, IEnumerable<string> paths)
    {
        string[] extensions = OperatingSystem.IsWindows() ? [".exe", ".cmd"] : [""];
        foreach (string folder in paths)
        foreach (string extension in extensions)
        {
            string file = Path.Combine(folder, name + extension);
            if (!Path.IsPathFullyQualified(file) || !File.Exists(file)) continue;
            if (OperatingSystem.IsWindows() || (File.GetUnixFileMode(file) &
                (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0) return file;
        }
        return null;
    }

    internal static string? Locate(CodingAgent agent, IEnumerable<string>? paths = null) =>
        Find(agent == CodingAgent.Codex ? "codex" : "claude", paths ?? Locations());

    internal static ProcessStartInfo Terminal(string folder, string executable)
    {
        var info = new ProcessStartInfo { WorkingDirectory = folder, UseShellExecute = false };
        void Set(string file, params string[] args)
        {
            info.FileName = file;
            foreach (var arg in args) info.ArgumentList.Add(arg);
        }
        if (OperatingSystem.IsWindows())
        {
            // A GUI application needs a separate interactive console. Pass the working directory
            // through ShellExecute, and quote the resolved executable as a PowerShell literal.
            info.UseShellExecute = true;
            Set(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                "-NoLogo", "-NoProfile", "-NoExit", "-Command", "& '" + executable.Replace("'", "''") + "'");
        }
        else if (OperatingSystem.IsMacOS())
        {
            Set("/usr/bin/osascript", "-e", """
                on run argv
                    set cmd to "cd " & quoted form of (item 1 of argv) & " && " & quoted form of (item 2 of argv)
                    tell application "Terminal"
                        activate
                        do script cmd
                    end tell
                end run
                """, folder, executable);
        }
        else
        {
            string? terminal = new[] { "x-terminal-emulator", "gnome-terminal", "konsole", "xterm" }
                .Select(name => Find(name, Locations())).FirstOrDefault(path => path != null);
            if (terminal == null) throw new InvalidOperationException("Install a terminal or run the CLI in the scripts folder.");
            switch (Path.GetFileName(terminal))
            {
                case "gnome-terminal": Set(terminal, "--working-directory=" + folder, "--", executable); break;
                case "konsole": Set(terminal, "--workdir", folder, "-e", executable); break;
                default: Set(terminal, "-e", executable); break;
            }
        }
        return info;
    }

    internal static void Launch(CodingAgent agent, string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Reconnect the scripts folder first.");
        string executable = Locate(agent) ?? throw new InvalidOperationException("Install the CLI and check again.");
        using var process = Process.Start(Terminal(folder, executable)) ??
            throw new InvalidOperationException("Could not start the terminal.");
    }
}
