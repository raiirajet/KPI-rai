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
    string Message,
    DateTime? PurgeAfterUtc = null);

public sealed record LicenseActionResult(
    bool Success,
    string Status,
    DateTime? ValidUntilUtc,
    string Message,
    DateTime? PurgeAfterUtc = null);

public static class LicenseService
{
    public const int TrialDays = 7;
    public const string AdministratorEmail = "irajet.ramadani@gmail.com";
    public static string SuspendedMessage =>
        $"Diese Installation wurde gesperrt. Bitte wenden Sie sich an den Administrator: {AdministratorEmail}";

    // V15: Firma löschen mit Papierkorb (30 Tage). Serverstatus "trashed"
    // (im Papierkorb, purgeAfterUtc = früheste endgültige Löschung) und
    // "deleted" (endgültig gelöscht, Tombstone) sperren wie "suspended".
    public const string StatusSuspended = "suspended";
    public const string StatusTrashed = "trashed";
    public const string StatusDeleted = "deleted";
    public const string CodeCompanyTrashed = "company_trashed";
    public const string CodeCompanyDeleted = "company_deleted";

    /// <summary>Status, die jeden Zugang sperren – auch Trial und Offline.</summary>
    public static bool IsBlockingStatus(string? status) =>
        string.Equals(status, StatusSuspended, StringComparison.OrdinalIgnoreCase) ||
        IsCompanyGoneStatus(status);

    /// <summary>Firma im Papierkorb oder endgültig gelöscht.</summary>
    public static bool IsCompanyGoneStatus(string? status) =>
        string.Equals(status, StatusTrashed, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, StatusDeleted, StringComparison.OrdinalIgnoreCase);

    /// <summary>Verständliche deutsche Sperrmeldung zum Status.</summary>
    public static string BlockingMessage(string? status, DateTime? purgeAfterUtc = null)
    {
        if (string.Equals(status, StatusTrashed, StringComparison.OrdinalIgnoreCase))
        {
            var purge = purgeAfterUtc is { } date
                ? $" Endgültige Löschung frühestens am {date.ToLocalTime():dd.MM.yyyy}."
                : string.Empty;
            return "Diese Firma wurde vom Administrator gelöscht und befindet sich im Papierkorb. " +
                   "Wiederherstellung ist innerhalb von 30 Tagen durch den Administrator möglich." +
                   purge +
                   $" Bitte wenden Sie sich an den Administrator: {AdministratorEmail}";
        }
        if (string.Equals(status, StatusDeleted, StringComparison.OrdinalIgnoreCase))
            return "Diese Firma wurde endgültig gelöscht. " +
                   $"Bitte wenden Sie sich an den Administrator: {AdministratorEmail}";
        return SuspendedMessage;
    }

    /// <summary>
    /// Erkennt Papierkorb/gelöscht in Serverfehlern (Login 403
    /// company_trashed, Sync/Cloud 403 mit Meldung) und liefert Status und
    /// ggf. Löschdatum. Grundlage für Login-/Sync-Anzeige statt „ungültig“.
    /// </summary>
    public static bool TryGetCompanyBlock(Exception? exception, out string status, out DateTime? purgeAfterUtc)
    {
        status = string.Empty;
        purgeAfterUtc = null;
        var unwrapped = exception is null ? null : FriendlyError.Unwrap(exception);
        if (unwrapped is not FirebaseCloudException cloud)
            return false;
        purgeAfterUtc = cloud.PurgeAfterUtc;
        if (string.Equals(cloud.Code, CodeCompanyTrashed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cloud.ServerStatus, StatusTrashed, StringComparison.OrdinalIgnoreCase))
        {
            status = StatusTrashed;
            return true;
        }
        if (string.Equals(cloud.Code, CodeCompanyDeleted, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cloud.ServerStatus, StatusDeleted, StringComparison.OrdinalIgnoreCase))
        {
            status = StatusDeleted;
            return true;
        }
        // Fallback über die deutsche Servermeldung (403 ohne Code).
        if (cloud.Status == System.Net.HttpStatusCode.Forbidden &&
            cloud.Message.Contains("Papierkorb", StringComparison.OrdinalIgnoreCase))
        {
            status = StatusTrashed;
            return true;
        }
        if (cloud.Status == System.Net.HttpStatusCode.Forbidden &&
            cloud.Message.Contains("endgültig gelöscht", StringComparison.OrdinalIgnoreCase))
        {
            status = StatusDeleted;
            return true;
        }
        purgeAfterUtc = null;
        return false;
    }

