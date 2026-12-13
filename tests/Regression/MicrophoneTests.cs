using System.IO.Compression;
using System.Text.Json;
using VoiceControl;
using Xunit;

namespace Regression;

public class MicrophoneTests : IsolatedTest
{
    [Fact]
    public void SettingsAreLocalAndOlderLibrariesUseTheSystemDefault()
    {
        Assert.Null(JsonSerializer.Deserialize<Settings>("{}")!.Microphone);
        var settings = Settings.Defaults();
        settings.ScriptDirectory = Path.Combine(Home, "Scripts");
        settings.Files.Initialize(settings);
        var selected = new Microphone("Private headset", "Driver");
        settings.Microphone = selected;
        settings.Save();
        Assert.Equal(selected, Settings.Load().Microphone);
        foreach (var file in Directory.EnumerateFiles(settings.ScriptDirectory, "*.json", SearchOption.AllDirectories))
            Assert.DoesNotContain(selected.Name, File.ReadAllText(file));
        using var buffer = new MemoryStream();
        ProfileArchive.Export(settings, settings.Current, buffer);
        buffer.Position = 0;
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);
        using var manifest = new StreamReader(zip.GetEntry("manifest.json")!.Open());
        Assert.DoesNotContain(selected.Name, manifest.ReadToEnd());
    }

    [Fact]
    public void SelectionSurvivesReindexingAndMissingDeviceNeverFallsBack()
    {
        var selected = new Microphone("USB headset", "Driver");
        InputDevice[] devices = [new(4, new("Built-in", "Driver"), true), new(1, selected, false)];
        Assert.Equal(4, Microphones.Resolve(null, devices));
        Assert.Equal(1, Microphones.Resolve(selected, devices));
        devices[1] = new(7, selected, false);
        Assert.Equal(7, Microphones.Resolve(selected, devices));
        Assert.Throws<InvalidOperationException>(() => Microphones.Resolve(selected, [devices[0]]));
        Assert.Throws<InvalidOperationException>(() => Microphones.Resolve(null, [devices[1]]));
        Assert.Throws<InvalidOperationException>(() => Microphones.Resolve(selected with { Host = "Other" }, devices));
        Assert.Throws<InvalidOperationException>(() => Microphones.Resolve(selected with { Instance = 2 }, devices));
    }

    [Fact]
    public void WindowsDriversOfferACompactListAndOtherPlatformsKeepAllInputs()
    {
        var mic = new InputDevice(4, new("USB mic", "Windows DirectSound"), false);
        var mapper = new InputDevice(3, new("Primary Sound Capture Driver", "Windows DirectSound"), false);
        var duplicate = new InputDevice(0, new("USB mic", "MME"), true);
        Assert.Equal(mic, Assert.Single(Microphones.Preferred([mic, mapper, duplicate])));
        var alsa = new InputDevice(1, new("USB mic", "ALSA"), false);
        Assert.Equal(alsa, Assert.Single(Microphones.Preferred([alsa])));
        Assert.Empty(Microphones.Preferred([]));
    }
}
