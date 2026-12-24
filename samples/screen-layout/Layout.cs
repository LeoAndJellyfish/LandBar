// C# 5 for Windows PowerShell 5.1. All dimensions, including the gap, are physical pixels.
namespace LandBar.ScreenLayout
{
    using System;
    using System.Collections.Generic;
    using System.Drawing;

    public enum WindowRole
    {
        General = 0,
        Primary = 1,
        Reference = 2,
        Console = 3,
        SidecarIM = 4,
        AmbientUtility = 5
    }

    public enum ReferenceKind
    {
        None = 0,
        GeneralWebOrDoc = 1,
        DevPreview = 2,
        PaperOrReading = 3,
        AiCompanion = 4
    }

    public enum SceneKind
    {
        AdaptiveGrid = 0,
        SingleFocus = 1,
        DevDebugging = 2,
        AiPairing = 3,
        LiteratureWriting = 4,
        SidecarChat = 5
    }

    public sealed class WindowItem
    {
        public int Id;
        public string AppKey;
        public WindowRole Role;
        public ReferenceKind RefKind;
        public bool IsWritingSurface;
        public int DisplayIndex;
        public Rectangle Bounds;
        public Size Minimum;
        public bool IsForeground;
        public int ZOrder;
        public double SecondsSinceActive;
        public int SwitchAffinity;
        public double PinnedBoost;
    }

    public sealed class DisplayArea
    {
        public int Index;
        public Rectangle WorkArea;
        public int Dpi;
        public int Gap;
        public bool IsPrimaryFocus;
    }

    public sealed class LayoutPreference
    {
        public string Key;
        public int PreferredSide;
        public double SplitRatio;
        public double Confidence;
    }

    public sealed class WorkspacePlan
    {
        public SceneKind PrimaryScene;
        public string SceneLabel;
        public int[] TargetDisplay;
        public Rectangle[] TargetBounds;
        public bool[] StashMinimize;
        public int ArrangedCount;
        public int StashedCount;
        public int OverflowedCount;
    }

    public static class Layout
    {
        const double MinPrefConfidence = 0.50;
        const double FocusActiveThreshold = 32.0;
        const int FocusMaxPerDisplay = 4;
        const double PortraitAspectThreshold = 1.15;
        const double MaximizedWidthFraction = 0.88;
        const double OverlapCenterFraction = 0.08;
        const double MinPairRatio = 0.22;
        const double MaxPairRatio = 0.82;
        const double MinImRatio = 0.16;
        const double MaxImRatio = 0.36;
        const double ImRailDip = 390.0;

        static string GetSceneLabel(SceneKind scene)
        {
            switch (scene)
            {
                case SceneKind.SingleFocus: return "\u4e13\u6ce8\u5355\u7a97";
                case SceneKind.DevDebugging: return "\u5f00\u53d1\u8054\u8c03";
                case SceneKind.AiPairing: return "AI \u7ed3\u5bf9";
                case SceneKind.LiteratureWriting: return "\u6587\u732e\u5199\u4f5c";
                case SceneKind.SidecarChat: return "\u8fb9\u804a\u8fb9\u6539";
                default: return "\u81ea\u9002\u5e94\u5e73\u94fa";
            }
        }

        public static Rectangle[] Plan(Rectangle workArea, Rectangle[] windows, int activeIndex, int gap, int dpi)
        {
            return Plan(workArea, windows, activeIndex, gap, dpi, null);
        }

        public static Rectangle[] Plan(Rectangle workArea, Rectangle[] windows, int activeIndex, int gap, int dpi,
            Size[] minimum)
        {
            if (windows == null) throw new ArgumentNullException("windows");
            if (minimum != null && minimum.Length != windows.Length) throw new ArgumentException("minimum");
            if (windows.Length == 0) return new Rectangle[0];
            if (workArea.Width <= 0 || workArea.Height <= 0 || (long)workArea.Width * workArea.Height < windows.Length)
                throw new ArgumentOutOfRangeException("workArea");
            if (windows.Length == 1) return new[] { workArea };
            gap = Math.Max(0, gap);
            if (IsTiled(workArea, windows, gap, minimum)) return (Rectangle[])windows.Clone();
            var planner = new Planner(workArea, windows, activeIndex, gap, dpi, minimum);
            planner.Search(true);
            planner.Search(false);
            return planner.Best;
        }

        // Avoid using an earlier result as a new size preference on every click. Each tile owns
        // its right and bottom gutter, so exact coverage plus disjointness proves a full tiling.
        static bool IsTiled(Rectangle screen, Rectangle[] windows, int gap, Size[] minimum)
        {
            long remaining = (screen.Width + (long)gap) * (screen.Height + (long)gap);
            for (int i = 0; i < windows.Length; ++i)
            {
                Rectangle r = windows[i];
                if (r.Width < 1 || r.Height < 1 || !screen.Contains(r)) return false;
                if (minimum != null && (r.Width < minimum[i].Width || r.Height < minimum[i].Height)) return false;
                for (int j = 0; j < i; ++j)
                {
                    Rectangle s = windows[j];
                    if (r.Right + gap > s.Left && s.Right + gap > r.Left &&
                        r.Bottom + gap > s.Top && s.Bottom + gap > r.Top) return false;
                }
                remaining -= (r.Width + (long)gap) * (r.Height + (long)gap);
            }
            return remaining == 0;
        }

        struct Slice
        {
            public double Weight;
            public int Minimum, Offset, Length;
        }

        // Pin constrained slices, then share the remaining space proportionally. Reduce gutters
        // before violating a reported minimum. If even that fails, score the shortfall below.
        static double Divide(Slice[] slices, int start, int count, int length, int gap, int preferred)
        {
            int end = start + count;
            long required = 0, comfortable = 0;
            for (int i = start; i < end; ++i)
            {
                required += slices[i].Minimum;
                comfortable += Math.Max(preferred, slices[i].Minimum);
            }
            int requested = gap;
            gap = count == 1 ? 0 : (int)Math.Min(gap, Math.Max(0, length - required) / (count - 1));
            int free = length - gap * (count - 1);
            double weight = 0;
            for (int i = start; i < end; ++i)
            {
                slices[i].Length = 0;
                if (required > free)
                {
                    slices[i].Weight = Math.Max(preferred, slices[i].Minimum);
                    slices[i].Minimum = 1;
                }
                else if (comfortable <= free)
                    slices[i].Minimum = Math.Max(preferred, slices[i].Minimum);
                weight += slices[i].Weight;
            }

            bool changed;
            do
            {
                changed = false;
                for (int i = start; i < end; ++i)
                {
                    if (slices[i].Length != 0 || free * slices[i].Weight >= weight * slices[i].Minimum) continue;
                    slices[i].Length = slices[i].Minimum;
                    free -= slices[i].Length;
                    weight -= slices[i].Weight;
                    changed = true;
                }
            } while (changed);

            int cursor = 0, distributed = 0;
            double cumulative = 0;
            for (int i = start; i < end; ++i)
            {
                if (slices[i].Length == 0)
                {
                    cumulative += slices[i].Weight;
                    int boundary = (int)Math.Floor(free * cumulative / weight + 0.5);
                    slices[i].Length = boundary - distributed;
                    distributed = boundary;
                }
                slices[i].Offset = cursor;
                cursor += slices[i].Length + gap;
            }
            // Prefer a consistent gutter when two otherwise comparable plans are available.
            return (count - 1) * (1.0 - (gap + 1.0) / (requested + 1.0));
        }

