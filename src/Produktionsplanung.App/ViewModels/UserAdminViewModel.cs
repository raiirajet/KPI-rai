using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using Produktionsplanung.App.Data;
using Produktionsplanung.App.Models;
using Produktionsplanung.App.Services;

namespace Produktionsplanung.App.ViewModels;

public partial class UserAdminViewModel : ObservableObject
{
    public ObservableCollection<UserAdminRow> Users { get; } = new();
    public ObservableCollection<AuditLogRow> AuditRows { get; } = new();
    public IReadOnlyList<string> RoleOptions { get; } = UserRoles.All;

    private string cloudUserSetVersion = FirebaseCompanyClient.Profile?.UserSetVersion ?? "legacy";
    [ObservableProperty] private UserAdminRow? selectedUser;
    [ObservableProperty] private string username = string.Empty;
    [ObservableProperty] private string displayName = string.Empty;
    [ObservableProperty] private string selectedRole = UserRoles.Observer;
    [ObservableProperty] private bool isActive = true;
    [ObservableProperty] private string newPassword = string.Empty;
    [ObservableProperty] private string confirmNewPassword = string.Empty;
    [ObservableProperty] private string statusMessage = string.Empty;

    public UserAdminViewModel()
    {
        Refresh();
        NewUser();
    }

    public string EditorTitle => SelectedUser is null
        ? "Neuen Benutzer anlegen"
        : $"Benutzer bearbeiten · {SelectedUser.Username}";

    public bool CanGenerateTemporaryPassword =>
        SessionService.IsAdministrator && SelectedUser is { IsActive: true };

    partial void OnSelectedUserChanged(UserAdminRow? value)
    {
        OnPropertyChanged(nameof(EditorTitle));
        OnPropertyChanged(nameof(CanGenerateTemporaryPassword));
        if (value is null) return;
        Username = value.Username;
        DisplayName = value.DisplayName;
        SelectedRole = value.Role;
        IsActive = value.IsActive;
        NewPassword = string.Empty;
        ConfirmNewPassword = string.Empty;
        StatusMessage = string.Empty;
    }

    [RelayCommand]
    private void NewUser()
    {
        SelectedUser = null;
        Username = string.Empty;
        DisplayName = string.Empty;
        SelectedRole = UserRoles.Observer;
        IsActive = true;
        NewPassword = string.Empty;
        ConfirmNewPassword = string.Empty;
        StatusMessage = string.Empty;
        OnPropertyChanged(nameof(EditorTitle));
    }

