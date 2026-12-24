// Compiled together with Layout.cs by Windows PowerShell 5.1 (C# 5.0 + System.Drawing only).
namespace LandBar.ScreenLayout
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Drawing;
    using System.Globalization;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;

    public sealed class WindowArranger : IDisposable
    {
        private const int Maximize = 3, ShowWithoutActivation = 4, ShowMinNoActive = 7, AsyncPlacement = 4;
        private const int NoMove = 2, NoSize = 1, NoZOrder = 4;
        private const int PositionFlags = 0x4000 | 0x0200 | 0x0010; // async, no owner reorder, no activation
        private const int Child = 0x40000000, ResizeFrame = 0x00040000, Caption = 0x00C00000, MinimizeBox = 0x00020000;
        private const int NoActivate = 0x08000000, ToolWindow = 0x80, AppWindow = 0x00040000, Topmost = 8;
        private const int ProcessQueryLimitedInfo = 0x1000;
        private const uint EventSystemForeground = 0x0003;
        private const uint WinEventOutOfContext = 0x0000, WinEventSkipOwnProcess = 0x0002;
        private const int WmQuit = 0x0012;
        private const int MonitorInfoPrimary = 1;
        private const int ObservationDelayMs = 30000;
        private const int MaxPreferenceBytes = 65536;
        private const int MaxPreferenceItems = 64;
        private const double SwitchWindowSeconds = 600.0;

        private readonly Func<List<IntPtr>> enumerate;
        private readonly Func<IntPtr, WindowMetadata> classify;
        private readonly string preferencesPath;

        private readonly object stateLock = new object();
        private readonly Dictionary<string, PrefEntry> preferences = new Dictionary<string, PrefEntry>(StringComparer.Ordinal);
        private bool focusMode = true;
        private bool crossScreen = true;
        private List<Window> undo = new List<Window>();
        private Timer observationTimer;
        private ObservationSession observation;
        private bool disposed;

        private readonly object trackerLock = new object();
        private readonly Dictionary<IntPtr, DateTime> lastActiveUtc = new Dictionary<IntPtr, DateTime>();
        private readonly Dictionary<PairKey, List<DateTime>> switchHistory = new Dictionary<PairKey, List<DateTime>>();
        private IntPtr lastLeadHwnd;
        private DateTime lastLeadUtc = DateTime.MinValue;
        private readonly ManualResetEvent trackerReady = new ManualResetEvent(false);
        private readonly WinEventProc winEventDelegate;
        private Thread trackerThread;
        private uint trackerThreadId;

        internal sealed class WindowMetadata
        {
            public string ProcessName;
            public string Title;
            public string ClassName;
        }

        private sealed class PrefEntry
        {
            public string Key;
            public int PreferredSide;
            public double SplitRatio;
            public double Confidence;
            public DateTime UpdatedUtc;
        }

        private struct PairKey : IEquatable<PairKey>
        {
            public readonly IntPtr A;
            public readonly IntPtr B;

            public PairKey(IntPtr h1, IntPtr h2)
            {
                if (h1.ToInt64() <= h2.ToInt64()) { A = h1; B = h2; }
                else { A = h2; B = h1; }
            }

            public bool Equals(PairKey other) { return A == other.A && B == other.B; }

            public override bool Equals(object obj) { return obj is PairKey && Equals((PairKey)obj); }

            public override int GetHashCode()
            {
                unchecked { return (A.GetHashCode() * 397) ^ B.GetHashCode(); }
            }
        }

        private sealed class ObservedWindow
        {
            public IntPtr Handle;
            public uint Thread;
            public uint Process;
            public string Marker;
            public string AppKey;
            public WindowRole Role;
            public int DisplayIndex;
            public Rectangle DisplayWork;
            public Rectangle PlannedBounds;
        }

        private sealed class ObservationSession
        {
            public List<ObservedWindow> Arranged = new List<ObservedWindow>();
            public List<ObservedWindow> Stashed = new List<ObservedWindow>();
        }

        private sealed class Window
        {
            internal IntPtr Handle, Previous;
            internal uint Thread, Process;
            internal Placement Original;
            internal Rectangle Outer, Frame, Target;
            internal Size Minimum;
            internal string Marker;
            internal string AppKey;
            internal WindowRole Role;
            internal ReferenceKind RefKind;
            internal bool IsWritingSurface;
            internal int OriginalDisplay;
            internal int TargetDisplay;
            internal bool WasStashed;
            internal bool CrossedDisplay;

            // HWND values can be reused, even within a single process and GUI thread.
            internal bool Matches(bool allowIconic)
            {
                uint process;
                return GetWindowThreadProcessId(Handle, out process) == Thread && process == Process &&
                    GetProp(Handle, Marker) == new IntPtr(1) && Eligible(Handle, allowIconic);
            }

            internal void Unmark()
            {
                if (!string.IsNullOrEmpty(Marker) && GetProp(Handle, Marker) == new IntPtr(1))
                    RemoveProp(Handle, Marker);
            }
        }

        private sealed class Display
        {
            internal IntPtr Monitor;
            internal int Index;
            internal Rectangle Bounds, Work;
            internal int Dpi;
            internal int Gap;
            internal bool IsPrimary;
        }

        public WindowArranger() : this(DesktopWindows, null, DefaultPreferencesPath()) { }

        internal WindowArranger(Func<List<IntPtr>> enumerate) : this(enumerate, null, null) { }

        internal WindowArranger(Func<List<IntPtr>> enumerate, Func<IntPtr, WindowMetadata> classify, string preferencesPath)
        {
            if (enumerate == null) throw new ArgumentNullException("enumerate");
            this.enumerate = enumerate;
            this.classify = classify;
            this.preferencesPath = preferencesPath;
            LoadPreferences();
            winEventDelegate = OnWinEvent;
            StartTracker();
        }

        public bool CanUndo { get { lock (stateLock) { return undo.Count != 0; } } }

        public bool FocusMode
        {
            get { lock (stateLock) { return focusMode; } }
        }

        public bool CrossScreen
        {
            get { lock (stateLock) { return crossScreen; } }
        }

        public bool HasLearnedPreferences
        {
            get
            {
                lock (stateLock)
                {
                    foreach (PrefEntry entry in preferences.Values)
                        if (entry.Confidence > 0) return true;
                    return false;
                }
            }
        }

        public int MonitorCount
        {
            get
            {
                int count = 0;
                try
                {
                    EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                        delegate(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data) { count++; return true; },
                        IntPtr.Zero);
                }
                catch { }
                return count > 0 ? count : 1;
            }
        }

        public string ToggleMode()
        {
            lock (stateLock)
            {
                focusMode = !focusMode;
                return focusMode ? "已切换至智能聚焦" : "已切换至全部平铺";
            }
        }

        public string ToggleCrossScreen()
        {
            lock (stateLock)
            {
                crossScreen = !crossScreen;
                return crossScreen ? "已开启跨屏协同" : "已关闭跨屏协同";
            }
        }

        public string ResetPreferences()
        {
            CancelObservation();
            lock (stateLock)
            {
                preferences.Clear();
            }
            if (!string.IsNullOrEmpty(preferencesPath))
            {
                try
                {
                    if (File.Exists(preferencesPath)) File.Delete(preferencesPath);
                }
                catch { }
            }
            return "已重置排布习惯";
        }

        public string Arrange()
        {
            // Commit any pending observation edits before re-planning the workspace.
            EvaluateObservationNow();
            return InPhysicalPixels(ArrangeDesktop);
        }

        public string Undo()
        {
            CancelObservation();
            return InPhysicalPixels(RestoreDesktop);
        }

        public void Dispose()
        {
            lock (stateLock)
            {
                if (disposed) return;
                disposed = true;
            }
            CancelObservation();
            StopTracker();
            ClearUndo();
            trackerReady.Dispose();
        }

        internal void RecordActivation(IntPtr hwnd, DateTime whenUtc)
        {
            if (hwnd == IntPtr.Zero) return;
            if (IsWindow(hwnd) && !Eligible(hwnd, true)) return;
            if (whenUtc.Kind != DateTimeKind.Utc) whenUtc = whenUtc.ToUniversalTime();
            lock (trackerLock)
            {
                lastActiveUtc[hwnd] = whenUtc;
                if (lastLeadHwnd != IntPtr.Zero && lastLeadHwnd != hwnd && whenUtc >= lastLeadUtc)
                {
                    var key = new PairKey(lastLeadHwnd, hwnd);
                    List<DateTime> list;
                    if (!switchHistory.TryGetValue(key, out list))
                    {
                        list = new List<DateTime>();
                        switchHistory[key] = list;
                    }
                    list.Add(whenUtc);
                    PruneHistoryLocked(list, whenUtc);
                }
                if (lastLeadHwnd == IntPtr.Zero || whenUtc >= lastLeadUtc)
                {
                    lastLeadHwnd = hwnd;
                    lastLeadUtc = whenUtc;
                }
                if (lastActiveUtc.Count > 128) PruneTrackerMapsLocked(whenUtc);
            }
        }

        internal void EvaluateObservationNow()
        {
            ObservationSession session;
            lock (stateLock)
            {
                if (observationTimer != null)
                {
                    observationTimer.Dispose();
                    observationTimer = null;
                }
                session = observation;
                observation = null;
            }
            if (session == null) return;
            InPhysicalPixels(delegate
            {
                EvaluateObservation(session);
                return "";
            });
        }

        private void StartObservation(ObservationSession session)
        {
            lock (stateLock)
            {
                if (disposed) return;
                if (observationTimer != null)
                {
                    observationTimer.Dispose();
                    observationTimer = null;
                }
                observation = session;
                observationTimer = new Timer(OnObservationTimer, null, ObservationDelayMs, Timeout.Infinite);
            }
        }

        private void CancelObservation()
        {
            lock (stateLock)
            {
                if (observationTimer != null)
                {
                    observationTimer.Dispose();
                    observationTimer = null;
                }
                observation = null;
            }
        }

        private void OnObservationTimer(object state)
        {
            EvaluateObservationNow();
        }

        private static string DefaultPreferencesPath()
        {
            try
            {
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(local)) return null;
                return Path.Combine(local, "LandBar", "PluginData", "screen-layout", "preferences.json");
            }
            catch { return null; }
        }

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

        private void StartTracker()
        {
            try
            {
                trackerThread = new Thread(RunTracker);
                trackerThread.IsBackground = true;
                trackerThread.Name = "LandBar.ScreenLayout.Tracker";
                trackerThread.Start();
            }
            catch
            {
                trackerThread = null;
                trackerReady.Set();
            }
        }

        private void StopTracker()
        {
            Thread thread = trackerThread;
            if (thread == null) return;
            try
            {
                trackerReady.WaitOne(200);
                uint id;
                lock (trackerLock) { id = trackerThreadId; }
                if (id != 0) PostThreadMessage(id, WmQuit, IntPtr.Zero, IntPtr.Zero);
                thread.Join(500);
            }
            catch { }
            finally { trackerThread = null; }
        }

        private void RunTracker()
        {
            IntPtr hook = IntPtr.Zero;
            try
            {
                lock (trackerLock) { trackerThreadId = GetCurrentThreadId(); }
                hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero,
                    winEventDelegate, 0, 0, WinEventOutOfContext | WinEventSkipOwnProcess);
                trackerReady.Set();
                if (hook == IntPtr.Zero) return;
                NativeMsg msg;
                while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessage(ref msg);
                }
            }
            catch
            {
                trackerReady.Set();
            }
            finally
            {
                if (hook != IntPtr.Zero)
                {
                    try { UnhookWinEvent(hook); }
                    catch { }
                }
                lock (trackerLock) { trackerThreadId = 0; }
            }
        }

        private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
            uint eventThread, uint eventTime)
        {
            if (eventType != EventSystemForeground || hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;
            try { RecordActivation(hwnd, DateTime.UtcNow); }
            catch { }
        }

        private static void PruneHistoryLocked(List<DateTime> list, DateTime nowUtc)
        {
            DateTime cutoff = nowUtc.AddSeconds(-SwitchWindowSeconds);
            int removeCount = 0;
            while (removeCount < list.Count && list[removeCount] < cutoff) removeCount++;
            if (removeCount > 0) list.RemoveRange(0, removeCount);
        }

        private void PruneTrackerMapsLocked(DateTime nowUtc)
        {
            DateTime cutoff = nowUtc.AddSeconds(-SwitchWindowSeconds);
            var deadHandles = new List<IntPtr>();
            foreach (KeyValuePair<IntPtr, DateTime> kv in lastActiveUtc)
            {
                if (kv.Key != lastLeadHwnd && (kv.Value < cutoff || !IsWindow(kv.Key)))
                    deadHandles.Add(kv.Key);
            }
            for (int i = 0; i < deadHandles.Count; i++) lastActiveUtc.Remove(deadHandles[i]);

            var deadPairs = new List<PairKey>();
            foreach (KeyValuePair<PairKey, List<DateTime>> kv in switchHistory)
            {
                PruneHistoryLocked(kv.Value, nowUtc);
                if (kv.Value.Count == 0 || !IsWindow(kv.Key.A) || !IsWindow(kv.Key.B))
                    deadPairs.Add(kv.Key);
            }
            for (int i = 0; i < deadPairs.Count; i++) switchHistory.Remove(deadPairs[i]);
        }

        private static bool Eligible(IntPtr h) { return Eligible(h, false); }

        private static bool Eligible(IntPtr h, bool allowIconic)
        {
            if (!IsWindowVisible(h) || (!allowIconic && IsIconic(h)) || !IsWindowEnabled(h) ||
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

        private static Display ReadDisplay(IntPtr monitor, IntPtr fallbackWindow, int index)
        {
            var info = new MonitorInfo { Length = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return null;
            int dpi, y;
            if (GetDpiForMonitor(monitor, 0, out dpi, out y) != 0 || dpi <= 0)
                dpi = fallbackWindow != IntPtr.Zero ? Math.Max(96, GetDpiForWindow(fallbackWindow)) : 96;
            return new Display
            {
                Monitor = monitor,
                Index = index,
                Bounds = info.Bounds.Rectangle,
                Work = info.Work.Rectangle,
                Dpi = dpi,
                Gap = (int)Math.Round(dpi * 6.0 / 96.0),
                IsPrimary = (info.Flags & MonitorInfoPrimary) != 0
            };
        }

        private static List<Display> EnumerateDisplays()
        {
            var monitors = new List<IntPtr>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                delegate(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data) { monitors.Add(monitor); return true; },
                IntPtr.Zero);
            var result = new List<Display>();
            for (int i = 0; i < monitors.Count; i++)
            {
                Display d = ReadDisplay(monitors[i], IntPtr.Zero, result.Count);
                if (d != null) result.Add(d);
            }
            return result;
        }

        private static Window Capture(IntPtr h, Display display, ref int blocked)
        {
            var w = new Window { Handle = h, Previous = GetWindow(h, 3), OriginalDisplay = display.Index };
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

        private WindowMetadata ReadMetadata(IntPtr h, uint processId)
        {
            if (classify != null)
            {
                try
                {
                    WindowMetadata supplied = classify(h);
                    if (supplied != null) return supplied;
                }
                catch { }
            }
            var meta = new WindowMetadata { ProcessName = "", Title = "", ClassName = "" };
            var title = new StringBuilder(512);
            try { if (GetWindowText(h, title, title.Capacity) > 0) meta.Title = title.ToString(); }
            catch { }
            var cls = new StringBuilder(256);
            try { if (GetClassName(h, cls, cls.Capacity) > 0) meta.ClassName = cls.ToString(); }
            catch { }
            if (processId != 0)
            {
                IntPtr proc = IntPtr.Zero;
                try
                {
                    proc = OpenProcess(ProcessQueryLimitedInfo, false, processId);
                    if (proc != IntPtr.Zero)
                    {
                        var path = new StringBuilder(512);
                        int size = path.Capacity;
                        if (QueryFullProcessImageName(proc, 0, path, ref size) && size > 0)
                            meta.ProcessName = path.ToString(0, size);
                    }
                }
                catch { }
                finally
                {
                    if (proc != IntPtr.Zero) CloseHandle(proc);
                }
            }
            return meta;
        }

        private static string NormalizeAppKey(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return "";
            string name = processName.Trim();
            int slash = Math.Max(name.LastIndexOf('\\'), name.LastIndexOf('/'));
            if (slash >= 0 && slash + 1 < name.Length) name = name.Substring(slash + 1);
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 4);
            return name.Trim().ToLowerInvariant();
        }

        private static bool IsSidecarImApp(string key)
        {
            switch (key)
            {
                case "weixin": case "wechat": case "qq": case "tim":
                case "telegram": case "slack": case "discord": case "teams":
                case "ms-teams": case "dingtalk": case "feishu": case "lark":
                case "whatsapp": return true;
                default: return false;
            }
        }

        private static bool IsAmbientUtilityApp(string key)
        {
            if (key.Length == 0) return false;
            switch (key)
            {
                case "cloudmusic": case "spotify": case "qqmusic": case "kuwo": case "kugou":
                case "clash": case "clash-verge": case "clash for windows": case "v2rayn": case "mihomo":
                case "taskmgr": case "perfmon": case "sysinform": case "hwinfo": case "afterburner":
                case "everything": case "snipaste": case "sharex": case "potplayer": case "vlc":
                case "steam": case "epicgameslauncher": case "battle.net": return true;
            }
            return key.Contains("clash") || key.Contains("v2ray") || key.Contains("mihomo") ||
                key.Contains("hwinfo") || key.Contains("afterburner") || key.Contains("potplayer") ||
                key.Contains("steamwebhelper") || key.Contains("epicgameslauncher") || key.Contains("battle.net");
        }

        private static bool IsConsoleApp(string key, string className)
        {
            if (string.Equals(className, "CASCADIA_HOSTING_WINDOW_CLASS", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(className, "ConsoleWindowClass", StringComparison.OrdinalIgnoreCase))
                return true;
            switch (key)
            {
                case "windowsterminal": case "powershell": case "pwsh": case "cmd": case "wt":
                case "conhost": case "alacritty": case "wezterm": case "kitty": case "mintty":
                case "bash": case "git-bash": case "ubuntu": case "wsl": return true;
                default: return false;
            }
        }

        private static bool IsIdeApp(string key)
        {
            switch (key)
            {
                case "code": case "code - insiders": case "cursor": case "windsurf":
                case "devenv": case "rider": case "rider64": case "pycharm": case "pycharm64":
                case "idea": case "idea64": case "goland": case "goland64":
                case "webstorm": case "webstorm64": case "clion": case "clion64":
                case "sublime_text": case "notepad++": case "notepad": case "vim": case "nvim":
                case "zed": case "hx": return true;
                default: return false;
            }
        }

        private static bool IsOtherIdeForAntigravity(string key)
        {
            switch (key)
            {
                case "code": case "cursor": case "devenv":
                case "rider": case "rider64": case "pycharm": case "pycharm64":
                case "idea": case "idea64": case "goland": case "goland64":
                case "webstorm": case "webstorm64": case "clion": case "clion64":
                case "zed": return true;
                default: return false;
            }
        }

        private static bool IsWritingSurfaceApp(string key)
        {
            switch (key)
            {
                case "winword": case "obsidian": case "typora": case "notion": case "logseq":
                case "onenote": case "wps": case "texstudio": case "lyx": case "figma":
                case "blender": case "photoshop": case "illustrator": return true;
                default: return false;
            }
        }

        private static bool IsBrowserApp(string key)
        {
            switch (key)
            {
                case "chrome": case "msedge": case "firefox": case "brave": case "arc":
                case "vivaldi": case "opera": case "zen": case "iexplore": return true;
                default: return false;
            }
        }

        private static bool IsReaderApp(string key)
        {
            switch (key)
            {
                case "acrobat": case "acrord32": case "sumatrapdf": case "foxitpdfreader":
                case "zotero": case "calibre": case "okular": case "evince":
                case "pdfxcview": case "koodo": case "readest": return true;
                default: return false;
            }
        }

        private static bool IsAiCompanionApp(string key)
        {
            switch (key)
            {
                case "claude": case "chatgpt": case "codex": case "copilot": case "cursor-ai": return true;
                default: return false;
            }
        }

        private static bool ContainsAny(string text, string[] terms)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < terms.Length; i++)
                if (text.Contains(terms[i])) return true;
            return false;
        }

        private static readonly string[] AiTitleTerms =
            { "chatgpt", "claude", "gemini", "deepseek", "perplexity", "aistudio" };
        private static readonly string[] DevPreviewTerms =
            { "localhost", "127.0.0.1", "0.0.0.0", "devtools", "storybook", "swagger", "vite", "webpack", "next.js", "preview" };
        private static readonly string[] PaperTerms =
            { ".pdf", "arxiv", "paper", "doi", "ieee", "acm", "springer", "pubmed", "scholar", "zotero" };

        private void ClassifySnapshot(List<Window> windows)
        {
            var metas = new WindowMetadata[windows.Count];
            var keys = new string[windows.Count];
            bool hasOtherIde = false;
            for (int i = 0; i < windows.Count; i++)
            {
                metas[i] = ReadMetadata(windows[i].Handle, windows[i].Process);
                keys[i] = NormalizeAppKey(metas[i].ProcessName);
                if (IsOtherIdeForAntigravity(keys[i])) hasOtherIde = true;
            }
            for (int i = 0; i < windows.Count; i++)
            {
                Window w = windows[i];
                string key = keys[i];
                string title = (metas[i].Title ?? "").ToLowerInvariant();
                string cls = metas[i].ClassName ?? "";
                w.AppKey = key;
                w.Role = WindowRole.General;
                w.RefKind = ReferenceKind.None;
                w.IsWritingSurface = false;

                if (IsSidecarImApp(key))
                {
                    w.Role = WindowRole.SidecarIM;
                }
                else if (IsAmbientUtilityApp(key))
                {
                    w.Role = WindowRole.AmbientUtility;
                }
                else if (IsConsoleApp(key, cls))
                {
                    w.Role = WindowRole.Console;
                }
                else if (IsBrowserApp(key) && title.Contains("overleaf"))
                {
                    w.Role = WindowRole.Primary;
                    w.IsWritingSurface = true;
                }
                else if (IsIdeApp(key))
                {
                    w.Role = WindowRole.Primary;
                }
                else if (IsWritingSurfaceApp(key))
                {
                    w.Role = WindowRole.Primary;
                    w.IsWritingSurface = true;
                }
                else if (key == "antigravity")
                {
                    bool hasWorkspacePattern = (metas[i].Title ?? "").Contains(" - ");
                    if (hasOtherIde && !hasWorkspacePattern)
                    {
                        w.Role = WindowRole.Reference;
                        w.RefKind = ReferenceKind.AiCompanion;
                    }
                    else
                    {
                        w.Role = WindowRole.Primary;
                    }
                }
                else if (IsAiCompanionApp(key) || (IsBrowserApp(key) && ContainsAny(title, AiTitleTerms)))
                {
                    w.Role = WindowRole.Reference;
                    w.RefKind = ReferenceKind.AiCompanion;
                }
                else if (IsBrowserApp(key) || IsReaderApp(key))
                {
                    w.Role = WindowRole.Reference;
                    if (ContainsAny(title, DevPreviewTerms))
                        w.RefKind = ReferenceKind.DevPreview;
                    else if (IsReaderApp(key) || ContainsAny(title, PaperTerms))
                        w.RefKind = ReferenceKind.PaperOrReading;
                    else
                        w.RefKind = ReferenceKind.GeneralWebOrDoc;
                }
            }
        }

        private string ArrangeDesktop()
        {
            IntPtr foreground = GetForegroundWindow();
            List<Display> displays = EnumerateDisplays();
            var monitorToIndex = new Dictionary<IntPtr, int>();
            for (int i = 0; i < displays.Count; i++)
                if (!monitorToIndex.ContainsKey(displays[i].Monitor))
                    monitorToIndex[displays[i].Monitor] = i;

            var windows = new List<Window>();
            int blocked = 0;
            foreach (IntPtr h in enumerate())
            {
                if (!Eligible(h)) continue;
                IntPtr monitor = MonitorFromWindow(h, 0);
                int displayIndex;
                if (!monitorToIndex.TryGetValue(monitor, out displayIndex))
                {
                    Display added = ReadDisplay(monitor, h, displays.Count);
                    if (added == null) continue;
                    displayIndex = displays.Count;
                    displays.Add(added);
                    monitorToIndex[monitor] = displayIndex;
                }
                Window w = Capture(h, displays[displayIndex], ref blocked);
                if (w == null) continue;
                windows.Add(w);
            }
            if (windows.Count == 0) return blocked > 0 ? "窗口未响应或权限不足" : "当前桌面没有可排布的窗口";

            ClassifySnapshot(windows);

            DateTime nowUtc = DateTime.UtcNow;
            IntPtr leadHwnd;
            var activeTimes = new Dictionary<IntPtr, DateTime>();
            var affinities = new int[windows.Count];
            lock (trackerLock)
            {
                leadHwnd = lastLeadHwnd;
                for (int i = 0; i < windows.Count; i++)
                {
                    DateTime ts;
                    if (lastActiveUtc.TryGetValue(windows[i].Handle, out ts))
                        activeTimes[windows[i].Handle] = ts;
                }
                for (int i = 0; i < windows.Count; i++)
                {
                    int total = 0;
                    for (int j = 0; j < windows.Count; j++)
                    {
                        if (i == j) continue;
                        List<DateTime> hist;
                        if (switchHistory.TryGetValue(new PairKey(windows[i].Handle, windows[j].Handle), out hist))
                        {
                            PruneHistoryLocked(hist, nowUtc);
                            total += hist.Count;
                        }
                    }
                    affinities[i] = total;
                }
            }

            // Pick the focus display: lead window if captured, else foreground if captured, else primary monitor.
            int focusDisplayIndex = -1;
            int leadIndex = windows.FindIndex(w => w.Handle == leadHwnd);
            int fgIndex = windows.FindIndex(w => w.Handle == foreground);
            if (leadIndex >= 0) focusDisplayIndex = windows[leadIndex].OriginalDisplay;
            else if (fgIndex >= 0) focusDisplayIndex = windows[fgIndex].OriginalDisplay;
            else
            {
                for (int i = 0; i < displays.Count; i++)
                    if (displays[i].IsPrimary) { focusDisplayIndex = i; break; }
                if (focusDisplayIndex < 0) focusDisplayIndex = 0;
            }

            bool currentFocusMode;
            bool currentCrossScreen;
            var pinBoosts = new Dictionary<string, double>(StringComparer.Ordinal);
            var layoutPrefs = new List<LayoutPreference>();
            lock (stateLock)
            {
                currentFocusMode = focusMode;
                currentCrossScreen = crossScreen;
                foreach (PrefEntry entry in preferences.Values)
                {
                    if (entry.Key.StartsWith("pin:", StringComparison.Ordinal))
                    {
                        pinBoosts[entry.Key.Substring(4)] = Clamp(entry.SplitRatio, 0.0, 1.0);
                    }
                    else
                    {
                        layoutPrefs.Add(new LayoutPreference
                        {
                            Key = entry.Key,
                            PreferredSide = entry.PreferredSide,
                            SplitRatio = entry.SplitRatio,
                            Confidence = entry.Confidence
                        });
                    }
                }
            }

            var displayAreas = new DisplayArea[displays.Count];
            for (int i = 0; i < displays.Count; i++)
            {
                displayAreas[i] = new DisplayArea
                {
                    Index = i,
                    WorkArea = displays[i].Work,
                    Dpi = displays[i].Dpi,
                    Gap = displays[i].Gap,
                    IsPrimaryFocus = (i == focusDisplayIndex)
                };
            }

            var items = new WindowItem[windows.Count];
            for (int i = 0; i < windows.Count; i++)
            {
                Window w = windows[i];
                double seconds;
                DateTime ts;
                if (activeTimes.TryGetValue(w.Handle, out ts))
                    seconds = Math.Max(0.0, (nowUtc - ts).TotalSeconds);
                else if (w.Handle == foreground || w.Handle == leadHwnd)
                    seconds = 0.0;
                else
                    seconds = 300.0 + i * 30.0;

                double pin = 0.0;
                if (!string.IsNullOrEmpty(w.AppKey)) pinBoosts.TryGetValue(w.AppKey, out pin);

                items[i] = new WindowItem
                {
                    Id = i,
                    AppKey = w.AppKey,
                    Role = w.Role,
                    RefKind = w.RefKind,
                    IsWritingSurface = w.IsWritingSurface,
                    DisplayIndex = w.OriginalDisplay,
                    Bounds = w.Frame,
                    Minimum = w.Minimum,
                    IsForeground = (w.Handle == foreground || (fgIndex < 0 && w.Handle == leadHwnd)),
                    ZOrder = i,
                    SecondsSinceActive = seconds,
                    SwitchAffinity = affinities[i],
                    PinnedBoost = pin
                };
            }

            WorkspacePlan plan = Layout.PlanWorkspace(displayAreas, items, currentFocusMode, currentCrossScreen,
                layoutPrefs.ToArray());
            if (plan == null || plan.TargetBounds == null || plan.TargetBounds.Length != windows.Count)
                return "窗口排布规划失败";

            var moves = new List<Window>();
            var stashes = new List<Window>();
            int limited = 0;
            for (int i = 0; i < windows.Count; i++)
            {
                Window w = windows[i];
                bool stash = plan.StashMinimize != null && i < plan.StashMinimize.Length && plan.StashMinimize[i];
                int targetDisp = (plan.TargetDisplay != null && i < plan.TargetDisplay.Length)
                    ? plan.TargetDisplay[i] : w.OriginalDisplay;
                if (targetDisp < 0 || targetDisp >= displays.Count) targetDisp = w.OriginalDisplay;
                w.TargetDisplay = targetDisp;
                w.CrossedDisplay = (targetDisp != w.OriginalDisplay);

                if (stash)
                {
                    w.WasStashed = true;
                    stashes.Add(w);
                    continue;
                }

                Rectangle work = displays[targetDisp].Work;
                Rectangle rawTile = plan.TargetBounds[i];
                if (windows.Count == 1 && w.Original.Show == Maximize && !w.CrossedDisplay)
                {
                    w.Target = w.Frame;
                    continue;
                }
                w.Target = Expand(rawTile, w.Minimum, work);
                if (rawTile.Width < w.Minimum.Width || rawTile.Height < w.Minimum.Height) limited++;
                if (w.Frame != w.Target || w.CrossedDisplay) moves.Add(w);
            }

            if (moves.Count == 0 && stashes.Count == 0) return "已是目标布局";

            string marker = "LandBar.ScreenLayout." + Guid.NewGuid().ToString("N");
            var changed = new List<Window>();
            var maximized = new List<Window>();
            var crossed = new List<Window>();
            var stashedChanged = new List<Window>();

            foreach (Window w in stashes)
            {
                w.Marker = marker;
                if (!SetProp(w.Handle, marker, new IntPtr(1))) continue;
                if (!w.Matches(false)) { w.Unmark(); continue; }
                if (!ShowWindowAsync(w.Handle, ShowMinNoActive)) { w.Unmark(); continue; }
                changed.Add(w);
                stashedChanged.Add(w);
            }

            foreach (Window w in moves)
            {
                w.Marker = marker;
                if (!SetProp(w.Handle, marker, new IntPtr(1))) continue;
                if (!w.Matches(false)) { w.Unmark(); continue; }
                if (w.Original.Show == Maximize)
                {
                    if (!ShowWindowAsync(w.Handle, ShowWithoutActivation)) { w.Unmark(); continue; }
                    maximized.Add(w);
                }
                else
                {
                    if (!Move(w, w.Outer, w.Frame, false)) { w.Unmark(); continue; }
                    if (w.CrossedDisplay) crossed.Add(w);
                }
                changed.Add(w);
            }

            // A maximized frame has different invisible borders. Wait once for all restores, then
            // position front to back so each window follows its already-positioned predecessor.
            if (maximized.Count > 0)
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 350 && maximized.Exists(w => IsZoomed(w.Handle)))
                    Thread.Sleep(8);
                foreach (Window w in maximized)
                {
                    Rectangle outer, frame;
                    if (!w.Matches(false) || IsZoomed(w.Handle) || !Bounds(w.Handle, out outer, out frame) ||
                        !Move(w, outer, frame, !w.CrossedDisplay))
                    {
                        if (w.Matches(false)) Restore(w);
                        w.Unmark();
                        changed.Remove(w);
                        continue;
                    }
                    if (w.CrossedDisplay) crossed.Add(w);
                }
            }

            // Cross-screen DPI stabilization: re-read bounds and apply a corrective pass when needed.
            if (crossed.Count > 0)
            {
                Thread.Sleep(25);
                foreach (Window w in crossed)
                {
                    Rectangle outer, frame;
                    if (!w.Matches(false) || !Bounds(w.Handle, out outer, out frame)) continue;
                    if (Math.Abs(frame.X - w.Target.X) > 2 || Math.Abs(frame.Y - w.Target.Y) > 2 ||
                        Math.Abs(frame.Width - w.Target.Width) > 2 || Math.Abs(frame.Height - w.Target.Height) > 2)
                    {
                        Move(w, outer, frame, false);
                    }
                }
            }

            if (changed.Count == 0) return "窗口未响应或权限不足";
            ClearUndo();
            undo = changed;

            // Build 30s observation session.
            var session = new ObservationSession();
            for (int i = 0; i < windows.Count; i++)
            {
                Window w = windows[i];
                if (w.WasStashed)
                {
                    if (stashedChanged.Contains(w))
                    {
                        session.Stashed.Add(new ObservedWindow
                        {
                            Handle = w.Handle,
                            Thread = w.Thread,
                            Process = w.Process,
                            Marker = w.Marker,
                            AppKey = w.AppKey,
                            Role = w.Role,
                            DisplayIndex = w.OriginalDisplay,
                            DisplayWork = displays[w.OriginalDisplay].Work,
                            PlannedBounds = w.Frame
                        });
                    }
                }
                else
                {
                    // Skip windows whose move failed.
                    if (moves.Contains(w) && !changed.Contains(w)) continue;
                    session.Arranged.Add(new ObservedWindow
                    {
                        Handle = w.Handle,
                        Thread = w.Thread,
                        Process = w.Process,
                        Marker = changed.Contains(w) ? w.Marker : null,
                        AppKey = w.AppKey,
                        Role = w.Role,
                        DisplayIndex = w.TargetDisplay,
                        DisplayWork = displays[w.TargetDisplay].Work,
                        PlannedBounds = w.Target
                    });
                }
            }
            StartObservation(session);

            int skipped = (moves.Count + stashes.Count) - changed.Count;
            int stashedOk = stashedChanged.Count;
            int arrangedOk = Math.Max(0, (windows.Count - stashes.Count) - Math.Max(0, moves.Count - (changed.Count - stashedOk)));
            int crossedOk = 0;
            for (int i = 0; i < changed.Count; i++)
                if (!changed[i].WasStashed && changed[i].CrossedDisplay) crossedOk++;

            string label = string.IsNullOrEmpty(plan.SceneLabel) ? "智能排布" : plan.SceneLabel;
            var msg = new StringBuilder();
            msg.Append(label);
            msg.Append(" · 排布 ");
            msg.Append(arrangedOk);
            msg.Append(" 个");
            if (crossedOk > 0)
            {
                msg.Append("，跨屏 ");
                msg.Append(crossedOk);
                msg.Append(" 个");
            }
            if (stashedOk > 0)
            {
                msg.Append("，收纳 ");
                msg.Append(stashedOk);
                msg.Append(" 个");
            }
            if (skipped + blocked > 0)
            {
                msg.Append("，跳过 ");
                msg.Append(skipped + blocked);
                msg.Append(" 个");
            }
            else if (limited > 0)
            {
                msg.Append("，");
                msg.Append(limited);
                msg.Append(" 个受尺寸限制");
            }
            return msg.ToString();
        }

        private static Rectangle Expand(Rectangle tile, Size minimum, Rectangle work)
        {
            // If minimums conflict, keep every title bar reachable within the work area.
            int width = Math.Min(work.Width, Math.Max(tile.Width, minimum.Width));
            int height = Math.Min(work.Height, Math.Max(tile.Height, minimum.Height));
            return new Rectangle(Math.Min(tile.X, work.Right - width), Math.Min(tile.Y, work.Bottom - height),
                width, height);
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
            if (!w.WasStashed && !w.CrossedDisplay && original.Show != Maximize && !IsZoomed(w.Handle))
                return Position(w, w.Outer, false, 0);

            // WINDOWPLACEMENT is in workspace coordinates. Round-trip it separately from screen pixels.
            original.Flags = AsyncPlacement;
            if (original.Show != Maximize) original.Show = ShowWithoutActivation;
            if (!SetWindowPlacement(w.Handle, ref original)) return false;

            if (w.WasStashed)
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 250 && IsIconic(w.Handle))
                    Thread.Sleep(8);
            }
            if (w.CrossedDisplay && original.Show != Maximize)
            {
                var clock = Stopwatch.StartNew();
                Rectangle outer, frame;
                while (clock.ElapsedMilliseconds < 120 && Bounds(w.Handle, out outer, out frame) &&
                    (Math.Abs(frame.X - w.Frame.X) > 2 || Math.Abs(frame.Y - w.Frame.Y) > 2 ||
                     Math.Abs(frame.Width - w.Frame.Width) > 2 || Math.Abs(frame.Height - w.Frame.Height) > 2))
                {
                    Position(w, w.Outer, false, 0);
                    Thread.Sleep(15);
                }
            }
            Position(w, Rectangle.Empty, true, NoMove | NoSize);
            return true;
        }

        private string RestoreDesktop()
        {
            if (!CanUndo) return "暂无可还原的布局";
            int restored = 0;
            foreach (Window w in undo)
            {
                if (w.Matches(w.WasStashed) && Restore(w)) restored++;
            }
            int skipped = undo.Count - restored;
            ClearUndo();
            if (restored == 0) return "原窗口已关闭或暂不可用";
            return "已还原 " + restored + " 个窗口" + (skipped == 0 ? "" : "，跳过 " + skipped + " 个");
        }

        private void ClearUndo()
        {
            foreach (Window w in undo) w.Unmark();
            undo.Clear();
        }

        private static bool MatchesObserved(ObservedWindow obs, bool allowIconic)
        {
            uint process;
            if (GetWindowThreadProcessId(obs.Handle, out process) != obs.Thread || process != obs.Process)
                return false;
            if (!string.IsNullOrEmpty(obs.Marker) && GetProp(obs.Handle, obs.Marker) != new IntPtr(1))
                return false;
            return Eligible(obs.Handle, allowIconic);
        }

        private void EvaluateObservation(ObservationSession session)
        {
            bool changed = false;
            DateTime nowUtc = DateTime.UtcNow;

            // 1. Rescued stashed windows -> boost pin:<app>.
            for (int i = 0; i < session.Stashed.Count; i++)
            {
                ObservedWindow s = session.Stashed[i];
                if (string.IsNullOrEmpty(s.AppKey)) continue;
                if (MatchesObserved(s, true) && !IsIconic(s.Handle) && IsWindowVisible(s.Handle))
                {
                    lock (stateLock)
                    {
                        string key = "pin:" + s.AppKey;
                        PrefEntry entry;
                        if (preferences.TryGetValue(key, out entry))
                        {
                            entry.SplitRatio = Clamp(entry.SplitRatio * 0.45 + 1.0 * 0.55, 0.0, 1.0);
                            entry.Confidence = Math.Min(0.95, entry.Confidence * 0.6 + 0.45);
                            entry.UpdatedUtc = nowUtc;
                        }
                        else
                        {
                            preferences[key] = new PrefEntry
                            {
                                Key = key,
                                PreferredSide = 0,
                                SplitRatio = 0.55,
                                Confidence = 0.60,
                                UpdatedUtc = nowUtc
                            };
                        }
                    }
                    changed = true;
                }
            }

            // Capture current frames for still-valid arranged windows.
            var live = new List<ObservedWindow>();
            var frames = new List<Rectangle>();
            for (int i = 0; i < session.Arranged.Count; i++)
            {
                ObservedWindow a = session.Arranged[i];
                if (!MatchesObserved(a, false)) continue;
                Rectangle outer, frame;
                if (!Bounds(a.Handle, out outer, out frame)) continue;
                live.Add(a);
                frames.Add(frame);
            }

            // 2. SidecarIM edge moves or width resizes.
            for (int i = 0; i < live.Count; i++)
            {
                ObservedWindow a = live[i];
                if (a.Role != WindowRole.SidecarIM || string.IsNullOrEmpty(a.AppKey)) continue;
                Rectangle work = a.DisplayWork;
                if (work.Width <= 0) continue;
                double workMid = work.Left + work.Width * 0.5;
                int plannedSide = (a.PlannedBounds.Left + a.PlannedBounds.Width * 0.5) < workMid ? -1 : 1;
                int actualSide = (frames[i].Left + frames[i].Width * 0.5) < workMid ? -1 : 1;
                double plannedShare = (double)a.PlannedBounds.Width / work.Width;
                double actualShare = Clamp((double)frames[i].Width / work.Width, 0.16, 0.36);
                if (actualSide != plannedSide || Math.Abs((double)frames[i].Width / work.Width - plannedShare) >= 0.05)
                {
                    if (UpdatePreference("im:" + a.AppKey, actualSide, actualShare, nowUtc))
                        changed = true;
                }
            }

            // 3. Horizontal swaps and split ratio resizes among same-display pairs.
            for (int i = 0; i < live.Count; i++)
            {
                for (int j = i + 1; j < live.Count; j++)
                {
                    ObservedWindow a = live[i];
                    ObservedWindow b = live[j];
                    if (a.DisplayIndex != b.DisplayIndex) continue;
                    Rectangle work = a.DisplayWork;
                    if (work.Width <= 0) continue;

                    Rectangle fa = frames[i];
                    Rectangle fb = frames[j];
                    int hOverlap = Math.Max(0, Math.Min(fa.Right, fb.Right) - Math.Max(fa.Left, fb.Left));
                    int minW = Math.Max(1, Math.Min(fa.Width, fb.Width));
                    if ((double)hOverlap / minW >= 0.20) continue;
                    int vOverlap = Math.Max(0, Math.Min(fa.Bottom, fb.Bottom) - Math.Max(fa.Top, fb.Top));
                    if (vOverlap <= 0) continue;

                    int pOverlap = Math.Max(0, Math.Min(a.PlannedBounds.Right, b.PlannedBounds.Right) -
                        Math.Max(a.PlannedBounds.Left, b.PlannedBounds.Left));
                    int pMinW = Math.Max(1, Math.Min(a.PlannedBounds.Width, b.PlannedBounds.Width));
                    int pVOverlap = Math.Max(0, Math.Min(a.PlannedBounds.Bottom, b.PlannedBounds.Bottom) -
                        Math.Max(a.PlannedBounds.Top, b.PlannedBounds.Top));
                    if ((double)pOverlap / pMinW >= 0.20 || pVOverlap <= 0) continue;

                    double pCenterA = a.PlannedBounds.Left + a.PlannedBounds.Width * 0.5;
                    double pCenterB = b.PlannedBounds.Left + b.PlannedBounds.Width * 0.5;
                    double fCenterA = fa.Left + fa.Width * 0.5;
                    double fCenterB = fb.Left + fb.Width * 0.5;

                    bool swapped = (pCenterA < pCenterB) != (fCenterA < fCenterB);
                    double plannedRatioA = Clamp((double)a.PlannedBounds.Width /
                        Math.Max(1, a.PlannedBounds.Width + b.PlannedBounds.Width), 0.22, 0.82);
                    double actualRatioA = Clamp((double)fa.Width / Math.Max(1, fa.Width + fb.Width), 0.22, 0.82);
                    bool ratioChanged = Math.Abs(actualRatioA - plannedRatioA) >= 0.05 &&
                        (fa.Width + fb.Width) >= work.Width * 0.55;

                    if (!swapped && !ratioChanged) continue;

                    if (!string.IsNullOrEmpty(a.AppKey) && !string.IsNullOrEmpty(b.AppKey) &&
                        !string.Equals(a.AppKey, b.AppKey, StringComparison.Ordinal))
                    {
                        bool aFirst = string.CompareOrdinal(a.AppKey, b.AppKey) <= 0;
                        string key = aFirst ? ("app:" + a.AppKey + "|" + b.AppKey) : ("app:" + b.AppKey + "|" + a.AppKey);
                        int side = aFirst ? (fCenterA < fCenterB ? -1 : 1) : (fCenterB < fCenterA ? -1 : 1);
                        double ratio = aFirst ? actualRatioA : Clamp(1.0 - actualRatioA, 0.22, 0.82);
                        if (UpdatePreference(key, side, ratio, nowUtc)) changed = true;
                    }

                    if (a.Role != b.Role)
                    {
                        string ra = a.Role.ToString();
                        string rb = b.Role.ToString();
                        bool aFirst = string.CompareOrdinal(ra, rb) <= 0;
                        string key = aFirst ? ("role:" + ra + "|" + rb) : ("role:" + rb + "|" + ra);
                        int side = aFirst ? (fCenterA < fCenterB ? -1 : 1) : (fCenterB < fCenterA ? -1 : 1);
                        double ratio = aFirst ? actualRatioA : Clamp(1.0 - actualRatioA, 0.22, 0.82);
                        if (UpdatePreference(key, side, ratio, nowUtc)) changed = true;
                    }
                }
            }

            if (changed) SavePreferences();
        }

        private bool UpdatePreference(string key, int side, double ratio, DateTime nowUtc)
        {
            lock (stateLock)
            {
                PrefEntry entry;
                if (!preferences.TryGetValue(key, out entry))
                {
                    preferences[key] = new PrefEntry
                    {
                        Key = key,
                        PreferredSide = side,
                        SplitRatio = ratio,
                        Confidence = 0.60,
                        UpdatedUtc = nowUtc
                    };
                    return true;
                }
                entry.UpdatedUtc = nowUtc;
                if (entry.PreferredSide == side)
                {
                    entry.SplitRatio = entry.SplitRatio * 0.45 + ratio * 0.55;
                    entry.Confidence = Math.Min(0.85, entry.Confidence * 0.6 + 0.35);
                }
                else
                {
                    if (entry.Confidence <= 0.65)
                    {
                        entry.PreferredSide = side;
                        entry.SplitRatio = ratio;
                        entry.Confidence = 0.60;
                    }
                    else
                    {
                        entry.Confidence = Math.Max(0.30, entry.Confidence - 0.25);
                    }
                }
                return true;
            }
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private void LoadPreferences()
        {
            if (string.IsNullOrEmpty(preferencesPath)) return;
            try
            {
                if (!File.Exists(preferencesPath)) return;
                var info = new FileInfo(preferencesPath);
                if (info.Length <= 0 || info.Length > MaxPreferenceBytes) return;
                string text = File.ReadAllText(preferencesPath, Encoding.UTF8);
                List<PrefEntry> parsed = ParsePreferencesJson(text);
                lock (stateLock)
                {
                    preferences.Clear();
                    for (int i = 0; i < parsed.Count; i++)
                    {
                        PrefEntry e = parsed[i];
                        if (!string.IsNullOrEmpty(e.Key)) preferences[e.Key] = e;
                    }
                }
            }
            catch
            {
                lock (stateLock) { preferences.Clear(); }
            }
        }

        private void SavePreferences()
        {
            if (string.IsNullOrEmpty(preferencesPath)) return;
            try
            {
                List<PrefEntry> snapshot;
                lock (stateLock)
                {
                    TrimPreferencesLocked();
                    snapshot = new List<PrefEntry>(preferences.Values);
                }
                string dir = Path.GetDirectoryName(preferencesPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string json = SerializePreferencesJson(snapshot);
                string tempPath = preferencesPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                    if (File.Exists(preferencesPath))
                    {
                        try { File.Replace(tempPath, preferencesPath, null); }
                        catch
                        {
                            File.Delete(preferencesPath);
                            File.Move(tempPath, preferencesPath);
                        }
                    }
                    else
                    {
                        File.Move(tempPath, preferencesPath);
                    }
                }
                finally
                {
                    if (File.Exists(tempPath))
                    {
                        try { File.Delete(tempPath); }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private void TrimPreferencesLocked()
        {
            if (preferences.Count <= MaxPreferenceItems) return;
            var list = new List<PrefEntry>(preferences.Values);
            list.Sort(delegate(PrefEntry a, PrefEntry b)
            {
                int c = b.Confidence.CompareTo(a.Confidence);
                return c != 0 ? c : b.UpdatedUtc.CompareTo(a.UpdatedUtc);
            });
            preferences.Clear();
            for (int i = 0; i < Math.Min(MaxPreferenceItems, list.Count); i++)
                preferences[list[i].Key] = list[i];
        }

        private static string SerializePreferencesJson(List<PrefEntry> items)
        {
            var sb = new StringBuilder();
            sb.Append("{\"version\":1,\"items\":[");
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append(',');
                PrefEntry e = items[i];
                sb.Append("{\"key\":");
                AppendJsonString(sb, e.Key);
                sb.Append(",\"side\":");
                sb.Append(e.PreferredSide.ToString(CultureInfo.InvariantCulture));
                sb.Append(",\"ratio\":");
                sb.Append(e.SplitRatio.ToString("0.####", CultureInfo.InvariantCulture));
                sb.Append(",\"confidence\":");
                sb.Append(e.Confidence.ToString("0.####", CultureInfo.InvariantCulture));
                sb.Append(",\"updated\":");
                AppendJsonString(sb, e.UpdatedUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static void AppendJsonString(StringBuilder sb, string value)
        {
            sb.Append('"');
            if (!string.IsNullOrEmpty(value))
            {
                for (int i = 0; i < value.Length; i++)
                {
                    char c = value[i];
                    if (c == '"') sb.Append("\\\"");
                    else if (c == '\\') sb.Append("\\\\");
                    else if (c == '\b') sb.Append("\\b");
                    else if (c == '\f') sb.Append("\\f");
                    else if (c == '\n') sb.Append("\\n");
                    else if (c == '\r') sb.Append("\\r");
                    else if (c == '\t') sb.Append("\\t");
                    else if (c < 0x20)
                    {
                        sb.Append("\\u");
                        sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else sb.Append(c);
                }
            }
            sb.Append('"');
        }

        private static List<PrefEntry> ParsePreferencesJson(string text)
        {
            var result = new List<PrefEntry>();
            if (string.IsNullOrEmpty(text)) return result;
            var reader = new JsonReader(text);
            if (!reader.Consume('{')) return result;
            while (reader.SkipWs() && !reader.Peek('}'))
            {
                string prop = reader.ReadString();
                if (prop == null || !reader.Consume(':')) return new List<PrefEntry>();
                if (prop == "items")
                {
                    if (!reader.Consume('[')) return new List<PrefEntry>();
                    while (reader.SkipWs() && !reader.Peek(']'))
                    {
                        PrefEntry item = ReadPrefItem(reader);
                        if (item == null) return new List<PrefEntry>();
                        if (!string.IsNullOrEmpty(item.Key)) result.Add(item);
                        reader.SkipWs();
                        if (reader.Peek(',')) reader.Advance();
                        else break;
                    }
                    if (!reader.Consume(']')) return new List<PrefEntry>();
                }
                else
                {
                    if (!reader.SkipValue()) return new List<PrefEntry>();
                }
                reader.SkipWs();
                if (reader.Peek(',')) reader.Advance();
                else break;
            }
            return reader.Consume('}') && !reader.SkipWs() ? result : new List<PrefEntry>();
        }

        private static PrefEntry ReadPrefItem(JsonReader reader)
        {
            if (!reader.Consume('{')) return null;
            var entry = new PrefEntry { UpdatedUtc = DateTime.UtcNow };
            while (reader.SkipWs() && !reader.Peek('}'))
            {
                string prop = reader.ReadString();
                if (prop == null || !reader.Consume(':')) return null;
                if (prop == "key")
                {
                    string s = reader.ReadString();
                    if (s == null) return null;
                    entry.Key = s;
                }
                else if (prop == "side")
                {
                    double d;
                    if (!reader.ReadNumber(out d)) return null;
                    entry.PreferredSide = (int)Math.Round(d);
                }
                else if (prop == "ratio")
                {
                    double d;
                    if (!reader.ReadNumber(out d) || double.IsNaN(d) || double.IsInfinity(d)) return null;
                    entry.SplitRatio = d;
                }
                else if (prop == "confidence")
                {
                    double d;
                    if (!reader.ReadNumber(out d) || double.IsNaN(d) || double.IsInfinity(d)) return null;
                    entry.Confidence = d;
                }
                else if (prop == "updated")
                {
                    string s = reader.ReadString();
                    if (s == null) return null;
                    DateTime dt;
                    if (DateTime.TryParse(s, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
                        entry.UpdatedUtc = dt;
                }
                else
                {
                    if (!reader.SkipValue()) return null;
                }
                reader.SkipWs();
                if (reader.Peek(',')) reader.Advance();
                else break;
            }
            return reader.Consume('}') ? entry : null;
        }

        private sealed class JsonReader
        {
            private readonly string text;
            private int pos;

            public JsonReader(string text) { this.text = text; }

            public bool SkipWs()
            {
                while (pos < text.Length)
                {
                    char c = text[pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                    else return true;
                }
                return false;
            }

            public bool Peek(char expected) { return pos < text.Length && text[pos] == expected; }

            public void Advance() { if (pos < text.Length) pos++; }

            public bool Consume(char expected)
            {
                if (!SkipWs() || text[pos] != expected) return false;
                pos++;
                return true;
            }

            public string ReadString()
            {
                if (!Consume('"')) return null;
                var sb = new StringBuilder();
                while (pos < text.Length)
                {
                    char c = text[pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (pos >= text.Length) return null;
                        char esc = text[pos++];
                        if (esc == '"') sb.Append('"');
                        else if (esc == '\\') sb.Append('\\');
                        else if (esc == '/') sb.Append('/');
                        else if (esc == 'b') sb.Append('\b');
                        else if (esc == 'f') sb.Append('\f');
                        else if (esc == 'n') sb.Append('\n');
                        else if (esc == 'r') sb.Append('\r');
                        else if (esc == 't') sb.Append('\t');
                        else if (esc == 'u')
                        {
                            if (pos + 4 > text.Length) return null;
                            int code;
                            if (!int.TryParse(text.Substring(pos, 4), NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture, out code)) return null;
                            sb.Append((char)code);
                            pos += 4;
                        }
                        else return null;
                    }
                    else sb.Append(c);
                }
                return null;
            }

            public bool ReadNumber(out double value)
            {
                value = 0;
                if (!SkipWs()) return false;
                int start = pos;
                while (pos < text.Length)
                {
                    char c = text[pos];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                        pos++;
                    else break;
                }
                if (pos == start) return false;
                return double.TryParse(text.Substring(start, pos - start), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out value);
            }

            public bool SkipValue()
            {
                if (!SkipWs()) return false;
                char c = text[pos];
                if (c == '"') return ReadString() != null;
                if (c == '{')
                {
                    pos++;
                    while (SkipWs() && !Peek('}'))
                    {
                        if (ReadString() == null || !Consume(':') || !SkipValue()) return false;
                        SkipWs();
                        if (Peek(',')) Advance();
                        else break;
                    }
                    return Consume('}');
                }
                if (c == '[')
                {
                    pos++;
                    while (SkipWs() && !Peek(']'))
                    {
                        if (!SkipValue()) return false;
                        SkipWs();
                        if (Peek(',')) Advance();
                        else break;
                    }
                    return Consume(']');
                }
                if (c == 't' && text.Length - pos >= 4 && text.Substring(pos, 4) == "true") { pos += 4; return true; }
                if (c == 'f' && text.Length - pos >= 5 && text.Substring(pos, 5) == "false") { pos += 5; return true; }
                if (c == 'n' && text.Length - pos >= 4 && text.Substring(pos, 4) == "null") { pos += 4; return true; }
                double ignored;
                return ReadNumber(out ignored);
            }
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
        [StructLayout(LayoutKind.Sequential)] private struct NativeMsg
        {
            public IntPtr Window;
            public uint Message;
            public IntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public Point Point;
        }

        private delegate bool EnumProc(IntPtr h, IntPtr data);
        private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);
        private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
            uint eventThread, uint eventTime);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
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
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder text, int length);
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
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, uint processId);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(
            IntPtr process, int flags, StringBuilder path, ref int size);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax,
            IntPtr module, WinEventProc callback, uint processId, uint threadId, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] private static extern int GetMessage(out NativeMsg msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref NativeMsg msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref NativeMsg msg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, int message, IntPtr w, IntPtr l);
    }
}