        struct Window
        {
            public double X, Y, Aspect, Area;
            public Size Min;
        }

        sealed class Planner
        {
            readonly Rectangle screen;
            readonly Window[] items;
            readonly int n, gap, preferredWidth, preferredHeight;
            readonly int[] counts, order, sorted;
            readonly Slice[] lanes, cells;
            readonly Rectangle[] candidate;
            double bestCost = double.PositiveInfinity;
            public readonly Rectangle[] Best;

            public Planner(Rectangle screen, Rectangle[] windows, int active, int gap, int dpi, Size[] minimum)
            {
                this.screen = screen;
                this.gap = gap;
                n = windows.Length;
                preferredWidth = (int)Math.Round(320.0 * (dpi > 0 ? dpi : 96) / 96);
                preferredHeight = (int)Math.Round(200.0 * (dpi > 0 ? dpi : 96) / 96);
                counts = new int[n];
                order = new int[n];
                sorted = new int[n];
                lanes = new Slice[n];
                cells = new Slice[n];
                candidate = new Rectangle[n];
                Best = new Rectangle[n];
                items = new Window[n];
                double mean = 0, total = 0;
                foreach (var rect in windows) mean += Math.Max(1.0, (double)rect.Width * rect.Height) / n;
                for (int i = 0; i < n; ++i)
                {
                    Rectangle rect = windows[i];
                    double area = Math.Max(1.0, (double)rect.Width * rect.Height);
                    // A maximized app still leaves useful room for small companions.
                    double size = Math.Min(1.55, Math.Max(0.65, Math.Pow(area / mean, 0.35)));
                    if (i == active) size = Math.Max(1.2, size * 1.5);
                    items[i] = new Window {
                        X = Math.Max(0, Math.Min(1, (rect.X - screen.X + rect.Width * 0.5) / screen.Width)),
                        Y = Math.Max(0, Math.Min(1, (rect.Y - screen.Y + rect.Height * 0.5) / screen.Height)),
                        Aspect = Math.Min(2.4, Math.Max(0.5, (double)rect.Width / Math.Max(1, rect.Height))),
                        Min = minimum == null ? Size.Empty : minimum[i],
                        Area = size
                    };
                    total += size;
                }
                for (int i = 0; i < n; ++i) items[i].Area *= (double)screen.Width * screen.Height / total;
            }

            int Compare(int a, int b, bool horizontal)
            {
                int result = horizontal ? items[a].X.CompareTo(items[b].X) : items[a].Y.CompareTo(items[b].Y);
                return result != 0 ? result : a.CompareTo(b);
            }

            public void Search(bool columns)
            {
                int across = columns ? screen.Width : screen.Height;
                for (int i = 0; i < n; ++i) sorted[i] = i;
                Array.Sort(sorted, (a, b) => Compare(a, b, columns));
                var withinLane = Comparer<int>.Create((a, b) => Compare(a, b, !columns));

                // Balanced bands (including ragged counts for odd n) and a full-span lead pane
                // on either edge or in the middle. Evaluate both rows and columns.
                for (int k = 1; k <= Math.Min(n, across); ++k)
                {
                    TryBands(k, columns, withinLane, -1, true);
                    if (n % k != 0) TryBands(k, columns, withinLane, -1, false);
                    if (k >= 2 && k <= 3 && n >= 2 * k)
                        for (int lead = 0; lead < k; ++lead) TryBands(k, columns, withinLane, lead, false);
                }
            }

            void TryBands(int k, bool columns, IComparer<int> withinLane, int lead, bool extraAtEnd)
            {
                int reserved = lead >= 0 ? 1 : 0;
                int groups = k - reserved, rest = n - reserved;
                if ((rest + groups - 1) / groups > (columns ? screen.Height : screen.Width)) return;
                sorted.CopyTo(order, 0);
                int start = 0, extra = rest % groups;
                for (int j = 0; j < k; ++j)
                {
                    int rank = extraAtEnd ? k - 1 - j : j - (j > lead ? reserved : 0);
                    counts[j] = j == lead ? 1 : rest / groups + (rank < extra ? 1 : 0);
                    Array.Sort(order, start, counts[j], withinLane);
                    start += counts[j];
                }
                double cost = Evaluate(k, columns);
                // Pair exchanges can move a tall chat into a narrow column or make room
                // for a wide editor. Bound the search on crowded desktops.
                if (n > 16) return;
                for (int a = 0; a < n; ++a)
                for (int b = a + 1; b < n; ++b)
                {
                    Swap(a, b);
                    double next = Evaluate(k, columns);
                    if (next + 1e-9 < cost) cost = next;
                    else Swap(a, b);
                }
            }

            void Swap(int a, int b)
            {
                int previous = order[a];
                order[a] = order[b];
                order[b] = previous;
            }

            static double Square(double x) { return x * x; }

            double Evaluate(int k, bool columns)
            {
                double cost = 0;
                int index = 0;
                for (int j = 0; j < k; ++j)
                {
                    double area = 0, inverseAspect = 0;
                    int minimum = 1;
                    for (int i = 0; i < counts[j]; ++i, ++index)
                    {
                        Window window = items[order[index]];
                        double ratio = columns ? 1 / window.Aspect : window.Aspect;
                        minimum = Math.Max(minimum, columns ? window.Min.Width : window.Min.Height);
                        area += window.Area;
                        inverseAspect += ratio;
                        cells[index].Weight = Math.Sqrt(window.Area * ratio);
                        cells[index].Minimum = Math.Max(1, columns ? window.Min.Height : window.Min.Width);
                    }
                    // For a column of width w, its ideal total area is w^2 * sum(height/width).
                    lanes[j].Weight = Math.Sqrt(area / inverseAspect);
                    lanes[j].Minimum = minimum;
                    cost += Divide(cells, index - counts[j], counts[j], columns ? screen.Height : screen.Width, gap,
                        columns ? preferredHeight : preferredWidth);
                }
                cost += Divide(lanes, 0, k, columns ? screen.Width : screen.Height, gap,
                    columns ? preferredWidth : preferredHeight);
                index = 0;
                for (int j = 0; j < k; ++j)
                for (int i = 0; i < counts[j]; ++i, ++index)
                {
                    Slice x = columns ? lanes[j] : cells[index], y = columns ? cells[index] : lanes[j];
                    int id = order[index];
                    Window window = items[id];
                    candidate[id] = new Rectangle(screen.X + x.Offset, screen.Y + y.Offset, x.Length, y.Length);
                    double dx = (x.Offset + x.Length * 0.5) / screen.Width - window.X;
                    double dy = (y.Offset + y.Length * 0.5) / screen.Height - window.Y;
                    cost += 2 * (Square(dx) + Square(dy))
                        + Square(Math.Log(x.Length / (y.Length * window.Aspect)))
                        + 1.4 * Square(Math.Log((double)x.Length * y.Length / window.Area))
                        + 8 * (Square(Math.Max(0, 1 - (double)x.Length / preferredWidth))
                             + Square(Math.Max(0, 1 - (double)y.Length / preferredHeight)));
                    if (x.Length < window.Min.Width || y.Length < window.Min.Height)
                    {
                        // If all arrangements conflict, minimize the overlap from expanding a tile
                        // to the application's minimum size.
                        double expandedArea = (double)Math.Max(x.Length, window.Min.Width) *
                            Math.Max(y.Length, window.Min.Height);
                        cost += 1000 + 10000 * (1 - (double)x.Length * y.Length / expandedArea);
                    }
                }
                if (cost + 1e-9 < bestCost)
                {
                    bestCost = cost;
                    candidate.CopyTo(Best, 0);
                }
                return cost;
            }
        }

