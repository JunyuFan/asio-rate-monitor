using System;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Windows.Automation;

namespace AsioRateMonitor
{
    // Used only by --taskbar-slot, before single-instance or driver initialization.
    internal static class TaskbarSlotProbe
    {
        internal static int Run()
        {
            string answer = null;
            Thread reader = new Thread(delegate() {
                try
                {
                    TaskbarNative.MatchTaskbarDpi();
                    answer = Measure(TaskbarLayout.Capture());
                }
                catch (Exception) { answer = null; }
            }) { IsBackground = true };
            reader.SetApartmentState(ApartmentState.MTA);
            reader.Start();
            if (!reader.Join(4000) || answer == null) return 1;
            Console.WriteLine(answer);
            return 0;
        }

        private static Rectangle Bounds(AutomationElement button)
        {
            if (button == null) return Rectangle.Empty;
            System.Windows.Rect bounds = button.Current.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return Rectangle.Empty;
            return Rectangle.FromLTRB((int)bounds.Left, (int)bounds.Top, (int)bounds.Right, (int)bounds.Bottom);
        }

        private static string Measure(TaskbarLayout s)
        {
            if (s.Host == IntPtr.Zero) return null;
            var root = AutomationElement.FromHandle(s.Host);
            var visibleButton = new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false));
            var buttons = new TreeWalker(visibleButton);
            var widget = root.FindFirst(TreeScope.Descendants, new AndCondition(visibleButton,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "WidgetsButton")));
            Rectangle weather = Bounds(widget);
            AutomationElement previous;
            bool nearWeather = !weather.IsEmpty && weather.Left >= s.Bounds.Left + s.Pixels(120);
            Rectangle anchor = nearWeather ? weather : s.TrayBounds;
            if (anchor.IsEmpty || !s.Bounds.IntersectsWith(anchor)) return null;
            if (nearWeather)
            {
                // The adjacent app button is the right boundary of the app group.
                previous = buttons.GetPreviousSibling(widget);
            }
            else
            {
                // With Widgets disabled (or at far left), approach from the tray.
                // Stop at the first non-tray button, never walk the app list.
                previous = buttons.GetLastChild(root);
                for (int i = 0; i < 24 && previous != null; ++i)
                {
                    Rectangle candidate = Bounds(previous);
                    if (candidate.IsEmpty) return null;
                    if (candidate.Left < anchor.Left) break;
                    previous = buttons.GetPreviousSibling(previous);
                }
            }
            Rectangle neighbor = Bounds(previous);
            if (neighbor.IsEmpty || neighbor.Left >= anchor.Left) return null;
            Rectangle slot = TaskbarGeometry.Beside(s.Bounds, anchor,
                new[] { neighbor, s.TrayBounds, weather }, s.Pixels(112), s.Pixels(8));
            if (slot.IsEmpty || neighbor.Right > slot.Left) return "busy";
            return (nearWeather ? "W" : "T") + (slot.Left - s.Bounds.Left).ToString(CultureInfo.InvariantCulture);
        }
    }
}
