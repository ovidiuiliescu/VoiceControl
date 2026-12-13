using System.Runtime.InteropServices;

namespace VoiceControl;

sealed class Keyboard : IDisposable
{
    const ushort VkPause = 0x13;
    readonly nint window;
    readonly nint display;
    ulong modifiers;
    const string Quartz = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string X11 = "libX11.so.6";
    readonly record struct Code(int Windows, ushort Mac, string X);
    static readonly Dictionary<string, Code> Map = Build();
    static Dictionary<string, Code> Build()
    {
        var map = new Dictionary<string, Code>(StringComparer.OrdinalIgnoreCase)
        {
            ["Escape"] = new(27,53,"Escape"), ["Enter"] = new(13,36,"Return"),
            ["Pause"] = new(VkPause,113,"Pause"), // Quartz F15 on extended Mac keyboards
            ["Tab"] = new(9,48,"Tab"), ["Space"] = new(32,49,"space"),
            ["Backspace"] = new(8,51,"BackSpace"), ["Delete"] = new(46,117,"Delete"),
            ["Left"] = new(37,123,"Left"), ["Up"] = new(38,126,"Up"),
            ["Right"] = new(39,124,"Right"), ["Down"] = new(40,125,"Down"),
            ["Ctrl"] = new(17,59,"Control_L"), ["Shift"] = new(16,56,"Shift_L"),
            ["Alt"] = new(18,58,"Alt_L"), ["Meta"] = new(91,55,"Super_L"),
            ["Home"] = new(36,115,"Home"), ["End"] = new(35,119,"End"),
            ["PageUp"] = new(33,116,"Page_Up"), ["PageDown"] = new(34,121,"Page_Down")
        };
        ushort[] mac = [0,11,8,2,14,3,5,4,34,38,40,37,46,45,31,35,12,15,1,17,32,9,13,7,16,6,
            29,18,19,20,21,23,22,26,28,25];
        const string keys = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        for (int i = 0; i < keys.Length; i++)
            map[keys[i].ToString()] = new(keys[i], mac[i], keys[i].ToString());
        ushort[] f = [122,120,99,118,96,97,98,100,101,109,103,111];
        for (int i = 0; i < f.Length; i++) map[$"F{i+1}"] = new(112+i, f[i], $"F{i+1}");
        return map;
    }

    public static void Validate(string name)
    {
        if (!Map.ContainsKey(name)) throw new ArgumentException("Unknown key “" + name + "”.");
    }

    public static void ValidateChord(string[] names)
    {
        if (names.Length is < 1 or > 6 || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new ArgumentException("Use one to six distinct keys.");
        foreach (var name in names) Validate(name);
    }

    public Keyboard()
    {
        if (OperatingSystem.IsWindows())
        {
            window = GetForegroundWindow();
            GetWindowThreadProcessId(window, out var pid);
            if (window == 0 || pid == Environment.ProcessId)
                throw new InvalidOperationException("Switch to your game before sending keys.");
        }
        else if (OperatingSystem.IsLinux())
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
                throw new PlatformNotSupportedException("Key injection requires an X11 session.");
            display = XOpenDisplay(0);
            if (display == 0) throw new InvalidOperationException("Cannot connect to the X11 display.");
        }
        else if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
    }

    public void Send(string name, bool down)
    {
        var code = Map[name];
        if (OperatingSystem.IsWindows())
        {
            if (down && GetForegroundWindow() != window)
                throw new InvalidOperationException("Stopped because the focused window changed.");
            var input = WindowsInput(name, down);
            if (SendInput(1, ref input, Marshal.SizeOf<Input>()) != 1)
                throw new InvalidOperationException("The focused application did not accept keyboard input.");
        }
        else if (OperatingSystem.IsMacOS())
        {
            var e = CGEventCreateKeyboardEvent(0, code.Mac, down);
            if (e == 0) throw new InvalidOperationException("Check macOS Accessibility permission.");
            ulong mask = code.Mac switch { 56 => 1UL << 17, 59 => 1UL << 18, 58 => 1UL << 19, 55 => 1UL << 20, _ => 0 };
            modifiers = down ? modifiers | mask : modifiers & ~mask;
            try { CGEventSetFlags(e, modifiers); CGEventPost(0, e); }
            finally { CFRelease(e); }
        }
        else
        {
            var key = XKeysymToKeycode(display, XStringToKeysym(code.X));
            if (key == 0 || XTestFakeKeyEvent(display, key, down, 0) == 0)
                throw new InvalidOperationException("XTest could not send the key.");
            XFlush(display);
        }
    }

    public void Dispose() { if (display != 0) XCloseDisplay(display); }
    public static void LockSession()
    {
        if (!OperatingSystem.IsWindows() || !LockWorkStation())
            throw new InvalidOperationException("Windows could not lock this session.");
    }

    internal static Input WindowsInput(string name, bool down)
    {
        int key = Map[name].Windows;
        uint flags = down ? 0u : 2u;
        // Pause has an E1 prefix. The ordinary extended scan-code flag only represents E0.
        if (key == VkPause) return new Input { Type = 1, VirtualKey = VkPause, Flags = flags };
        uint scan = MapVirtualKeyW((uint)key, 4);
        if (scan == 0) throw new InvalidOperationException($"Cannot map key {name}.");
        return new Input { Type = 1, Scan = (ushort)(scan & 255),
            Flags = 8u | flags | (scan > 255 ? 1u : 0u) };
    }

    // INPUT is a tagged union with eight-byte alignment and a 32-byte payload on Win64.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort VirtualKey;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
    }
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern bool LockWorkStation();
    [DllImport(Quartz)] static extern void CGEventSetFlags(nint evt, ulong flags);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint handle, out uint pid);
    [DllImport("user32")] static extern uint MapVirtualKeyW(uint code, uint kind);
    [DllImport("user32")] static extern uint SendInput(uint count, ref Input input, int size);
    [DllImport(Quartz)] static extern nint CGEventCreateKeyboardEvent(nint source, ushort key, [MarshalAs(UnmanagedType.I1)] bool down);
    [DllImport(Quartz)] static extern void CGEventPost(int tap, nint evt);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] static extern void CFRelease(nint obj);
    [DllImport(X11)] static extern nint XOpenDisplay(nint name);
    [DllImport(X11)] static extern int XCloseDisplay(nint display);
    [DllImport(X11)] static extern int XFlush(nint display);
    [DllImport(X11)] static extern nuint XStringToKeysym(string name);
    [DllImport(X11)] static extern byte XKeysymToKeycode(nint display, nuint key);
    [DllImport("libXtst.so.6")] static extern int XTestFakeKeyEvent(nint display, uint key, bool pressed, nuint delay);
}
