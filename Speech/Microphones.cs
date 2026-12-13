using PortAudioSharp;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace VoiceControl;

// PortAudio indexes are valid only until the next initialization.
public sealed record Microphone(string Name, string Host, int Instance = 1)
{
    internal string DisplayName => Instance > 1 ? $"{Name} ({Instance})" : Name;
    public override string ToString() => $"{DisplayName} · {Host}";
}

internal sealed record InputDevice(int Index, Microphone Source, bool Default);

internal static class Microphones
{
    // PortAudioSharp exposes the host index but not its display name.
    [StructLayout(LayoutKind.Sequential)]
    struct HostInfo { public int Version, Type; public nint Name; }

    [DllImport("portaudio", CallingConvention = CallingConvention.Cdecl)]
    static extern nint Pa_GetHostApiInfo(int index);

    static string HostName(int index)
    {
        var host = Pa_GetHostApiInfo(index);
        if (host == 0) throw new InvalidOperationException("Audio driver unavailable.");
        return Marshal.PtrToStringUTF8(Marshal.PtrToStructure<HostInfo>(host).Name) ?? "Audio";
    }

    static InputDevice[] Enumerate()
    {
        int count = PortAudio.DeviceCount;
        int preferred = PortAudio.DefaultInputDevice;
        List<InputDevice> devices = [];
        for (int i = 0; i < count; i++)
        {
            var info = PortAudio.GetDeviceInfo(i);
            if (info.maxInputChannels < 1) continue;
            string host = HostName(info.hostApi);
            int instance = 1 + devices.Count(d => d.Source.Name == info.name && d.Source.Host == host);
            devices.Add(new(i, new(info.name, host, instance), i == preferred));
        }
        return devices.ToArray();
    }

    internal static int Resolve(Microphone? selected, IEnumerable<InputDevice> devices)
    {
        var match = devices.FirstOrDefault(d => selected == null ? d.Default : d.Source == selected);
        return match?.Index ?? throw new InvalidOperationException(selected == null
            ? "No default input. Choose a device under Microphone."
            : "Selected microphone unavailable. Reconnect it or choose another under Microphone.");
    }

    internal static InputDevice[] Preferred(InputDevice[] devices)
    {
        // Windows reports each endpoint through several drivers. DirectSound exposes full
        // names and supports sample rate conversion for the recognizer's 16 kHz stream.
        var named = devices.Where(d => d.Source.Host == "Windows DirectSound" &&
            d.Source.Name != "Primary Sound Capture Driver").ToArray();
        return named.Length > 0 ? named : devices;
    }

    internal static int Resolve(Microphone? selected)
    {
        if (selected == null)
        {
            int index = PortAudio.DefaultInputDevice;
            if (index >= 0) return index;
        }
        return Resolve(selected, Enumerate());
    }

    internal static int Worker()
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            PortAudio.Initialize();
            try { Console.WriteLine(JsonSerializer.Serialize(Enumerate())); }
            finally { PortAudio.Terminate(); }
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.GetType().Name); return 1; }
    }
}