    /// <summary>
    /// Reine, testbare Gate-Logik. Sperrstatus (suspended/trashed/deleted)
    /// gewinnt immer – kein Trial- und kein Offline-Fallback, auch nicht mit
    /// gecachtem Status. Online zählt eine gültige aktive Lizenz; offline ist
    /// nach der Testphase eine Online-Prüfung nötig.
    /// </summary>
    public static LicenseGateResult EvaluateGate(
        string? status,
        DateTime? validUntilUtc,
        DateTime? purgeAfterUtc,
        DateTime trialEndUtc,
        DateTime nowUtc,
        bool onlineChecked,
        string? serverMessage = null)
    {
        var normalized = (status ?? string.Empty).Trim().ToLowerInvariant();
        if (IsBlockingStatus(normalized))
            return new LicenseGateResult(false, false, 0, normalized, validUntilUtc,
                BlockingMessage(normalized, purgeAfterUtc), purgeAfterUtc);

        if (onlineChecked &&
            string.Equals(normalized, "active", StringComparison.OrdinalIgnoreCase) &&
            validUntilUtc is { } validUntil && validUntil > nowUtc)
            return new LicenseGateResult(true, false, 0, normalized, validUntilUtc,
                $"Lizenz freigeschaltet bis {validUntil.ToLocalTime():d}.");

        if (nowUtc < trialEndUtc)
        {
            var remaining = Math.Max(1, (int)Math.Ceiling((trialEndUtc - nowUtc).TotalDays));
            return new LicenseGateResult(true, true, remaining, normalized, validUntilUtc,
                $"DEMO · Testphase aktiv · noch {remaining} Tag(e).");
        }

        if (!onlineChecked)
            return new LicenseGateResult(false, false, 0, normalized, validUntilUtc,
                "Nach Ablauf der 7-tägigen Testphase ist beim Programmstart eine Internetverbindung zur Lizenzprüfung erforderlich. " +
                (serverMessage ?? string.Empty));

        return new LicenseGateResult(false, false, 0, normalized, validUntilUtc,
            string.IsNullOrWhiteSpace(serverMessage)
                ? "Die Lizenz ist nicht aktiv. Bitte Registrierung/Freischaltung prüfen oder den Administrator kontaktieren."
                : serverMessage);
    }

    /// <summary>Sperrstatus lokal cachen (wie bisher suspended), damit offline nichts geht.</summary>
    public static void CacheCompanyBlock(string status, DateTime? purgeAfterUtc)
    {
        if (!IsBlockingStatus(status))
            return;
        AppSettingsService.Update(value =>
        {
            value.LicenseStatus = status.Trim().ToLowerInvariant();
            value.LicensePurgeAfterUtc = purgeAfterUtc;
            value.LicenseLastCheckedAtUtc = DateTime.UtcNow;
        });
    }

