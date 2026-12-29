using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AsioRateMonitor
{
    internal static class TaskbarNative
    {
        [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out Rect r);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint command);
        internal delegate void WinEventProc(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint time);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
        [DllImport("user32.dll")] internal static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] public static extern IntPtr SetWindowLongPtr(IntPtr h, int index, IntPtr value);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int height, uint flags);
        [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref Point p);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr h);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("kernel32.dll")] public static extern void SetLastError(uint error);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
        public static void MatchTaskbarDpi()
        {
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            if (taskbar != IntPtr.Zero) SetThreadDpiAwarenessContext(GetWindowDpiAwarenessContext(taskbar));
        }
        public static Rectangle Bounds(IntPtr h)
        {
            Rect r;
            return GetWindowRect(h, out r) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : Rectangle.Empty;
        }
        public static IntPtr ButtonHost(IntPtr taskbar)
        {
            // The readout is a direct child of Shell_TrayWnd. A descendant query on
            // that window asks our own WinForms control for accessibility objects
            // even if the results are later filtered by control type or process.
            if (taskbar == IntPtr.Zero) return IntPtr.Zero;
            IntPtr host = FindWindowEx(taskbar, IntPtr.Zero, "Windows.UI.Composition.DesktopWindowContentBridge", null);
            if (host == IntPtr.Zero) host = FindWindowEx(taskbar, IntPtr.Zero, "ReBarWindow32", null);
            return host;
        }
    }

    internal sealed class TaskbarPlacement
    {
        public IntPtr Taskbar;
        public Rectangle Bounds;
        public uint Dpi = 96;
        public string Detail;
        public bool Valid { get { return Taskbar != IntPtr.Zero && Bounds.Width > 0; } }
    }

    internal static class TaskbarGeometry
    {
        public static Rectangle Beside(Rectangle bar, Rectangle anchor, IList<Rectangle> occupied, int width, int gap)
        {
            // Keep a fixed side, even when shell menus temporarily hide buttons.
            // If the left slot is occupied, use the tray fallback instead of jumping.
            Rectangle candidate = new Rectangle(anchor.Left - gap - width, bar.Top, width, bar.Height);
            if (!bar.Contains(candidate)) return Rectangle.Empty;
            foreach (Rectangle button in occupied)
                if (candidate.IntersectsWith(button)) return Rectangle.Empty;
            return candidate;
        }
    }

    internal sealed class TaskbarReadout : Form
    {
        private string label = "-- kHz";
        private Color color = Color.LightGray;
        private readonly ToolTip tooltip = new ToolTip();
        private Rectangle previousBounds;
        private IntPtr attachedTaskbar;
        private bool available;
        private string paintedKey;
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x00000080 | 0x00080000; return p; }
        }
        public TaskbarReadout(ContextMenuStrip menu)
        {
            Text = "ASIO Rate Monitor 任务栏采样率";
            AccessibleName = "ASIO Rate Monitor -- kHz";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(32, 32, 32);
            Font = CreateReadoutFont(15);
            ContextMenuStrip = menu;
            // Shell child composition can cover ordinary GDI children even when
            // IsWindowVisible and mouse hit testing report them as present.
            // Use a per-pixel composited surface, with no color-key click-through.
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            paintedKey = null;
        }
        public void EnsureAboveSiblings()
        {
            if (!IsDisposed && Visible && attachedTaskbar != IntPtr.Zero && TaskbarNative.GetWindow(attachedTaskbar, 5) != Handle)
                TaskbarNative.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002);
        }
        internal static Font CreateReadoutFont(float size)
        {
            Font font = new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel);
            if (font.Name == "Segoe UI Semibold") return font;
            font.Dispose();
            return new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
        }
        private void UpdatePalette()
        {
            bool light = false;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    light = key != null && Object.Equals(key.GetValue("SystemUsesLightTheme"), 1);
            }
            catch (System.Security.SecurityException) { }
            color = available ? (light ? Color.FromArgb(30, 30, 30) : Color.White)
                : (light ? Color.DimGray : Color.FromArgb(175, 180, 185));
        }
        public void UpdateReading(RateReading reading, string mode)
        {
            string next = reading.State == ReadingState.Available ? reading.Label : "-- kHz";
            available = reading.State == ReadingState.Available;
            UpdatePalette();
            if (label != next)
            {
                label = next;
                AccessibleName = "ASIO Rate Monitor " + label;
            }
            tooltip.SetToolTip(this, "ASIO Rate Monitor · " + (reading.State == ReadingState.Available ? reading.Hertz + " Hz" : reading.Detail) + "\n" + mode + "\n右键打开设置");
            if (Visible) PaintLayer();
        }
        public bool Attach(TaskbarPlacement placement)
        {
            if (!placement.Valid || !TaskbarNative.IsWindow(placement.Taskbar)) { Hide(); return false; }
            UpdatePalette();
            if (attachedTaskbar != placement.Taskbar || TaskbarNative.GetParent(Handle) != placement.Taskbar)
            {
                long style = TaskbarNative.GetWindowLongPtr(Handle, -16).ToInt64();
                TaskbarNative.SetWindowLongPtr(Handle, -16, new IntPtr((style & ~0x80000000L) | 0x40000000L | 0x04000000L));
                TaskbarNative.SetLastError(0);
                IntPtr old = TaskbarNative.SetParent(Handle, placement.Taskbar);
                if (old == IntPtr.Zero && Marshal.GetLastWin32Error() != 0) { Hide(); return false; }
                attachedTaskbar = placement.Taskbar;
                previousBounds = Rectangle.Empty;
            }
            if (previousBounds != placement.Bounds || !Visible)
            {
                float size = (float)(15 * placement.Dpi / 96.0);
                if (Math.Abs(Font.Size - size) > 0.1f)
                {
                    Font old = Font; Font = CreateReadoutFont(size); old.Dispose();
                }
                TaskbarNative.Point origin = new TaskbarNative.Point { X = placement.Bounds.X, Y = placement.Bounds.Y };
                TaskbarNative.ScreenToClient(placement.Taskbar, ref origin);
                if (!Visible) Show();
                TaskbarNative.SetWindowPos(Handle, IntPtr.Zero, origin.X, origin.Y,
                    placement.Bounds.Width, placement.Bounds.Height, 0x0010 | 0x0040);
                previousBounds = placement.Bounds;
            }
            EnsureAboveSiblings();
            return PaintLayer();
        }
        protected override void WndProc(ref Message m)
        {
            if ((m.Msg == 0x031A || m.Msg == 0x0015 || m.Msg == 0x001A) && Visible)
            {
                UpdatePalette();
                PaintLayer();
            }
            if (m.Msg == 0x0084) { m.Result = new IntPtr(1); return; } // HTCLIENT
            if (m.Msg == 0x0021) { m.Result = new IntPtr(3); return; } // MA_NOACTIVATE
            if (m.Msg == 0x007B) // WM_CONTEXTMENU: never forward to Explorer.
            {
                if (ContextMenuStrip != null && !ContextMenuStrip.Visible)
                {
                    Point point = m.LParam.ToInt64() == -1 ? new Point(Width / 2, Height / 2)
                        : PointToClient(new Point(unchecked((short)(m.LParam.ToInt64() & 0xffff)),
                            unchecked((short)((m.LParam.ToInt64() >> 16) & 0xffff))));
                    ContextMenuStrip.Show(this, point);
                }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            // The compositor receives premultiplied pixels in PaintLayer.
        }
        private bool PaintLayer()
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return false;
            string key = label + ":" + Width + ":" + Height + ":" + Font.Size + ":" + color.ToArgb();
            if (paintedKey == key) return true;
            try
            {
                using (Bitmap bitmap = LayeredReadoutRenderer.Draw(Width, Height, label, Font, color))
                    LayeredReadoutRenderer.Present(Handle, bitmap);
            }
            catch (System.ComponentModel.Win32Exception) { Hide(); paintedKey = null; return false; }
            paintedKey = key;
            return true;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                tooltip.Dispose(); Font.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class ShellMessageWindow : Form
    {
        private readonly uint taskbarCreated = TaskbarNative.RegisterWindowMessage("TaskbarCreated");
        private readonly TaskbarNative.WinEventProc shellEvent;
        private IntPtr watchedBar, watchedHost, locationHook, reorderHook;
        public event Action<bool> LayoutChanged;
        public event Action Reordered;
        public ShellMessageWindow()
        {
            // The tray and the button host are siblings. Track native geometry and
            // host replacement without subscribing to accessibility events.
            shellEvent = delegate(IntPtr hook, uint kind, IntPtr window, int obj, int child, uint thread, uint time) {
                if (watchedBar == IntPtr.Zero || window == IntPtr.Zero) return;
                if (hook == reorderHook && window == watchedBar)
                {
                    if (Reordered != null) Reordered();
                    IntPtr host = TaskbarNative.ButtonHost(watchedBar);
                    if (host == watchedHost) return;
                    watchedHost = host;
                }
                else if (hook != locationHook || obj != 0 || child != 0 ||
                    (window != watchedBar && TaskbarNative.GetParent(window) != watchedBar)) return;
                if (LayoutChanged != null) LayoutChanged(false);
            };
        }
        public void WatchTaskbar(bool enabled)
        {
            watchedBar = IntPtr.Zero;
            if (locationHook != IntPtr.Zero) TaskbarNative.UnhookWinEvent(locationHook);
            if (reorderHook != IntPtr.Zero) TaskbarNative.UnhookWinEvent(reorderHook);
            locationHook = reorderHook = IntPtr.Zero;
            if (!enabled) return;
            IntPtr bar = TaskbarNative.FindWindow("Shell_TrayWnd", null);
            uint shellProcess;
            if (bar == IntPtr.Zero || TaskbarNative.GetWindowThreadProcessId(bar, out shellProcess) == 0) return;
            watchedBar = bar;
            watchedHost = TaskbarNative.ButtonHost(bar);
            // EVENT_OBJECT_LOCATIONCHANGE and EVENT_OBJECT_REORDER, out of process.
            locationHook = TaskbarNative.SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, shellEvent, shellProcess, 0, 2);
            reorderHook = TaskbarNative.SetWinEventHook(0x8004, 0x8004, IntPtr.Zero, shellEvent, shellProcess, 0, 2);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) WatchTaskbar(false);
            base.Dispose(disposing);
        }
        protected override void WndProc(ref Message m)
        {
            if ((uint)m.Msg == taskbarCreated || m.Msg == 0x007E || m.Msg == 0x001A)
                if (LayoutChanged != null) LayoutChanged((uint)m.Msg == taskbarCreated);
            base.WndProc(ref m);
        }
    }
}
