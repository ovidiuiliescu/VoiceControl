using System.Runtime.InteropServices;
using SkiaSharp;

namespace VoiceControl;

internal static class ScreenCapture
{
    public static void SaveToDesktop(CancellationToken token)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrEmpty(desktop)) throw new IOException("Cannot locate your Desktop folder.");
        Save(desktop, OperatingSystem.IsWindows() ? Windows.Capture :
            OperatingSystem.IsMacOS() ? Mac.Capture : X11.Capture, token);
    }

    internal static string Save(string desktop, Func<SKBitmap> capture, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var bitmap = capture();
        token.ThrowIfCancellationRequested();
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new IOException("Could not encode the screenshot.");
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(desktop);
        string path = Path.Combine(desktop, $"VoiceControl {DateTime.Now:yyyy-MM-dd HH-mm-ss-fffffff}.png");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            png.SaveTo(stream);
            stream.Flush();
            return path;
        }
        catch
        {
            stream.Dispose();
            File.Delete(path);
            throw;
        }
    }

    static SKBitmap Bitmap(int width, int height) => new(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);

    static class Windows
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MonitorInfo
        {
            public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BitmapInfo
        {
            public int Size, Width, Height;
            public short Planes, Bits;
            public int Compression, Bytes, XResolution, YResolution, Colors, Important;
        }

        public static SKBitmap Capture()
        {
            var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(MonitorFromWindow(GetForegroundWindow(), 1), ref monitor))
                throw new IOException("Cannot locate the foreground display.");
            int width = monitor.Right - monitor.Left, height = monitor.Bottom - monitor.Top;
            var source = GetDC(0);
            var target = CreateCompatibleDC(source);
            var image = CreateCompatibleBitmap(source, width, height);
            try
            {
                if (source == 0 || target == 0 || image == 0) throw new IOException("Cannot open the display for capture.");
                var previous = SelectObject(target, image);
                bool copied = BitBlt(target, 0, 0, width, height, source, monitor.Left, monitor.Top, 0x40CC0020); // SRCCOPY | CAPTUREBLT
                SelectObject(target, previous);
                if (!copied) throw new IOException("Cannot capture this display. Try borderless windowed mode.");
                var info = new BitmapInfo { Size = Marshal.SizeOf<BitmapInfo>(), Width = width, Height = -height, Planes = 1, Bits = 32 };
                var bitmap = Bitmap(width, height);
                if (GetDIBits(target, image, 0, height, bitmap.GetPixels(), ref info, 0) == height) return bitmap;
                bitmap.Dispose();
                throw new IOException("Cannot read the captured screen.");
            }
            finally
            {
                if (image != 0) DeleteObject(image);
                if (target != 0) DeleteDC(target);
                if (source != 0) ReleaseDC(0, source);
            }
        }

        [DllImport("user32")] static extern nint GetForegroundWindow();
        [DllImport("user32")] static extern nint MonitorFromWindow(nint window, int flags);
        [DllImport("user32")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
        [DllImport("user32")] static extern nint GetDC(nint window);
        [DllImport("user32")] static extern int ReleaseDC(nint window, nint dc);
        [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint dc);
        [DllImport("gdi32")] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
        [DllImport("gdi32")] static extern nint SelectObject(nint dc, nint obj);
        [DllImport("gdi32")] static extern bool BitBlt(nint dc, int x, int y, int w, int h, nint src, int sx, int sy, uint operation);
        [DllImport("gdi32")] static extern int GetDIBits(nint dc, nint bitmap, int start, int count, nint bits, ref BitmapInfo info, int usage);
        [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
        [DllImport("gdi32")] static extern bool DeleteDC(nint dc);
    }

    static class X11
    {
        const string X = "libX11.so.6", RandR = "libXrandr.so.2";
        [StructLayout(LayoutKind.Sequential)]
        struct Monitor
        {
            public nint Name;
            public int Primary, Automatic, Count, Left, Top, Width, Height, WidthMm, HeightMm;
            public nint Outputs;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Image
        {
            public int Width, Height, Offset, Format;
            public nint Data;
            public int ByteOrder, Unit, BitOrder, Pad, Depth, Stride, Bits;
            public nuint Red, Green, Blue;
        }

        public static SKBitmap Capture()
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
                throw new IOException("Screen capture on Linux requires an X11 session.");
            var display = XOpenDisplay(0);
            if (display == 0) throw new IOException("Cannot open the X11 display.");
            nint monitors = 0, image = 0;
            try
            {
                var root = XDefaultRootWindow(display);
                monitors = XRRGetMonitors(display, root, 1, out int count);
                if (monitors == 0 || count == 0 || !XQueryPointer(display, root, out _, out _, out int x, out int y, out _, out _, out _))
                    throw new IOException("Cannot locate the display under the pointer.");
                for (int i = 0; i < count; i++)
                {
                    var m = Marshal.PtrToStructure<Monitor>(monitors + i * Marshal.SizeOf<Monitor>());
                    if (x < m.Left || x >= m.Left + m.Width || y < m.Top || y >= m.Top + m.Height) continue;
                    image = XGetImage(display, root, m.Left, m.Top, m.Width, m.Height, nuint.MaxValue, 2);
                    break;
                }
                if (image == 0) throw new IOException("Cannot capture the X11 display.");
                var data = Marshal.PtrToStructure<Image>(image);
                if (data.Bits != 32 || data.ByteOrder != 0 || data.Red != 0xff0000 || data.Green != 0xff00 || data.Blue != 0xff)
                    throw new IOException("Unsupported X11 pixel format. Use a standard 24-bit RGB display.");
                using var pixels = new SKPixmap(new SKImageInfo(data.Width, data.Height, SKColorType.Bgra8888,
                    SKAlphaType.Opaque), data.Data, data.Stride);
                var bitmap = Bitmap(data.Width, data.Height);
                if (pixels.ReadPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes)) return bitmap;
                bitmap.Dispose();
                throw new IOException("Cannot copy the X11 display.");
            }
            finally
            {
                if (image != 0) XDestroyImage(image);
                if (monitors != 0) XRRFreeMonitors(monitors);
                XCloseDisplay(display);
            }
        }

        [DllImport(X)] static extern nint XOpenDisplay(nint name);
        [DllImport(X)] static extern int XCloseDisplay(nint display);
        [DllImport(X)] static extern nint XDefaultRootWindow(nint display);
        [DllImport(X)] static extern bool XQueryPointer(nint display, nint window, out nint root, out nint child, out int x, out int y, out int wx, out int wy, out uint mask);
        [DllImport(X)] static extern nint XGetImage(nint display, nint drawable, int x, int y, int width, int height, nuint planes, int format);
        [DllImport(X)] static extern int XDestroyImage(nint image);
        [DllImport(RandR)] static extern nint XRRGetMonitors(nint display, nint root, int active, out int count);
        [DllImport(RandR)] static extern void XRRFreeMonitors(nint monitors);
    }

    static class Mac
    {
        const string Quartz = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
        [StructLayout(LayoutKind.Sequential)]
        readonly record struct Rect(double X, double Y, double Width, double Height);

        public static SKBitmap Capture()
        {
            if (!CGPreflightScreenCaptureAccess() && !CGRequestScreenCaptureAccess())
                throw new IOException("Allow VoiceControl in Screen Recording settings, then restart it.");
            var image = CGDisplayCreateImage(CGMainDisplayID());
            if (image == 0) throw new IOException("Cannot capture the main display.");
            var space = CGColorSpaceCreateDeviceRGB();
            try
            {
                int width = checked((int)CGImageGetWidth(image)), height = checked((int)CGImageGetHeight(image));
                var bitmap = Bitmap(width, height);
                var context = CGBitmapContextCreate(bitmap.GetPixels(), width, height, 8, bitmap.RowBytes, space, 0x2006);
                if (context == 0)
                {
                    bitmap.Dispose();
                    throw new IOException("Cannot create the capture buffer.");
                }
                CGContextDrawImage(context, new Rect(0, 0, width, height), image);
                CGContextRelease(context);
                return bitmap;
            }
            finally { CGColorSpaceRelease(space); CGImageRelease(image); }
        }

        [DllImport(Quartz)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGPreflightScreenCaptureAccess();
        [DllImport(Quartz)] [return: MarshalAs(UnmanagedType.I1)] static extern bool CGRequestScreenCaptureAccess();
        [DllImport(Quartz)] static extern uint CGMainDisplayID();
        [DllImport(Quartz)] static extern nint CGDisplayCreateImage(uint display);
        [DllImport(Quartz)] static extern nint CGImageGetWidth(nint image);
        [DllImport(Quartz)] static extern nint CGImageGetHeight(nint image);
        [DllImport(Quartz)] static extern nint CGColorSpaceCreateDeviceRGB();
        [DllImport(Quartz)] static extern nint CGBitmapContextCreate(nint data, nint width, nint height, nint bits, nint stride, nint space, uint info);
        [DllImport(Quartz)] static extern void CGContextDrawImage(nint context, Rect rect, nint image);
        [DllImport(Quartz)] static extern void CGContextRelease(nint context);
        [DllImport(Quartz)] static extern void CGColorSpaceRelease(nint space);
        [DllImport(Quartz)] static extern void CGImageRelease(nint image);
    }
}