        public static WorkspacePlan PlanWorkspace(
            DisplayArea[] displays,
            WindowItem[] windows,
            bool focusMode,
            bool allowCrossScreen,
            LayoutPreference[] preferences)
        {
            if (windows == null || windows.Length == 0)
            {
                return new WorkspacePlan
                {
                    PrimaryScene = SceneKind.AdaptiveGrid,
                    SceneLabel = GetSceneLabel(SceneKind.AdaptiveGrid),
                    TargetDisplay = new int[0],
                    TargetBounds = new Rectangle[0],
                    StashMinimize = new bool[0],
                    ArrangedCount = 0,
                    StashedCount = 0,
                    OverflowedCount = 0
                };
            }
            if (displays == null || displays.Length == 0)
                throw new ArgumentException("displays");

            int displayCount = displays.Length;
            for (int d = 0; d < displayCount; ++d)
            {
                if (displays[d] == null) throw new ArgumentException("displays");
                if (displays[d].WorkArea.Width <= 0 || displays[d].WorkArea.Height <= 0)
                    throw new ArgumentOutOfRangeException("displays");
            }

            int n = windows.Length;
            int[] targetDisplay = new int[n];
            Rectangle[] targetBounds = new Rectangle[n];
            bool[] stash = new bool[n];
            int[] initialSlot = new int[n];
            int[] assignedSlot = new int[n];
            double[] scores = new double[n];
            bool[] ambientStashed = new bool[n];

            bool hasAnyForeground = false;
            for (int i = 0; i < n; ++i)
            {
                if (windows[i] == null) throw new ArgumentException("windows");
                if (windows[i].IsForeground) hasAnyForeground = true;
            }

            for (int i = 0; i < n; ++i)
            {
                WindowItem w = windows[i];
                targetDisplay[i] = w.DisplayIndex;
                targetBounds[i] = w.Bounds;
                int slot = MatchDisplaySlot(displays, w.DisplayIndex);
                initialSlot[i] = slot;
                assignedSlot[i] = slot;

                if (focusMode && !w.IsForeground && w.Role == WindowRole.AmbientUtility && w.PinnedBoost < 0.6)
                {
                    ambientStashed[i] = true;
                    stash[i] = true;
                    scores[i] = -1.0;
                }
                else
                {
                    scores[i] = ComputeWindowScore(w, hasAnyForeground);
                }
            }

            int focusSlot = SelectFocusDisplay(displays, windows, assignedSlot, ambientStashed, scores);

            // Track which windows moved across displays.
            int overflowedCount = 0;
            if (allowCrossScreen && displayCount > 1)
            {
                overflowedCount = ApplyCrossScreenOverflow(
                    displays, windows, assignedSlot, targetDisplay, ambientStashed, scores, focusMode, focusSlot);
            }

            // Per-display active lists and focus-mode cap.
            List<int>[] perDisplay = new List<int>[displayCount];
            for (int d = 0; d < displayCount; ++d) perDisplay[d] = new List<int>();
            for (int i = 0; i < n; ++i)
            {
                if (!ambientStashed[i]) perDisplay[assignedSlot[i]].Add(i);
            }

            int nonEmptyDisplays = 0;
            for (int d = 0; d < displayCount; ++d)
            {
                if (perDisplay[d].Count > 0) nonEmptyDisplays++;
            }

            Comparison<int> priorityCompare = delegate(int a, int b)
            {
                WindowItem wa = windows[a];
                WindowItem wb = windows[b];
                if (wa.IsForeground != wb.IsForeground) return wa.IsForeground ? -1 : 1;
                int sc = scores[b].CompareTo(scores[a]);
                if (sc != 0) return sc;
                int zc = wa.ZOrder.CompareTo(wb.ZOrder);
                if (zc != 0) return zc;
                return a.CompareTo(b);
            };

            List<int>[] activeByDisplay = new List<int>[displayCount];
            for (int d = 0; d < displayCount; ++d)
            {
                List<int> list = perDisplay[d];
                list.Sort(priorityCompare);
                List<int> active = new List<int>();
                if (!focusMode)
                {
                    active.AddRange(list);
                }
                else
                {
                    for (int k = 0; k < list.Count; ++k)
                    {
                        int idx = list[k];
                        if (scores[idx] >= FocusActiveThreshold)
                        {
                            if (active.Count < FocusMaxPerDisplay) active.Add(idx);
                            else stash[idx] = true;
                        }
                        else
                        {
                            stash[idx] = true;
                        }
                    }
                    if (active.Count == 0 && nonEmptyDisplays == 1 && list.Count > 0)
                    {
                        int keep = Math.Min(2, list.Count);
                        for (int k = 0; k < keep; ++k)
                        {
                            int idx = list[k];
                            stash[idx] = false;
                            active.Add(idx);
                        }
                    }
                }
                activeByDisplay[d] = active;
            }

            // Guarantee stashed windows retain their original display and bounds.
            int arrangedCount = 0;
            int stashedCount = 0;
            for (int i = 0; i < n; ++i)
            {
                if (stash[i])
                {
                    if (assignedSlot[i] != initialSlot[i] && overflowedCount > 0) overflowedCount--;
                    assignedSlot[i] = initialSlot[i];
                    targetDisplay[i] = windows[i].DisplayIndex;
                    targetBounds[i] = windows[i].Bounds;
                    stashedCount++;
                }
                else
                {
                    targetDisplay[i] = displays[assignedSlot[i]].Index;
                    arrangedCount++;
                }
            }

            Dictionary<string, LayoutPreference> prefMap = BuildPreferenceMap(preferences);

            SceneKind primaryScene = SceneKind.AdaptiveGrid;
            for (int d = 0; d < displayCount; ++d)
            {
                List<int> active = activeByDisplay[d];
                if (active.Count == 0) continue;
                SceneKind scene = ArrangeDisplay(displays[d], windows, active, targetBounds, prefMap);
                if (d == focusSlot) primaryScene = scene;
            }

            // If focusSlot ended up empty (e.g. only stashed windows), pick scene from first active display.
            if (activeByDisplay[focusSlot].Count == 0)
            {
                for (int d = 0; d < displayCount; ++d)
                {
                    if (activeByDisplay[d].Count > 0)
                    {
                        primaryScene = DetectScene(windows, activeByDisplay[d]);
                        break;
                    }
                }
            }

            return new WorkspacePlan
            {
                PrimaryScene = primaryScene,
                SceneLabel = GetSceneLabel(primaryScene),
                TargetDisplay = targetDisplay,
                TargetBounds = targetBounds,
                StashMinimize = stash,
                ArrangedCount = arrangedCount,
                StashedCount = stashedCount,
                OverflowedCount = overflowedCount
            };
        }

