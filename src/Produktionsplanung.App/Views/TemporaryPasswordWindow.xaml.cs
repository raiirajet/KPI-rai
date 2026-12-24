using System.Windows;

namespace Produktionsplanung.App.Views;

/// <summary>
/// Zeigt ein frisch erzeugtes temporäres Passwort genau einmal an.
/// Der Klartext wird weder gespeichert noch protokolliert.
/// </summary>
public partial class TemporaryPasswordWindow : Window
{
    public TemporaryPasswordWindow(string username, string temporaryPassword, DateTime? expiresAtUtc)
    {
        InitializeComponent();
        var expiryText = expiresAtUtc.HasValue
            ? $" Es ist bis {expiresAtUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm} gültig."
            : string.Empty;
        DescriptionBlock.Text =
            $"Für den Benutzer «{username}» wurde ein temporäres Passwort erzeugt.{expiryText} " +
            "Das bisherige Passwort ist ab sofort ungültig.";
        TemporaryPasswordBox.Text = temporaryPassword;
        Closing += (_, _) => TemporaryPasswordBox.Clear();
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TemporaryPasswordBox.Text))
            return;
        Clipboard.SetText(TemporaryPasswordBox.Text);
        StatusBlock.Text = "Temporäres Passwort wurde in die Zwischenablage kopiert.";
    }
}
