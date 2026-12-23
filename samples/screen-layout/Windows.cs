// Compiled together with Layout.cs by Windows PowerShell 5.1.
namespace LandBar.ScreenLayout
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;

    public sealed class WindowArranger : IDisposable
    {
        private const int Maximize = 3, ShowWithoutActivation = 4, AsyncPlacement = 4;
        private const int NoMove = 2, NoSize = 1, NoZOrder = 4;
        private const int PositionFlags = 0x4000 | 0x0200 | 0x0010; // async, no owner reorder, no activation
        private const int Child = 0x40000000, ResizeFrame = 0x00040000, Caption = 0x00C00000, MinimizeBox = 0x00020000;
        private const int NoActivate = 0x08000000, ToolWindow = 0x80, AppWindow = 0x00040000, Topmost = 8;
        private readonly Func<List<IntPtr>> enumerate;
        private List<Window> undo = new List<Window>();

        public WindowArranger() : this(DesktopWindows) { }
        internal WindowArranger(Func<List<IntPtr>> enumerate) { this.enumerate = enumerate; }
        public bool CanUndo { get { return undo.Count != 0; } }
        public string Arrange() { return InPhysicalPixels(ArrangeDesktop); }
        public string Undo() { return InPhysicalPixels(RestoreDesktop); }

        private static string InPhysicalPixels(Func<string> action)
        {
            // DWM reports physical bounds, while user32 normally virtualizes for the PowerShell host.
            IntPtr old = SetThreadDpiAwarenessContext(new IntPtr(-4)); // PER_MONITOR_AWARE_V2
            if (old == IntPtr.Zero) return "无法读取显示器缩放比例";
            try { return action(); }
            finally { SetThreadDpiAwarenessContext(old); }
        }

        private static List<IntPtr> DesktopWindows()
        {
            var handles = new List<IntPtr>();
            EnumWindows(delegate(IntPtr handle, IntPtr unused) { handles.Add(handle); return true; }, IntPtr.Zero);
            return handles;
        }

        private sealed class Window
        {
            internal IntPtr Handle, Previous;
            internal uint Thread, Process;
            internal Placement Original;
            internal Rectangle Outer, Frame, Target;
            internal Size Minimum;
            internal string Marker;

            // HWND values can be reused, even within a single process and GUI thread.
            internal bool Matches()
            {
                uint process;
                return GetWindowThreadProcessId(Handle, out process) == Thread && process == Process &&
                    GetProp(Handle, Marker) == new IntPtr(1) && Eligible(Handle);
            }

            internal void Unmark()
            {
                if (GetProp(Handle, Marker) == new IntPtr(1)) RemoveProp(Handle, Marker);
            }
        }

        private sealed class Display
        {
            internal Rectangle Bounds, Work;
            internal int Dpi;
            internal List<Window> Windows = new List<Window>();
        }

        private static bool Eligible(IntPtr h)
        {
            if (!IsWindowVisible(h) || IsIconic(h) || !IsWindowEnabled(h) ||
                GetWindow(h, 4) != IntPtr.Zero || h == GetShellWindow()) return false;
            int style = GetWindowLong(h, -16), extended = GetWindowLong(h, -20);
            // Require a resize frame and a regular app surface. Excludes LandBar, palettes and overlays.
            if ((style & (Child | ResizeFrame)) != ResizeFrame || (extended & (NoActivate | ToolWindow)) != 0 ||
                ((style & (Caption | MinimizeBox)) == 0 && (extended & AppWindow) == 0)) return false;
            int cloaked;
            if (DwmGetWindowAttribute(h, 14, out cloaked, 4) != 0 || cloaked != 0) return false;
            var name = new StringBuilder(256);
            if (GetClassName(h, name, name.Capacity) == 0) return false;
            switch (name.ToString())
            {
                case "#32770": case "Progman": case "WorkerW": case "Shell_TrayWnd":
                case "Shell_SecondaryTrayWnd": return false;
                default: return true;
            }
        }

        private static bool Bounds(IntPtr h, out Rectangle outer, out Rectangle frame)
        {
            Rect raw, visible;
            bool valid = GetWindowRect(h, out raw);
            outer = frame = raw.Rectangle;
            if (!valid || outer.Width <= 0 || outer.Height <= 0) return false;
            if (DwmGetWindowAttribute(h, 9, out visible, 16) == 0 &&
                visible.Right > visible.Left && visible.Bottom > visible.Top && outer.Contains(visible.Rectangle))
                frame = visible.Rectangle;
            return true;
        }

        private static Display ReadDisplay(IntPtr monitor, IntPtr h)
        {
            var info = new MonitorInfo { Length = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return null;
            int dpi, y;
            if (GetDpiForMonitor(monitor, 0, out dpi, out y) != 0 || dpi <= 0) dpi = Math.Max(96, GetDpiForWindow(h));
            return new Display { Bounds = info.Bounds.Rectangle, Work = info.Work.Rectangle, Dpi = dpi };
        }

        private static Window Capture(IntPtr h, Display display, ref int blocked)
        {
            var w = new Window { Handle = h, Previous = GetWindow(h, 3) };
            w.Thread = GetWindowThreadProcessId(h, out w.Process);
            w.Original.Length = Marshal.SizeOf(typeof(Placement));
            if (w.Thread == 0 || !GetWindowPlacement(h, ref w.Original) ||
                !Bounds(h, out w.Outer, out w.Frame) || !w.Frame.IntersectsWith(display.Work)) return null;
            if (w.Frame.Contains(display.Bounds) && (w.Original.Show != Maximize || display.Work != display.Bounds))
                return null;

            // Ask for tracking limits with a bounded wait. Busy and higher-integrity windows stay untouched.
            var limits = new MinMaxInfo { MaxSize = display.Work.Size, MaxTrack = display.Bounds.Size };
            IntPtr ignored;
            if (SendMessageTimeout(h, 0x24, IntPtr.Zero, ref limits, 0x23, 60, out ignored) == IntPtr.Zero)
            {
                blocked++;
                return null;
            }
            int dpi = GetDpiForWindow(h);
            double scale = dpi > 0 ? (double)display.Dpi / dpi : 1;
            w.Minimum = new Size(
                Math.Max(0, (int)Math.Ceiling(limits.MinTrack.Width * scale) - w.Outer.Width + w.Frame.Width),
                Math.Max(0, (int)Math.Ceiling(limits.MinTrack.Height * scale) - w.Outer.Height + w.Frame.Height));
            return w;
        }

        private static Rectangle Expand(Rectangle tile, Size minimum, Rectangle work)
        {
            // If minimums conflict, keep every title bar reachable within the work area.
            int width = Math.Min(work.Width, Math.Max(tile.Width, minimum.Width));
            int height = Math.Min(work.Height, Math.Max(tile.Height, minimum.Height));
            return new Rectangle(Math.Min(tile.X, work.Right - width), Math.Min(tile.Y, work.Bottom - height),
                width, height);
        }

        private static void Plan(Display display, IntPtr foreground, List<Window> moves, ref int limited)
        {
            var windows = display.Windows;
            if (windows.Count == 0 || (windows.Count == 1 && windows[0].Original.Show == Maximize)) return;
            // Clicking LandBar may have taken focus. EnumWindows places the last main window first.
            int active = Math.Max(0, windows.FindIndex(w => w.Handle == foreground));
            Rectangle[] tiles = Layout.Plan(display.Work, windows.ConvertAll(w => w.Frame).ToArray(),
                active, (int)Math.Round(display.Dpi * 6.0 / 96), display.Dpi,
                windows.ConvertAll(w => w.Minimum).ToArray());
            for (int i = 0; i < windows.Count; i++)
            {
                Window w = windows[i];
                w.Target = Expand(tiles[i], w.Minimum, display.Work);
                if (tiles[i].Width < w.Minimum.Width || tiles[i].Height < w.Minimum.Height) limited++;
                if (w.Frame != w.Target) moves.Add(w);
            }
        }

        private string ArrangeDesktop()
        {
            IntPtr foreground = GetForegroundWindow();
            var displays = new Dictionary<IntPtr, Display>();
            int count = 0, limited = 0, blocked = 0;
            foreach (IntPtr h in enumerate())
            {
                if (!Eligible(h)) continue;
                IntPtr monitor = MonitorFromWindow(h, 0);
                Display display;
                if (!displays.TryGetValue(monitor, out display))
                {
                    display = ReadDisplay(monitor, h);
                    if (display == null) continue;
                    displays.Add(monitor, display);
                }
                Window w = Capture(h, display, ref blocked);
                if (w == null) continue;
                display.Windows.Add(w);
                count++;
            }
            if (count == 0) return blocked > 0 ? "窗口未响应或权限不足" : "当前桌面没有可排布的窗口";
            var moves = new List<Window>();
            foreach (Display display in displays.Values) Plan(display, foreground, moves, ref limited);
            if (moves.Count == 0) return "已是目标布局";

            string marker = "LandBar.ScreenLayout." + Guid.NewGuid().ToString("N");
            var changed = new List<Window>();
            var maximized = new List<Window>();
            foreach (Window w in moves)
            {
                w.Marker = marker;
                if (!SetProp(w.Handle, marker, new IntPtr(1))) continue;
                if (!w.Matches()) { w.Unmark(); continue; }
                if (w.Original.Show == Maximize)
                {
                    if (!ShowWindowAsync(w.Handle, ShowWithoutActivation)) { w.Unmark(); continue; }
                    maximized.Add(w);
                }
                else if (!Move(w, w.Outer, w.Frame, false)) { w.Unmark(); continue; }
                changed.Add(w);
            }

            // A maximized frame has different invisible borders. Wait once for all restores, then
            // position front to back so each window follows its already-positioned predecessor.
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 350 && maximized.Exists(w => IsZoomed(w.Handle)))
                Thread.Sleep(8);
            foreach (Window w in maximized)
            {
                Rectangle outer, frame;
                if (!w.Matches() || IsZoomed(w.Handle) || !Bounds(w.Handle, out outer, out frame) ||
                    !Move(w, outer, frame, true))
                {
                    if (w.Matches()) Restore(w);
                    w.Unmark();
                    changed.Remove(w);
                }
            }
            if (changed.Count == 0) return "窗口未响应或权限不足";
            ClearUndo();
            undo = changed;
            int skipped = moves.Count - changed.Count;
            string result = "已排布 " + (count - skipped) + " 个窗口";
            if (skipped + blocked > 0) return result + "，跳过 " + (skipped + blocked) + " 个";
            if (limited > 0) return result + "，" + limited + " 个受尺寸限制";
            return result;
        }

        private static bool Move(Window w, Rectangle outer, Rectangle frame, bool restoreOrder)
        {
            Rectangle tile = w.Target;
            return Position(w, new Rectangle(tile.Left + outer.Left - frame.Left, tile.Top + outer.Top - frame.Top,
                tile.Width + outer.Width - frame.Width, tile.Height + outer.Height - frame.Height), restoreOrder, 0);
        }

        private static bool Position(Window w, Rectangle target, bool restoreOrder, int flags)
        {
            // SW_SHOWNOACTIVATE can still raise a window. Reinsert behind its original neighbour
            // without ever inserting an ordinary window in the topmost band.
            if (!restoreOrder || w.Previous == IntPtr.Zero || !IsWindow(w.Previous) ||
                (GetWindowLong(w.Previous, -20) & Topmost) != (GetWindowLong(w.Handle, -20) & Topmost))
                flags |= NoZOrder;
            return SetWindowPos(w.Handle, w.Previous, target.X, target.Y, target.Width, target.Height,
                flags | PositionFlags);
        }

        private static bool Restore(Window w)
        {
            var original = w.Original;
            if (original.Show != Maximize && !IsZoomed(w.Handle)) return Position(w, w.Outer, false, 0);
            // WINDOWPLACEMENT is in workspace coordinates. Round-trip it separately from screen pixels.
            original.Flags = AsyncPlacement;
            if (original.Show != Maximize) original.Show = ShowWithoutActivation;
            if (!SetWindowPlacement(w.Handle, ref original)) return false;
            Position(w, Rectangle.Empty, true, NoMove | NoSize);
            return true;
        }

        private string RestoreDesktop()
        {
            if (!CanUndo) return "暂无可还原的布局";
            int restored = 0;
            foreach (Window w in undo)
                if (w.Matches() && Restore(w)) restored++;
            int skipped = undo.Count - restored;
            ClearUndo();
            if (restored == 0) return "原窗口已关闭或暂不可用";
            return "已还原 " + restored + " 个窗口" + (skipped == 0 ? "" : "，跳过 " + skipped + " 个");
        }

        public void Dispose() { ClearUndo(); }

        private void ClearUndo()
        {
            foreach (Window w in undo) w.Unmark();
            undo.Clear();
        }

        [StructLayout(LayoutKind.Sequential)] private struct Rect
        {
            public int Left, Top, Right, Bottom;
            public Rectangle Rectangle { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        }
        [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo
        {
            public int Length;
            public Rect Bounds, Work;
            public int Flags;
        }
        [StructLayout(LayoutKind.Sequential)] private struct Placement
        {
            public int Length, Flags, Show;
            public Point Min, Max;
            public Rect Normal;
        }
        [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo
        {
            public Point Reserved;
            public Size MaxSize;
            public Point MaxPosition;
            public Size MinTrack, MaxTrack;
        }
        private delegate bool EnumProc(IntPtr h, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr data);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, int command);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder text, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(IntPtr h, string name, IntPtr value);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr h, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RemoveProp(IntPtr h, string name);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr h, int flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern int GetDpiForWindow(IntPtr h);
        [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out int x, out int y);
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr h, ref Placement placement);
        [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr h, ref Placement placement);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect rect);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out Rect rect, int size);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
        [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int show);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr h, int message,
            IntPtr param, ref MinMaxInfo limits, int flags, int timeout, out IntPtr result);
    }
}