        static int MatchDisplaySlot(DisplayArea[] displays, int displayIndex)
        {
            for (int d = 0; d < displays.Length; ++d)
            {
                if (displays[d].Index == displayIndex) return d;
            }
            return 0;
        }

        static double ComputeWindowScore(WindowItem w, bool hasAnyForeground)
        {
            double baseScore;
            if (w.IsForeground || (!hasAnyForeground && w.ZOrder == 0))
            {
                baseScore = 100.0;
            }
            else if (!double.IsNaN(w.SecondsSinceActive) && w.SecondsSinceActive >= 0.0)
            {
                double s = w.SecondsSinceActive;
                if (s <= 300.0)
                    baseScore = 75.0 - 0.08 * s;
                else if (s <= 600.0)
                    baseScore = 51.0 - 0.07 * (s - 300.0);
                else
                    baseScore = Math.Max(5.0, 20.0 - 0.01 * (s - 600.0));
            }
            else
            {
                int z = w.ZOrder;
                if (z <= 0) baseScore = 95.0;
                else if (z == 1) baseScore = 72.0;
                else if (z == 2) baseScore = 58.0;
                else if (z == 3) baseScore = 42.0;
                else baseScore = Math.Max(10.0, 25.0 - 4.0 * (z - 4));
            }

            double affinity = Math.Min(25.0, Math.Max(0, w.SwitchAffinity) * 6.0);
            double pinned = Math.Max(0.0, w.PinnedBoost) * 35.0;
            double roleBoost = (w.Role == WindowRole.Primary || w.Role == WindowRole.Reference || w.Role == WindowRole.Console)
                ? 6.0 : 0.0;
            return baseScore + affinity + pinned + roleBoost;
        }

        static int SelectFocusDisplay(
            DisplayArea[] displays,
            WindowItem[] windows,
            int[] assignedSlot,
            bool[] ambientStashed,
            double[] scores)
        {
            for (int d = 0; d < displays.Length; ++d)
            {
                if (displays[d].IsPrimaryFocus) return d;
            }

            int bestFg = -1;
            int bestAny = -1;
            for (int i = 0; i < windows.Length; ++i)
            {
                if (ambientStashed[i]) continue;
                if (windows[i].IsForeground)
                {
                    if (bestFg < 0 || scores[i] > scores[bestFg]) bestFg = i;
                }
                if (bestAny < 0 || scores[i] > scores[bestAny]) bestAny = i;
            }
            if (bestFg >= 0) return assignedSlot[bestFg];
            if (bestAny >= 0) return assignedSlot[bestAny];
            return 0;
        }

        static bool IsOverflowSecondaryRole(WindowRole role)
        {
            return role == WindowRole.Reference || role == WindowRole.Console || role == WindowRole.SidecarIM;
        }

        static bool IsFocusCrowded(WindowItem[] windows, List<int> active)
        {
            if (active.Count >= 4) return true;
            if (active.Count == 3)
            {
                bool hasPrimary = false;
                bool hasSecondary = false;
                for (int k = 0; k < active.Count; ++k)
                {
                    WindowRole r = windows[active[k]].Role;
                    if (r == WindowRole.Primary) hasPrimary = true;
                    else if (IsOverflowSecondaryRole(r)) hasSecondary = true;
                }
                return hasPrimary && hasSecondary;
            }
            return false;
        }

        static bool IsDisplayIdle(WindowItem[] windows, List<int> active)
        {
            if (active.Count == 0) return true;
            if (active.Count == 1)
            {
                WindowRole r = windows[active[0]].Role;
                return r == WindowRole.SidecarIM || r == WindowRole.AmbientUtility;
            }
            return false;
        }

        static int ApplyCrossScreenOverflow(
            DisplayArea[] displays,
            WindowItem[] windows,
            int[] assignedSlot,
            int[] targetDisplay,
            bool[] ambientStashed,
            double[] scores,
            bool focusMode,
            int focusSlot)
        {
            int displayCount = displays.Length;
            List<int>[] candidates = new List<int>[displayCount];
            for (int d = 0; d < displayCount; ++d) candidates[d] = new List<int>();
            for (int i = 0; i < windows.Length; ++i)
            {
                if (ambientStashed[i]) continue;
                if (!focusMode || scores[i] >= FocusActiveThreshold)
                    candidates[assignedSlot[i]].Add(i);
            }

            Comparison<int> moveOrder = delegate(int a, int b)
            {
                WindowItem wa = windows[a];
                WindowItem wb = windows[b];
                if (wa.IsForeground != wb.IsForeground) return wa.IsForeground ? 1 : -1;
                bool pa = wa.Role == WindowRole.Primary;
                bool pb = wb.Role == WindowRole.Primary;
                if (pa != pb) return pa ? 1 : -1;
                int sc = scores[a].CompareTo(scores[b]);
                if (sc != 0) return sc;
                int ra = RoleMovePriority(wa.Role);
                int rb = RoleMovePriority(wb.Role);
                if (ra != rb) return ra.CompareTo(rb);
                return b.CompareTo(a);
            };

            int moved = 0;
            if (focusMode)
            {
                List<int> focusList = candidates[focusSlot];
                if (!IsFocusCrowded(windows, focusList)) return 0;

                int idleSlot = -1;
                for (int d = 0; d < displayCount; ++d)
                {
                    if (d == focusSlot) continue;
                    if (candidates[d].Count == 0)
                    {
                        idleSlot = d;
                        break;
                    }
                    if (idleSlot < 0 && IsDisplayIdle(windows, candidates[d])) idleSlot = d;
                }
                if (idleSlot < 0) return 0;

                List<int> movable = new List<int>();
                for (int k = 0; k < focusList.Count; ++k)
                {
                    int idx = focusList[k];
                    WindowItem w = windows[idx];
                    if (!w.IsForeground && w.Role != WindowRole.Primary)
                        movable.Add(idx);
                }
                if (movable.Count == 0) return 0;
                movable.Sort(moveOrder);

                int targetMove = focusList.Count >= 5 ? 2 : 1;
                int maxMove = Math.Min(2, movable.Count);
                if (targetMove > maxMove) targetMove = maxMove;

                for (int m = 0; m < targetMove; ++m)
                {
                    int idx = movable[m];
                    focusList.Remove(idx);
                    candidates[idleSlot].Add(idx);
                    assignedSlot[idx] = idleSlot;
                    targetDisplay[idx] = displays[idleSlot].Index;
                    moved++;
                }

                // Preserve idempotence: if moving 1 SidecarIM/AmbientUtility into an empty
                // display left focus crowded and target still idle, overflow a 2nd secondary.
                if (moved == 1 && movable.Count >= 2 &&
                    IsFocusCrowded(windows, focusList) &&
                    IsDisplayIdle(windows, candidates[idleSlot]))
                {
                    int idx = movable[1];
                    focusList.Remove(idx);
                    candidates[idleSlot].Add(idx);
                    assignedSlot[idx] = idleSlot;
                    targetDisplay[idx] = displays[idleSlot].Index;
                    moved++;
                }
            }
            else
            {
                // Non-focus mode: overflow 1-2 secondaries only when a display has >= 5 windows
                // and another display has 0 windows.
                for (int s = 0; s < displayCount; ++s)
                {
                    int src = (focusSlot + s) % displayCount;
                    List<int> srcList = candidates[src];
                    if (srcList.Count < 5) continue;

                    int emptySlot = -1;
                    for (int d = 0; d < displayCount; ++d)
                    {
                        if (d != src && candidates[d].Count == 0)
                        {
                            emptySlot = d;
                            break;
                        }
                    }
                    if (emptySlot < 0) break;

                    List<int> movable = new List<int>();
                    for (int k = 0; k < srcList.Count; ++k)
                    {
                        int idx = srcList[k];
                        WindowItem w = windows[idx];
                        if (!w.IsForeground && w.Role != WindowRole.Primary)
                            movable.Add(idx);
                    }
                    if (movable.Count == 0) continue;
                    movable.Sort(moveOrder);

                    int countToMove = Math.Min(2, Math.Min(movable.Count, srcList.Count - 3));
                    if (countToMove < 1) countToMove = 1;
                    for (int m = 0; m < countToMove; ++m)
                    {
                        int idx = movable[m];
                        srcList.Remove(idx);
                        candidates[emptySlot].Add(idx);
                        assignedSlot[idx] = emptySlot;
                        targetDisplay[idx] = displays[emptySlot].Index;
                        moved++;
                    }
                }
            }

            return moved;
        }

