using System.Diagnostics;
using System.Windows.Threading;
using HolidayLights.App.ScreenSaver.FullScreen;
using HolidayLights.Tests.Platform;

namespace HolidayLights.Tests.ScreenSaver;

/// <summary>The saver's frame clock: the compositor clock on Windows 11, <c>DwmFlush</c> on Windows 10.</summary>
public sealed class FramePacerTests
{
    [Fact]
    public void Windows11_HasTheCompositorClock()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            Assert.True(FramePacer.HasCompositorClock);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pacer_CallsTheFrameOncePerRefresh_AndStopsWhenDisposed(bool useCompositorClock)
    {
        if (useCompositorClock && !FramePacer.HasCompositorClock)
        {
            return;
        }

        using var ui = new DispatcherThread();
        int frames = 0;
        var watch = Stopwatch.StartNew();
        FramePacer pacer = ui.Invoke(() => new FramePacer(Dispatcher.CurrentDispatcher, () => Interlocked.Increment(ref frames), useCompositorClock));
        try
        {
            Assert.True(DispatcherThread.WaitFor(() => Volatile.Read(ref frames) >= 10, TimeSpan.FromSeconds(10)), "no frames");

            // Ten refreshes take at least 8 ms even at 1,000 Hz; a clock that does not wait delivers them far sooner.
            Assert.True(watch.Elapsed.TotalMilliseconds >= 8, $"10 frames in {watch.Elapsed.TotalMilliseconds:0.0} ms");
        }
        finally
        {
            watch.Restart();
            pacer.Dispose();
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"Dispose took {watch.Elapsed.TotalMilliseconds:0} ms");
        ui.Invoke(() => { }); // lets a frame that was already running finish
        int stoppedAt = Volatile.Read(ref frames);
        DispatcherThread.Wait(TimeSpan.FromMilliseconds(100));
        ui.Invoke(() => { });
        Assert.Equal(stoppedAt, Volatile.Read(ref frames));
    }
}
