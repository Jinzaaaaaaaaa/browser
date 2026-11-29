using System.Windows;
using System.Windows.Input;
using SearchBrowser.Helpers;

namespace SearchBrowser.Views;

public partial class SimpleInputDialog : Window
{
    public string Value { get; private set; } = string.Empty;

    public SimpleInputDialog(string title, string initialValue = "", string confirmLabel = "Save")
    {
        InitializeComponent();
        TitleText.Text = title;
        InputBox.Text = initialValue;
        ConfirmButton.Content = confirmLabel;
        Loaded += (_, _) =>
        {
            AnimationHelper.AnimateEntrance(DialogCardBorder, fromY: 8, fromScale: 0.955, ms: 155);
            InputBox.Focus();
            InputBox.SelectAll();
        };
    }

    private void InputBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Confirm();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
            Close();
            e.Handled = true;
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => Confirm();

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Confirm()
    {
        var text = InputBox.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            AnimationHelper.ShakeHorizontal(InputBox);
            InputBox.Focus();
            return;
        }

        Value = text;
        DialogResult = true;
        Close();
    }
}
