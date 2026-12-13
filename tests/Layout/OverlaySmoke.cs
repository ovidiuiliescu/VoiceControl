using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;
using VoiceControl;

static class OverlaySmoke
{
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern nint WindowFromPoint(PixelPoint point);
    [DllImport("user32")] static extern nint GetDC(nint window);
    [DllImport("user32")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32")] static extern uint GetPixel(nint dc, int x, int y);

    public static void Run()
    {
        using var end = new CancellationTokenSource(12000);
        Exception? error = null;
        bool passed = false;
        Dispatcher.UIThread.Post(async () =>
        {
            var overlay = new CommandOverlay();
            try
            {
                var screen = overlay.Screens.Primary!;
                var commands = new CommandSet([Settings.SlotExample(), .. Settings.Defaults().Scripts]);
                var first = commands.Match("please save to slot five")!;
                var foreground = OperatingSystem.IsWindows() ? GetForegroundWindow() : 0;
                overlay.Present(first, "Example", screen, OverlayCorner.TopRight, 100, 4);
                await Task.Delay(500);
                var handle = overlay.TryGetPlatformHandle()!;
                if (OperatingSystem.IsWindows())
                {
                    if (GetForegroundWindow() == handle.Handle || GetForegroundWindow() != foreground) throw new Exception("Focus changed");
                    var point = overlay.PointToScreen(new Point(42, 42));
                    if (WindowFromPoint(point) == handle.Handle) throw new Exception("Intercepted pointer");
                    // Sample only the label inside the test card to verify native composition.
                    var dc = GetDC(0);
                    int teal = 0;
                    try
                    {
                        for (int y = 12; y < 36; y += 2)
                        for (int x = 18; x < 175; x += 2)
                        {
                            var pos = overlay.PointToScreen(new Point(x,y));
                            var rgb = GetPixel(dc, pos.X, pos.Y);
                            if ((rgb & 255) < 160 && ((rgb >> 8) & 255) > 180 && ((rgb >> 16) & 255) > 148) teal++;
                            if (teal >= 4) break;
                        }
                    }
                    finally { ReleaseDC(0, dc); }
                    if (teal < 4) throw new Exception("Overlay label did not composite.");
                }
                Console.WriteLine($"Overlay shown at {overlay.Position} size={overlay.ClientSize} handle={handle.HandleDescriptor}");
                await Task.Delay(1650);
                if (overlay.Alpha is <= 0 or >= 1) throw new Exception("Fade did not start.");
                overlay.Present(commands.Match("quick load")!, "Example", screen, OverlayCorner.BottomLeft, 150, 3);
                if (overlay.Alpha != 1 || overlay.Arguments != "" || overlay.Phrase != "quick load") throw new Exception("Stale overlay");
                await Task.Delay(2300);
                if (!overlay.IsVisible || overlay.Alpha >= 1 || Math.Abs(overlay.ClientSize.Width - 513) > 1)
                    throw new Exception("Incorrect size or premature dismissal");
                await Task.Delay(1000);
                if (overlay.IsVisible) throw new Exception("Overlay did not expire");
                passed = true;
            }
            catch (Exception ex) { error = ex; }
            finally { overlay.Close(); end.Cancel(); }
        });
        Dispatcher.UIThread.MainLoop(end.Token);
        if (error != null) throw error;
        if (!passed) throw new TimeoutException("Overlay test timed out.");
        Console.WriteLine("Overlay focus, passthrough, fade, replacement and hide passed.");
    }
}
