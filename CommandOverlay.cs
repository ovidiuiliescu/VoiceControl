using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;

namespace VoiceControl;

public enum OverlayCorner { TopLeft, TopRight, BottomLeft, BottomRight }

public partial class MainWindow
{
    CommandOverlay? overlay;
    internal CommandOverlay? CurrentOverlay => overlay;

    void SetupOverlay()
    {
        OverlayToggle.IsChecked = settings.ShowOverlay;
        CornerPicker.ItemsSource = new[] { "Top left", "Top right", "Bottom left", "Bottom right" };
        CornerPicker.SelectedIndex = Enum.IsDefined(settings.OverlayCorner) ? (int)settings.OverlayCorner : 1;
        OverlaySize.Value = settings.OverlaySizePercent;
        OverlayDuration.Value = settings.OverlayDurationSeconds;
        void UpdateLabels()
        {
            OverlaySizeValue.Text = $"{OverlaySize.Value:0}%";
            OverlayDurationValue.Text = $"{OverlayDuration.Value:0.#} s";
        }
        UpdateLabels();
        OverlayButton.Classes.Set("selected", settings.ShowOverlay);
        bool pending = false;
        void SaveOverlay()
        {
            if (!pending) return;
            try { settings.Save(); pending = false; }
            catch (Exception ex) { Report(ex.Message); }
        }
        void UpdateOverlay()
        {
            if (CornerPicker.SelectedIndex < 0) return;
            settings.ShowOverlay = OverlayToggle.IsChecked == true;
            settings.OverlayCorner = (OverlayCorner)CornerPicker.SelectedIndex;
            settings.OverlaySizePercent = (int)Math.Round(OverlaySize.Value);
            settings.OverlayDurationSeconds = OverlayDuration.Value;
            UpdateLabels();
            OverlayButton.Classes.Set("selected", settings.ShowOverlay);
            overlay?.Dismiss();
            pending = true;
            if (!OverlayButton.Flyout!.IsOpen) SaveOverlay();
        }
        // Apply immediately, but avoid rewriting the library on each slider movement.
        OverlayToggle.IsCheckedChanged += (_, _) => UpdateOverlay();
        CornerPicker.SelectionChanged += (_, _) => UpdateOverlay();
        OverlaySize.ValueChanged += (_, _) => UpdateOverlay();
        OverlayDuration.ValueChanged += (_, _) => UpdateOverlay();
        OverlayButton.Flyout!.Closed += (_, _) => SaveOverlay();
        Closing += (_, _) => SaveOverlay();
        PreviewOverlay.Click += (_, _) =>
        {
            OverlayButton.Flyout?.Hide();
            var example = new CommandSet([Settings.SlotExample()]).Match("save to slot five")!;
            ShowMatch(example, true);
        };
    }

    void ShowMatch(Invocation hit, bool example = false)
    {
        if (closed || (!example && !settings.ShowOverlay)) return;
        try
        {
            var screen = Screens.Primary ?? Screens.ScreenFromWindow(this);
            if (screen == null) return;
            overlay ??= new CommandOverlay();
            string mode = example ? "Example" : settings.SampleMode ? "Sample" : settings.Preview ? "Preview" : "Live";
            overlay.Present(hit, mode, screen, settings.OverlayCorner, settings.OverlaySizePercent, settings.OverlayDurationSeconds);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Failure("overlay", ex);
            Report("Cannot show overlay. " + ex.Message);
        }
    }
}