    [RelayCommand]
    private async Task SaveUser()
    {
        if (!SessionService.IsAdministrator)
        {
            StatusMessage = "Nur Administratoren dürfen Benutzer verwalten.";
            return;
        }

        var normalizedUsername = Username.Trim();
        if (normalizedUsername.Length < 3)
        {
            StatusMessage = "Der Benutzername muss mindestens 3 Zeichen lang sein.";
            return;
        }
        if (!UserRoles.All.Contains(SelectedRole))
        {
            StatusMessage = "Bitte eine gültige Rolle auswählen.";
            return;
        }

        if (FirebaseCompanyClient.Enabled)
        {
            if (NewPassword != ConfirmNewPassword) { StatusMessage = "Die Passwörter stimmen nicht überein."; return; }
            try
            {
                await FirebaseCloudAdministration.SaveUserAsync(SelectedUser?.Id ?? 0, normalizedUsername, DisplayName, SelectedRole, IsActive, NewPassword, cloudUserSetVersion);
                cloudUserSetVersion = FirebaseCompanyClient.Profile!.UserSetVersion;
                Refresh(); NewUser(); StatusMessage = "Benutzer in Firebase gespeichert.";
            }
            catch (Exception ex) { StatusMessage = ex.Message; }
            return;
        }
        using var db = new AppDbContext();
        var editingId = SelectedUser?.Id;
        var invalidateQuickAccess = editingId.HasValue &&
            (!IsActive || !string.IsNullOrWhiteSpace(NewPassword) || !string.IsNullOrWhiteSpace(ConfirmNewPassword));
        var duplicateUsername = db.UserAccounts.AsNoTracking()
            .AsEnumerable()
            .Any(x => string.Equals(x.Username.Trim(), normalizedUsername, StringComparison.OrdinalIgnoreCase) &&
                      (!editingId.HasValue || x.Id != editingId.Value));
        if (duplicateUsername)
        {
            StatusMessage = "Dieser Benutzername existiert bereits. Gross-/Kleinschreibung wird dabei nicht unterschieden.";
            return;
        }

        if (SelectedUser is null)
        {
            if (NewPassword != ConfirmNewPassword)
            {
                StatusMessage = "Die Passwörter stimmen nicht überein.";
                return;
            }

            var validation = PasswordService.ValidatePassword(NewPassword);
            if (validation is not null)
            {
                StatusMessage = validation;
                return;
            }

            var (hash, salt) = PasswordService.HashPassword(NewPassword);
            db.UserAccounts.Add(new UserAccount
            {
                Username = normalizedUsername,
                DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? normalizedUsername : DisplayName.Trim(),
                Role = SelectedRole,
                IsActive = IsActive,
                PasswordHash = hash,
                PasswordSalt = salt,
                CreatedAtUtc = DateTime.UtcNow,
                PasswordChangedAtUtc = DateTime.UtcNow
            });
        }
        else
        {
            var entity = db.UserAccounts.First(x => x.Id == SelectedUser.Id);
            if (SessionService.CurrentUser?.Id == entity.Id && (!IsActive || SelectedRole != UserRoles.Administrator))
            {
                StatusMessage = "Der aktuell angemeldete Administrator kann sich nicht selbst deaktivieren oder die eigene Admin-Rolle entfernen.";
                return;
            }

            if (entity.Role == UserRoles.Administrator && (SelectedRole != UserRoles.Administrator || !IsActive))
            {
                var activeAdmins = db.UserAccounts.Count(x => x.Role == UserRoles.Administrator && x.IsActive);
                if (activeAdmins <= 1)
                {
                    StatusMessage = "Mindestens ein aktiver Administrator muss erhalten bleiben.";
                    return;
                }
            }

            entity.Username = normalizedUsername;
            entity.DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? normalizedUsername : DisplayName.Trim();
            entity.Role = SelectedRole;
            entity.IsActive = IsActive;

            if (!string.IsNullOrWhiteSpace(NewPassword) || !string.IsNullOrWhiteSpace(ConfirmNewPassword))
            {
                if (NewPassword != ConfirmNewPassword)
                {
                    StatusMessage = "Die Passwörter stimmen nicht überein.";
                    return;
                }

                var validation = PasswordService.ValidatePassword(NewPassword);
                if (validation is not null)
                {
                    StatusMessage = validation;
                    return;
                }
                var (hash, salt) = PasswordService.HashPassword(NewPassword);
                entity.PasswordHash = hash;
                entity.PasswordSalt = salt;
                entity.MustChangePassword = false;
                entity.TemporaryPasswordExpiresAtUtc = null;
                entity.PasswordChangedAtUtc = DateTime.UtcNow;
            }
        }

        try
        {
            db.SaveChanges();
            if (editingId.HasValue && invalidateQuickAccess)
                QuickAccessService.ClearIfUser(editingId.Value);
            var savedUsername = normalizedUsername;
            LoadUsers();
            SelectedUser = Users.FirstOrDefault(x =>
                string.Equals(x.Username, savedUsername, StringComparison.Ordinal));
            LoadAudit();
            StatusMessage = "Benutzer gespeichert.";
            OnlineAccessSyncService.QueueSync();
            NewPassword = string.Empty;
            ConfirmNewPassword = string.Empty;
            OnPropertyChanged(nameof(EditorTitle));
        }
        catch (DbUpdateException ex)
        {
            StatusMessage = $"Benutzer konnte nicht gespeichert werden: {ex.GetBaseException().Message}";
        }
    }

