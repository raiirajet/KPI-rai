using System.Windows;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App;

public partial class ChangePasswordWindow : Window
{
    private enum Mode
    {
        /// <summary>Freiwillige Änderung aus der laufenden Sitzung.</summary>
        Own,
        /// <summary>Änderung nach lokalem Login mit temporärem Passwort (wird hier angewendet).</summary>
        RequiredLocal,
        /// <summary>Änderung nach Cloud-Login mit temporärem Passwort; der Aufrufer
        /// setzt das neue Passwort über den Server-Endpoint und meldet sich neu an.</summary>
        RequiredCloud
    }

    private readonly Mode _mode;

    /// <summary>Im Cloud-Zwangsmodus: das eingegebene neue Passwort (nach DialogResult = true).</summary>
    public string EnteredNewPassword { get; private set; } = string.Empty;

    public ChangePasswordWindow() : this(Mode.Own, null, null)
    {
    }

    private ChangePasswordWindow(Mode mode, DateTime? temporaryPasswordExpiresAtUtc, string? temporaryPassword)
    {
        InitializeComponent();
        _mode = mode;

        if (mode != Mode.Own)
        {
            Title = "SolutionCompakt – Passwortänderung erforderlich";
            TitleBlock.Text = "Passwortänderung erforderlich";
            var expiryText = temporaryPasswordExpiresAtUtc.HasValue
                ? $" Das temporäre Passwort ist bis {temporaryPasswordExpiresAtUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm} gültig."
                : string.Empty;
            DescriptionBlock.Text =
                "Du hast dich mit einem temporären Passwort angemeldet. Bitte setze jetzt ein eigenes neues Passwort " +
                "(mindestens 10 Zeichen, Gross-/Kleinbuchstaben und eine Zahl)." + expiryText +
                " Ohne neues Passwort ist keine Anmeldung möglich; «Abmelden» bricht die Anmeldung ab.";
            CurrentPasswordLabel.Text = "Temporäres Passwort";
            CancelButton.Content = "Abmelden";
            ChangeButton.Content = "Neues Passwort setzen";
            if (!string.IsNullOrEmpty(temporaryPassword))
                CurrentPasswordBox.Password = temporaryPassword;
        }

        Loaded += (_, _) =>
        {
            if (string.IsNullOrEmpty(CurrentPasswordBox.Password))
                CurrentPasswordBox.Focus();
            else
                NewPasswordBox.Focus();
        };
    }

    /// <summary>Zwangsdialog nach lokalem Login mit temporärem Passwort.</summary>
    public static ChangePasswordWindow RequiredLocal(DateTime? temporaryPasswordExpiresAtUtc, string temporaryPassword) =>
        new(Mode.RequiredLocal, temporaryPasswordExpiresAtUtc, temporaryPassword);

    /// <summary>Zwangsdialog nach Cloud-Login; neues Passwort steht danach in EnteredNewPassword.</summary>
    public static ChangePasswordWindow RequiredCloud(DateTime? temporaryPasswordExpiresAtUtc, string temporaryPassword) =>
        new(Mode.RequiredCloud, temporaryPasswordExpiresAtUtc, temporaryPassword);

    private async void Change_Click(object sender, RoutedEventArgs e)
    {
        if (NewPasswordBox.Password != ConfirmPasswordBox.Password)
        {
            StatusBlock.Text = "Die neuen Passwörter stimmen nicht überein.";
            return;
        }
        if (PasswordService.ValidatePassword(NewPasswordBox.Password) is { } validation)
        {
            StatusBlock.Text = validation;
            return;
        }
        if (string.Equals(CurrentPasswordBox.Password, NewPasswordBox.Password, StringComparison.Ordinal))
        {
            StatusBlock.Text = "Das neue Passwort muss sich vom bisherigen Passwort unterscheiden.";
            return;
        }

        if (_mode == Mode.RequiredCloud)
        {
            EnteredNewPassword = NewPasswordBox.Password;
            DialogResult = true;
            Close();
            return;
        }

        if (_mode == Mode.Own && FirebaseCompanyClient.Enabled)
        {
            try
            {
                var user = SessionService.CurrentUser!;
                await FirebaseCloudAdministration.SaveUserAsync(user.Id, user.Username, user.DisplayName, user.Role, true,
                    NewPasswordBox.Password, FirebaseCompanyClient.Profile!.UserSetVersion, true, CurrentPasswordBox.Password);
                QuickAccessService.Clear(); DialogResult = true; Close();
            }
            catch (Exception ex) { StatusBlock.Text = FriendlyError.Describe(ex); }
            return;
        }
        var result = AuthenticationService.ChangeOwnPassword(CurrentPasswordBox.Password, NewPasswordBox.Password);
        if (!result.Success)
        {
            StatusBlock.Text = result.Message;
            return;
        }

        MessageBox.Show(result.Message, "SolutionCompakt", MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
        Close();
    }
}
