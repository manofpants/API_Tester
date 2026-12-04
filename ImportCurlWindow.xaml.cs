using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ApiTester.Services;

namespace ApiTester;

public partial class ImportCurlWindow : Window
{
    public ImportCurlWindow(AppTheme theme)
    {
        InitializeComponent();
        ApplyChrome(theme);
        Loaded += (_, _) => CommandBox.Focus();
    }

    /// <summary>The parsed request after the user clicks Import successfully.</summary>
    public SavedRequest? ImportedRequest { get; private set; }

    private void ApplyChrome(AppTheme theme)
    {
        Background = theme.WindowBackgroundBrush;
        Foreground = theme.PrimaryTextBrush;

        SetBrush("WindowBackgroundBrush", theme.WindowBackground);
        SetBrush("SurfaceBackgroundBrush", theme.SurfaceBackground);
        SetBrush("PrimaryTextBrush", theme.PrimaryText);
        SetBrush("SecondaryTextBrush", theme.SecondaryText);
        SetBrush("BorderBrushTheme", theme.Border);

        // Selection color inside the paste box.
        Resources[SystemColors.HighlightBrushKey] = theme.AccentBrush;
        Resources[SystemColors.HighlightTextBrushKey] = theme.AccentTextBrush;
        Resources[SystemColors.InactiveSelectionHighlightBrushKey] = theme.AccentBrush;
        Resources[SystemColors.InactiveSelectionHighlightTextBrushKey] = theme.AccentTextBrush;

        ErrorText.Foreground = theme.IsDark
            ? new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5))
            : new SolidColorBrush(Color.FromRgb(0xB9, 0x1C, 0x1C));

        ImportButton.Background = theme.AccentBrush;
        ImportButton.Foreground = theme.AccentTextBrush;
        ImportButton.BorderThickness = new Thickness(0);

        CancelButton.Background = theme.ControlBackgroundBrush;
        CancelButton.Foreground = theme.PrimaryTextBrush;
        CancelButton.BorderBrush = theme.ControlBorderBrush;
        CancelButton.BorderThickness = new Thickness(1);
    }

    private void SetBrush(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Resources[key] = brush;
    }

    private void CommandBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Clear a stale error as soon as the user edits the command.
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        var result = CurlConverter.Parse(CommandBox.Text);
        if (!result.Success)
        {
            ErrorText.Text = result.Error ?? "Couldn't read that cURL command.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        ImportedRequest = result.Request;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
