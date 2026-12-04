using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ApiTester.Services;

namespace ApiTester;

public partial class SettingsWindow : Window
{
    private static readonly ShortcutInfo[] Shortcuts =
    {
        new("Ctrl + Enter", "Send the request"),
        new("Esc", "Cancel the request in progress"),
        new("Ctrl + T", "Open a new tab"),
        new("Ctrl + W", "Close the current tab"),
        new("Ctrl + Tab", "Switch to the next tab"),
        new("Ctrl + Shift + Tab", "Switch to the previous tab"),
        new("Middle-click a tab", "Close that tab"),
        new("Enter (History list)", "Open the selected request in a tab"),
        new("Delete (History list)", "Remove the selected request"),
        new("Triple-click", "Select all text in a box")
    };

    private readonly ObservableCollection<ThemeOption> _options = new();
    private readonly Action<string> _onThemeSelected;
    private bool _ready;

    public SettingsWindow(string currentThemeId, Action<string> onThemeSelected, AppTheme hostTheme)
    {
        _onThemeSelected = onThemeSelected;
        InitializeComponent();
        ApplyChrome(hostTheme);

        foreach (var theme in AppThemes.All)
        {
            _options.Add(new ThemeOption
            {
                Id = theme.Id,
                Name = theme.Name,
                Description = theme.Description,
                Swatch1 = theme.WindowBackgroundBrush,
                Swatch2 = theme.PanelBackgroundBrush,
                Swatch3 = theme.AccentBrush,
                Swatch4 = theme.PrimaryTextBrush,
                IsSelected = string.Equals(theme.Id, currentThemeId, StringComparison.OrdinalIgnoreCase)
            });
        }

        ThemeList.ItemsSource = _options;
        ShortcutList.ItemsSource = Shortcuts;
        _ready = true;
    }

    private void ApplyChrome(AppTheme theme)
    {
        SetBrush("SettingsWindowBackground", theme.WindowBackground);
        SetBrush("SettingsPrimaryText", theme.PrimaryText);
        SetBrush("SettingsSecondaryText", theme.SecondaryText);
        SetBrush("SettingsAccent", theme.Accent);
        SetBrush("SettingsAccentText", theme.AccentText);

        Background = theme.WindowBackgroundBrush;
        Foreground = theme.PrimaryTextBrush;
    }

    private void SetBrush(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Resources[key] = brush;
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not RadioButton { Tag: string id })
            return;

        foreach (var option in _options)
            option.IsSelected = string.Equals(option.Id, id, StringComparison.OrdinalIgnoreCase);

        _onThemeSelected(id);
        ApplyChrome(AppThemes.GetById(id));
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}

public sealed record ShortcutInfo(string Keys, string Description);

public sealed class ThemeOption : INotifyPropertyChanged
{
    private bool _isSelected;

    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required Brush Swatch1 { get; init; }
    public required Brush Swatch2 { get; init; }
    public required Brush Swatch3 { get; init; }
    public required Brush Swatch4 { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