    /// <summary>
    /// Erzeugt für den ausgewählten aktiven Benutzer ein temporäres Passwort
    /// (lokal). Der Klartext wird an die View zurückgegeben und dort genau
    /// einmal angezeigt. Im Cloud-Modus läuft der Reset über die
    /// Lizenzverwaltung, weil dort kein lokales Flag gesetzt werden kann.
    /// </summary>
    public (bool Success, string Message, string? TemporaryPassword, DateTime? ExpiresAtUtc) GenerateTemporaryPasswordForSelected()
    {
        if (!SessionService.IsAdministrator)
        {
            StatusMessage = "Nur Administratoren dürfen ein temporäres Passwort erzeugen.";
            return (false, StatusMessage, null, null);
        }
        if (SelectedUser is null)
        {
            StatusMessage = "Bitte zuerst einen Benutzer in der Liste auswählen.";
            return (false, StatusMessage, null, null);
        }
        if (!SelectedUser.IsActive)
        {
            StatusMessage = "Dieser Benutzer ist deaktiviert. Bitte ihn zuerst wieder aktivieren.";
            return (false, StatusMessage, null, null);
        }
        if (FirebaseCompanyClient.Enabled)
        {
            StatusMessage = "Im Firmenkonto (Cloud) läuft der Passwort-Reset über die Lizenzverwaltung: " +
                            "Dort wird ein temporäres Passwort erzeugt, das der Benutzer beim nächsten Login ändern muss. " +
                            "Alternativ hier ein neues Passwort manuell setzen und sicher übergeben.";
            return (false, StatusMessage, null, null);
        }

        var result = AuthenticationService.AdminResetPassword(SelectedUser.Id);
        StatusMessage = result.Message;
        if (result.Success)
            LoadUsers();
        return result;
    }

    [RelayCommand]
    private void Refresh()
    {
        LoadUsers();
        LoadAudit();
        StatusMessage = string.Empty;
    }

    private void LoadUsers()
    {
        using var db = new AppDbContext();
        var selectedId = SelectedUser?.Id;
        var rows = db.UserAccounts.AsNoTracking().OrderBy(x => x.Username).ToList();
        Users.Clear();
        foreach (var x in rows)
        {
            Users.Add(new UserAdminRow
            {
                Id = x.Id,
                Username = x.Username,
                DisplayName = x.DisplayName,
                Role = x.Role,
                IsActive = x.IsActive,
                LastLoginAtUtc = x.LastLoginAtUtc,
                MustChangePassword = x.MustChangePassword,
                TemporaryPasswordExpiresAtUtc = x.TemporaryPasswordExpiresAtUtc
            });
        }
        SelectedUser = selectedId.HasValue ? Users.FirstOrDefault(x => x.Id == selectedId) : null;
    }

    private void LoadAudit()
    {
        using var db = new AppDbContext();
        var rows = db.AuditLogs.AsNoTracking()
            .OrderByDescending(x => x.TimestampUtc)
            .Take(500)
            .ToList();

        AuditRows.Clear();
        foreach (var x in rows)
        {
            AuditRows.Add(new AuditLogRow
            {
                Id = x.Id,
                TimestampUtc = x.TimestampUtc,
                Username = x.Username,
                Action = x.Action,
                EntityType = x.EntityType,
                EntityId = x.EntityId,
                Details = x.Details
            });
        }
    }
}

public class UserAdminRow
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public bool IsActive { get; set; }
    public DateTime? LastLoginAtUtc { get; set; }
    public bool MustChangePassword { get; set; }
    public DateTime? TemporaryPasswordExpiresAtUtc { get; set; }
    public string LastLoginText => LastLoginAtUtc.HasValue ? LastLoginAtUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "–";
    public string PasswordStatusText => !MustChangePassword
        ? "–"
        : TemporaryPasswordExpiresAtUtc is { } expiresAtUtc
            ? expiresAtUtc <= DateTime.UtcNow
                ? $"Temporäres Passwort abgelaufen ({expiresAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}) – neues erzeugen"
                : $"Passwortänderung nötig bis {expiresAtUtc.ToLocalTime():dd.MM.yyyy HH:mm}"
            : "Passwortänderung nötig";
}

public class AuditLogRow
{
    public long Id { get; set; }
    public DateTime TimestampUtc { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public string? EntityId { get; set; }
    public string? Details { get; set; }
    public string TimestampText => TimestampUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
}