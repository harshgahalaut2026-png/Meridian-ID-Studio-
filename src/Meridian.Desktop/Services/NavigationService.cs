using Meridian.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Meridian.Desktop.Services;

public interface INavigationService
{
    ViewModelBase? Current { get; }
    event Action? Navigated;
    void NavigateTo<T>() where T : ViewModelBase;
    void NavigateTo(Type viewModelType);
}

/// <summary>Creates a fresh view model per navigation and starts its async initialisation.</summary>
public sealed class NavigationService : INavigationService
{
    private readonly IServiceProvider _services;

    public NavigationService(IServiceProvider services) => _services = services;

    public ViewModelBase? Current { get; private set; }
    public event Action? Navigated;

    public void NavigateTo<T>() where T : ViewModelBase => NavigateTo(typeof(T));

    public void NavigateTo(Type viewModelType)
    {
        var vm = (ViewModelBase)_services.GetRequiredService(viewModelType);
        Current = vm;
        Navigated?.Invoke();
        _ = InitializeSafelyAsync(vm);
    }

    private static async Task InitializeSafelyAsync(ViewModelBase vm)
    {
        try { await vm.InitializeAsync(); }
        catch (Exception ex)
        {
            Log.Error(ex, "Initialising {ViewModel} failed", vm.GetType().Name);
            vm.ErrorMessage = ex.Message;
        }
    }
}