        static int RoleMovePriority(WindowRole role)
        {
            switch (role)
            {
                case WindowRole.AmbientUtility: return 0;
                case WindowRole.General: return 1;
                case WindowRole.SidecarIM: return 2;
                case WindowRole.Console: return 3;
                case WindowRole.Reference: return 4;
                default: return 5;
            }
        }

        static Dictionary<string, LayoutPreference> BuildPreferenceMap(LayoutPreference[] preferences)
        {
            Dictionary<string, LayoutPreference> map = new Dictionary<string, LayoutPreference>(StringComparer.OrdinalIgnoreCase);
            if (preferences == null) return map;
            for (int i = 0; i < preferences.Length; ++i)
            {
                LayoutPreference p = preferences[i];
                if (p == null || string.IsNullOrEmpty(p.Key) || double.IsNaN(p.Confidence) || p.Confidence < MinPrefConfidence)
                    continue;
                LayoutPreference existing;
                if (!map.TryGetValue(p.Key, out existing) || p.Confidence > existing.Confidence)
                    map[p.Key] = p;
            }
            return map;
        }

        static bool TryLookupPairPreference(
            Dictionary<string, LayoutPreference> prefMap,
            string prefix,
            string keyA,
            string keyB,
            out int side,
            out double ratio)
        {
            side = 0;
            ratio = double.NaN;
            if (prefMap.Count == 0 || string.IsNullOrEmpty(keyA) || string.IsNullOrEmpty(keyB))
                return false;

            LayoutPreference p;
            string direct = prefix + keyA + "|" + keyB;
            if (prefMap.TryGetValue(direct, out p))
            {
                side = p.PreferredSide < 0 ? -1 : (p.PreferredSide > 0 ? 1 : 0);
                if (!double.IsNaN(p.SplitRatio) && p.SplitRatio >= MinPairRatio && p.SplitRatio <= MaxPairRatio)
                    ratio = p.SplitRatio;
                return true;
            }

            string reverse = prefix + keyB + "|" + keyA;
            if (prefMap.TryGetValue(reverse, out p))
            {
                side = p.PreferredSide < 0 ? 1 : (p.PreferredSide > 0 ? -1 : 0);
                if (!double.IsNaN(p.SplitRatio) && p.SplitRatio >= MinPairRatio && p.SplitRatio <= MaxPairRatio)
                    ratio = 1.0 - p.SplitRatio;
                return true;
            }

            return false;
        }

        static bool TryLookupImPreference(
            Dictionary<string, LayoutPreference> prefMap,
            string imAppKey,
            out int imSide,
            out double imRatio)
        {
            imSide = 0;
            imRatio = double.NaN;
            if (prefMap.Count == 0 || string.IsNullOrEmpty(imAppKey))
                return false;

            LayoutPreference p;
            if (!prefMap.TryGetValue("im:" + imAppKey, out p))
                return false;

            imSide = p.PreferredSide < 0 ? -1 : (p.PreferredSide > 0 ? 1 : 0);
            if (!double.IsNaN(p.SplitRatio) && p.SplitRatio >= MinImRatio && p.SplitRatio <= MaxImRatio)
                imRatio = p.SplitRatio;
            return true;
        }

        // Resolve side and ratio for (first, second) using app: -> im: -> role: precedence.
        // Returns true in primaryFirst if first should occupy left (or top on portrait).
        static void ResolvePairPreference(
            Dictionary<string, LayoutPreference> prefMap,
            WindowItem first,
            WindowItem second,
            bool secondIsIm,
            out int sideForFirst,
            out double ratioForFirst,
            out double imRatioOverride)
        {
            sideForFirst = 0;
            ratioForFirst = double.NaN;
            imRatioOverride = double.NaN;

            int s;
            double r;
            if (TryLookupPairPreference(prefMap, "app:", first.AppKey, second.AppKey, out s, out r))
            {
                if (s != 0) sideForFirst = s;
                if (!double.IsNaN(r)) ratioForFirst = r;
            }

            if (secondIsIm)
            {
                int imSide;
                double imRatio;
                if (TryLookupImPreference(prefMap, second.AppKey, out imSide, out imRatio))
                {
                    if (sideForFirst == 0)
                        sideForFirst = imSide < 0 ? 1 : -1;
                    if (double.IsNaN(ratioForFirst) && !double.IsNaN(imRatio))
                        imRatioOverride = imRatio;
                }
            }

            if (TryLookupPairPreference(prefMap, "role:", first.Role.ToString(), second.Role.ToString(), out s, out r))
            {
                if (sideForFirst == 0 && s != 0) sideForFirst = s;
                if (double.IsNaN(ratioForFirst) && !double.IsNaN(r)) ratioForFirst = r;
            }
        }

        static bool ChooseFirstBeforeSecond(Rectangle work, Rectangle a, Rectangle b, bool vertical, int sideForFirst)
        {
            if (sideForFirst < 0) return true;
            if (sideForFirst > 0) return false;

            if (vertical)
            {
                bool bothTall = a.Height >= work.Height * MaximizedWidthFraction &&
                                b.Height >= work.Height * MaximizedWidthFraction;
                double cyA = a.Y + a.Height * 0.5;
                double cyB = b.Y + b.Height * 0.5;
                bool overlapping = Math.Abs(cyA - cyB) < work.Height * OverlapCenterFraction;
                if (bothTall || overlapping) return true;
                return cyA <= cyB;
            }
            else
            {
                bool bothWide = a.Width >= work.Width * MaximizedWidthFraction &&
                                b.Width >= work.Width * MaximizedWidthFraction;
                double cxA = a.X + a.Width * 0.5;
                double cxB = b.X + b.Width * 0.5;
                bool overlapping = Math.Abs(cxA - cxB) < work.Width * OverlapCenterFraction;
                if (bothWide || overlapping) return true;
                return cxA <= cxB;
            }
        }

