using System.Windows.Threading;

namespace SideMapApp;

/// <summary>
/// A thread of its own for work that makes WPF pictures (its image encoders want a single-threaded apartment). WPF gives
/// each thread that makes one a dispatcher, with a window whose class stays registered in the session's table of names
/// for as long as the app runs, unless the dispatcher shuts down: so it does, once the work is done.
/// </summary>
static class PictureThread
{
    /// <summary>Runs the work, handing back what it makes or what it throws.</summary>
    public static Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously); // (none on this thread)
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
            // Where Windows refused its window, WPF keeps a dispatcher without one, which throws as it shuts down:
            // there's nothing to let go then.
            try { Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
            catch (NullReferenceException) { }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }
}
