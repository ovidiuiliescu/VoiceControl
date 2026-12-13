using Avalonia.Controls;

namespace VoiceControl;

public partial class MainWindow
{
    CancellationTokenSource? inputScan;
    InputDevice[] inputs = [];
    sealed record Choice(Microphone? Source, string Label, bool Available = true)
    {
        public override string ToString() => Label;
    }

    void SetupMicrophone()
    {
        UpdateMicLabel();
        MicButton.Flyout!.Opened += async (_, _) => await ScanInputs();
        MicButton.Flyout.Closed += (_, _) => inputScan?.Cancel();
        RefreshInputs.Click += async (_, _) => await ScanInputs();
        ShowDrivers.IsCheckedChanged += (_, _) => PopulateInputs();
        InputPicker.SelectionChanged += (_, _) =>
        {
            var item = InputPicker.SelectedItem as Choice;
            UseInput.IsEnabled = item?.Available == true;
            ToolTip.SetTip(InputPicker, item?.Label);
            UpdateInputHelp();
        };
        UseInput.Click += (_, _) =>
        {
            if (InputPicker.SelectedItem is not Choice { Available: true } choice) return;
            var previous = settings.Microphone;
            settings.Microphone = choice.Source;
            try { settings.Save(); }
            catch (Exception ex) { settings.Microphone = previous; InputHelp.Text = ex.Message; return; }
            UpdateMicLabel();
            MicButton.Flyout.Hide();
            Restart();
        };
    }

    void UpdateMicLabel()
    {
        ToolTip.SetTip(MicButton, settings.Microphone?.ToString() ?? "System default microphone");
        MicButton.Classes.Set("selected", settings.Microphone != null);
    }

    void UpdateInputHelp()
    {
        InputHelp.Text = InputPicker.SelectedItem is Choice { Available: false }
            ? "Reconnect your microphone and refresh, or choose another input."
            : inputs.Length == 0 ? "No inputs found. Connect a microphone and refresh."
            : "Applies to all profiles on this device. Switching restarts capture if listening.";
    }

    async Task ScanInputs()
    {
        inputScan?.Cancel();
        using var scan = inputScan = new CancellationTokenSource();
        RefreshInputs.IsEnabled = InputPicker.IsEnabled = UseInput.IsEnabled = ShowDrivers.IsEnabled = false;
        InputHelp.Text = "Finding microphones…";
        try
        {
            var devices = await ListeningProcess.ListInputs(scan.Token);
            if (scan.IsCancellationRequested) return;
            inputs = devices;
            PopulateInputs();
        }
        catch (OperationCanceledException) when (scan.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (scan.IsCancellationRequested) return;
            inputs = [];
            PopulateInputs();
            InputHelp.Text = "Could not list microphones. Refresh to try again.";
            DiagnosticLog.Failure("input scan", ex);
        }
        finally
        {
            if (inputScan == scan)
            {
                inputScan = null;
                RefreshInputs.IsEnabled = InputPicker.IsEnabled = ShowDrivers.IsEnabled = true;
                UseInput.IsEnabled = InputPicker.SelectedItem is Choice { Available: true };
            }
        }
    }

    void PopulateInputs()
    {
        var saved = settings.Microphone;
        var preferred = Microphones.Preferred(inputs);
        ShowDrivers.IsVisible = preferred.Length != inputs.Length;
        bool all = ShowDrivers.IsVisible && ShowDrivers.IsChecked == true;
        var choices = new List<Choice> { new(null, "System default") };
        foreach (var device in inputs)
        {
            var source = device.Source;
            if (!all && !preferred.Contains(device) && source != saved) continue;
            bool showHost = all || !preferred.Contains(device) ||
                preferred.Any(d => d.Index != device.Index && d.Source.DisplayName == source.DisplayName);
            choices.Add(new(source, showHost ? source.ToString() : source.DisplayName));
        }
        if (saved != null && !inputs.Any(d => d.Source == saved))
            choices.Add(new(saved, "Unavailable · " + saved.DisplayName, false));
        InputPicker.ItemsSource = choices;
        InputPicker.SelectedIndex = choices.FindIndex(c => c.Source == saved);
        UpdateInputHelp();
    }
}