        static bool ChooseFirstBeforeBounds(Rectangle work, Rectangle a, Rectangle bCenterRect, bool vertical, int sideForFirst)
        {
            if (sideForFirst < 0) return true;
            if (sideForFirst > 0) return false;

            if (vertical)
            {
                bool bothTall = a.Height >= work.Height * MaximizedWidthFraction &&
                                bCenterRect.Height >= work.Height * MaximizedWidthFraction;
                double cyA = a.Y + a.Height * 0.5;
                double cyB = bCenterRect.Y + bCenterRect.Height * 0.5;
                if (bothTall || Math.Abs(cyA - cyB) < work.Height * OverlapCenterFraction) return true;
                return cyA <= cyB;
            }
            else
            {
                bool bothWide = a.Width >= work.Width * MaximizedWidthFraction &&
                                bCenterRect.Width >= work.Width * MaximizedWidthFraction;
                double cxA = a.X + a.Width * 0.5;
                double cxB = bCenterRect.X + bCenterRect.Width * 0.5;
                if (bothWide || Math.Abs(cxA - cxB) < work.Width * OverlapCenterFraction) return true;
                return cxA <= cxB;
            }
        }

        static void SplitSlices(int length, int gap, double[] weights, int[] mins, out int[] offsets, out int[] lengths)
        {
            int count = weights.Length;
            Slice[] slices = new Slice[count];
            for (int i = 0; i < count; ++i)
            {
                slices[i].Weight = Math.Max(0.0001, weights[i]);
                slices[i].Minimum = Math.Max(1, mins[i]);
            }
            Divide(slices, 0, count, length, Math.Max(0, gap), 1);
            offsets = new int[count];
            lengths = new int[count];
            for (int i = 0; i < count; ++i)
            {
                offsets[i] = slices[i].Offset;
                lengths[i] = slices[i].Length;
            }
        }

        static void SplitRectTwo(
            Rectangle area,
            int gap,
            bool vertical,
            double weightFirst,
            double weightSecond,
            int minFirst,
            int minSecond,
            out Rectangle first,
            out Rectangle second)
        {
            int[] offsets;
            int[] lengths;
            SplitSlices(
                vertical ? area.Height : area.Width,
                gap,
                new double[] { weightFirst, weightSecond },
                new int[] { minFirst, minSecond },
                out offsets,
                out lengths);
            if (vertical)
            {
                first = new Rectangle(area.X, area.Y + offsets[0], area.Width, lengths[0]);
                second = new Rectangle(area.X, area.Y + offsets[1], area.Width, lengths[1]);
            }
            else
            {
                first = new Rectangle(area.X + offsets[0], area.Y, lengths[0], area.Height);
                second = new Rectangle(area.X + offsets[1], area.Y, lengths[1], area.Height);
            }
        }

        static Rectangle[] SplitRectMany(Rectangle area, int gap, bool vertical, double[] weights, int[] mins)
        {
            int[] offsets;
            int[] lengths;
            SplitSlices(vertical ? area.Height : area.Width, gap, weights, mins, out offsets, out lengths);
            Rectangle[] rects = new Rectangle[weights.Length];
            for (int i = 0; i < weights.Length; ++i)
            {
                rects[i] = vertical
                    ? new Rectangle(area.X, area.Y + offsets[i], area.Width, lengths[i])
                    : new Rectangle(area.X + offsets[i], area.Y, lengths[i], area.Height);
            }
            return rects;
        }

        static Rectangle UnionBounds(WindowItem[] windows, List<int> indices)
        {
            Rectangle u = windows[indices[0]].Bounds;
            for (int k = 1; k < indices.Count; ++k)
                u = Rectangle.Union(u, windows[indices[k]].Bounds);
            return u;
        }

        static SceneKind DetectScene(WindowItem[] windows, List<int> active)
        {
            int count = active.Count;
            if (count <= 0) return SceneKind.AdaptiveGrid;
            if (count == 1) return SceneKind.SingleFocus;

            int primaryIdx = -1;
            int writingIdx = -1;
            int paperIdx = -1;
            int paperCount = 0;
            int aiIdx = -1;
            int consoleIdx = -1;
            int imCount = 0;
            int nonImCount = 0;
            int nonImIdx = -1;
            bool hasDevRef = false;

            for (int k = 0; k < count; ++k)
            {
                int idx = active[k];
                WindowItem w = windows[idx];
                if (w.Role == WindowRole.Primary && primaryIdx < 0) primaryIdx = idx;
                if (w.IsWritingSurface && writingIdx < 0) writingIdx = idx;
                if (w.RefKind == ReferenceKind.PaperOrReading)
                {
                    paperCount++;
                    if (paperIdx < 0) paperIdx = idx;
                }
                if (w.RefKind == ReferenceKind.AiCompanion && aiIdx < 0) aiIdx = idx;
                if (w.Role == WindowRole.Console && consoleIdx < 0) consoleIdx = idx;
                if (w.Role == WindowRole.SidecarIM) imCount++;
                else
                {
                    nonImCount++;
                    if (nonImIdx < 0) nonImIdx = idx;
                }
            }

            if (imCount >= 1 && nonImCount == 1 && windows[nonImIdx].Role != WindowRole.AmbientUtility)
                return SceneKind.SidecarChat;

            if (count == 2 && paperCount == 1)
            {
                int peerIdx = active[0] == paperIdx ? active[1] : active[0];
                if (windows[peerIdx].IsWritingSurface || windows[peerIdx].Role == WindowRole.Primary)
                    return SceneKind.LiteratureWriting;
            }

            if (primaryIdx >= 0 && aiIdx >= 0 && aiIdx != primaryIdx)
            {
                if (count == 2) return SceneKind.AiPairing;
                if (count == 3 && consoleIdx >= 0 && consoleIdx != primaryIdx && consoleIdx != aiIdx)
                    return SceneKind.AiPairing;
            }

            if (primaryIdx >= 0 && count >= 2 && count <= 4)
            {
                for (int k = 0; k < count; ++k)
                {
                    int idx = active[k];
                    if (idx == primaryIdx) continue;
                    WindowItem w = windows[idx];
                    if (w.RefKind == ReferenceKind.DevPreview || w.Role == WindowRole.Console || w.Role == WindowRole.Reference)
                    {
                        hasDevRef = true;
                        break;
                    }
                }
                if (hasDevRef) return SceneKind.DevDebugging;
            }

            return SceneKind.AdaptiveGrid;
        }

