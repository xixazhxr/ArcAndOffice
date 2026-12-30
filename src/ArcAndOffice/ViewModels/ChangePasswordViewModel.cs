using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Security;

namespace ArcAndOffice.ViewModels;

/// <summary>Lets the signed-in user choose a new password. Forced after an administrator reset the old one.</summary>
public partial class ChangePasswordViewModel : ObservableObject
{
    private readonly IAuthService _auth;

    public ChangePasswordViewModel(IAuthService auth) => _auth = auth;

    /// <summary>Raised when the window should close: true once the password has been changed.</summary>
    public event Action<bool>? Completed;

    /// <summary>When true the user cannot skip this: an administrator reset their password.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Prompt), nameof(CanCancel))]
    private bool _isForced;

    [ObservableProperty] private string _currentPassword = string.Empty;
    [ObservableProperty] private string _newPassword = string.Empty;
    [ObservableProperty] private string _confirmPassword = string.Empty;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SubmitCommand))] private bool _isBusy;

    public bool CanCancel => !IsForced;

    public string Prompt => IsForced
        ? "An administrator gave you a temporary password. Choose your own before you continue."
        : $"Choose a new password of at least {AccountRules.MinPasswordLength} characters.";

    private bool CanSubmit() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task SubmitAsync()
    {
        ErrorMessage = null;
        if (NewPassword != ConfirmPassword)
        {
            ErrorMessage = "The two new passwords are not the same.";
            return;
        }

        IsBusy = true;
        try
        {
            ErrorMessage = await _auth.ChangePasswordAsync(CurrentPassword, NewPassword);
            if (ErrorMessage is null)
            {
                Completed?.Invoke(true);
                return;
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Could not change the password: {ex.InnerException?.Message ?? ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel() => Completed?.Invoke(false);
}