    /// <summary>Gecachten Sperrstatus aufheben (Firma wiederhergestellt/aktiv).</summary>
    public static void ClearCachedCompanyBlock()
    {
        var settings = AppSettingsService.Load();
        if (!IsBlockingStatus(settings.LicenseStatus) && settings.LicensePurgeAfterUtc is null)
            return;
        AppSettingsService.Update(value =>
        {
            if (IsBlockingStatus(value.LicenseStatus))
                value.LicenseStatus = "active";
            value.LicensePurgeAfterUtc = null;
        });
    }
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
        // Gecachter Sperrstatus (suspended/trashed/deleted) schlägt die Testphase.
        if (IsBlockingStatus(settings.LicenseStatus))
            return new LicenseGateResult(false, false, 0, settings.LicenseStatus,
                settings.LicenseValidUntilUtc,
                BlockingMessage(settings.LicenseStatus, settings.LicensePurgeAfterUtc),
                settings.LicensePurgeAfterUtc);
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
            if (allowed)
                return new LicenseGateResult(true, false, 0, "active", FirebaseCompanyClient.Profile?.LicenseValidUntilUtc,
                    "Firmenlizenz aktiv.");
            // Firma im Papierkorb/gelöscht: verständliche Meldung statt generischem Login-Hinweis,
            // und kein Offline-/Trial-Fallback (ValidateCachedAsync hat den Status gecacht).
            var cached = AppSettingsService.Load();
            if (IsCompanyGoneStatus(cached.LicenseStatus))
                return new LicenseGateResult(false, false, 0, cached.LicenseStatus,
                    cached.LicenseValidUntilUtc,
                    BlockingMessage(cached.LicenseStatus, cached.LicensePurgeAfterUtc),
                    cached.LicensePurgeAfterUtc);
            return new LicenseGateResult(false, false, 0, "cloud-login", FirebaseCompanyClient.Profile?.LicenseValidUntilUtc,
                "Bitte mit dem Firmenkonto anmelden.");
        }
        var settings = EnsureLocalLicenseIdentity();
        _ = TrySyncPendingRecoveryCodeAsync();
        var now = DateTime.UtcNow;
        var trialEnd = settings.TrialStartedAtUtc!.Value.AddDays(TrialDays);

        // Always ask the license server when it is reachable, even during the trial.
        // This makes an administrator suspension (or trashing/deleting the
        // company) effective immediately on the next check and removes DEMO
        // mode as soon as the installation has been activated.
        var online = await CheckOnlineAsync(cancellationToken);
        if (online.Success)
            return EvaluateGate(online.Status, online.ValidUntilUtc, online.PurgeAfterUtc,
                trialEnd, now, onlineChecked: true, serverMessage: online.Message);

        // Server nicht erreichbar: gecachter Sperrstatus (suspended/trashed/
        // deleted) sperrt weiter, sonst gilt die lokale Testphase.
        var cachedSettings = AppSettingsService.Load();
        return EvaluateGate(cachedSettings.LicenseStatus, cachedSettings.LicenseValidUntilUtc,
            cachedSettings.LicensePurgeAfterUtc, trialEnd, now,
            onlineChecked: false, serverMessage: online.Message);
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
            if (!response.IsSuccessStatusCode && !IsBlockingStatus(payload.Status))
                return new LicenseActionResult(false, payload.Status, payload.ValidUntilUtc, payload.Message ?? "Registrierung konnte nicht gesendet werden.", payload.PurgeAfterUtc);

            AppSettingsService.Update(value =>
            {
                value.LicenseEmail = email;
                value.LicenseStatus = payload.Status;
                value.LicenseValidUntilUtc = payload.ValidUntilUtc;
                value.LicensePurgeAfterUtc = IsCompanyGoneStatus(payload.Status) ? payload.PurgeAfterUtc : null;
                if (string.IsNullOrWhiteSpace(value.CompanyName) ||
                    string.Equals(value.CompanyName, "SolutionCompakt", StringComparison.OrdinalIgnoreCase))
                    value.CompanyName = companyName;
            });

            await TrySyncPendingRecoveryCodeAsync(cancellationToken);

            return new LicenseActionResult(
                !IsBlockingStatus(payload.Status),
                payload.Status,
                payload.ValidUntilUtc,
                IsBlockingStatus(payload.Status)
                    ? BlockingMessage(payload.Status, payload.PurgeAfterUtc)
                    : payload.Message ?? "Registrierungsanfrage wurde gesendet.",
                payload.PurgeAfterUtc);
        }
        catch (Exception ex)
        {
            FriendlyError.Log("Registrierungsanfrage fehlgeschlagen", ex);
            return new LicenseActionResult(false, settings.LicenseStatus, settings.LicenseValidUntilUtc,
                "Keine Verbindung zum Lizenzserver. Bitte Internetverbindung prüfen und erneut versuchen.",
                settings.LicensePurgeAfterUtc);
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
            // Sperrstatus (trashed/deleted/suspended) gilt auch, wenn der
            // Server ihn mit HTTP 403 meldet: cachen und als geprüft werten,
            // damit kein Trial-/Offline-Fallback entsteht.
            if (!response.IsSuccessStatusCode && !IsBlockingStatus(payload.Status))
                return new LicenseActionResult(false, payload.Status, payload.ValidUntilUtc, payload.Message ?? "Lizenzprüfung fehlgeschlagen.", payload.PurgeAfterUtc);

            AppSettingsService.Update(value =>
            {
                value.LicenseStatus = payload.Status;
                value.LicenseValidUntilUtc = payload.ValidUntilUtc;
                value.LicensePurgeAfterUtc = IsCompanyGoneStatus(payload.Status) ? payload.PurgeAfterUtc : null;
                value.LicenseLastCheckedAtUtc = DateTime.UtcNow;
            });

            await TrySyncPendingRecoveryCodeAsync(cancellationToken);

            return new LicenseActionResult(
                true,
                payload.Status,
                payload.ValidUntilUtc,
                IsBlockingStatus(payload.Status)
                    ? BlockingMessage(payload.Status, payload.PurgeAfterUtc)
                    : payload.Message ?? "Lizenzstatus aktualisiert.",
                payload.PurgeAfterUtc);
        }
        catch (Exception ex)
        {
            FriendlyError.Log("Lizenzprüfung fehlgeschlagen", ex);
            return new LicenseActionResult(false, settings.LicenseStatus, settings.LicenseValidUntilUtc,
                "Lizenzserver nicht erreichbar. Bitte Internetverbindung prüfen.",
                settings.LicensePurgeAfterUtc);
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
            var payload = await response.Content.ReadFromJsonAsync<LicenseServerPayload>(JsonOptions, cancellationToken)
                ?? new LicenseServerPayload { Status = "unknown" };
            // Server darf den Sperrgrund auch nur als code/error melden.
            if (string.IsNullOrWhiteSpace(payload.Status) || payload.Status == "unknown")
            {
                payload.Status = payload.Code switch
                {
                    CodeCompanyTrashed => StatusTrashed,
                    CodeCompanyDeleted => StatusDeleted,
                    _ => payload.Status
                };
            }
            payload.Message ??= payload.Error;
            return payload;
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
        public string? Code { get; set; }
        public string? Error { get; set; }
        public DateTime? ValidUntilUtc { get; set; }
        public DateTime? PurgeAfterUtc { get; set; }
        public string? Message { get; set; }
    }
}
