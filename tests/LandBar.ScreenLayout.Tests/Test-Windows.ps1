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
    using System.Runtime.InteropServices;
    using System.Threading;
    using System.Windows.Forms;

    public static class Fixture
    {
        static readonly List<IntPtr> created = new List<IntPtr>();
        static readonly ManualResetEvent ready = new ManualResetEvent(false);
        static readonly List<IntPtr> selected = new List<IntPtr>();
        static IntPtr regular, maximized, secondMax, minimized, closing;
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
            for (int i = 0; i < 100; i++)
            {
                if (check()) return;
                Thread.Sleep(12);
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

        public static void Run()
        {
            IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
            var gui = new Thread(RunWindows) { IsBackground = true };
            gui.SetApartmentState(ApartmentState.STA);
            gui.Start();
            try
            {
                Require(ready.WaitOne(5000), "GUI thread startup");
                if (failure != null) throw failure;
                using (var arranger = new WindowArranger(() => selected))
                {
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
            }
            finally
            {
                PostThreadMessage(threadId, 0x12, IntPtr.Zero, IntPtr.Zero);
                gui.Join(2000);
                SetThreadDpiAwarenessContext(previous);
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
Write-Output 'PASS window filtering, DWM layout, repeat, maximized restore and minimize/close-safe undo'
