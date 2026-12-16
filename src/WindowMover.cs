using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace WinTeleport
{
    internal enum MoveResult { Ok, AccessDenied, NotResponding, Failed }
    internal enum ShowState { Normal, Maximized, Minimized }

    /// <summary>ウィンドウの位置と表示状態。Frameは見えている枠(最大化・最小化中は元に戻した時の枠)。</summary>
    internal sealed class WindowSnapshot
    {
        public IntPtr Hwnd;
        public uint Thread;
        public Rectangle Frame;
        public ShowState State;
        public MonitorInfo Monitor;
        public bool Reachable;
    }

    internal static class WindowMover
    {
        static readonly HashSet<string> ShellClasses = new HashSet<string>
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
            "TaskListThumbnailWnd", "MultitaskingViewFrame", "ForegroundStaging"
        };

        // ---- 列挙と判定 ----

        /// <summary>移動してよいウィンドウか。デスクトップやタスクバー、別の仮想デスクトップの窓は除く。</summary>
        public static bool IsMovable(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd)) return false;
            int cloaked;
            if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return false;
            if (ShellClasses.Contains(ClassName(hwnd))) return false;

            IntPtr owner = Native.GetWindow(hwnd, Native.GW_OWNER);
            long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            bool utility = (ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)) != 0 && (ex & Native.WS_EX_APPWINDOW) == 0;
            if (utility && !IsMovable(owner)) return false;

            Native.RECT rect;
            if (!Native.GetWindowRect(hwnd, out rect)) return false;
            return Native.IsIconic(hwnd) || (rect.Right > rect.Left && rect.Bottom > rect.Top);
        }

        /// <summary>移動対象を手前から順に返す。</summary>
        public static List<IntPtr> EnumerateMovable()
        {
            var list = new List<IntPtr>();
            Native.EnumWindows((hwnd, data) =>
            {
                if (IsMovable(hwnd) && (Title(hwnd).Length > 0 || IsMovable(Native.GetWindow(hwnd, Native.GW_OWNER)))) list.Add(hwnd);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static string ClassName(IntPtr hwnd)
        {
            var text = new StringBuilder(256);
            Native.GetClassName(hwnd, text, text.Capacity);
            return text.ToString();
        }

        public static string Title(IntPtr hwnd)
        {
            var text = new StringBuilder(512);
            Native.GetWindowText(hwnd, text, text.Capacity);
            return text.ToString();
        }

        public static WindowSnapshot Capture(IntPtr hwnd, IList<MonitorInfo> monitors)
        {
            var snapshot = new WindowSnapshot { Hwnd = hwnd, Thread = Native.GetWindowThreadProcessId(hwnd, IntPtr.Zero) };
            snapshot.State = Native.IsIconic(hwnd) ? ShowState.Minimized
                : Native.IsZoomed(hwnd) ? ShowState.Maximized : ShowState.Normal;
            if (snapshot.State == ShowState.Normal)
            {
                snapshot.Frame = VisibleFrame(hwnd);
                snapshot.Monitor = Geometry.MonitorOf(monitors, snapshot.Frame);
                snapshot.Reachable = Geometry.IsReachable(monitors, snapshot.Frame);
                return snapshot;
            }

            var placement = GetPlacement(hwnd);
            Rectangle normal = placement.NormalPosition.ToRectangle();
            snapshot.Frame = Offset(normal, Geometry.MonitorOf(monitors, normal), +1);
            if (snapshot.State == ShowState.Maximized)
            {
                // 最大化中は「戻した時の位置」と「いま載っている画面」が食い違うことがあるので、実際の位置で判定する
                Rectangle actual = VisibleFrame(hwnd);
                snapshot.Monitor = Geometry.MonitorOf(monitors, actual);
                snapshot.Reachable = Geometry.IsReachable(monitors, actual);
            }
            else
            {
                snapshot.Monitor = Geometry.MonitorOf(monitors, snapshot.Frame);
                snapshot.Reachable = Geometry.IsReachable(monitors, snapshot.Frame);
            }
            return snapshot;
        }

        // ---- 移動 ----

        /// <summary>ウィンドウを、付随するダイアログやパレットごと移動する。</summary>
        public static MoveResult Move(IntPtr hwnd, MonitorInfo target, IList<MonitorInfo> monitors, bool scale)
        {
            IntPtr root = hwnd;
            for (IntPtr o = Native.GetWindow(root, Native.GW_OWNER); IsMovable(o); o = Native.GetWindow(root, Native.GW_OWNER)) root = o;

            var group = new List<IntPtr>();
            Native.EnumWindows((h, data) =>
            {
                if (h != root && IsMovable(h) && IsOwnedBy(h, root)) group.Add(h);
                return true;
            }, IntPtr.Zero);
            group.Reverse();
            group.Insert(0, root);

            MoveResult result = MoveResult.Ok;
            foreach (IntPtr h in group)
            {
                WindowSnapshot snapshot = Capture(h, monitors);
                if (h != hwnd && snapshot.Monitor == target && snapshot.Reachable) continue;
                MoveResult r = MoveOne(snapshot, target, scale);
                if (h == hwnd || r != MoveResult.Ok) result = r;
            }
            return result;
        }

        public static MoveResult MoveOne(WindowSnapshot from, MonitorInfo target, bool scale)
        {
            IntPtr hwnd = from.Hwnd;
            bool resizable = (Style(hwnd) & Native.WS_THICKFRAME) != 0;
            MonitorInfo source = from.Monitor;

            // 全画面表示の窓は作業領域ではなく画面全体に合わせる
            if (from.State == ShowState.Normal && from.Frame == source.Bounds && (Style(hwnd) & Native.WS_CAPTION) != Native.WS_CAPTION)
                return Apply(hwnd, ShowState.Normal, target, true, s => target.Bounds, from.Frame.Size);

            Func<Size, Rectangle> place = size => from.Reachable
                ? Geometry.MapPosition(from.Frame, source.Work, target.Work, size)
                : Geometry.CenterIn(target.Work, size);
            Size newSize = Geometry.MapSize(from.Frame.Size, source.Work, target.Work, scale && from.Reachable, resizable);
            return Apply(hwnd, from.State, target, resizable, place, newSize);
        }

        /// <summary>記録しておいた位置へ戻す。</summary>
        public static MoveResult Restore(WindowSnapshot snapshot, IList<MonitorInfo> monitors)
        {
            if (!IsSameWindow(snapshot)) return MoveResult.Failed;
            MonitorInfo target = monitors.FirstOrDefault(m => m.Id == snapshot.Monitor.Id);
            if (target == null) return MoveResult.Failed;
            bool resizable = (Style(snapshot.Hwnd) & Native.WS_THICKFRAME) != 0;
            Rectangle frame = snapshot.Frame;
            // 記録した時と解像度や並びが変わっていたら、その画面の中での相対位置に合わせる
            if (target.Bounds != snapshot.Monitor.Bounds)
                frame = Geometry.MapPosition(frame, snapshot.Monitor.Work, target.Work,
                    Geometry.MapSize(frame.Size, snapshot.Monitor.Work, target.Work, true, resizable));
            // 最大化先の画面と復元位置の画面が違う場合は、最大化先を優先する
            if (snapshot.State == ShowState.Maximized && Geometry.MonitorOf(monitors, frame) != target)
                frame = Geometry.CenterIn(target.Work, frame.Size);
            return Apply(snapshot.Hwnd, snapshot.State, target, resizable, s => new Rectangle(frame.Location, s), frame.Size);
        }

        /// <summary>
        /// 外れていたモニターが戻った時の復帰。記録時に最小化されていた窓は、今の表示状態を保って位置だけ戻す。
        /// </summary>
        /// <returns>すでに元の位置にある、または閉じられていて、動かす必要がなければnull</returns>
        public static MoveResult? Return(WindowSnapshot snapshot, IList<MonitorInfo> monitors)
        {
            if (!IsSameWindow(snapshot) || !IsMovable(snapshot.Hwnd)) return null;
            WindowSnapshot now = Capture(snapshot.Hwnd, monitors);
            ShowState state = snapshot.State == ShowState.Minimized ? now.State : snapshot.State;
            if (now.State == state && now.Frame == snapshot.Frame && now.Monitor.Id == snapshot.Monitor.Id) return null;
            return Restore(new WindowSnapshot { Hwnd = snapshot.Hwnd, Thread = snapshot.Thread, Frame = snapshot.Frame, Monitor = snapshot.Monitor, State = state }, monitors);
        }

        /// <summary>閉じた窓の番号が別の窓に使い回されていないか。</summary>
        static bool IsSameWindow(WindowSnapshot snapshot)
        {
            uint thread = Native.GetWindowThreadProcessId(snapshot.Hwnd, IntPtr.Zero);
            return thread != 0 && thread == snapshot.Thread;
        }

        static MoveResult Apply(IntPtr hwnd, ShowState state, MonitorInfo target, bool resizable, Func<Size, Rectangle> place, Size size)
        {
            if (!Native.IsWindow(hwnd)) return MoveResult.Failed;
            if (Native.IsHungAppWindow(hwnd)) return MoveResult.NotResponding;

            // 通常表示に戻す場合も、いま最大化や最小化されていれば先に解除する
            if (state != ShowState.Normal || Native.IsIconic(hwnd) || Native.IsZoomed(hwnd))
            {
                var placement = GetPlacement(hwnd);
                if (state != ShowState.Minimized) placement.Flags = 0;
                placement.NormalPosition = new Native.RECT(Offset(place(size), target, -1));
                placement.ShowCmd = state == ShowState.Minimized ? Native.SW_SHOWMINNOACTIVE : Native.SW_SHOWNOACTIVATE;
                if (!Native.SetWindowPlacement(hwnd, ref placement)) return LastError();
                if (state == ShowState.Minimized) return MoveResult.Ok;
            }

            // DPIの違う画面へ入った瞬間にアプリ側が自分でサイズを変えるため、2回目で最終位置に確定させる
            for (int pass = 0; pass < 2; pass++)
            {
                Native.RECT r;
                Native.GetWindowRect(hwnd, out r);
                Rectangle outer = r.ToRectangle(), frame = VisibleFrame(hwnd);
                Rectangle want = place(resizable ? size : frame.Size);
                int x = want.Left - (frame.Left - outer.Left), y = want.Top - (frame.Top - outer.Top);
                int w = want.Width + (outer.Width - frame.Width), h = want.Height + (outer.Height - frame.Height);
                uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER;
                if (!resizable) flags |= Native.SWP_NOSIZE;
                if (!Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, flags)) return LastError();
            }

            if (state == ShowState.Maximized) Native.ShowWindow(hwnd, Native.SW_SHOWMAXIMIZED);
            return MoveResult.Ok;
        }

        public static void Activate(IntPtr hwnd)
        {
            if (Native.GetForegroundWindow() == hwnd) return;
            // 直前に入力を送ったプロセスだけが前面を切り替えられるので、何も起きないマウス入力を1つ送る
            var nothing = new Native.INPUT[1];
            Native.SendInput(1, nothing, Marshal.SizeOf(typeof(Native.INPUT)));
            Native.SetForegroundWindow(hwnd);
        }

        // ---- 補助 ----

        /// <summary>影やつかみしろを除いた、実際に見えている枠。</summary>
        public static Rectangle VisibleFrame(IntPtr hwnd)
        {
            Native.RECT rect;
            if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf(typeof(Native.RECT))) != 0
                || rect.Right <= rect.Left)
                Native.GetWindowRect(hwnd, out rect);
            return rect.ToRectangle();
        }

        static long Style(IntPtr hwnd) { return Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64(); }

        static bool IsOwnedBy(IntPtr hwnd, IntPtr root)
        {
            for (IntPtr o = Native.GetWindow(hwnd, Native.GW_OWNER); o != IntPtr.Zero; o = Native.GetWindow(o, Native.GW_OWNER))
                if (o == root) return true;
            return false;
        }

        static Native.WINDOWPLACEMENT GetPlacement(IntPtr hwnd)
        {
            var placement = new Native.WINDOWPLACEMENT();
            placement.Length = Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
            Native.GetWindowPlacement(hwnd, ref placement);
            return placement;
        }

        /// <summary>WINDOWPLACEMENTの座標は作業領域基準(タスクバーが上や左にあるとずれる)なので、画面座標と相互変換する。</summary>
        static Rectangle Offset(Rectangle r, MonitorInfo m, int sign)
        {
            r.Offset(sign * (m.Work.Left - m.Bounds.Left), sign * (m.Work.Top - m.Bounds.Top));
            return r;
        }

        static MoveResult LastError()
        {
            return Marshal.GetLastWin32Error() == Native.ERROR_ACCESS_DENIED ? MoveResult.AccessDenied : MoveResult.Failed;
        }
    }
}
