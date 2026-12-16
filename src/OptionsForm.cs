using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace WinTeleport
{
    /// <summary>元のWindowTeleportの設定画面に、画面回収の欄を足したもの。</summary>
    internal sealed class OptionsForm : Form
    {
        static readonly int[] CycleKeys = { 0x1B, 0x1D, 0x1C, 0x2D, 0x24, 0x23, 0x21, 0x22,
            0x70, 0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79, 0x7A, 0x7B };

        readonly KeyEngine engine;
        readonly RadioButton useTap, useHotkey, cycleWin, cycleHotkey;
        readonly ComboBox tapKey, cycleWinKey, cycleOrder, mouse;
        readonly NumericUpDown tapCount;
        readonly HotkeyBox previewBox, cycleBox, gatherBox;
        readonly CheckBox winArrow, useCycle, autoRescue, autoReturn, scaleSize, fastPreview, confirmAdmin, autoStart;

        public Settings Result { get; private set; }
        public bool AutoStart { get { return autoStart.Checked; } }

        public OptionsForm(KeyEngine engine, Settings s, bool autoStartEnabled)
        {
            this.engine = engine;
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Yu Gothic UI", 9.5f);
            Text = "WinTeleport オプション";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Icon = AppIcon.Load();
            ClientSize = new Size(400, 730);

            AddLabel(this, "ショートカットキー", 12, 10);
            var trigger = AddPanel(this, 24, 32, 364, 116);
            useTap = AddRadio(trigger, "特定のキーを数回叩く", 8, 2);
            tapKey = AddCombo(trigger, 36, 28, 88, Settings.TapKeyNames);
            AddLabel(trigger, "を", 130, 31);
            tapCount = new NumericUpDown { Left = 156, Top = 28, Width = 44, Minimum = 2, Maximum = 10, TextAlign = HorizontalAlignment.Right };
            trigger.Controls.Add(tapCount);
            AddLabel(trigger, "回叩く", 206, 31);
            useHotkey = AddRadio(trigger, "複数のキーを組み合わせる", 8, 58);
            previewBox = AddHotkeyBox(trigger, 36, 84, 190);
            winArrow = AddCheck(this, "Windowsキー + 矢印 で移動(&W)", 32, 152);

            useCycle = AddCheck(this, "順次移動キーを使う(&N)", 32, 180);
            var cycle = new GroupBox { Left = 20, Top = 184, Width = 368, Height = 158 };
            Controls.Add(cycle);
            cycleWin = AddRadio(cycle, "Windowsキーと組み合わせる", 28, 20);
            AddLabel(cycle, "Windowsキー +", 46, 47);
            cycleWinKey = AddCombo(cycle, 146, 44, 84, CycleKeys.Select(KeyNames.Of).ToArray());
            cycleHotkey = AddRadio(cycle, "複数のキーを組み合わせる", 28, 72);
            cycleBox = AddHotkeyBox(cycle, 46, 97, 190);
            AddLabel(cycle, "移動方向", 28, 129);
            cycleOrder = AddCombo(cycle, 100, 126, 136, Geometry.OrderNames);

            AddLabel(this, "画面の回収", 12, 354);
            AddLabel(this, "全ウィンドウをマウスのある画面へ集める", 32, 378);
            gatherBox = AddHotkeyBox(this, 60, 402, 190);
            autoRescue = AddCheck(this, "画面構成が変わったら画面外のウィンドウを自動で戻す", 32, 432);

            autoReturn = AddCheck(this, "外れたモニターが戻ったらウィンドウも元の位置に戻す", 32, 456);

            AddLabel(this, "マウス", 12, 490);
            AddLabel(this, "タイトルバーを", 32, 515);
            mouse = AddCombo(this, 124, 512, 170, new[] { "使わない", "中央ボタンでクリック", "戻るボタンでクリック", "進むボタンでクリック" });

            AddLabel(this, "その他のオプション", 12, 550);
            scaleSize = AddCheck(this, "解像度によって移動後のウィンドウサイズを調整する", 32, 572);
            fastPreview = AddCheck(this, "プレビューウィンドウを高速描画する", 32, 596);
            confirmAdmin = AddCheck(this, "管理者モード移行を確認する", 32, 620);
            autoStart = AddCheck(this, "Windowsの起動時に自動で開始する", 32, 644);

            Controls.Add(new Label { Left = 12, Top = 678, Width = 376, Height = 2, BorderStyle = BorderStyle.Fixed3D });
            var ok = new Button { Text = "OK", Left = 204, Top = 690, Width = 88, Height = 28, DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "キャンセル", Left = 300, Top = 690, Width = 88, Height = 28, DialogResult = DialogResult.Cancel };
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
            useCycle.BringToFront();

            Fill(s, autoStartEnabled);
            EventHandler update = (o, e) => UpdateEnabled(cycle);
            foreach (var r in new[] { useTap, useHotkey, cycleWin, cycleHotkey }) r.CheckedChanged += update;
            useCycle.CheckedChanged += update;
            UpdateEnabled(cycle);
            ok.Click += (o, e) => Result = Collect(s);
            ResumeLayout(false);
            PerformLayout();
        }

        void Fill(Settings s, bool autoStartEnabled)
        {
            useTap.Checked = s.UseTap;
            useHotkey.Checked = !s.UseTap;
            tapKey.SelectedIndex = Math.Max(0, Array.IndexOf(Settings.TapKeys, s.TapKey));
            tapCount.Value = s.TapCount;
            previewBox.Value = Hotkey.FromInt(s.PreviewHotkey);
            winArrow.Checked = s.WinArrow;
            useCycle.Checked = s.UseCycle;
            cycleWin.Checked = s.CycleWithWin;
            cycleHotkey.Checked = !s.CycleWithWin;
            cycleWinKey.SelectedIndex = Math.Max(0, Array.IndexOf(CycleKeys, s.CycleWinKey));
            cycleBox.Value = Hotkey.FromInt(s.CycleHotkey);
            cycleOrder.SelectedIndex = s.CycleOrder;
            gatherBox.Value = Hotkey.FromInt(s.GatherHotkey);
            autoRescue.Checked = s.AutoRescue;
            autoReturn.Checked = s.AutoReturn;
            mouse.SelectedIndex = s.Mouse;
            scaleSize.Checked = s.ScaleSize;
            fastPreview.Checked = s.FastPreview;
            confirmAdmin.Checked = s.ConfirmAdmin;
            autoStart.Checked = autoStartEnabled;
        }

        Settings Collect(Settings original)
        {
            Settings s = original.Clone();
            s.UseTap = useTap.Checked;
            s.TapKey = Settings.TapKeys[tapKey.SelectedIndex];
            s.TapCount = (int)tapCount.Value;
            s.PreviewHotkey = previewBox.Value.ToInt();
            s.WinArrow = winArrow.Checked;
            s.UseCycle = useCycle.Checked;
            s.CycleWithWin = cycleWin.Checked;
            s.CycleWinKey = CycleKeys[cycleWinKey.SelectedIndex];
            s.CycleHotkey = cycleBox.Value.ToInt();
            s.CycleOrder = cycleOrder.SelectedIndex;
            s.GatherHotkey = gatherBox.Value.ToInt();
            s.AutoRescue = autoRescue.Checked;
            s.AutoReturn = autoReturn.Checked;
            s.Mouse = mouse.SelectedIndex;
            s.ScaleSize = scaleSize.Checked;
            s.FastPreview = fastPreview.Checked;
            s.ConfirmAdmin = confirmAdmin.Checked;
            return s;
        }

        void UpdateEnabled(Control cycle)
        {
            tapKey.Enabled = tapCount.Enabled = useTap.Checked;
            previewBox.Enabled = useHotkey.Checked;
            foreach (Control c in cycle.Controls) c.Enabled = useCycle.Checked;
            cycleWinKey.Enabled = useCycle.Checked && cycleWin.Checked;
            cycleBox.Enabled = useCycle.Checked && cycleHotkey.Checked;
        }

        protected override void OnDeactivate(EventArgs e) { engine.Capture = null; base.OnDeactivate(e); }
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            var box = ActiveControl as HotkeyBox;
            if (box != null) box.BeginCapture();
        }
        protected override void OnFormClosed(FormClosedEventArgs e) { engine.Capture = null; base.OnFormClosed(e); }

        static void AddLabel(Control parent, string text, int x, int y)
        {
            parent.Controls.Add(new Label { Text = text, Left = x, Top = y, AutoSize = true });
        }

        static Panel AddPanel(Control parent, int x, int y, int w, int h)
        {
            var panel = new Panel { Left = x, Top = y, Width = w, Height = h };
            parent.Controls.Add(panel);
            return panel;
        }

        static RadioButton AddRadio(Control parent, string text, int x, int y)
        {
            var c = new RadioButton { Text = text, Left = x, Top = y, AutoSize = true };
            parent.Controls.Add(c);
            return c;
        }

        static CheckBox AddCheck(Control parent, string text, int x, int y)
        {
            var c = new CheckBox { Text = text, Left = x, Top = y, AutoSize = true };
            parent.Controls.Add(c);
            return c;
        }

        static ComboBox AddCombo(Control parent, int x, int y, int w, string[] items)
        {
            var c = new ComboBox { Left = x, Top = y, Width = w, DropDownStyle = ComboBoxStyle.DropDownList };
            c.Items.AddRange(items);
            parent.Controls.Add(c);
            return c;
        }

        HotkeyBox AddHotkeyBox(Control parent, int x, int y, int w)
        {
            var c = new HotkeyBox(engine) { Left = x, Top = y, Width = w };
            parent.Controls.Add(c);
            return c;
        }
    }

    /// <summary>押したキーの組み合わせをそのまま登録する入力欄。BackSpaceで「なし」になる。</summary>
    internal sealed class HotkeyBox : TextBox
    {
        readonly KeyEngine engine;
        Hotkey value;

        public HotkeyBox(KeyEngine engine) { this.engine = engine; ReadOnly = true; BackColor = SystemColors.Window; }

        public Hotkey Value
        {
            get { return value; }
            set { this.value = value; Text = value.ToString(); }
        }

        /// <summary>Windowsキーも拾えるよう、通常のKeyDownではなくフック経由で受け取る。</summary>
        public void BeginCapture()
        {
            engine.Capture = hotkey => BeginInvoke(new Action(() => Value = hotkey));
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); BeginCapture(); }
        protected override void OnLostFocus(EventArgs e) { engine.Capture = null; base.OnLostFocus(e); }
    }
}
