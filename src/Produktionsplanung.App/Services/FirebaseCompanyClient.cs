using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Produktionsplanung.App.Models;

namespace Produktionsplanung.App.Services;

public sealed class FirebaseCompanyProfile
{
    public string CompanyId { get; set; } = "";
    public string CompanyCode { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public string SiteName { get; set; } = "";
    public string UserSetVersion { get; set; } = "legacy";
    public string CredentialVersion { get; set; } = "legacy";
    public int SourceUserId { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = "";
    public bool MustChangePassword { get; set; }
    public DateTime? TemporaryPasswordExpiresAtUtc { get; set; }
    public DateTime LicenseValidUntilUtc { get; set; }
    public string? DataSetId { get; set; }
    public List<FirebasePublicUser> Users { get; set; } = new();
    public string IdToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public DateTime TokenExpiresAtUtc { get; set; }
    public DateTime LastVerifiedAtUtc { get; set; }
}
public sealed record FirebasePublicUser(int Id, string Username, string DisplayName, string Role, bool IsActive, bool MustChangePassword = false, DateTime? TemporaryPasswordExpiresAtUtc = null);
internal sealed class FirebaseAuthTokens
{
    public string IdToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public string ExpiresIn { get; set; } = "3600";
}
public sealed class FirebaseCloudException(
    HttpStatusCode status,
    string message,
    string? details = null,
    string? code = null,
    string? serverStatus = null,
    DateTime? purgeAfterUtc = null) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
    public string? Details { get; } = details;
    /// <summary>Maschinenlesbarer Servercode, z. B. "company_trashed" (V15).</summary>
    public string? Code { get; } = code;
    /// <summary>Lizenzstatus vom Server, z. B. "trashed"/"deleted" (V15).</summary>
    public string? ServerStatus { get; } = serverStatus;
    /// <summary>Früheste endgültige Löschung bei Firma im Papierkorb (V15).</summary>
    public DateTime? PurgeAfterUtc { get; } = purgeAfterUtc;
}

public static class FirebaseCompanyClient
{
    internal static HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly SemaphoreSlim TokenGate = new(1,1);
    private static readonly object SessionFileGate = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SolutionCompakt.Firebase.Company.v1");
    public static FirebaseCompanyProfile? Profile { get; internal set; }
    public static bool Enabled => AppSettingsService.Load().FirebaseCompanyEnabled;
    private static string SessionPath => Path.Combine(AppPaths.ConfigDirectory, "firebase-company-session.bin");
    public static string CachePath(FirebaseCompanyProfile p) => Path.Combine(AppPaths.DataDirectory,"Cloud",p.CompanyId, $"{p.SourceUserId}-{p.Role}", "produktionsplanung.db");
    public static bool OfflineAccessAllowed =>
        // Gecachter Papierkorb-/Löschstatus sperrt auch den Offline-Zugang.
        !LicenseService.IsBlockingStatus(AppSettingsService.Load().LicenseStatus) &&
        Profile is { } p && DateTime.UtcNow < p.LicenseValidUntilUtc && DateTime.UtcNow < p.LastVerifiedAtUtc.AddHours(24);

