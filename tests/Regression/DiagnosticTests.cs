using VoiceControl;
using Xunit;

namespace Regression;

public class DiagnosticTests : IsolatedTest
{
    [Fact]
    public void LoggingIsOptInBoundedAndRedactsExceptions()
    {
        DiagnosticLog.Write("disabled");
        Assert.False(Directory.Exists(DiagnosticLog.Folder));
        string path = Path.Combine(DiagnosticLog.Folder, "desktop.log");
        try
        {
            DiagnosticLog.Start();
            File.WriteAllText(path, new string('a', DiagnosticLog.Limit));
            DiagnosticLog.Write("after rotation");
            Assert.True(File.Exists(path + ".previous"));
            Assert.Contains("after rotation", File.ReadAllText(path));
            DiagnosticLog.Failure("test", new InvalidOperationException("private transcript or script"));
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                DiagnosticLog.Write("locked");
            DiagnosticLog.Write("unlocked again");
        }
        finally { DiagnosticLog.Stop(); }
        DiagnosticLog.Write("disabled");
        string result = File.ReadAllText(path);
        Assert.Contains("unlocked again", result);
        Assert.Contains("InvalidOperationException", result);
        Assert.DoesNotContain("private", result);
        Assert.DoesNotContain("disabled", result);
        Assert.True(result.Length < 4096);
    }
}
