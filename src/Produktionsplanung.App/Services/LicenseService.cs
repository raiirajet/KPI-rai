using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace Produktionsplanung.App.Services;

public sealed record LicenseGateResult(
    bool Allowed,
    bool IsTrial,
    int TrialDaysRemaining,
    string Status,
    DateTime? ValidUntilUtc,
    string Message);

public sealed record LicenseActionResult(
    bool Success,
    string Status,
    DateTime? ValidUntilUtc,
    string Message);

public static class LicenseService
{
    public const int TrialDays = 7;
    public const string AdministratorEmail = "irajet.ramadani@gmail.com";
    public static string SuspendedMessage =>
        $"Diese Installation wurde gesperrt. Bitte wenden Sie sich an den Administrator: {AdministratorEmail}";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    /// <summary>Tests können die Hash-Registrierung abschalten (kein Netzwerk).</summary>
    internal static bool RecoverySyncEnabled { get; set; } = true;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static AppSettings EnsureLocalLicenseIdentity()
    {
        var existing = AppSettingsService.Load();
        if (existing.TrialStartedAtUtc.HasValue && !string.IsNullOrWhiteSpace(existing.LicenseInstallationId) &&
            !string.IsNullOrWhiteSpace(existing.LicenseSecret))
            return existing;
        return AppSettingsService.Update(settings =>
        {
            settings.TrialStartedAtUtc ??= DateTime.UtcNow;
            if (string.IsNullOrWhiteSpace(settings.LicenseInstallationId))
                settings.LicenseInstallationId = Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(settings.LicenseSecret))
                settings.LicenseSecret = CreateSecret();
        });
    }

    public static LicenseGateResult GetLocalTrialState()
    {
        var settings = EnsureLocalLicenseIdentity();
        _ = TrySyncPendingRecoveryCodeAsync();
        var now = DateTime.UtcNow;
        var trialEnd = settings.TrialStartedAtUtc!.Value.AddDays(TrialDays);
        var remaining = Math.Max(0, (int)Math.Ceiling((trialEnd - now).TotalDays));
        var allowed = now < trialEnd;
        return new LicenseGateResult(
            allowed,
            allowed,
            remaining,
            settings.LicenseStatus,
            settings.LicenseValidUntilUtc,
            allowed
                ? $"Testphase aktiv · noch {remaining} Tag(e)."
                : "Die 7-tägige Testphase ist abgelaufen.");
    }

    public static async Task<LicenseGateResult> EvaluateStartupAsync(CancellationToken cancellationToken = default)
    {
        if (FirebaseCompanyClient.Enabled)
        {
            var allowed = await FirebaseCompanyClient.ValidateCachedAsync(cancellationToken);
            return new LicenseGateResult(allowed, false, 0, allowed ? "active" : "cloud-login", FirebaseCompanyClient.Profile?.LicenseValidUntilUtc,
                allowed ? "Firmenlizenz aktiv." : "Bitte mit dem Firmenkonto anmelden.");
        }
        var settings = EnsureLocalLicenseIdentity();
        _ = TrySyncPendingRecoveryCodeAsync();
        var now = DateTime.UtcNow;
        var trialEnd = settings.TrialStartedAtUtc!.Value.AddDays(TrialDays);

        // Always ask the license server when it is reachable, even during the trial.
        // This makes an administrator suspension effective immediately on the next check
        // and removes DEMO mode as soon as the installation has been activated.
        var online = await CheckOnlineAsync(cancellationToken);
        if (online.Success)
        {
            if (string.Equals(online.Status, "suspended", StringComparison.OrdinalIgnoreCase))
            {
                return new LicenseGateResult(
                    false,
                    false,
                    0,
                    online.Status,
                    online.ValidUntilUtc,
                    SuspendedMessage);
            }

            var active = string.Equals(online.Status, "active", StringComparison.OrdinalIgnoreCase) &&
                         online.ValidUntilUtc is { } validUntil &&
                         validUntil > now;

            if (active)
            {
                return new LicenseGateResult(
                    true,
                    false,
                    0,
                    online.Status,
                    online.ValidUntilUtc,
                    $"Lizenz freigeschaltet bis {online.ValidUntilUtc!.Value.ToLocalTime():d}.");
            }

            if (now < trialEnd)
            {
                var remaining = Math.Max(1, (int)Math.Ceiling((trialEnd - now).TotalDays));
                return new LicenseGateResult(
                    true,
                    true,
                    remaining,
                    online.Status,
                    online.ValidUntilUtc,
                    $"DEMO · Testphase aktiv · noch {remaining} Tag(e).");
            }

            return new LicenseGateResult(
                false,
                false,
                0,
                online.Status,
                online.ValidUntilUtc,
                online.Message);
        }

        // Never fall back to offline trial use after a suspension has already been cached locally.
        if (string.Equals(settings.LicenseStatus, "suspended", StringComparison.OrdinalIgnoreCase))
        {
            return new LicenseGateResult(
                false,
                false,
                0,
                settings.LicenseStatus,
                settings.LicenseValidUntilUtc,
                SuspendedMessage);
        }

        if (now < trialEnd)
        {
            var remaining = Math.Max(1, (int)Math.Ceiling((trialEnd - now).TotalDays));
            return new LicenseGateResult(
                true,
                true,
                remaining,
                settings.LicenseStatus,
                settings.LicenseValidUntilUtc,
                $"DEMO · Testphase aktiv · noch {remaining} Tag(e).");
        }

        return new LicenseGateResult(
            false,
            false,
            0,
            online.Status,
            online.ValidUntilUtc,
            "Nach Ablauf der 7-tägigen Testphase ist beim Programmstart eine Internetverbindung zur Lizenzprüfung erforderlich. " +
            online.Message);
    }

    public static async Task<LicenseActionResult> RequestRegistrationAsync(
        string companyName,
        string email,
        CancellationToken cancellationToken = default)
    {
        var settings = EnsureLocalLicenseIdentity();
        companyName = (companyName ?? string.Empty).Trim();
        email = (email ?? string.Empty).Trim().ToLowerInvariant();

        if (companyName.Length < 2)
            return new LicenseActionResult(false, settings.LicenseStatus, settings.LicenseValidUntilUtc, "Bitte einen gültigen Firmennamen eingeben.");
        if (!email.Contains('@') || email.Length < 5)
            return new LicenseActionResult(false, settings.LicenseStatus, settings.LicenseValidUntilUtc, "Bitte eine gültige E-Mail-Adresse eingeben.");

        try
        {
            using var response = await Http.PostAsJsonAsync(
                settings.LicenseRequestEndpoint,
                new
                {
                    installationId = settings.LicenseInstallationId,
                    secret = settings.LicenseSecret,
                    companyName,
                    email,
                    appVersion = CurrentVersionText()
                },
                JsonOptions,
                cancellationToken);

            var payload = await ReadPayloadAsync(response, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new LicenseActionResult(false, payload.Status, payload.ValidUntilUtc, payload.Message ?? "Registrierung konnte nicht gesendet werden.");

            AppSettingsService.Update(value =>
            {
                value.LicenseEmail = email;
                value.LicenseStatus = payload.Status;
                value.LicenseValidUntilUtc = payload.ValidUntilUtc;
                if (string.IsNullOrWhiteSpace(value.CompanyName) ||
                    string.Equals(value.CompanyName, "SolutionCompakt", StringComparison.OrdinalIgnoreCase))
                    value.CompanyName = companyName;
            });

            await TrySyncPendingRecoveryCodeAsync(cancellationToken);

            return new LicenseActionResult(
                true,
                payload.Status,
                payload.ValidUntilUtc,
                payload.Message ?? "Registrierungsanfrage wurde gesendet.");
        }
        catch (Exception ex)
        {
            return new LicenseActionResult(false, settings.LicenseStatus, settings.LicenseValidUntilUtc,
                "Keine Verbindung zum Lizenzserver. " + ex.Message);
        }
    }

    public static async Task<LicenseActionResult> CheckOnlineAsync(CancellationToken cancellationToken = default)
    {
        var settings = EnsureLocalLicenseIdentity();
        try
        {
            using var response = await Http.PostAsJsonAsync(
                settings.LicenseStatusEndpoint,
                new
                {
                    installationId = settings.LicenseInstallationId,
                    secret = settings.LicenseSecret,
                    appVersion = CurrentVersionText()
                },
                JsonOptions,
                cancellationToken);

            var payload = await ReadPayloadAsync(response, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new LicenseActionResult(false, payload.Status, payload.ValidUntilUtc, payload.Message ?? "Lizenzprüfung fehlgeschlagen.");

            AppSettingsService.Update(value =>
            {
                value.LicenseStatus = payload.Status;
                value.LicenseValidUntilUtc = payload.ValidUntilUtc;
                value.LicenseLastCheckedAtUtc = DateTime.UtcNow;
            });

            await TrySyncPendingRecoveryCodeAsync(cancellationToken);

            return new LicenseActionResult(
                true,
                payload.Status,
                payload.ValidUntilUtc,
                payload.Message ?? "Lizenzstatus aktualisiert.");
        }
        catch (Exception ex)
        {
            return new LicenseActionResult(false, settings.LicenseStatus, settings.LicenseValidUntilUtc,
                "Lizenzserver nicht erreichbar. " + ex.Message);
        }
    }

    /// <summary>
    /// V14: Der Recovery-Code wird nicht mehr im Klartext gespeichert oder
    /// synchronisiert. Er gilt nur auf diesem PC (lokaler Hash in den
    /// Einstellungen) und wird nirgends angezeigt. Für einen Reset ohne Code
    /// erzeugt ein Administrator bzw. die Lizenzverwaltung ein temporäres
    /// Passwort. Ein früher zwischengespeicherter Klartext (Pending) wird
    /// hier gelöscht; gesendet wird höchstens die Hash-Registrierung.
    /// </summary>
    public static void QueueRecoveryCodeForSupportSync(string recoveryCode)
    {
        // Klartext bewusst verwerfen und einen Alt-Pending-Wert löschen.
        _ = recoveryCode;
        AppSettingsService.Update(settings =>
        {
            settings.RecoveryCodePendingSupportSync = string.Empty;
        });

        _ = TrySyncPendingRecoveryCodeAsync();
    }

    public static async Task<bool> TrySyncPendingRecoveryCodeAsync(CancellationToken cancellationToken = default)
    {
        var settings = EnsureLocalLicenseIdentity();
        // Altlast aus früheren Versionen: zwischengespeicherten Klartext
        // löschen, ohne ihn noch einmal zu senden.
        if (!string.IsNullOrWhiteSpace(settings.RecoveryCodePendingSupportSync))
        {
            settings = AppSettingsService.Update(value =>
            {
                value.RecoveryCodePendingSupportSync = string.Empty;
            });
        }

        if (!RecoverySyncEnabled)
            return true;
        if (string.IsNullOrWhiteSpace(settings.RecoveryCodeHash) ||
            string.IsNullOrWhiteSpace(settings.RecoveryCodeSalt))
            return true;

        // Hash-Registrierung nur einmal pro neu erzeugtem Code senden.
        if (settings.RecoveryCodeCreatedAtUtc is { } createdAtUtc &&
            settings.RecoveryCodeLastSupportSyncAtUtc is { } lastSyncAtUtc &&
            lastSyncAtUtc >= createdAtUtc)
            return true;

        try
        {
            // Nur Hash-Registrierung (kein Klartext). Ältere Server, die das
            // nicht kennen, lehnen ab; das ist unkritisch, weil der Code nur
            // lokal gilt und der Reset über ein temporäres Passwort läuft.
            using var response = await Http.PostAsJsonAsync(
                settings.LicenseRecoverySyncEndpoint,
                new
                {
                    installationId = settings.LicenseInstallationId,
                    secret = settings.LicenseSecret,
                    recoveryCodeHash = settings.RecoveryCodeHash,
                    recoveryCodeSalt = settings.RecoveryCodeSalt,
                    recoveryCodeCreatedAtUtc = settings.RecoveryCodeCreatedAtUtc,
                    companyName = settings.CompanyName,
                    appVersion = CurrentVersionText()
                },
                JsonOptions,
                cancellationToken);

            if (!response.IsSuccessStatusCode)
                return false;

            AppSettingsService.Update(value =>
            {
                value.RecoveryCodePendingSupportSync = string.Empty;
                value.RecoveryCodeLastSupportSyncAtUtc = DateTime.UtcNow;
            });
            return true;
        }
        catch
        {
            // Offline use stays possible. Es wird kein Klartext zwischengespeichert.
            return false;
        }
    }

    public static string CurrentVersionText() =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    private static async Task<LicenseServerPayload> ReadPayloadAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var payload = await response.Content.ReadFromJsonAsync<LicenseServerPayload>(JsonOptions, cancellationToken);
            return payload ?? new LicenseServerPayload { Status = "unknown", Message = response.ReasonPhrase };
        }
        catch
        {
            return new LicenseServerPayload { Status = "unknown", Message = response.ReasonPhrase };
        }
    }

    private static string CreateSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private sealed class LicenseServerPayload
    {
        public bool Ok { get; set; }
        public string Status { get; set; } = "unknown";
        public DateTime? ValidUntilUtc { get; set; }
        public string? Message { get; set; }
    }
}
