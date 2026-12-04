using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ApiTester;

public partial class App : Application
{
    public App()
    {
        // Triple-click selects all text in any TextBox in the app.
        EventManager.RegisterClassHandler(
            typeof(TextBox),
            UIElement.PreviewMouseLeftButtonDownEvent,
            new MouseButtonEventHandler(TextBox_PreviewMouseLeftButtonDown));
    }

    private static void TextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 3 || sender is not TextBox textBox)
            return;

        textBox.Focus();
        textBox.SelectAll();
        e.Handled = true;
    }
}
