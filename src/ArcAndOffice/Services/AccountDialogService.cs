using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using ArcAndOffice.ViewModels;
using ArcAndOffice.Views;

namespace ArcAndOffice.Services;

/// <summary>Opens the sign-in and change-password windows.</summary>
public interface IAccountDialogService
{
    /// <summary>Shows the sign-in window (or first-run setup). Returns null if it was closed without signing in.</summary>
    Task<SignInOutcome?> ShowSignInAsync();

    /// <summary>Shows the change-password window. Returns true once the password was changed.</summary>
    bool ShowChangePassword(bool forced);
}

/// <param name="MustChangePassword">The account has a temporary password that must be replaced before any work.</param>
public sealed record SignInOutcome(bool MustChangePassword);

public sealed class AccountDialogService : IAccountDialogService
{
    private readonly IServiceProvider _services;

    public AccountDialogService(IServiceProvider services) => _services = services;

    public async Task<SignInOutcome?> ShowSignInAsync()
    {
        var viewModel = _services.GetRequiredService<LoginViewModel>();
        await viewModel.InitializeAsync();
        var window = new LoginWindow(viewModel);
        return window.ShowDialog() == true ? new SignInOutcome(viewModel.MustChangePassword) : null;
    }

    public bool ShowChangePassword(bool forced)
    {
        var viewModel = _services.GetRequiredService<ChangePasswordViewModel>();
        viewModel.IsForced = forced;
        var window = new ChangePasswordWindow(viewModel);
        var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible);
        if (owner is not null) window.Owner = owner;
        return window.ShowDialog() == true;
    }
}
