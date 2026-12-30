using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

namespace ArcAndOffice.Services;

/// <summary>Implemented by view models that need to load data when they become the active page.</summary>
public interface INavigationAware
{
    Task OnNavigatedToAsync(object? parameter);
}

/// <summary>Implemented by view models that may veto leaving the page (e.g. unsaved changes).</summary>
public interface INavigationGuard
{
    Task<bool> CanNavigateAwayAsync();
}

public interface INavigationService
{
    ObservableObject? CurrentViewModel { get; }
    event EventHandler<ObservableObject>? Navigated;

    /// <summary>Navigates to <typeparamref name="TViewModel"/>; returns false if the current page vetoed it.</summary>
    Task<bool> NavigateToAsync<TViewModel>(object? parameter = null) where TViewModel : ObservableObject;

    /// <summary>Drops the current page without asking about unsaved changes. Used when someone signs out.</summary>
    void Reset();
}

/// <summary>
/// View-model-first navigation: resolves the target view model from DI and exposes it as
/// <see cref="CurrentViewModel"/>. The matching view is selected by implicit DataTemplates.
/// </summary>
public partial class NavigationService : ObservableObject, INavigationService
{
    private readonly IServiceProvider _services;

    public NavigationService(IServiceProvider services) => _services = services;

    [ObservableProperty]
    private ObservableObject? _currentViewModel;

    public event EventHandler<ObservableObject>? Navigated;

    public void Reset() => CurrentViewModel = null;

    public async Task<bool> NavigateToAsync<TViewModel>(object? parameter = null) where TViewModel : ObservableObject
    {
        if (CurrentViewModel is INavigationGuard guard && !await guard.CanNavigateAwayAsync())
        {
            return false;
        }

        var vm = _services.GetRequiredService<TViewModel>();
        CurrentViewModel = vm;
        Navigated?.Invoke(this, vm);

        if (vm is INavigationAware aware)
        {
            await aware.OnNavigatedToAsync(parameter);
        }

        return true;
    }
}
