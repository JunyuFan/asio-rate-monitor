using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading;

namespace AsioRateMonitor
{
    // Compare native, taskbar-relative geometry before doing any accessibility work.
    // The shell moves all its children together during auto-hide animations.
    internal struct TaskbarLayout
    {
        public IntPtr Bar, Host, Tray;
        public Rectangle Bounds, TrayBounds;
        public int TaskWidth;
        public uint Dpi;
        public static TaskbarLayout Capture()
        {
            TaskbarLayout s = new TaskbarLayout();
            s.Bar = TaskbarNative.FindWindow("Shell_TrayWnd", null);
            if (s.Bar == IntPtr.Zero) return s;
            s.Host = TaskbarNative.ButtonHost(s.Bar);
            s.Tray = TaskbarNative.FindWindowEx(s.Bar, IntPtr.Zero, "TrayNotifyWnd", null);
            s.Bounds = TaskbarNative.Bounds(s.Bar);
            s.TrayBounds = TaskbarNative.Bounds(s.Tray);
            s.TaskWidth = TaskbarNative.Bounds(TaskbarNative.FindWindowEx(s.Bar, IntPtr.Zero, "ReBarWindow32", null)).Width;
            s.Dpi = TaskbarNative.GetDpiForWindow(s.Bar);
            if (s.Dpi == 0) s.Dpi = 96;
            return s;
        }
        public int Pixels(int value) { return (int)Math.Ceiling(value * Dpi / 96.0); }
        public bool SameAs(TaskbarLayout other)
        {
            return Bar == other.Bar && Host == other.Host && Tray == other.Tray && Dpi == other.Dpi &&
                Bounds.Size == other.Bounds.Size && TaskWidth == other.TaskWidth &&
                TrayBounds.Width == other.TrayBounds.Width &&
                TrayBounds.Left - Bounds.Left == other.TrayBounds.Left - other.Bounds.Left;
        }
    }

    internal sealed class LayoutCache
    {
        private TaskbarLayout last;
        private bool ready;
        private long nextAutomatic;
        internal const int MinInterval = 5000;
        public int Delay(long now, bool force)
        {
            return force || now >= nextAutomatic ? 0 : (int)(nextAutomatic - now);
        }
        public bool NeedsMeasurement(TaskbarLayout current, bool force)
        {
            return force || !ready || !last.SameAs(current);
        }
        public void Record(TaskbarLayout current, long now)
        {
            ready = true;
            last = current;
            nextAutomatic = now + MinInterval;
        }
        public void Invalidate() { ready = false; }
    }

    // Keeps UI Automation and its native allocations out of the resident process.
    // One short-lived copy of the same binary returns only an anchor type and X offset.
    internal sealed class TaskbarLayoutObserver : IDisposable
    {
        private readonly AutoResetEvent requested = new AutoResetEvent(false);
        private readonly Thread worker;
        private readonly Action<TaskbarPlacement> updated;
        private readonly LayoutCache cache = new LayoutCache();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private volatile bool stopping, enabled;
        private bool force, retried;
        private int generation, queryCount;
        public int QueryCount { get { return Volatile.Read(ref queryCount); } }

        public TaskbarLayoutObserver(Action<TaskbarPlacement> updated, bool enabled)
        {
            this.updated = updated;
            worker = new Thread(Run) { IsBackground = true, Name = "Taskbar geometry" };
            worker.Start();
            if (enabled) SetEnabled(true);
        }
        public void SetEnabled(bool value)
        {
            lock (requested)
            {
                if (stopping) return;
                enabled = value;
                generation++;
                force = value;
                requested.Set();
            }
        }
        public void Request(bool refresh = false)
        {
            lock (requested)
            {
                if (stopping || !enabled) return;
                force |= refresh;
                requested.Set();
            }
        }
        private void Run()
        {
            try
            {
                while (!stopping)
                {
                    requested.WaitOne();
                    if (stopping) break;
                    if (!enabled) continue;
                    // Merge shell bursts. Wait only for a pending change, never poll.
                    Thread.Sleep(350);
                    int epoch;
                    bool refresh;
                    while (true)
                    {
                        int delay;
                        lock (requested)
                        {
                            requested.Reset();
                            epoch = generation;
                            refresh = force;
                            delay = cache.Delay(clock.ElapsedMilliseconds, refresh);
                            if (stopping || !enabled || delay == 0) { force = false; break; }
                        }
                        requested.WaitOne(delay);
                    }
                    if (stopping || !enabled) continue;
                    TaskbarPlacement result;
                    try { result = Inspect(TaskbarLayout.Capture(), refresh); }
                    catch (Exception ex) { result = Unavailable("任务栏定位失败：" + ex.GetType().Name); }
                    if (result == null) continue;
                    lock (requested)
                        if (stopping || !enabled || epoch != generation) continue;
                    updated(result);
                }
            }
            finally { lock (requested) requested.Dispose(); }
        }
        private TaskbarPlacement Unavailable(string detail)
        {
            // Explorer may still be starting. Retry once after the cooldown, then
            // wait for a real layout change or a manual request.
            if (!retried)
            {
                retried = true;
                cache.Invalidate();
                Request();
            }
            return new TaskbarPlacement { Detail = detail };
        }
        // A null result means the existing placement is still current.
        internal TaskbarPlacement Inspect(TaskbarLayout current, bool refresh)
        {
            if (!cache.NeedsMeasurement(current, refresh)) return null;
            if (refresh) retried = false;
            cache.Record(current, clock.ElapsedMilliseconds);
            if (current.Bar == IntPtr.Zero || current.Host == IntPtr.Zero) return Unavailable("等待任务栏启动");
            if (current.Bounds.Width <= current.Bounds.Height)
                return new TaskbarPlacement { Detail = "未找到横向任务栏按钮区域，已使用托盘图标" };

            var start = new ProcessStartInfo(typeof(Program).Assembly.Location, "--taskbar-slot") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            };
            Interlocked.Increment(ref queryCount);
            string line;
            using (var child = Process.Start(start))
            using (var output = child.StandardOutput)
            {
                if (!child.WaitForExit(6000))
                {
                    try { child.Kill(); } catch (InvalidOperationException) { }
                    return Unavailable("任务栏定位超时，已使用托盘图标");
                }
                line = child.ExitCode == 0 ? output.ReadLine() : null;
            }
            TaskbarLayout after = TaskbarLayout.Capture();
            if (!after.SameAs(current))
            {
                cache.Invalidate();
                Request();
                return new TaskbarPlacement { Detail = "等待任务栏布局稳定" };
            }
            int offset;
            if (line == "busy")
            {
                retried = false;
                return new TaskbarPlacement { Detail = "任务栏空间不足，已使用托盘图标" };
            }
            if (line == null || line.Length < 2 || (line[0] != 'W' && line[0] != 'T') ||
                !Int32.TryParse(line.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out offset) ||
                offset > after.Bounds.Width - after.Pixels(112))
                return Unavailable("未能确认任务栏空位，已使用托盘图标");
            retried = false;
            return new TaskbarPlacement {
                Taskbar = after.Bar, Dpi = after.Dpi,
                Bounds = new Rectangle(after.Bounds.Left + offset, after.Bounds.Top, after.Pixels(112), after.Bounds.Height),
                Detail = line[0] == 'W' ? "任务栏天气左侧" : "任务栏通知区域旁"
            };
        }
        public void Dispose()
        {
            lock (requested)
            {
                if (stopping) return;
                stopping = true;
                requested.Set();
            }
            worker.Join(1000);
        }
    }
}
