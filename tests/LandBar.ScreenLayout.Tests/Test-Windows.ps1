#requires -Version 5.1
# Interactive Windows smoke test. The only handles supplied to the arranger belong to this fixture.
$ErrorActionPreference = 'Stop'
$directory = Join-Path $PSScriptRoot '../../samples/screen-layout'
$fixture = @'
namespace LandBar.ScreenLayout
{
    using System;
    using System.Collections.Generic;
    using System.Drawing;
    using System.IO;
    using System.Runtime.InteropServices;
    using System.Text;
    using System.Threading;
    using System.Windows.Forms;

    public static class Fixture
    {
        static readonly List<IntPtr> created = new List<IntPtr>();
        static readonly ManualResetEvent ready = new ManualResetEvent(false);
        static readonly List<IntPtr> selected = new List<IntPtr>();
        static IntPtr regular, maximized, secondMax, minimized, closing;
        static IntPtr devCode, devPreview, devTerm, ambientMusic, aiCompanion;
        static Rectangle work;
        static uint threadId;
        static Exception failure;

        static IntPtr Create(int style = 0xCF0000, int extended = 0, int show = 8, IntPtr owner = default(IntPtr))
        {
            // Layered at zero opacity and click-through. No user window is used as an owner.
            IntPtr h = CreateWindowEx(extended | 0x80020, "STATIC", "LandBar smoke fixture", style,
                work.Left + 20, work.Top + 30, 420, 300, owner, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            Require(h != IntPtr.Zero, "create window");
            created.Add(h);
            Require(SetLayeredWindowAttributes(h, 0, 0, 2), "make transparent");
            if (show != 0) ShowWindow(h, show);
            return h;
        }

        static void RunWindows()
        {
            IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
            try
            {
                threadId = GetCurrentThreadId();
                work = Screen.PrimaryScreen.WorkingArea;
                closing = Create();
                selected.Add(minimized = Create(show: 7));
                selected.Add(Create(show: 0));                  // hidden
                selected.Add(Create(extended: 0x80));           // tool
                selected.Add(Create(extended: 0x08000000));     // non-activating popup
                selected.Add(Create(style: 0xCB0000));          // fixed size
                selected.Add(Create(style: 0x08CF0000));        // disabled by modal dialog
                selected.Add(Create(owner: closing));           // owned
                IntPtr full = Create();
                Rectangle screen = Screen.PrimaryScreen.Bounds;
                int border = Frame(full).Left - (work.Left + 20);
                Require(SetWindowPos(full, IntPtr.Zero, screen.Left - border, screen.Top,
                    screen.Width + 80, screen.Height + 80, 0x14) && Frame(full).Contains(screen),
                    "full screen " + Frame(full) + " vs " + screen);
                selected.Add(full);
                secondMax = Create(style: 0x01CF0000);
                maximized = Create(style: 0x01CF0000);
                regular = Create();
                devCode = Create();
                devPreview = Create();
                devTerm = Create();
                ambientMusic = Create();
                aiCompanion = Create();
                ready.Set();
                Application.Run();
            }
            catch (Exception e) { failure = e; ready.Set(); }
            finally
            {
                foreach (IntPtr h in created) DestroyWindow(h);
                SetThreadDpiAwarenessContext(previous);
            }
        }

        static void Require(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
        }

        static void Eventually(Func<bool> check, string label)
        {
            for (int i = 0; i < 120; i++)
            {
                if (check()) return;
                Thread.Sleep(15);
            }
            throw new InvalidOperationException(label + " (normal " + Frame(regular) +
                ", maximized " + Frame(maximized) + ", work " + work + ")");
        }

        static Rectangle Frame(IntPtr h)
        {
            Rect bounds;
            Require(DwmGetWindowAttribute(h, 9, out bounds, 16) == 0, "visible frame");
            return Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
        }

        static void MoveFrame(IntPtr h, Rectangle target)
        {
            Rect raw;
            Require(GetWindowRect(h, out raw), "get window rect");
            Rectangle outer = Rectangle.FromLTRB(raw.Left, raw.Top, raw.Right, raw.Bottom);
            Rectangle frame = Frame(h);
            int x = target.Left + outer.Left - frame.Left;
            int y = target.Top + outer.Top - frame.Top;
            int w = target.Width + outer.Width - frame.Width;
            int ht = target.Height + outer.Height - frame.Height;
            Require(SetWindowPos(h, IntPtr.Zero, x, y, w, ht, 0x14), "move frame");
        }

        static WindowArranger.WindowMetadata ClassifyFixture(IntPtr h)
        {
            if (h == devCode)
                return new WindowArranger.WindowMetadata { ProcessName = "Code.exe", Title = "LandBar - Visual Studio Code", ClassName = "Chrome_WidgetWin_1" };
            if (h == devPreview)
                return new WindowArranger.WindowMetadata { ProcessName = "chrome.exe", Title = "localhost:3000 - Preview - Google Chrome", ClassName = "Chrome_WidgetWin_1" };
            if (h == devTerm)
                return new WindowArranger.WindowMetadata { ProcessName = "WindowsTerminal.exe", Title = "PowerShell", ClassName = "CASCADIA_HOSTING_WINDOW_CLASS" };
            if (h == ambientMusic)
                return new WindowArranger.WindowMetadata { ProcessName = "cloudmusic.exe", Title = "NetEase Cloud Music", ClassName = "OrpheusBrowserHost" };
            if (h == aiCompanion)
                return new WindowArranger.WindowMetadata { ProcessName = "Antigravity.exe", Title = "Agent Chat", ClassName = "Chrome_WidgetWin_1" };
            return new WindowArranger.WindowMetadata { ProcessName = "notepad.exe", Title = "Smoke", ClassName = "STATIC" };
        }

        public static void Run()
        {
            IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
            var gui = new Thread(RunWindows) { IsBackground = true };
            gui.SetApartmentState(ApartmentState.STA);
            gui.Start();
            string tempDir = Path.Combine(Path.GetTempPath(), "LandBarScreenLayoutTest_" + Guid.NewGuid().ToString("N"));
            string prefsPath = Path.Combine(tempDir, "preferences.json");
            try
            {
                Require(ready.WaitOne(5000), "GUI thread startup");
                if (failure != null) throw failure;

                // 1. Existing filtering, DWM tiling, Z-order, maximized restore, minimize/close-safe undo.
                using (var arranger = new WindowArranger(() => selected))
                {
                    Require(arranger.FocusMode && arranger.CrossScreen && arranger.MonitorCount >= 1, "default flags");
                    Require(!arranger.HasLearnedPreferences, "no initial prefs");
                    if (arranger.MonitorCount > 1)
                    {
                        string xToggle = arranger.ToggleCrossScreen();
                        Require(!arranger.CrossScreen && xToggle.Contains("关闭跨屏"), "disable cross screen for single-screen fixture: " + xToggle);
                    }
                    Require(IsIconic(minimized) && IsZoomed(maximized) && IsZoomed(secondMax), "initial states");
                    string status = arranger.Arrange();
                    Require(!arranger.CanUndo && IsIconic(minimized), "ignore ineligible windows: " + status);
                    selected.Add(regular);
                    selected.Add(maximized);
                    selected.Add(secondMax);
                    Rectangle before = Frame(regular);
                    bool neighbours = GetWindow(maximized, 3) == regular && GetWindow(secondMax, 3) == maximized;
                    status = arranger.Arrange();
                    Require(arranger.CanUndo, "arrange eligible windows: " + status);
                    Eventually(() => {
                        Rectangle a = Frame(regular), b = Frame(maximized), c = Frame(secondMax);
                        return !IsZoomed(maximized) && !IsZoomed(secondMax) &&
                            !a.IntersectsWith(b) && !b.IntersectsWith(c) && !a.IntersectsWith(c) &&
                            Rectangle.Union(Rectangle.Union(a, b), c) == work;
                    }, "fill work area: " + status);
                    Require(IsIconic(minimized), "keep minimized");
                    if (neighbours) Eventually(() => GetWindow(maximized, 3) == regular &&
                        GetWindow(secondMax, 3) == maximized, "keep Z order");
                    arranger.Arrange(); // No drift and no replacement of the previous undo snapshot.
                    status = arranger.Undo();
                    Eventually(() => IsZoomed(maximized) && IsZoomed(secondMax) && Frame(regular) == before,
                        "restore all windows: " + status);
                    Require(!arranger.CanUndo, "consume undo snapshot");

                    selected.Clear();
                    selected.Add(regular);
                    status = arranger.Arrange();
                    Eventually(() => Frame(regular) == work, "single window: " + status);
                    Require(ShowWindowAsync(regular, 7), "user minimizes window");
                    Eventually(() => IsIconic(regular), "minimize completed");
                    arranger.Undo();
                    Require(IsIconic(regular) && !arranger.CanUndo, "do not unminimize during undo");

                    selected.Clear();
                    selected.Add(closing);
                    arranger.Arrange();
                    Eventually(() => Frame(closing) == work, "arrange before close");
                    Require(PostMessage(closing, 0x10, IntPtr.Zero, IntPtr.Zero), "request close");
                    Eventually(() => !IsWindow(closing), "window closed");
                    arranger.Undo();
                    Require(!arranger.CanUndo && !IsWindow(closing), "discard stale window");
                }

                // 2. Smart DevDebugging scene, AmbientUtility stashing, FocusMode=false, and full Undo.
                using (var arranger = new WindowArranger(() => selected, ClassifyFixture, prefsPath))
                {
                    if (arranger.CrossScreen) arranger.ToggleCrossScreen();
                    DateTime now = DateTime.UtcNow;
                    arranger.RecordActivation(devCode, now.AddSeconds(-3));
                    arranger.RecordActivation(devPreview, now.AddSeconds(-2));
                    arranger.RecordActivation(devCode, now.AddSeconds(-1));
                    arranger.RecordActivation(ambientMusic, now.AddSeconds(-400));

                    MoveFrame(devCode, new Rectangle(work.Left + 20, work.Top + 20, 480, 320));
                    MoveFrame(devPreview, new Rectangle(work.Left + 520, work.Top + 20, 420, 320));
                    MoveFrame(devTerm, new Rectangle(work.Left + 520, work.Top + 360, 420, 260));
                    MoveFrame(ambientMusic, new Rectangle(work.Left + 80, work.Top + 360, 400, 280));
                    Rectangle musicBefore = Frame(ambientMusic);
                    Rectangle codeBefore = Frame(devCode);

                    selected.Clear();
                    selected.Add(devCode);
                    selected.Add(devPreview);
                    selected.Add(devTerm);
                    selected.Add(ambientMusic);

                    string status = arranger.Arrange();
                    Require(arranger.CanUndo && status.Contains("开发联调") && status.Contains("收纳 1"),
                        "dev debugging status: " + status);
                    Eventually(() => IsIconic(ambientMusic), "ambient music stashed");
                    Eventually(() => {
                        Rectangle a = Frame(devCode), b = Frame(devPreview), c = Frame(devTerm);
                        return !a.IntersectsWith(b) && !b.IntersectsWith(c) && !a.IntersectsWith(c);
                    }, "dev debugging tiles disjoint: " + status);

                    status = arranger.Undo();
                    Eventually(() => !IsIconic(ambientMusic) && Frame(ambientMusic) == musicBefore &&
                        Frame(devCode) == codeBefore, "undo restores stashed and tiled windows: " + status);
                    Require(!arranger.CanUndo, "undo consumed after stash restore");

                    // Toggle FocusMode off -> ambient music stays un-stashed.
                    string modeStatus = arranger.ToggleMode();
                    Require(!arranger.FocusMode && modeStatus.Contains("全部平铺"), "toggle mode off: " + modeStatus);
                    status = arranger.Arrange();
                    Require(!status.Contains("收纳") && !IsIconic(ambientMusic), "focus off keeps ambient un-stashed: " + status);
                    arranger.Undo();
                    Eventually(() => Frame(devCode) == codeBefore && !IsIconic(ambientMusic), "undo after full tile");
                    modeStatus = arranger.ToggleMode();
                    Require(arranger.FocusMode && modeStatus.Contains("智能聚焦"), "toggle mode on: " + modeStatus);
                }

                // 3. Observation learning: Undo cancels, swap persists & reloads, rescued stash learns pin, Reset deletes.
                Rectangle startCode = new Rectangle(work.Left + 40, work.Top + 40, 520, 360);
                Rectangle startPreview = new Rectangle(work.Left + 60, work.Top + 60, 520, 360);
                string cancelPrefs = Path.Combine(tempDir, "cancel.json");
                using (var arranger = new WindowArranger(() => selected, ClassifyFixture, cancelPrefs))
                {
                    if (arranger.CrossScreen) arranger.ToggleCrossScreen();
                    MoveFrame(devCode, startCode);
                    MoveFrame(devPreview, startPreview);
                    Eventually(() => Frame(devCode) == startCode && Frame(devPreview) == startPreview, "cancel start settled");
                    selected.Clear();
                    selected.Add(devCode);
                    selected.Add(devPreview);
                    arranger.Arrange();
                    Eventually(() => {
                        Rectangle f1 = Frame(devCode), f2 = Frame(devPreview);
                        return !f1.IntersectsWith(f2) && f1.Width + f2.Width > work.Width - 64 && f1.Height > work.Height - 40;
                    }, "initial pair arranged");
                    Rectangle a = Frame(devCode), b = Frame(devPreview);
                    MoveFrame(devCode, b);
                    MoveFrame(devPreview, a);
                    Eventually(() => Frame(devCode) == b && Frame(devPreview) == a, "cancel swap settled");
                    arranger.Undo();
                    Eventually(() => Frame(devCode) == startCode && Frame(devPreview) == startPreview, "cancel undo settled");
                    arranger.EvaluateObservationNow();
                    Require(!arranger.HasLearnedPreferences && !File.Exists(cancelPrefs), "undo cancels observation");
                }

                using (var arranger = new WindowArranger(() => selected, ClassifyFixture, prefsPath))
                {
                    if (arranger.CrossScreen) arranger.ToggleCrossScreen();
                    MoveFrame(devCode, startCode);
                    MoveFrame(devPreview, startPreview);
                    Eventually(() => Frame(devCode) == startCode && Frame(devPreview) == startPreview, "swap start settled");
                    selected.Clear();
                    selected.Add(devCode);
                    selected.Add(devPreview);
                    DateTime now = DateTime.UtcNow;
                    arranger.RecordActivation(devCode, now.AddSeconds(-2));
                    arranger.RecordActivation(devPreview, now.AddSeconds(-1));
                    string status = arranger.Arrange();
                    Eventually(() => {
                        Rectangle f1 = Frame(devCode), f2 = Frame(devPreview);
                        return !f1.IntersectsWith(f2) && f1.Width + f2.Width > work.Width - 64 && f1.Height > work.Height - 40;
                    }, "pair arranged for swap: " + status);
                    Rectangle a = Frame(devCode), b = Frame(devPreview);
                    MoveFrame(devCode, b);
                    MoveFrame(devPreview, a);
                    Eventually(() => Frame(devCode) == b && Frame(devPreview) == a, "manual swap settled");
                    Require(!arranger.HasLearnedPreferences, "not learned before evaluation");
                    arranger.EvaluateObservationNow();
                    Require(arranger.HasLearnedPreferences && File.Exists(prefsPath), "learned swap saved");
                    string json = File.ReadAllText(prefsPath, Encoding.UTF8);
                    Require(json.Contains("app:chrome|code") && json.Contains("role:Primary|Reference"), "json content: " + json);

                    // Rescued stashed window learns pin:<app>.
                    selected.Clear();
                    selected.Add(devCode);
                    selected.Add(devPreview);
                    selected.Add(ambientMusic);
                    arranger.RecordActivation(ambientMusic, DateTime.UtcNow.AddSeconds(-500));
                    arranger.Arrange();
                    Eventually(() => IsIconic(ambientMusic), "ambient stashed before rescue");
                    Require(ShowWindowAsync(ambientMusic, 4), "rescue stashed window");
                    Eventually(() => !IsIconic(ambientMusic), "ambient rescued");
                    arranger.EvaluateObservationNow();
                    json = File.ReadAllText(prefsPath, Encoding.UTF8);
                    Require(json.Contains("pin:cloudmusic"), "pin learned on rescue: " + json);
                }

                // Reload in fresh instance + reset.
                using (var reloaded = new WindowArranger(() => selected, ClassifyFixture, prefsPath))
                {
                    Require(reloaded.HasLearnedPreferences, "reloaded learned prefs from disk");
                    string resetStatus = reloaded.ResetPreferences();
                    Require(!reloaded.HasLearnedPreferences && !File.Exists(prefsPath) && resetStatus.Contains("重置"),
                        "reset clears prefs and deletes file: " + resetStatus);
                }

                // Corrupt JSON degrades silently without throwing or blocking Arrange().
                Directory.CreateDirectory(tempDir);
                File.WriteAllText(prefsPath, "{{{not valid json", new UTF8Encoding(false));
                using (var corrupt = new WindowArranger(() => selected, ClassifyFixture, prefsPath))
                {
                    if (corrupt.CrossScreen) corrupt.ToggleCrossScreen();
                    Require(!corrupt.HasLearnedPreferences, "corrupt json ignored");
                    selected.Clear();
                    selected.Add(devCode);
                    selected.Add(aiCompanion);
                    string aiStatus = corrupt.Arrange();
                    Require(corrupt.CanUndo && aiStatus.Contains("AI"), "corrupt fallback arrange + antigravity companion: " + aiStatus);
                    corrupt.Undo();
                }
            }
            finally
            {
                PostThreadMessage(threadId, 0x12, IntPtr.Zero, IntPtr.Zero);
                gui.Join(2000);
                SetThreadDpiAwarenessContext(previous);
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); }
                catch { }
            }
        }

        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, int message, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(int extended,
            string cls, string caption, int style, int x, int y, int width, int height, IntPtr owner,
            IntPtr menu, IntPtr module, IntPtr param);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, uint color, byte alpha, int flags);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, int command);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect rect);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, int flags);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int message, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int show);
        [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int show);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out Rect bounds, int size);
    }
}
'@
$source = @(
    [IO.File]::ReadAllText((Join-Path $directory 'Layout.cs'))
    [IO.File]::ReadAllText((Join-Path $directory 'Windows.cs'))
    $fixture
) -join [Environment]::NewLine
Add-Type -TypeDefinition $source -ReferencedAssemblies System.Drawing,System.Windows.Forms
[LandBar.ScreenLayout.Fixture]::Run()
Write-Output 'PASS window filtering, DWM layout, repeat, maximized restore, minimize/close-safe undo, smart scenes, stash/undo, learning/persistence and corrupt fallback'
