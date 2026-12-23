// C# 5 for Windows PowerShell 5.1. All dimensions, including the gap, are physical pixels.
namespace LandBar.ScreenLayout
{
    using System;
    using System.Collections.Generic;
    using System.Drawing;

    public static class Layout
    {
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
    }
}
