using System.Diagnostics;
using System.Windows.Threading;
using HolidayLights.App.ScreenSaver.Native;

namespace HolidayLights.App.ScreenSaver.FullScreen;

/// <summary>
/// Calls a frame callback on the UI thread once per refresh of the compositor (Windows 11 <c>DCompositionWaitForCompositorClock</c>,
/// Windows 10 <c>DwmFlush</c>), so Smooth Motion keeps pace with any refresh rate. A frame is only queued when the previous
/// one has run: a busy UI thread skips refreshes instead of piling up work.
/// </summary>
internal sealed class FramePacer : IDisposable
{
    private const uint WaitTimeoutMilliseconds = 250;

    /// <summary>The frame time when <c>DwmFlush</c> does not wait for a refresh (it failed or returned at once): about 60 Hz.</summary>
    private const int FlushFallbackMilliseconds = 16;

    /// <summary>A <c>DwmFlush</c> that returns sooner than this did not wait for a refresh.</summary>
    private const double FlushWaitedMilliseconds = 1;

    /// <summary>How long <see cref="Dispose"/> waits for the pacing thread (a <c>DwmFlush</c> cannot be interrupted).</summary>
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(1);

    private readonly Dispatcher dispatcher;
    private readonly Action frame;
    private readonly ManualResetEvent stop = new(false);
    private readonly Thread thread;
    private volatile bool stopped;
    private int queued;

    /// <summary>Starts calling <paramref name="frame"/> on the dispatcher's thread every compositor frame.</summary>
    /// <param name="dispatcher">The UI thread's dispatcher.</param>
    /// <param name="frame">The frame callback.</param>
    public FramePacer(Dispatcher dispatcher, Action frame)
        : this(dispatcher, frame, HasCompositorClock)
    {
    }

    /// <summary>Starts calling <paramref name="frame"/> with the given frame clock (tests pick the Windows 10 one).</summary>
    /// <param name="dispatcher">The UI thread's dispatcher.</param>
    /// <param name="frame">The frame callback.</param>
    /// <param name="useCompositorClock">Pace with the Windows 11 compositor clock; otherwise with <c>DwmFlush</c>.</param>
    internal FramePacer(Dispatcher dispatcher, Action frame, bool useCompositorClock)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(frame);
        this.dispatcher = dispatcher;
        this.frame = frame;
        thread = new Thread(useCompositorClock ? WaitForClock : WaitForFlush)
        {
            IsBackground = true,
            Name = "Holiday Lights Saver Frames",
            Priority = ThreadPriority.AboveNormal,
        };
        thread.Start();
    }

    /// <summary>Whether this Windows has the compositor clock (Windows 11); Windows 10 paces with <c>DwmFlush</c>.</summary>
    internal static bool HasCompositorClock { get; } = SaverNativeMethods.HasCompositorClock();

    /// <summary>Stops the frames (waits for the pacing thread to finish).</summary>
    public void Dispose()
    {
        if (stopped)
        {
            return;
        }

        stopped = true;
        stop.Set();

        // A thread still inside DwmFlush may touch the event later, so it is only closed once the thread has ended.
        if (thread.Join(StopTimeout))
        {
            stop.Dispose();
        }
    }

    private void WaitForClock()
    {
        nint[] handles = [stop.SafeWaitHandle.DangerousGetHandle()];
        while (true)
        {
            uint result = SaverNativeMethods.DCompositionWaitForCompositorClock(1, handles, WaitTimeoutMilliseconds);
            if (result == SaverNativeMethods.WAIT_OBJECT_0 || stopped)
            {
                return;
            }

            if (result == SaverNativeMethods.WAIT_OBJECT_0 + 1)
            {
                QueueFrame();
            }
        }
    }

    private void WaitForFlush()
    {
        var watch = new Stopwatch();
        while (!stopped)
        {
            watch.Restart();
            bool waited = SaverNativeMethods.DwmFlush() >= 0 && watch.Elapsed.TotalMilliseconds >= FlushWaitedMilliseconds;
            if (stopped || (!waited && stop.WaitOne(FlushFallbackMilliseconds)))
            {
                return;
            }

            QueueFrame();
        }
    }

    private void QueueFrame()
    {
        if (Interlocked.Exchange(ref queued, 1) == 0)
        {
            dispatcher.BeginInvoke(new Action(RunFrame), DispatcherPriority.Render);
        }
    }

    private void RunFrame()
    {
        Volatile.Write(ref queued, 0);
        if (!stopped)
        {
            frame();
        }
    }
}
