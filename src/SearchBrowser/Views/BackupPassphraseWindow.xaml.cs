using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SearchBrowser.Helpers;

namespace SearchBrowser.Views;

public partial class BackupPassphraseWindow : Window
{
    private readonly bool _confirmPassphrase;
    private string _passphrase = string.Empty;

    public BackupPassphraseWindow(Window owner, bool confirmPassphrase)
    {
        InitializeComponent();
        Owner = owner;
        _confirmPassphrase = confirmPassphrase;
        Title = confirmPassphrase ? "Create Portable Backup" : "Unlock Portable Backup";
        HeadingText.Text = confirmPassphrase ? "Protect Portable Backup" : "Enter Backup Passphrase";
        DescriptionText.Text = confirmPassphrase
            ? "Use at least 12 characters. You will need this passphrase to restore the backup on any device."
            : "Enter the passphrase used when this backup was created.";
        ContinueButton.Content = confirmPassphrase ? "Create Backup" : "Unlock";
        ConfirmPanel.Visibility = confirmPassphrase ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            AnimationHelper.AnimateEntrance(DialogCardBorder, fromY: 8, fromScale: 0.955, ms: 155);
            PassphraseBox.Focus();
        };
        Closed += (_, _) => ClearPasswordBoxes();
    }

    public string TakePassphrase()
    {
        var value = _passphrase;
        _passphrase = string.Empty;
        ClearPasswordBoxes();
        return value;
    }

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        var value = PassphraseBox.Password;
        if (value.Length is < 12 or > 1024)
        {
            ErrorText.Text = "Passphrases must contain between 12 and 1024 characters.";
            AnimationHelper.ShakeHorizontal(DialogCardBorder);
            return;
        }
        if (_confirmPassphrase && !string.Equals(value, ConfirmPassphraseBox.Password, StringComparison.Ordinal))
        {
            ErrorText.Text = "Passphrases do not match.";
            AnimationHelper.ShakeHorizontal(DialogCardBorder);
            return;
        }

        _passphrase = value;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void PasswordBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            Continue_Click(sender, e);
    }

    private void ClearPasswordBoxes()
    {
        PassphraseBox.Clear();
        ConfirmPassphraseBox.Clear();
    }
}
