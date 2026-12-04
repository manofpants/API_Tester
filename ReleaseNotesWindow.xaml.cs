using System.Windows;
using System.Windows.Media;
using ApiTester.Services;

namespace ApiTester;

public partial class ReleaseNotesWindow : Window
{
    public ReleaseNotesWindow(ReleaseNotesResult notes, AppTheme theme)
    {
        InitializeComponent();
        ApplyChrome(theme);

        TitleText.Text = "Release notes";
        SubtitleText.Text = notes.ReleaseCount == 1
            ? $"You're running v{notes.CurrentVersion}."
            : $"All {notes.ReleaseCount} published versions, newest first. You're running v{notes.CurrentVersion}.";
        NotesViewer.Document = MarkdownRenderer.Render(
            string.IsNullOrWhiteSpace(notes.Notes)
                ? "No release notes were provided for this version."
                : notes.Notes.Trim(),
            theme);
    }

    private void ApplyChrome(AppTheme theme)
    {
        Background = theme.WindowBackgroundBrush;
        Foreground = theme.PrimaryTextBrush;

        SetBrush("WindowBackgroundBrush", theme.WindowBackground);
        SetBrush("SurfaceBackgroundBrush", theme.SurfaceBackground);
        SetBrush("PrimaryTextBrush", theme.PrimaryText);
        SetBrush("SecondaryTextBrush", theme.SecondaryText);
        SetBrush("BorderBrushTheme", theme.Border);
        SetBrush("AccentBrush", theme.Accent);
        SetBrush("AccentTextBrush", theme.AccentText);

        CloseButton.Background = theme.AccentBrush;
        CloseButton.Foreground = theme.AccentTextBrush;
        CloseButton.BorderThickness = new Thickness(0);
    }

    private void SetBrush(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Resources[key] = brush;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