        static SceneKind ArrangeDisplay(
            DisplayArea display,
            WindowItem[] windows,
            List<int> active,
            Rectangle[] targetBounds,
            Dictionary<string, LayoutPreference> prefMap)
        {
            Rectangle work = display.WorkArea;
            int gap = Math.Max(0, display.Gap);
            int dpi = display.Dpi > 0 ? display.Dpi : 96;
            bool portrait = work.Height > work.Width * PortraitAspectThreshold;
            SceneKind scene = DetectScene(windows, active);

            if (scene == SceneKind.SingleFocus)
            {
                targetBounds[active[0]] = work;
                return scene;
            }

            if (scene == SceneKind.SidecarChat)
            {
                int coreIdx = -1;
                List<int> imIndices = new List<int>();
                for (int k = 0; k < active.Count; ++k)
                {
                    int idx = active[k];
                    if (windows[idx].Role == WindowRole.SidecarIM) imIndices.Add(idx);
                    else coreIdx = idx;
                }
                WindowItem core = windows[coreIdx];
                WindowItem leadIm = windows[imIndices[0]];
                int imMinW = 1;
                for (int k = 0; k < imIndices.Count; ++k)
                    imMinW = Math.Max(imMinW, windows[imIndices[k]].Minimum.Width);

                int sideForCore;
                double ratioForCore;
                double imRatioOverride;
                ResolvePairPreference(prefMap, core, leadIm, true, out sideForCore, out ratioForCore, out imRatioOverride);

                double targetRailPx = Math.Round(ImRailDip * dpi / 96.0);
                if (!double.IsNaN(ratioForCore))
                    targetRailPx = Math.Round(work.Width * (1.0 - ratioForCore));
                else if (!double.IsNaN(imRatioOverride))
                    targetRailPx = Math.Round(work.Width * imRatioOverride);

                int maxRail = Math.Max(1, (int)Math.Round(work.Width * MaxImRatio));
                int railW = Math.Max(imMinW, Math.Min(maxRail, (int)targetRailPx));
                int free = Math.Max(2, work.Width - (work.Width >= imMinW + Math.Max(1, core.Minimum.Width) + gap ? gap : 0));
                int coreWeight = Math.Max(1, free - railW);

                Rectangle imBounds = UnionBounds(windows, imIndices);
                bool coreOnLeft = ChooseFirstBeforeBounds(work, core.Bounds, imBounds, false, sideForCore);

                Rectangle coreRect;
                Rectangle railRect;
                if (coreOnLeft)
                {
                    SplitRectTwo(work, gap, false, coreWeight, railW, core.Minimum.Width, imMinW, out coreRect, out railRect);
                }
                else
                {
                    SplitRectTwo(work, gap, false, railW, coreWeight, imMinW, core.Minimum.Width, out railRect, out coreRect);
                }

                targetBounds[coreIdx] = coreRect;
                if (imIndices.Count == 1)
                {
                    targetBounds[imIndices[0]] = railRect;
                }
                else
                {
                    double[] imWeights = new double[imIndices.Count];
                    int[] imMins = new int[imIndices.Count];
                    for (int k = 0; k < imIndices.Count; ++k)
                    {
                        imWeights[k] = 1.0;
                        imMins[k] = Math.Max(1, windows[imIndices[k]].Minimum.Height);
                    }
                    Rectangle[] imRects = SplitRectMany(railRect, gap, true, imWeights, imMins);
                    for (int k = 0; k < imIndices.Count; ++k)
                        targetBounds[imIndices[k]] = imRects[k];
                }
                return scene;
            }

            if (scene == SceneKind.LiteratureWriting)
            {
                int paperIdx = windows[active[0]].RefKind == ReferenceKind.PaperOrReading ? active[0] : active[1];
                int writeIdx = active[0] == paperIdx ? active[1] : active[0];
                ArrangeTwoPane(work, gap, portrait, windows[writeIdx], windows[paperIdx], writeIdx, paperIdx,
                    0.52, prefMap, targetBounds);
                return scene;
            }

            if (scene == SceneKind.AiPairing)
            {
                int primaryIdx = FindRoleIndex(windows, active, WindowRole.Primary);
                int aiIdx = -1;
                int consoleIdx = -1;
                for (int k = 0; k < active.Count; ++k)
                {
                    int idx = active[k];
                    if (idx == primaryIdx) continue;
                    if (windows[idx].RefKind == ReferenceKind.AiCompanion && aiIdx < 0) aiIdx = idx;
                    else if (windows[idx].Role == WindowRole.Console && consoleIdx < 0) consoleIdx = idx;
                }
                if (active.Count == 2)
                {
                    ArrangeTwoPane(work, gap, portrait, windows[primaryIdx], windows[aiIdx], primaryIdx, aiIdx,
                        0.58, prefMap, targetBounds);
                }
                else
                {
                    ArrangeThreePane(work, gap, portrait, windows, primaryIdx, aiIdx, consoleIdx,
                        portrait ? 0.52 : 0.58, 0.64, true, prefMap, targetBounds);
                }
                return scene;
            }

            if (scene == SceneKind.DevDebugging)
            {
                int primaryIdx = FindRoleIndex(windows, active, WindowRole.Primary);
                List<int> secs = new List<int>();
                for (int k = 0; k < active.Count; ++k)
                {
                    if (active[k] != primaryIdx) secs.Add(active[k]);
                }

                if (secs.Count == 1)
                {
                    int secIdx = secs[0];
                    WindowItem sec = windows[secIdx];
                    double defaultRatio = (sec.Role == WindowRole.Console && sec.RefKind != ReferenceKind.DevPreview)
                        ? 0.64 : 0.60;
                    ArrangeTwoPane(work, gap, portrait, windows[primaryIdx], sec, primaryIdx, secIdx,
                        defaultRatio, prefMap, targetBounds);
                }
                else if (secs.Count == 2)
                {
                    int topIdx = secs[0];
                    int botIdx = secs[1];
                    if (SecondaryTopRank(windows[botIdx]) < SecondaryTopRank(windows[topIdx]))
                    {
                        int tmp = topIdx;
                        topIdx = botIdx;
                        botIdx = tmp;
                    }
                    ArrangeThreePane(work, gap, portrait, windows, primaryIdx, topIdx, botIdx,
                        portrait ? 0.56 : 0.60, portrait ? 0.60 : 0.65, false, prefMap, targetBounds);
                }
                else
                {
                    // 4-pane: primary column 0.52 (or top 0.46 portrait), side column stacked evenly.
                    secs.Sort(delegate(int a, int b)
                    {
                        int ra = SecondaryTopRank(windows[a]);
                        int rb = SecondaryTopRank(windows[b]);
                        if (ra != rb) return ra.CompareTo(rb);
                        return active.IndexOf(a).CompareTo(active.IndexOf(b));
                    });

                    WindowItem primary = windows[primaryIdx];
                    WindowItem topSec = windows[secs[0]];
                    int sideForPrimary;
                    double ratioForPrimary;
                    double unusedImRatio;
                    ResolvePairPreference(prefMap, primary, topSec, false, out sideForPrimary, out ratioForPrimary, out unusedImRatio);

                    double primaryRatio = !double.IsNaN(ratioForPrimary) ? ratioForPrimary : (portrait ? 0.46 : 0.52);
                    int sideMinW = 1;
                    int sideMinH = 0;
                    for (int k = 0; k < secs.Count; ++k)
                    {
                        sideMinW = Math.Max(sideMinW, windows[secs[k]].Minimum.Width);
                        sideMinH += Math.Max(1, windows[secs[k]].Minimum.Height);
                    }
                    int sideMin = portrait ? sideMinH + Math.Max(0, secs.Count - 1) * gap : sideMinW;
                    int primMin = portrait ? primary.Minimum.Height : primary.Minimum.Width;

                    Rectangle secUnion = UnionBounds(windows, secs);
                    bool primaryFirst = ChooseFirstBeforeBounds(work, primary.Bounds, secUnion, portrait, sideForPrimary);

                    Rectangle primaryRect;
                    Rectangle sideRect;
                    if (primaryFirst)
                    {
                        SplitRectTwo(work, gap, portrait, primaryRatio, 1.0 - primaryRatio, primMin, sideMin,
                            out primaryRect, out sideRect);
                    }
                    else
                    {
                        SplitRectTwo(work, gap, portrait, 1.0 - primaryRatio, primaryRatio, sideMin, primMin,
                            out sideRect, out primaryRect);
                    }
                    targetBounds[primaryIdx] = primaryRect;

                    double[] weights = new double[secs.Count];
                    int[] mins = new int[secs.Count];
                    for (int k = 0; k < secs.Count; ++k)
                    {
                        weights[k] = 1.0;
                        mins[k] = Math.Max(1, windows[secs[k]].Minimum.Height);
                    }
                    Rectangle[] stack = SplitRectMany(sideRect, gap, true, weights, mins);
                    for (int k = 0; k < secs.Count; ++k)
                        targetBounds[secs[k]] = stack[k];
                }
                return scene;
            }

            // AdaptiveGrid fallback: reuse existing Layout.Plan solver.
            Rectangle[] rects = new Rectangle[active.Count];
            Size[] minsArr = new Size[active.Count];
            int activeIdx = 0;
            bool foundPrimary = false;
            for (int k = 0; k < active.Count; ++k)
            {
                WindowItem w = windows[active[k]];
                rects[k] = w.Bounds;
                minsArr[k] = w.Minimum;
                if (!foundPrimary && w.Role == WindowRole.Primary)
                {
                    activeIdx = k;
                    foundPrimary = true;
                }
            }
            Rectangle[] planned = Plan(work, rects, activeIdx, gap, dpi, minsArr);
            for (int k = 0; k < active.Count; ++k)
                targetBounds[active[k]] = planned[k];
            return SceneKind.AdaptiveGrid;
        }

