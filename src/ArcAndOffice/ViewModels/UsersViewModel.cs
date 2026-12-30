using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Models;
using ArcAndOffice.Security;
using ArcAndOffice.Services;

namespace ArcAndOffice.ViewModels;

/// <summary>Administrators add accounts, change roles, deactivate people and reset passwords.</summary>
public partial class UsersViewModel : ObservableObject, INavigationAware
{
    private readonly IUserService _users;
    private readonly ICurrentUser _current;
    private readonly IDialogService _dialogs;

    public UsersViewModel(IUserService users, ICurrentUser current, IDialogService dialogs)
    {
        _users = users;
        _current = current;
        _dialogs = dialogs;
    }

    public ObservableCollection<AppUser> Users { get; } = new();

    public IReadOnlyList<UserRole> Roles { get; } = Enum.GetValues<UserRole>().Reverse().ToList();

    [ObservableProperty] private AppUser? _selectedUser;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(EditorTitle), nameof(IsExisting), nameof(RoleSummary))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(CancelCommand), nameof(ResetPasswordCommand))]
    private bool _isEditing;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(EditorTitle), nameof(IsExisting))]
    [NotifyCanExecuteChangedFor(nameof(ResetPasswordCommand))]
    private int _editingId;

    [ObservableProperty] private string _editingUsername = string.Empty;
    [ObservableProperty] private string _editingDisplayName = string.Empty;
    [ObservableProperty] private string? _editingEmail;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RoleSummary))] private UserRole _editingRole = UserRole.Staff;
    [ObservableProperty] private bool _editingIsActive = true;

    public bool IsExisting => EditingId > 0;
    public string EditorTitle => IsExisting ? "Edit user" : "New user";

    /// <summary>What the chosen role can do, so an administrator sees it before saving.</summary>
    public string RoleSummary
    {
        get
        {
            var allowed = RolePermissions.For(EditingRole);
            var can = Enum.GetValues<Permission>().Where(allowed.Contains).Select(RolePermissions.Describe);
            return "Can: " + string.Join("; ", can) + ".";
        }
    }

    public Task OnNavigatedToAsync(object? parameter) => LoadAsync();

    partial void OnSelectedUserChanged(AppUser? value)
    {
        if (value is null) return;
        EditingId = value.Id;
        EditingUsername = value.Username;
        EditingDisplayName = value.DisplayName;
        EditingEmail = value.Email;
        EditingRole = value.Role;
        EditingIsActive = value.IsActive;
        IsEditing = true;
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        try
        {
            var selectedId = SelectedUser?.Id;
            var all = await _users.GetAllAsync();
            Users.Clear();
            foreach (var u in all) Users.Add(u);
            SelectedUser = Users.FirstOrDefault(u => u.Id == selectedId);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Could not load users", ex.Message);
        }
    }

    [RelayCommand]
    private void New()
    {
        SelectedUser = null;
        EditingId = 0;
        EditingUsername = string.Empty;
        EditingDisplayName = string.Empty;
        EditingEmail = null;
        EditingRole = UserRole.Staff;
        EditingIsActive = true;
        IsEditing = true;
    }

    private bool HasEditing() => IsEditing;
    private bool CanReset() => IsEditing && IsExisting;

    [RelayCommand(CanExecute = nameof(HasEditing))]
    private async Task SaveAsync()
    {
        try
        {
            if (IsExisting)
            {
                await _users.UpdateAsync(EditingId, EditingDisplayName, EditingEmail, EditingRole, EditingIsActive);
                await LoadAsync();
            }
            else
            {
                var (user, temporary) = await _users.CreateAsync(EditingUsername, EditingDisplayName, EditingEmail, EditingRole);
                await LoadAsync();
                SelectedUser = Users.FirstOrDefault(u => u.Id == user.Id);
                await ShowTemporaryPasswordAsync($"User '{user.Username}' created", user.Username, temporary);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or PermissionDeniedException)
        {
            await _dialogs.ShowErrorAsync("Could not save the user", ex.Message);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Could not save the user", ex.InnerException?.Message ?? ex.Message);
        }
    }

    /// <summary>The row's Edit button: opens that person in the form on the right.</summary>
    [RelayCommand]
    private void Edit(AppUser? user)
    {
        if (user is null) return;
        SelectedUser = user;
    }

    /// <summary>Nobody can delete their own account, so the button is off for the signed-in user.</summary>
    private bool CanDelete(AppUser? user) => user is not null && user.Id != _current.User?.Id;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private async Task DeleteAsync(AppUser? user)
    {
        if (user is null) return;
        if (!await _dialogs.ConfirmAsync("Delete user",
                $"Delete the account '{user.Username}' ({user.DisplayName})? They will no longer be able to sign in, and this cannot be undone.\n\n" +
                "The activity log keeps their name against what they did. To keep the account but stop it being used, " +
                "untick \"Can sign in\" instead.", "Delete"))
            return;

        try
        {
            await _users.DeleteAsync(user.Id);
            if (EditingId == user.Id) Cancel();
            await LoadAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or PermissionDeniedException)
        {
            await _dialogs.ShowErrorAsync("Could not delete the user", ex.Message);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Could not delete the user", ex.InnerException?.Message ?? ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanReset))]
    private async Task ResetPasswordAsync()
    {
        if (!await _dialogs.ConfirmAsync("Reset password",
                $"Give '{EditingUsername}' a new temporary password? The current password stops working immediately.", "Reset"))
            return;

        try
        {
            var temporary = await _users.ResetPasswordAsync(EditingId);
            await LoadAsync();
            await ShowTemporaryPasswordAsync("Password reset", EditingUsername, temporary);
        }
        catch (Exception ex)
        {
            await _dialogs.ShowErrorAsync("Could not reset the password", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(HasEditing))]
    private void Cancel()
    {
        SelectedUser = null;
        IsEditing = false;
    }

    /// <summary>The one-time password is shown once, and copied, because it cannot be looked up afterwards.</summary>
    private async Task ShowTemporaryPasswordAsync(string title, string username, string temporary)
    {
        var copied = _dialogs.CopyToClipboard(temporary);
        await _dialogs.ShowInfoAsync(title,
            $"Temporary password for '{username}':\n\n{temporary}\n\n" +
            (copied ? "It has been copied to the clipboard. " : "") +
            "Give it to them privately. It is shown only now, and they must choose their own password when they sign in.");
    }
}
