using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ArcAndOffice.Security;

namespace ArcAndOffice.ViewModels;

/// <summary>
/// The sign-in screen. On a fresh install, with no accounts yet, it becomes the one-time setup that creates
/// the first administrator (there is no default password to guess).
/// </summary>
public partial class LoginViewModel : ObservableObject
{
    private readonly IAuthService _auth;

    public LoginViewModel(IAuthService auth) => _auth = auth;

    /// <summary>Raised when the window should close: true after a successful sign-in.</summary>
    public event Action<bool>? Completed;

    /// <summary>True when the account that signed in has to choose a new password before continuing.</summary>
    public bool MustChangePassword { get; private set; }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Heading), nameof(Prompt), nameof(SubmitText))]
    private bool _isSetup;

    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private string _displayName = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _confirmPassword = string.Empty;
    [ObservableProperty] private string? _errorMessage;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SubmitCommand))] private bool _isBusy;

    public string Heading => IsSetup ? "Welcome" : "Sign in";

    public string Prompt => IsSetup
        ? $"There are no accounts yet. Create the administrator account. Use at least {AccountRules.MinPasswordLength} characters for the password."
        : "Sign in to continue.";

    public string SubmitText => IsSetup ? "Create account and sign in" : "Sign in";

    public async Task InitializeAsync() => IsSetup = !await _auth.HasAnyUserAsync();

    private bool CanSubmit() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    private async Task SubmitAsync()
    {
        ErrorMessage = null;
        IsBusy = true;
        try
        {
            LoginResult result;
            if (IsSetup)
            {
                if (Password != ConfirmPassword)
                {
                    ErrorMessage = "The two passwords are not the same.";
                    return;
                }
                result = await _auth.CreateFirstAdministratorAsync(Username, DisplayName, Password);
            }
            else
            {
                result = await _auth.LoginAsync(Username, Password);
            }

            if (result.Success)
            {
                MustChangePassword = result.MustChangePassword;
                Password = ConfirmPassword = string.Empty;
                Completed?.Invoke(true);
                return;
            }

            ErrorMessage = result.Error;
            Password = ConfirmPassword = string.Empty;
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Could not sign in: {ex.InnerException?.Message ?? ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
