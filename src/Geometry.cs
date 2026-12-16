using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace WinTeleport
{
    internal enum Direction { Left, Right, Up, Down }

    internal sealed class MonitorInfo
    {
        public string Device;
        /// <summary>機種と接続口で決まる識別子。Deviceの番号と違い、つなぎ直しても変わらない。</summary>
        public string Id;
        public Rectangle Bounds;
        public Rectangle Work;
        public bool Primary;
        public int Dpi = 96;
        /// <summary>左から数えた番号(1始まり)。プレビューの数字キーと対応する。</summary>
        public int Number;

        public static List<MonitorInfo> GetAll()
        {
            var list = new List<MonitorInfo>();
            Native.MonitorEnumProc proc = delegate(IntPtr handle, IntPtr hdc, ref Native.RECT rect, IntPtr data)
            {
                var info = new Native.MONITORINFOEX();
                info.Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFOEX));
                if (!Native.GetMonitorInfo(handle, ref info)) return true;
                int dpiX, dpiY;
                if (Native.GetDpiForMonitor(handle, 0, out dpiX, out dpiY) != 0) dpiX = 96;
                list.Add(new MonitorInfo
                {
                    Device = info.Device,
                    Id = IdOf(info.Device),
                    Bounds = info.Monitor.ToRectangle(),
                    Work = info.Work.ToRectangle(),
                    Primary = (info.Flags & 1) != 0,
                    Dpi = dpiX
                });
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
            list = Geometry.Order(list, 0);
            for (int i = 0; i < list.Count; i++) list[i].Number = i + 1;
            return list;
        }

        static string IdOf(string device)
        {
            const uint EDD_GET_DEVICE_INTERFACE_NAME = 1;
            var display = new Native.DISPLAY_DEVICE();
            display.Size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE));
            return Native.EnumDisplayDevices(device, 0, ref display, EDD_GET_DEVICE_INTERFACE_NAME) && !string.IsNullOrEmpty(display.DeviceId)
                ? display.DeviceId : device;
        }

        public static MonitorInfo AtCursor(IList<MonitorInfo> monitors)
        {
            Native.POINT p;
            Native.GetCursorPos(out p);
            return Geometry.MonitorOf(monitors, new Rectangle(p.X, p.Y, 1, 1));
        }
    }

    /// <summary>座標計算だけを行う純粋関数群。Win32には触らない。</summary>
    internal static class Geometry
    {
        public static readonly string[] OrderNames = { "左→右,上→下", "右→左,下→上", "上→下,左→右", "下→上,右→左" };

        public static List<MonitorInfo> Order(IEnumerable<MonitorInfo> monitors, int order)
        {
            bool vertical = order == 2 || order == 3;
            var sorted = vertical
                ? monitors.OrderBy(m => m.Bounds.Top).ThenBy(m => m.Bounds.Left).ToList()
                : monitors.OrderBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
            if (order == 1 || order == 3) sorted.Reverse();
            return sorted;
        }

        public static MonitorInfo Next(IList<MonitorInfo> monitors, MonitorInfo source, int order)
        {
            if (monitors.Count < 2) return null;
            var sorted = Order(monitors, order);
            return sorted[(sorted.IndexOf(source) + 1) % sorted.Count];
        }

        /// <summary>指定方向で最も近いディスプレイ。無ければnull。</summary>
        public static MonitorInfo Neighbor(IEnumerable<MonitorInfo> monitors, MonitorInfo source, Direction direction)
        {
            MonitorInfo best = null;
            long bestScore = long.MaxValue;
            Point from = Center(source.Bounds);
            foreach (var m in monitors)
            {
                if (m == source) continue;
                Point c = Center(m.Bounds);
                bool horizontal = direction == Direction.Left || direction == Direction.Right;
                bool forward = direction == Direction.Right || direction == Direction.Down;
                // 高さの違う画面が横に並んでいるだけの時に「下にある」と誤認しないよう、
                // 移動する軸で半分以上重なっている画面は対象外にする
                Rectangle s = source.Bounds, t = m.Bounds;
                int overlap = horizontal
                    ? Math.Min(s.Right, t.Right) - Math.Max(s.Left, t.Left)
                    : Math.Min(s.Bottom, t.Bottom) - Math.Max(s.Top, t.Top);
                int smaller = horizontal ? Math.Min(s.Width, t.Width) : Math.Min(s.Height, t.Height);
                int delta = horizontal ? c.X - from.X : c.Y - from.Y;
                if (overlap * 2 >= smaller || (forward ? delta <= 0 : delta >= 0)) continue;
                long along = Math.Abs(horizontal ? c.X - from.X : c.Y - from.Y);
                long across = Math.Abs(horizontal ? c.Y - from.Y : c.X - from.X);
                long score = along + across * 2;
                if (score < bestScore) { bestScore = score; best = m; }
            }
            return best;
        }

        /// <summary>矩形が最も広く載っているディスプレイ。どこにも載っていなければ最寄り。</summary>
        public static MonitorInfo MonitorOf(IEnumerable<MonitorInfo> monitors, Rectangle rect)
        {
            MonitorInfo best = null;
            long bestArea = 0, bestDistance = long.MaxValue;
            foreach (var m in monitors)
            {
                Rectangle overlap = Rectangle.Intersect(m.Bounds, rect);
                long area = (long)overlap.Width * overlap.Height;
                long distance = Distance(m.Bounds, rect);
                if (area > bestArea || (bestArea == 0 && area == 0 && distance < bestDistance))
                {
                    best = m; bestArea = area; bestDistance = distance;
                }
            }
            return best;
        }

        /// <summary>つかめる程度の大きさがどこかの画面に見えているか。</summary>
        public static bool IsReachable(IEnumerable<MonitorInfo> monitors, Rectangle rect)
        {
            int needWidth = Math.Min(40, rect.Width), needHeight = Math.Min(20, rect.Height);
            return monitors.Any(m =>
            {
                Rectangle o = Rectangle.Intersect(m.Bounds, rect);
                return o.Width > 0 && o.Height > 0 && o.Width >= needWidth && o.Height >= needHeight;
            });
        }

        /// <summary>移動先サイズ。resizable=falseなら元のまま。</summary>
        public static Size MapSize(Size size, Rectangle source, Rectangle target, bool scale, bool resizable)
        {
            if (!resizable) return size;
            double w = size.Width, h = size.Height;
            if (scale)
            {
                w = w * target.Width / source.Width;
                h = h * target.Height / source.Height;
            }
            return new Size(Math.Min((int)Math.Round(w), target.Width), Math.Min((int)Math.Round(h), target.Height));
        }

        /// <summary>
        /// 余白に対する割合を保って配置する。端に寄せた窓は移動先でも端に寄り、結果は必ず画面内に収まる。
        /// </summary>
        public static Rectangle MapPosition(Rectangle original, Rectangle source, Rectangle target, Size newSize)
        {
            int x = target.Left + MapAxis(original.Left - source.Left, source.Width - original.Width, target.Width - newSize.Width);
            int y = target.Top + MapAxis(original.Top - source.Top, source.Height - original.Height, target.Height - newSize.Height);
            return new Rectangle(new Point(x, y), newSize);
        }

        public static Rectangle CenterIn(Rectangle target, Size size)
        {
            return new Rectangle(
                target.Left + Math.Max(0, (target.Width - size.Width) / 2),
                target.Top + Math.Max(0, (target.Height - size.Height) / 2), size.Width, size.Height);
        }

        static int MapAxis(int offset, int sourceFree, int targetFree)
        {
            if (targetFree <= 0 || sourceFree <= 0) return 0;
            double ratio = Math.Max(0, Math.Min(1, (double)offset / sourceFree));
            return (int)Math.Round(ratio * targetFree);
        }

        static Point Center(Rectangle r) { return new Point(r.Left + r.Width / 2, r.Top + r.Height / 2); }

        static long Distance(Rectangle a, Rectangle b)
        {
            long dx = Math.Max(0, Math.Max(a.Left - b.Right, b.Left - a.Right));
            long dy = Math.Max(0, Math.Max(a.Top - b.Bottom, b.Top - a.Bottom));
            return dx * dx + dy * dy;
        }
    }
}