internal sealed class CommandOverlay : Window
{
    readonly TextBlock label = new() { Foreground = Brush.Parse("#82E7CF"), FontSize = 13, FontWeight = FontWeight.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock phrase = new() { Foreground = Brushes.White, FontSize = 21, FontWeight = FontWeight.SemiBold,
        MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock arguments = new() { Foreground = Brush.Parse("#C8BAFF"), FontSize = 16,
        FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace"), TextWrapping = TextWrapping.Wrap };
    readonly Border card;
    int revision;
    internal string? Phrase => phrase.Text;
    internal string? Arguments => arguments.Text;
    internal double Alpha => card.Opacity;

    public CommandOverlay()
    {
        Title = "VoiceControl command";
        WindowStartupLocation = WindowStartupLocation.Manual;
        SystemDecorations = SystemDecorations.None;
        CanResize = ShowInTaskbar = ShowActivated = Focusable = IsHitTestVisible = false;
        Topmost = true;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        card = new Border
        {
            Width = 342,
            Background = Brush.Parse("#F5101722"), BorderBrush = Brush.Parse("#567E7C"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14), Padding = new Thickness(19, 14),
            Child = new StackPanel { Spacing = 5, Children = { label, phrase, arguments } }
        };
        Content = new Viewbox { Child = card, Stretch = Stretch.Uniform };
        Closed += (_, _) => revision++;
    }

    internal static PixelPoint Corner(PixelRect area, double scale, Size size, OverlayCorner corner)
    {
        int pad = (int)Math.Round(22 * scale);
        int right = area.Right - (int)Math.Ceiling(size.Width * scale) - pad;
        int bottom = area.Bottom - (int)Math.Ceiling(size.Height * scale) - pad;
        return new PixelPoint(corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft ? area.X + pad : right,
            corner is OverlayCorner.TopLeft or OverlayCorner.TopRight ? area.Y + pad : bottom);
    }

    public void Present(Invocation hit, string mode, Screen screen, OverlayCorner corner, int sizePercent, double seconds)
    {
        label.Text = $"{mode}   ·   {hit.Script.Name}";
        phrase.Text = hit.Phrase ?? hit.Script.Pattern;
        arguments.Text = string.Join("   ·   ", hit.Arguments.Select(pair => $"{pair.Key} = {pair.Value}"));
        arguments.IsVisible = hit.Arguments.Count > 0;
        card.Measure(Size.Infinity);
        var size = Fit(card.DesiredSize, screen.WorkingArea, screen.Scaling, sizePercent);
        Width = size.Width;
        Height = size.Height;
        Position = Corner(screen.WorkingArea, screen.Scaling, new Size(Width, Height), corner);
        card.Opacity = 1;
        if (!IsVisible)
        {
            Show();
            // The desktop window must remain interactive even under the notification.
            if (TryGetPlatformHandle() is { HandleDescriptor: "HWND", Handle: var hwnd } && OperatingSystem.IsWindows())
            {
                const int extendedStyle = -20, transparent = 0x20, layered = 0x80000, noActivate = 0x08000000;
                SetWindowLongW(hwnd, extendedStyle, GetWindowLongW(hwnd, extendedStyle) | transparent | layered | noActivate);
            }
        }
        _ = Fade(++revision, seconds);
    }

    internal static Size Fit(Size cardSize, PixelRect area, double scaling, int sizePercent)
    {
        double width = Math.Max(1, area.Width / scaling - 44);
        double height = Math.Max(1, area.Height / scaling - 44);
        double scale = Math.Min(sizePercent / 100d, Math.Min(width / cardSize.Width, height / cardSize.Height));
        return new Size(Math.Ceiling(cardSize.Width * scale), Math.Ceiling(cardSize.Height * scale));
    }

    public void Dismiss()
    {
        revision++;
        if (IsVisible) Hide();
    }

    async Task Fade(int current, double seconds)
    {
        double duration = seconds * 1000;
        double fade = Math.Min(2500, duration * 0.625);
        var clock = Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromMilliseconds(duration - fade));
        while (revision == current)
        {
            double remaining = duration - clock.Elapsed.TotalMilliseconds;
            if (remaining <= 0) { Dismiss(); return; }
            card.Opacity = Math.Min(1, remaining / fade);
            await Task.Delay(40);
        }
    }

    [DllImport("user32")] static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32")] static extern int SetWindowLongW(nint window, int index, int style);
}
