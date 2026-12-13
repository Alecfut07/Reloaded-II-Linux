using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reloaded.Linux.Core.Mods;
using Reloaded.Linux.Input;

namespace Reloaded.Linux.ViewModels;

/// <summary>One setting with an editor that works with a controller (switch, ‹ › choices, − + numbers).</summary>
public sealed partial class SettingItem : ObservableObject
{
    private readonly ModSettingsViewModel _owner;
    private bool _loading;

    public SettingItem(ModSettingsViewModel owner, ModSetting setting, string? header)
    {
        _owner = owner;
        Setting = setting;
        Header = header;
    }

    public ModSetting Setting { get; }
    public string Label => Setting.DisplayName;
    public string? Description => Setting.Description;
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    /// <summary>Category title shown above the first setting of a category.</summary>
    public string? Header { get; }
    public bool HasHeader => Header != null;

    public bool IsToggle => Setting.Kind == SettingKind.Toggle;
    public bool IsChoice => Setting.Kind == SettingKind.Choice;
    public bool IsNumber => Setting.Kind is SettingKind.Integer or SettingKind.Decimal;
    public bool IsText => Setting.Kind == SettingKind.Text;

    public decimal Minimum => Setting.Kind == SettingKind.Integer ? Setting.Minimum : decimal.MinValue;
    public decimal Maximum => Setting.Kind == SettingKind.Integer ? Setting.Maximum : decimal.MaxValue;
    public decimal Increment => Setting.Kind == SettingKind.Integer ? 1 : 0.1m;
    public string NumberFormat => Setting.Kind == SettingKind.Integer ? "0" : "0.0######";

    /// <summary>Shown when the value is unknown until the mod's first run.</summary>
    public string Placeholder => "Mod's default";

    [ObservableProperty]
    private bool _toggleValue;

    [ObservableProperty]
    private decimal? _numberValue;

    [ObservableProperty]
    private string? _textValue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChoiceText))]
    private int _choiceIndex = -1;

    public string ChoiceText => ChoiceIndex >= 0 && ChoiceIndex < Setting.Choices.Count ? Setting.Choices[ChoiceIndex].Name : "Mod's default";

    /// <summary>Loads a value without marking the page changed.</summary>
    internal void Show(JsonNode? value)
    {
        _loading = true;
        try
        {
            switch (Setting.Kind)
            {
                case SettingKind.Toggle:
                    ToggleValue = value is JsonValue b && b.GetValueKind() == System.Text.Json.JsonValueKind.True;
                    break;
                case SettingKind.Integer or SettingKind.Decimal:
                    // Values parsed from the file and ones built in code (defaults) both arrive here; go through the
                    // JSON text so either kind of number converts.
                    NumberValue = value is JsonValue n && n.GetValueKind() == System.Text.Json.JsonValueKind.Number
                                  && decimal.TryParse(n.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
                        ? number
                        : null;
                    break;
                case SettingKind.Text:
                    TextValue = value is JsonValue t && t.GetValueKind() == System.Text.Json.JsonValueKind.String ? t.GetValue<string>() : null;
                    break;
                case SettingKind.Choice:
                    var choice = ModSettings.ChoiceValue(Setting, value);
                    ChoiceIndex = choice == null ? -1 : Setting.Choices.ToList().FindIndex(c => c.Value == choice);
                    break;
            }
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>The value to save, or null to leave the file's (or the mod's default) alone.</summary>
    internal JsonNode? Value => Setting.Kind switch
    {
        SettingKind.Toggle => JsonValue.Create(ToggleValue),
        SettingKind.Integer => NumberValue is { } i ? JsonValue.Create((long)Math.Clamp(Math.Round(i), Setting.Minimum, Setting.Maximum)) : null,
        SettingKind.Decimal => NumberValue is { } d ? JsonValue.Create((double)d) : null,
        SettingKind.Text => TextValue == null ? null : JsonValue.Create(TextValue),
        SettingKind.Choice => ChoiceIndex >= 0 ? JsonValue.Create(Setting.Choices[ChoiceIndex].Value) : null,
        _ => null,
    };

    partial void OnToggleValueChanged(bool value) => Changed();
    partial void OnNumberValueChanged(decimal? value) => Changed();
    partial void OnTextValueChanged(string? value) => Changed();
    partial void OnChoiceIndexChanged(int value) => Changed();

    private void Changed()
    {
        if (!_loading)
            _owner.MarkChanged();
    }

    [RelayCommand]
    private void PreviousChoice() => ChoiceIndex = ChoiceIndex <= 0 ? Setting.Choices.Count - 1 : ChoiceIndex - 1;

    [RelayCommand]
    private void NextChoice() => ChoiceIndex = ChoiceIndex < 0 || ChoiceIndex >= Setting.Choices.Count - 1 ? 0 : ChoiceIndex + 1;
}

/// <summary>A mod's settings, read from its DLL and saved to the file the mod reads.</summary>
public sealed partial class ModSettingsViewModel : ViewModelBase, IBackHandler
{
    private readonly ModSettingsSchema _schema;
    private readonly Action _close;

    /// <param name="modName">Shown in the title.</param>
    /// <param name="schema">From <see cref="ModSettings.Read"/>.</param>
    /// <param name="close">Goes back to the page that opened this one.</param>
    public ModSettingsViewModel(string modName, ModSettingsSchema schema, Action close)
    {
        _schema = schema;
        _close = close;
        Title = $"{modName} settings";
        string? lastCategory = null;
        foreach (var setting in schema.Settings)
        {
            var header = setting.Category != null && setting.Category != lastCategory ? setting.Category : null;
            lastCategory = setting.Category ?? lastCategory;
            Items.Add(new SettingItem(this, setting, header));
        }
        Load();
    }

    public string Title { get; }
    public ObservableCollection<SettingItem> Items { get; } = [];

    /// <summary>Where the values are saved, for the curious.</summary>
    public string FileText => $"Saved to {_schema.ConfigPath}";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private bool _hasChanges;

    [ObservableProperty]
    private string? _status;

    [ObservableProperty]
    private string? _error;

    internal void MarkChanged()
    {
        HasChanges = true;
        Status = null;
    }

    private void Load()
    {
        var values = ModSettings.Load(_schema);
        foreach (var item in Items)
            item.Show(values.GetValueOrDefault(item.Setting.Key));
        HasChanges = false;
    }

    [RelayCommand(CanExecute = nameof(HasChanges))]
    private void Save()
    {
        Error = null;
        try
        {
            ModSettings.Save(_schema, Items.ToDictionary(i => i.Setting.Key, i => i.Value));
            HasChanges = false;
            Status = "Saved. The mod uses the new settings next time the game starts.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
        }
    }

    /// <summary>Puts back the defaults the mod declares (settings without one keep their value).</summary>
    [RelayCommand]
    private void ResetToDefaults()
    {
        foreach (var item in Items.Where(i => i.Setting.Default != null))
            item.Show(item.Setting.Default);
        HasChanges = true;
        Status = "Defaults restored. Save to keep them.";
    }

    [RelayCommand]
    private void Back() => _close();

    public bool GoBack()
    {
        Back();
        return true;
    }
}
