using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace VoiceControl;

public partial class MainWindow
{
    ScriptBinding? currentBinding;
    string? editingProfile;

    bool HasBindingDraft()
    {
        var profile = settings.Current.Name;
        if (editingProfile != profile) return false;
        return KindPicker.SelectedIndex != (int)(currentBinding?.Kind ?? VariableType.Key) ||
            VarName.Text != (currentBinding?.Name ?? "binding_") ||
            DefaultValue.Text != (currentBinding?.Default ?? "") ||
            (CustomToggle.IsChecked == true) != (currentBinding?.Overrides.ContainsKey(profile) == true) ||
            (CustomToggle.IsChecked == true && CustomValue.Text != currentBinding?.Value(profile));
    }

    void SetupBindings()
    {
        BindingsNav.Click += (_, _) => Page(5);
        KindPicker.ItemsSource = Enum.GetNames<VariableType>();
        KindPicker.SelectionChanged += (_, _) => BindingHelp();
        VarName.TextChanged += (_, _) => BindingHelp();
        CustomToggle.IsCheckedChanged += (_, _) => CustomValue.IsEnabled = CustomToggle.IsChecked == true;
        AddBinding.Click += (_, _) => { EditBinding(null); VarName.Focus(); };
        SaveBinding.Click += (_, _) => SaveVariable();
        DeleteBinding.Click += (_, _) =>
        {
            if (currentBinding == null) return;
            if (DeleteBinding.Content as string != "Confirm delete")
            {
                DeleteBinding.Content = "Confirm delete";
                VarNotice.Text = "Delete this variable and all its overrides? Scripts that reference it will need editing.";
                return;
            }
            var next = settings.Bindings.Where(b => b != currentBinding).ToList();
            ApplyBindings(next, next.FirstOrDefault());
        };
        BindingProfile.SelectionChanged += (_, _) =>
        {
            if (refreshing || BindingProfile.SelectedIndex < 0) return;
            SelectProfile(BindingProfile.SelectedIndex);
            EditBinding(currentBinding);
        };
    }

    void BindingHelp()
    {
        var name = VarName.Text ?? "";
        (VarHint.Text, Usage.Text) = (VariableType)KindPicker.SelectedIndex switch
        {
            VariableType.Sequence => ("Use commas between actions. Try Escape, 300ms, Down, Enter or Ctrl+S. Leave empty for no actions.", $"sequence({name})"),
            VariableType.Number => ("Enter a number. For delays, use whole milliseconds.", $"local value = {name}"),
            VariableType.Boolean => ("Use true or false.", $"if {name} then tap(\"Enter\") end"),
            VariableType.Text => ("A literal string, available to all scripts.", $"local text = {name}"),
            _ => ("Enter one key, such as F5 or Escape. Use Sequence for combinations.", $"tap({name})")
        };
    }

    void EditBinding(ScriptBinding? binding)
    {
        currentBinding = binding;
        editingProfile = settings.Current.Name;
        BindingRows.Children.Clear();
        var profile = settings.Current.Name;
        foreach (var item in settings.Bindings)
        {
            var label = new StackPanel { Spacing = 5 };
            label.Children.Add(new TextBlock { Text = item.Name, Classes = { "mono" }, FontSize = 13 });
            string source = item.Overrides.ContainsKey(profile) ? "Override" : "Default";
            label.Children.Add(new TextBlock { Text = $"{source}  ·  {item.Value(profile)}", Classes = { "sub" },
                MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
            var row = new Button { Content = label, Padding = new Thickness(12), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brush(item == binding ? "#203B3E" : "#1B2330") };
            row.Click += (_, _) => EditBinding(item);
            BindingRows.Children.Add(row);
        }
        VarName.Text = binding?.Name ?? "binding_";
        VarName.IsReadOnly = binding != null;
        KindPicker.SelectedIndex = (int)(binding?.Kind ?? VariableType.Key);
        KindPicker.IsEnabled = binding == null;
        DefaultValue.Text = binding?.Default ?? "";
        CustomToggle.Content = "Override for " + profile;
        CustomToggle.IsChecked = binding?.Overrides.ContainsKey(profile) == true;
        CustomValue.IsEnabled = CustomToggle.IsChecked == true;
        CustomValue.Text = binding?.Value(profile) ?? "";
        DeleteBinding.IsVisible = binding != null;
        DeleteBinding.Content = "Delete";
        VarNotice.Text = "";
        BindingHelp();
    }

    void SaveVariable()
    {
        var name = VarName.Text?.Trim() ?? "";
        if (currentBinding == null && settings.Bindings.Any(b => b.Name == name))
        {
            VarNotice.Text = "This variable already exists.";
            return;
        }
        var kind = (VariableType)KindPicker.SelectedIndex;
        string ReadValue(TextBox field) => kind == VariableType.Text ? field.Text ?? "" : field.Text?.Trim() ?? "";
        var overrides = new Dictionary<string, string>(currentBinding?.Overrides ?? []);
        if (CustomToggle.IsChecked == true) overrides[settings.Current.Name] = ReadValue(CustomValue);
        else overrides.Remove(settings.Current.Name);
        var next = new ScriptBinding(name, kind, ReadValue(DefaultValue), overrides);
        try { next.Validate(); }
        catch (Exception ex) { VarNotice.Text = ex.Message; return; }
        var list = settings.Bindings.ToList();
        if (currentBinding == null) list.Add(next);
        else list[list.IndexOf(currentBinding)] = next;
        ApplyBindings(list, next);
    }

    void ApplyBindings(List<ScriptBinding> list, ScriptBinding? next)
    {
        var previous = settings.Bindings;
        try
        {
            settings.Bindings = list;
            settings.Save();
        }
        catch (Exception ex) { settings.Bindings = previous; VarNotice.Text = ex.Message; return; }
        EditBinding(next);
        PlanText.Text = "";
        Restart();
        VarNotice.Text = "Saved. The active profile now uses these values.";
    }

    void ArchiveMessage(string text)
    {
        ArchiveNotice.IsVisible = true;
        ArchiveNotice.Text = text;
    }

    async Task ExportProfile(Profile profile)
    {
        try
        {
            var zip = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export profile", DefaultExtension = "zip",
                SuggestedFileName = string.Concat(profile.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)) + ".zip",
                FileTypeChoices = [new FilePickerFileType("VoiceControl ZIP") { Patterns = ["*.zip"] }]
            });
            if (zip == null) return;
            await using var output = await zip.OpenWriteAsync();
            if (output.CanSeek) output.SetLength(0);
            ProfileArchive.Export(settings, profile, output);
            ArchiveMessage($"Exported {profile.Name} to {zip.Name}.");
        }
        catch (Exception ex) { ArchiveMessage(ex.Message); }
    }

    async Task ImportProfile()
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Import a VoiceControl profile", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("VoiceControl ZIP") { Patterns = ["*.zip"] }]
            });
            if (files.Count == 0) return;
            await using var input = await files[0].OpenReadAsync();
            var profile = ProfileArchive.Import(settings, input);
            currentBinding = null;
            editingProfile = null;
            RefreshProfiles();
            RefreshScripts();
            ArchiveMessage($"Imported {profile.Name}. Review the scripts before activating the profile. Program launch is off.");
        }
        catch (Exception ex) { ArchiveMessage(ex.Message); }
    }
}
