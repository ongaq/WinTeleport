using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WinTeleport
{
    internal sealed class WindowItem
    {
        public IntPtr Hwnd;
        public string Title;
        public Icon Icon;
        public WindowSnapshot Snapshot;

        public string Place
        {
            get
            {
                if (!Snapshot.Reachable) return "画面外";
                return "画面" + Snapshot.Monitor.Number + (Snapshot.State == ShowState.Minimized ? " 最小化" : "");
            }
        }
    }

    /// <summary>
    /// 移動先を選ぶプレビュー。どの画面が見えていない状態でも操作できるよう、同じ内容を全ディスプレイに出す。
    /// </summary>
    internal sealed class Preview
    {
        readonly KeyEngine engine;
        readonly List<PreviewForm> forms = new List<PreviewForm>();

        public List<MonitorInfo> Monitors { get; private set; }
        public List<WindowItem> Items { get; private set; }
        public int Selected { get; private set; }
        public bool IsOpen { get { return forms.Count > 0; } }

        public Action<IntPtr, MonitorInfo> OnMove = (h, m) => { };
        public Action<MonitorInfo> OnGather = m => { };

        public Preview(KeyEngine engine) { this.engine = engine; }

        public void Open(IntPtr target, bool fast)
        {
            Close();
            Monitors = MonitorInfo.GetAll();
            Items = WindowMover.EnumerateMovable().Select(h => new WindowItem
            {
                Hwnd = h,
                Title = WindowMover.Title(h),
                Icon = GetIcon(h),
                Snapshot = WindowMover.Capture(h, Monitors)
            }).ToList();
            Selected = Math.Max(0, Items.FindIndex(i => i.Hwnd == target));
            foreach (var m in Monitors) forms.Add(new PreviewForm(this, m, fast));
            foreach (var f in forms) f.Show();
            engine.PreviewOpen = true;
        }

        public void Close()
        {
            engine.PreviewOpen = false;
            foreach (var f in forms) f.Dispose();
            forms.Clear();
        }

        public void Select(int index)
        {
            if (Items.Count == 0) return;
            Selected = (index + Items.Count) % Items.Count;
            foreach (var f in forms) f.Invalidate();
        }

        public void MoveSelected(MonitorInfo target)
        {
            if (Items.Count == 0 || target == null) return;
            IntPtr hwnd = Items[Selected].Hwnd;
            Close();
            OnMove(hwnd, target);
        }

        public void Gather(MonitorInfo target)
        {
            Close();
            OnGather(target);
        }

        public void HandleKey(int vk, bool shift)
        {
            if (!IsOpen) return;
            if (vk == 0x1B) { Close(); return; }
            if (vk == 0x09) { Select(Selected + (shift ? -1 : 1)); return; }
            if (vk >= 0x25 && vk <= 0x28)
            {
                if (Items.Count == 0) return;
                var directions = new[] { Direction.Left, Direction.Up, Direction.Right, Direction.Down };
                MonitorInfo source = Items[Selected].Snapshot.Monitor;
                MonitorInfo neighbor = Geometry.Neighbor(Monitors, source, directions[vk - 0x25]);
                if (neighbor != null) MoveSelected(neighbor);
                // 上下に画面が無い配置なら、上下キーは一覧の選択に使う
                else if (vk == 0x26) Select(Selected - 1);
                else if (vk == 0x28) Select(Selected + 1);
                return;
            }
            int number = vk >= 0x60 ? vk - 0x60 : vk - '0';
            MonitorInfo target = Monitors.FirstOrDefault(m => m.Number == number);
            if (target == null) return;
            if (shift) Gather(target); else MoveSelected(target);
        }

        /// <summary>プレビューの外がクリックされたら閉じる。</summary>
        public void HandleMouseDown(Point p)
        {
            if (IsOpen && !forms.Any(f => f.Area.Contains(p))) Close();
        }

        static Icon GetIcon(IntPtr hwnd)
        {
            const uint WM_GETICON = 0x7F;
            IntPtr icon = IntPtr.Zero;
            if (!Native.IsHungAppWindow(hwnd))
                foreach (int kind in new[] { 2, 1 })
                    if (icon == IntPtr.Zero) Native.SendMessageTimeout(hwnd, WM_GETICON, new IntPtr(kind), IntPtr.Zero, 2, 50, out icon);
            if (icon == IntPtr.Zero) icon = Native.GetClassLongPtr(hwnd, -34);
            if (icon == IntPtr.Zero) icon = Native.GetClassLongPtr(hwnd, -14);
            return icon == IntPtr.Zero ? null : Icon.FromHandle(icon);
        }
    }

    internal sealed class PreviewForm : Form
    {
        static readonly Color Back = Color.FromArgb(32, 34, 38), Cell = Color.FromArgb(48, 52, 60), Accent = Color.FromArgb(76, 164, 255),
            TextColor = Color.FromArgb(236, 238, 242), Dim = Color.FromArgb(160, 166, 176), Warn = Color.FromArgb(255, 140, 110);
        const int MaxRows = 10;

        sealed class CellLayout { public MonitorInfo Monitor; public Rectangle Box, Content, Button; public float Scale; }

        readonly Preview preview;
        readonly MonitorInfo monitor;
        readonly bool fast;
        readonly float unit;
        readonly List<CellLayout> cells = new List<CellLayout>();
        readonly List<IntPtr> thumbnails = new List<IntPtr>();
        readonly Font font, small;
        Rectangle list, hint;
        int rowHeight, rows;
        Point hover = new Point(-1, -1);

        public Rectangle Area { get; private set; }

        public PreviewForm(Preview preview, MonitorInfo monitor, bool fast)
        {
            this.preview = preview;
            this.monitor = monitor;
            this.fast = fast;
            unit = monitor.Dpi / 96f;
            font = new Font("Yu Gothic UI", 13 * unit, GraphicsUnit.Pixel);
            small = new Font("Yu Gothic UI", 11.5f * unit, GraphicsUnit.Pixel);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            BackColor = Back;
            Text = "WinTeleport プレビュー";
            ComputeLayout();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= (int)(Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
                return cp;
            }
        }

        int U(float value) { return (int)Math.Round(value * unit); }

        void ComputeLayout()
        {
            int pad = U(16), strip = U(30), gap = U(6);
            Rectangle union = preview.Monitors.Select(m => m.Bounds).Aggregate(Rectangle.Union);
            float scale = Math.Min((float)U(720) / union.Width, (float)U(300) / union.Height);
            int width = Math.Max((int)(union.Width * scale), U(560)) + pad * 2;
            int mapHeight = (int)(union.Height * scale);
            int mapLeft = (width - (int)(union.Width * scale)) / 2;

            foreach (var m in preview.Monitors)
            {
                var box = new Rectangle(mapLeft + (int)((m.Bounds.X - union.X) * scale), pad + (int)((m.Bounds.Y - union.Y) * scale),
                    (int)(m.Bounds.Width * scale), (int)(m.Bounds.Height * scale));
                box.Inflate(-gap / 2, -gap / 2);
                var body = new Rectangle(box.X + U(4), box.Y + strip, box.Width - U(8), box.Height - strip - U(4));
                float s = Math.Min((float)body.Width / m.Bounds.Width, (float)body.Height / m.Bounds.Height);
                var content = Geometry.CenterIn(body, new Size((int)(m.Bounds.Width * s), (int)(m.Bounds.Height * s)));
                cells.Add(new CellLayout
                {
                    Monitor = m, Box = box, Content = content, Scale = s,
                    Button = new Rectangle(box.Right - U(104), box.Top + U(4), U(100), strip - U(8))
                });
            }

            rowHeight = U(26);
            rows = Math.Min(MaxRows, Math.Max(1, preview.Items.Count));
            list = new Rectangle(pad, pad + mapHeight + U(10), width - pad * 2, rows * rowHeight);
            hint = new Rectangle(pad, list.Bottom + U(8), list.Width, U(38));
            Area = Geometry.CenterIn(monitor.Work, new Size(width, hint.Bottom + U(10)));
            Bounds = Area;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // WinFormsが作成時にDPI換算で大きさを変えることがあるので、計算した位置に確定させる
            Native.SetWindowPos(Handle, new IntPtr(-1), Area.X, Area.Y, Area.Width, Area.Height, Native.SWP_NOACTIVATE);
            if (!fast) RegisterThumbnails();
        }

        void RegisterThumbnails()
        {
            foreach (var item in Enumerable.Reverse(preview.Items).Where(i => i.Snapshot.State != ShowState.Minimized))
            {
                Native.RECT r;
                Native.GetWindowRect(item.Hwnd, out r);
                Rectangle window = r.ToRectangle();
                foreach (var cell in cells)
                {
                    Rectangle visible = Rectangle.Intersect(WindowMover.VisibleFrame(item.Hwnd), cell.Monitor.Bounds);
                    if (visible.Width <= 0 || visible.Height <= 0) continue;
                    IntPtr thumbnail;
                    if (Native.DwmRegisterThumbnail(Handle, item.Hwnd, out thumbnail) != 0) continue;
                    thumbnails.Add(thumbnail);
                    Native.SIZE size;
                    Native.DwmQueryThumbnailSourceSize(thumbnail, out size);
                    float sx = (float)size.Width / window.Width, sy = (float)size.Height / window.Height;
                    var properties = new Native.DWM_THUMBNAIL_PROPERTIES
                    {
                        Flags = 1 | 2 | 4 | 8,
                        Destination = new Native.RECT(ToCell(cell, visible)),
                        Source = new Native.RECT(Rectangle.FromLTRB((int)((visible.Left - window.Left) * sx), (int)((visible.Top - window.Top) * sy),
                            (int)((visible.Right - window.Left) * sx), (int)((visible.Bottom - window.Top) * sy))),
                        Opacity = 255,
                        Visible = true
                    };
                    Native.DwmUpdateThumbnailProperties(thumbnail, ref properties);
                }
            }
        }

        static Rectangle ToCell(CellLayout cell, Rectangle screen)
        {
            return new Rectangle(
                cell.Content.X + (int)((screen.X - cell.Monitor.Bounds.X) * cell.Scale), cell.Content.Y + (int)((screen.Y - cell.Monitor.Bounds.Y) * cell.Scale),
                Math.Max(2, (int)(screen.Width * cell.Scale)), Math.Max(2, (int)(screen.Height * cell.Scale)));
        }

        int FirstRow
        {
            get { return Math.Max(0, Math.Min(preview.Selected - rows / 2, preview.Items.Count - rows)); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            WindowItem selected = preview.Items.Count > 0 ? preview.Items[preview.Selected] : null;

            foreach (var cell in cells)
            {
                bool current = selected != null && selected.Snapshot.Monitor == cell.Monitor;
                bool hot = cell.Box.Contains(hover);
                using (var b = new SolidBrush(hot ? ControlPaint.Light(Cell, 0.15f) : Cell)) g.FillRectangle(b, cell.Box);
                using (var p = new Pen(current ? Accent : Color.FromArgb(80, 86, 96), U(current ? 2 : 1))) g.DrawRectangle(p, cell.Box);
                DrawText(g, "画面" + cell.Monitor.Number + (cell.Monitor.Primary ? " メイン" : ""), font, TextColor,
                    new Rectangle(cell.Box.X + U(8), cell.Button.Y, cell.Box.Width - U(116), cell.Button.Height), false);
                using (var b = new SolidBrush(cell.Button.Contains(hover) ? Accent : Color.FromArgb(70, 76, 88))) g.FillRectangle(b, cell.Button);
                DrawText(g, "全部ここへ集める", small, TextColor, cell.Button, true);
                DrawWindows(g, cell);
            }

            int first = FirstRow;
            for (int i = 0; i < rows && first + i < preview.Items.Count; i++)
            {
                WindowItem item = preview.Items[first + i];
                var row = new Rectangle(list.X, list.Y + i * rowHeight, list.Width, rowHeight);
                if (first + i == preview.Selected)
                    using (var b = new SolidBrush(Color.FromArgb(44, 84, 128))) g.FillRectangle(b, row);
                else if (row.Contains(hover))
                    using (var b = new SolidBrush(Cell)) g.FillRectangle(b, row);
                if (item.Icon != null) DrawIcon(g, item.Icon, new Rectangle(row.X + U(6), row.Y + U(5), U(16), U(16)));
                DrawText(g, item.Title, font, TextColor, new Rectangle(row.X + U(28), row.Y, row.Width - U(140), row.Height), false);
                DrawText(g, item.Place, font, item.Snapshot.Reachable ? Dim : Warn, new Rectangle(row.Right - U(106), row.Y, U(100), row.Height), false);
            }
            if (preview.Items.Count == 0) DrawText(g, "移動できるウィンドウがありません", font, Dim, list, false);

            int half = hint.Height / 2;
            DrawText(g, "矢印・数字: 選択中のウィンドウをその画面へ移動　　Tab: ウィンドウを選ぶ　　Esc: 閉じる", small, Dim, new Rectangle(hint.X, hint.Y, hint.Width, half), false);
            DrawText(g, "画面をクリックでも移動できます　　Shift+数字: その画面へ全部集める", small, Dim, new Rectangle(hint.X, hint.Y + half, hint.Width, half), false);
        }

        void DrawWindows(Graphics g, CellLayout cell)
        {
            using (var b = new SolidBrush(Color.FromArgb(24, 26, 30))) g.FillRectangle(b, cell.Content);
            g.SetClip(cell.Box);
            WindowItem selected = null;
            foreach (var item in Enumerable.Reverse(preview.Items).Where(i => i.Snapshot.State != ShowState.Minimized))
            {
                if (item == preview.Items[preview.Selected]) selected = item;
                Rectangle visible = Rectangle.Intersect(item.Snapshot.State == ShowState.Maximized ? item.Snapshot.Monitor.Work : item.Snapshot.Frame, cell.Monitor.Bounds);
                if (visible.Width <= 0 || visible.Height <= 0) continue;
                Rectangle r = ToCell(cell, visible);
                using (var b = new SolidBrush(Color.FromArgb(92, 100, 114))) g.FillRectangle(b, r);
                using (var p = new Pen(Back)) g.DrawRectangle(p, r);
                if (item.Icon != null && r.Width > U(26) && r.Height > U(26))
                    DrawIcon(g, item.Icon, Geometry.CenterIn(r, new Size(U(20), U(20))));
            }
            if (selected != null)
            {
                Rectangle visible = Rectangle.Intersect(selected.Snapshot.State == ShowState.Maximized ? selected.Snapshot.Monitor.Work : selected.Snapshot.Frame, cell.Monitor.Bounds);
                if (visible.Width > 0 && visible.Height > 0)
                {
                    Rectangle r = ToCell(cell, visible);
                    r.Inflate(U(2), U(2));
                    using (var p = new Pen(Accent, U(3))) g.DrawRectangle(p, r);
                }
            }
            g.ResetClip();
        }

        static void DrawIcon(Graphics g, Icon icon, Rectangle r)
        {
            // 列挙後に相手のアプリが終了するとアイコンも無効になる。絵が出ないだけなので続行する
            try { g.DrawIcon(icon, r); }
            catch (ArgumentException) { }
            catch (ExternalException) { }
        }

        static void DrawText(Graphics g, string text, Font font, Color color, Rectangle r, bool center)
        {
            TextRenderer.DrawText(g, text, font, r, color, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix
                | TextFormatFlags.SingleLine | (center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
        }

        protected override void OnMouseMove(MouseEventArgs e) { hover = e.Location; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = new Point(-1, -1); Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e) { preview.Select(preview.Selected + (e.Delta > 0 ? -1 : 1)); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            foreach (var cell in cells)
            {
                if (cell.Button.Contains(e.Location)) { preview.Gather(cell.Monitor); return; }
                if (cell.Box.Contains(e.Location)) { preview.MoveSelected(cell.Monitor); return; }
            }
            int index = FirstRow + (e.Y - list.Y) / rowHeight;
            if (list.Contains(e.Location) && index < preview.Items.Count) preview.Select(index);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; } // WM_MOUSEACTIVATE → MA_NOACTIVATE
            if (m.Msg == 0x2E0) return; // WM_DPICHANGED。大きさは自前で計算済み
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            foreach (IntPtr t in thumbnails) Native.DwmUnregisterThumbnail(t);
            thumbnails.Clear();
            if (disposing) { font.Dispose(); small.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