    /// <summary>Lokale Firmensitzung entfernen (z. B. nach Entfernen der lokalen Firmendaten).</summary>
    public static void ClearSession()
    {
        lock (SessionFileGate)
        {
            Profile = null;
            AppPaths.CloudDatabaseOverride = null;
            try { if (File.Exists(SessionPath)) File.Delete(SessionPath); } catch { /* Anzeige bleibt massgeblich */ }
        }
    }
    public static void RestoreSession()
    {
        Profile = null;
        if (!Enabled || !File.Exists(SessionPath)) return;
        try
        {
            Profile = JsonSerializer.Deserialize<FirebaseCompanyProfile>(ProtectedData.Unprotect(File.ReadAllBytes(SessionPath),Entropy,DataProtectionScope.CurrentUser),Json);
            if (Profile is null || !Guid.TryParse(Profile.CompanyId, out _) || !UserRoles.All.Contains(Profile.Role)) throw new InvalidOperationException();
            var path = CachePath(Profile);
            if (File.Exists(path)) AppPaths.CloudDatabaseOverride = path;
        }
        catch { Profile = null; }
    }
    public static void PersistSession()
    {
        lock(SessionFileGate)
        {
            if (Profile is null) return;
            Directory.CreateDirectory(AppPaths.ConfigDirectory);
            var path = SessionPath + ".tmp";
            File.WriteAllBytes(path, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(Profile,Json),Entropy,DataProtectionScope.CurrentUser));
            File.Move(path,SessionPath,true);
        }
    }
    public static async Task<FirebaseCompanyProfile> AuthenticateAsync(string companyCode, string username, string password, CancellationToken token = default)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(30));token=timeout.Token;
        await FirebaseCompanySync.PauseAsync().ConfigureAwait(false);
        var settings = AppSettingsService.Load();
        using var login = await Http.PostAsJsonAsync(RequireHttps(settings.FirebaseAuthEndpoint), new { companyCode, username, password },Json,token).ConfigureAwait(false);
        var body = await ReadAsync<JsonElement>(login,token).ConfigureAwait(false);
        var loginMustChangePassword = body.TryGetProperty("mustChangePassword", out var mustChange) &&
                                      mustChange.ValueKind == JsonValueKind.True;
        DateTime? loginTemporaryExpiresAtUtc = null;
        if (body.TryGetProperty("temporaryPasswordExpiresAtUtc", out var temporaryExpiry) &&
            temporaryExpiry.ValueKind == JsonValueKind.String &&
            temporaryExpiry.TryGetDateTime(out var parsedExpiry))
            loginTemporaryExpiresAtUtc = parsedExpiry;
        var custom = body.GetProperty("customToken").GetString();
        using var exchange = await Http.PostAsJsonAsync("https://identitytoolkit.googleapis.com/v1/accounts:signInWithCustomToken?key="+Uri.EscapeDataString(settings.FirebaseWebApiKey),new { token=custom, returnSecureToken=true },Json,token).ConfigureAwait(false);
        var auth = await ReadAsync<FirebaseAuthTokens>(exchange,token).ConfigureAwait(false);
        var previous = Profile;
        Profile = new() { IdToken=auth.IdToken, RefreshToken=auth.RefreshToken, TokenExpiresAtUtc=DateTime.UtcNow.AddSeconds(double.Parse(auth.ExpiresIn,System.Globalization.CultureInfo.InvariantCulture)) };
        try
        {
            var identity = LicenseService.EnsureLocalLicenseIdentity();
            var joined = await CallAsync<FirebaseCompanyProfile>("cloudCompanyJoin",new { installationId=identity.LicenseInstallationId, secret=identity.LicenseSecret },token).ConfigureAwait(false);
            if (!Guid.TryParse(joined.CompanyId,out _) || !UserRoles.All.Contains(joined.Role) || joined.SourceUserId < 1) throw new InvalidOperationException("Ungültige Firmenanmeldung.");
            joined.MustChangePassword = joined.MustChangePassword || loginMustChangePassword;
            joined.TemporaryPasswordExpiresAtUtc ??= loginTemporaryExpiresAtUtc;
            joined.IdToken=Profile.IdToken; joined.RefreshToken=Profile.RefreshToken; joined.TokenExpiresAtUtc=Profile.TokenExpiresAtUtc; joined.LastVerifiedAtUtc=DateTime.UtcNow;
            Profile=joined;
            // Erfolgreich angemeldet heisst: Firma ist (wieder) aktiv.
            LicenseService.ClearCachedCompanyBlock();
            return joined;
        }
        catch { Profile=previous; throw; }
    }
    public static async Task<bool> ValidateCachedAsync(CancellationToken token=default)
    {
        if (Profile is null) return false;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(30));token=timeout.Token;
        try
        {
            var settings=AppSettingsService.Load();
            var validated=await CallAsync<FirebaseCompanyProfile>("cloudCompanyJoin",new { installationId=settings.LicenseInstallationId, secret=settings.LicenseSecret },token).ConfigureAwait(false);
            if(validated.CompanyId!=Profile.CompanyId||validated.SourceUserId!=Profile.SourceUserId||validated.Role!=Profile.Role)return false;
            Profile.LastVerifiedAtUtc=DateTime.UtcNow;Profile.CompanyName=validated.CompanyName;Profile.Username=validated.Username;Profile.DisplayName=validated.DisplayName;Profile.SiteName=validated.SiteName;Profile.LicenseValidUntilUtc=validated.LicenseValidUntilUtc;Profile.MustChangePassword=validated.MustChangePassword;Profile.TemporaryPasswordExpiresAtUtc=validated.TemporaryPasswordExpiresAtUtc;PersistSession();
            LicenseService.ClearCachedCompanyBlock();
            return true;
        }
        catch(Exception ex)when(ex is HttpRequestException or TaskCanceledException) { return OfflineAccessAllowed; }
        catch(FirebaseCloudException ex)
        {
            Profile.LastVerifiedAtUtc=DateTime.MinValue;PersistSession();
            // Papierkorb/gelöscht cachen, damit weder Trial noch Offline geht
            // und die Startprüfung die verständliche Meldung zeigen kann.
            if (LicenseService.TryGetCompanyBlock(ex, out var blockStatus, out var purgeAfterUtc))
                LicenseService.CacheCompanyBlock(blockStatus, purgeAfterUtc);
            return false;
        }
    }
    /// <summary>
    /// Setzt mit einem temporären Passwort (Admin-/Lizenz-Reset) ein neues
    /// Passwort auf dem Server. Kein Login nötig; der Server prüft Firmen-Code,
    /// Benutzername, temporäres Passwort und dessen Ablauf.
    /// </summary>
    public static async Task ChangeTemporaryPasswordAsync(
        string companyCode, string username, string temporaryPassword, string newPassword,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(companyCode) || string.IsNullOrWhiteSpace(username) ||
            string.IsNullOrWhiteSpace(temporaryPassword))
            throw new InvalidOperationException("Bitte Firmen-Code, Benutzername und temporäres Passwort eingeben.");
        if (PasswordService.ValidatePassword(newPassword) is { } validation)
            throw new InvalidOperationException(validation);
        if (string.Equals(temporaryPassword, newPassword, StringComparison.Ordinal))
            throw new InvalidOperationException("Das neue Passwort muss sich vom temporären Passwort unterscheiden.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var settings = AppSettingsService.Load();
        var endpoint = RequireHttps(settings.FirebaseCloudBaseUrl.TrimEnd('/') + "/changeTemporaryPassword");
        using var response = await Http.PostAsJsonAsync(endpoint,
            new { companyCode = companyCode.Trim(), username = username.Trim(), temporaryPassword, newPassword },
            Json, timeout.Token).ConfigureAwait(false);
        var result = await ReadAsync<OkResponse>(response, timeout.Token).ConfigureAwait(false);
        if (!result.Ok)
            throw new InvalidOperationException("Das Passwort konnte nicht gesetzt werden. Bitte Eingaben prüfen oder einen Administrator um ein neues temporäres Passwort bitten.");
    }

    private sealed class OkResponse { public OkResponse() { } public bool Ok { get; set; } }

    public static async Task<T> CallAsync<T>(string endpoint, object payload, CancellationToken token = default)
    {
        if (Profile is null) throw new InvalidOperationException("Bitte mit dem Firmenkonto anmelden.");
        await TokenGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var tokenProfile=Profile;
            if (tokenProfile.TokenExpiresAtUtc <= DateTime.UtcNow.AddMinutes(2))
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await Http.PostAsync("https://securetoken.googleapis.com/v1/token?key="+Uri.EscapeDataString(AppSettingsService.Load().FirebaseWebApiKey), new FormUrlEncodedContent(new Dictionary<string,string> { ["grant_type"]="refresh_token", ["refresh_token"]=tokenProfile.RefreshToken }),timeout.Token).ConfigureAwait(false);
                if(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                {
                    if(ReferenceEquals(Profile,tokenProfile)){tokenProfile.LastVerifiedAtUtc=DateTime.MinValue;PersistSession();}
                    throw new FirebaseCloudException(HttpStatusCode.Unauthorized,"Die Anmeldung ist abgelaufen. Bitte erneut mit dem Firmenkonto anmelden.");
                }
                var refreshed = await ReadAsync<JsonElement>(response,token).ConfigureAwait(false);
                tokenProfile.IdToken=refreshed.GetProperty("id_token").GetString()!; tokenProfile.RefreshToken=refreshed.GetProperty("refresh_token").GetString()!;
                tokenProfile.TokenExpiresAtUtc=DateTime.UtcNow.AddSeconds(double.Parse(refreshed.GetProperty("expires_in").GetString()!,System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        finally { TokenGate.Release(); }
        var requestSession=Profile;
        var settings=AppSettingsService.Load();
        using var request = new HttpRequestMessage(HttpMethod.Post,RequireHttps(settings.FirebaseCloudBaseUrl.TrimEnd('/')+"/"+endpoint));
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",requestSession.IdToken);
        request.Headers.Add("X-SolutionCompakt-Device",settings.LicenseInstallationId); request.Headers.Add("X-SolutionCompakt-Secret",settings.LicenseSecret);
        request.Content=JsonContent.Create(payload, options:Json);
        using var result=await Http.SendAsync(request,token).ConfigureAwait(false);
        if(result.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden && ReferenceEquals(Profile,requestSession) && Guid.TryParse(Profile.CompanyId,out _))
        { Profile.LastVerifiedAtUtc=DateTime.MinValue;PersistSession(); }
        return await ReadAsync<T>(result,token).ConfigureAwait(false);
    }
    private static Uri RequireHttps(string uri) => Uri.TryCreate(uri,UriKind.Absolute,out var value) && value.Scheme == "https" ? value : throw new InvalidOperationException("Firebase-Verbindung muss HTTPS verwenden.");
    private static async Task<T> ReadAsync<T>(HttpResponseMessage response,CancellationToken token)
    {
        var json=await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var message="Firmenkonto konnte nicht erreicht werden."; string? details=null;
            string? code=null; string? serverStatus=null; DateTime? purgeAfterUtc=null;
            try
            {
                var value=JsonDocument.Parse(json).RootElement;
                // Deutsche Servermeldung durchreichen (error oder message),
                // dazu Code/Status/Löschdatum für Papierkorb (V15).
                if(value.TryGetProperty("error",out var error)&&error.ValueKind==JsonValueKind.String) message=error.GetString()!;
                else if(value.TryGetProperty("message",out var messageNode)&&messageNode.ValueKind==JsonValueKind.String) message=messageNode.GetString()!;
                if(value.TryGetProperty("code",out var codeNode)&&codeNode.ValueKind==JsonValueKind.String) code=codeNode.GetString();
                if(value.TryGetProperty("status",out var statusNode)&&statusNode.ValueKind==JsonValueKind.String) serverStatus=statusNode.GetString();
                if(value.TryGetProperty("purgeAfterUtc",out var purgeNode)&&purgeNode.ValueKind==JsonValueKind.String&&purgeNode.TryGetDateTime(out var parsedPurge)) purgeAfterUtc=parsedPurge;
                if(value.TryGetProperty("details",out var d)) details=d.GetRawText();
            } catch { }
            throw new FirebaseCloudException(response.StatusCode,message,details,code,serverStatus,purgeAfterUtc);
        }
        return JsonSerializer.Deserialize<T>(json,Json) ?? throw new InvalidOperationException("Ungültige Firebase-Antwort.");
    }
}
