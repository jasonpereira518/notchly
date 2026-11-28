// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: WPF drawing and bitmap objects belong to a single-threaded apartment, so the media tools' pixel work runs on a thread of
// its own that is one, instead of the UI thread (which must stay free) or a pool thread (which is not one).
namespace Notchly.App.MediaTools;

internal static class StaRunner
{
    /// <summary>Runs <paramref name="work"/> on a new STA thread and returns its result (or throws what it threw).</summary>
    public static Task<T> Run<T>(Func<T> work)
    {
        var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { source.SetResult(work()); }
            catch (Exception e) { source.SetException(e); }
        }) { IsBackground = true, Name = "Media tools" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return source.Task;
    }
}
