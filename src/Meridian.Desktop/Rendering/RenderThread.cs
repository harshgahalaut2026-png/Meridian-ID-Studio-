using System.Windows.Threading;

namespace Meridian.Desktop.Rendering;

/// <summary>
/// A background STA thread with its own dispatcher. WPF drawing needs such a thread, not the UI thread. Create the renderers
/// inside <see cref="RunAsync{T}"/> so they belong to this thread.
/// </summary>
public sealed class RenderThread : IDisposable
{
    private readonly Dispatcher _dispatcher;

    public RenderThread()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true, Name = "Card rendering" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _dispatcher = ready.Task.GetAwaiter().GetResult();
    }

    public Task<T> RunAsync<T>(Func<Task<T>> work) => _dispatcher.InvokeAsync(work).Task.Unwrap();

    public void Dispose() => _dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
}
