using CommunityToolkit.Mvvm.ComponentModel;
using Serilog;

namespace Meridian.Desktop.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _statusMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public virtual Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Runs work with busy/error handling. Exceptions are logged and shown, never thrown into the UI.</summary>
    protected async Task RunSafeAsync(Func<Task> work, string? status = null)
    {
        if (IsBusy) return;
        try
        {
            IsBusy = true;
            ErrorMessage = null;
            StatusMessage = status;
            await work();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error(ex, "Operation failed in {ViewModel}", GetType().Name);
            ErrorMessage = ex.Message;
            StatusMessage = null;
        }
        finally { IsBusy = false; }
    }
}