        static int FindRoleIndex(WindowItem[] windows, List<int> active, WindowRole role)
        {
            for (int k = 0; k < active.Count; ++k)
            {
                if (windows[active[k]].Role == role) return active[k];
            }
            return active[0];
        }

        static int SecondaryTopRank(WindowItem w)
        {
            if (w.RefKind == ReferenceKind.DevPreview) return 0;
            if (w.Role == WindowRole.Reference && w.RefKind != ReferenceKind.AiCompanion) return 1;
            if (w.RefKind == ReferenceKind.AiCompanion) return 2;
            if (w.Role == WindowRole.General) return 3;
            if (w.Role == WindowRole.SidecarIM) return 4;
            if (w.Role == WindowRole.Console) return 5;
            return 6;
        }

        static void ArrangeTwoPane(
            Rectangle work,
            int gap,
            bool vertical,
            WindowItem primary,
            WindowItem secondary,
            int primaryIdx,
            int secondaryIdx,
            double defaultPrimaryRatio,
            Dictionary<string, LayoutPreference> prefMap,
            Rectangle[] targetBounds)
        {
            int sideForPrimary;
            double ratioForPrimary;
            double unusedImRatio;
            ResolvePairPreference(prefMap, primary, secondary, false, out sideForPrimary, out ratioForPrimary, out unusedImRatio);

            double ratio = !double.IsNaN(ratioForPrimary) ? ratioForPrimary : defaultPrimaryRatio;
            bool primaryFirst = ChooseFirstBeforeSecond(work, primary.Bounds, secondary.Bounds, vertical, sideForPrimary);
            int pMin = vertical ? primary.Minimum.Height : primary.Minimum.Width;
            int sMin = vertical ? secondary.Minimum.Height : secondary.Minimum.Width;

            Rectangle firstRect;
            Rectangle secondRect;
            if (primaryFirst)
            {
                SplitRectTwo(work, gap, vertical, ratio, 1.0 - ratio, pMin, sMin, out firstRect, out secondRect);
                targetBounds[primaryIdx] = firstRect;
                targetBounds[secondaryIdx] = secondRect;
            }
            else
            {
                SplitRectTwo(work, gap, vertical, 1.0 - ratio, ratio, sMin, pMin, out firstRect, out secondRect);
                targetBounds[secondaryIdx] = firstRect;
                targetBounds[primaryIdx] = secondRect;
            }
        }

        static void ArrangeThreePane(
            Rectangle work,
            int gap,
            bool portrait,
            WindowItem[] windows,
            int primaryIdx,
            int topIdx,
            int botIdx,
            double defaultPrimaryRatio,
            double secondarySplitRatio,
            bool stackPortraitSideVertically,
            Dictionary<string, LayoutPreference> prefMap,
            Rectangle[] targetBounds)
        {
            WindowItem primary = windows[primaryIdx];
            WindowItem topSec = windows[topIdx];
            WindowItem botSec = windows[botIdx];

            int sideForPrimary;
            double ratioForPrimary;
            double unusedImRatio;
            ResolvePairPreference(prefMap, primary, topSec, false, out sideForPrimary, out ratioForPrimary, out unusedImRatio);
            if (sideForPrimary == 0 && double.IsNaN(ratioForPrimary))
            {
                ResolvePairPreference(prefMap, primary, botSec, false, out sideForPrimary, out ratioForPrimary, out unusedImRatio);
            }

            double primaryRatio = !double.IsNaN(ratioForPrimary) ? ratioForPrimary : defaultPrimaryRatio;
            bool sideVertical = !portrait || stackPortraitSideVertically;

            int primMin = portrait ? primary.Minimum.Height : primary.Minimum.Width;
            int sideMin;
            if (portrait)
            {
                sideMin = sideVertical
                    ? (Math.Max(1, topSec.Minimum.Height) + Math.Max(1, botSec.Minimum.Height) + gap)
                    : Math.Max(topSec.Minimum.Height, botSec.Minimum.Height);
            }
            else
            {
                sideMin = Math.Max(topSec.Minimum.Width, botSec.Minimum.Width);
            }

            Rectangle secUnion = Rectangle.Union(topSec.Bounds, botSec.Bounds);
            bool primaryFirst = ChooseFirstBeforeBounds(work, primary.Bounds, secUnion, portrait, sideForPrimary);

            Rectangle primaryRect;
            Rectangle sideRect;
            if (primaryFirst)
            {
                SplitRectTwo(work, gap, portrait, primaryRatio, 1.0 - primaryRatio, primMin, sideMin,
                    out primaryRect, out sideRect);
            }
            else
            {
                SplitRectTwo(work, gap, portrait, 1.0 - primaryRatio, primaryRatio, sideMin, primMin,
                    out sideRect, out primaryRect);
            }
            targetBounds[primaryIdx] = primaryRect;

            int tMin = sideVertical ? topSec.Minimum.Height : topSec.Minimum.Width;
            int bMin = sideVertical ? botSec.Minimum.Height : botSec.Minimum.Width;
            Rectangle topRect;
            Rectangle botRect;
            SplitRectTwo(sideRect, gap, sideVertical, secondarySplitRatio, 1.0 - secondarySplitRatio, tMin, bMin,
                out topRect, out botRect);
            targetBounds[topIdx] = topRect;
            targetBounds[botIdx] = botRect;
        }
    }
}
