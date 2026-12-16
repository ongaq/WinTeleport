using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WinTeleport
{
    internal static class AppIcon
    {
        public static Icon Load() { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
    }

    /// <summary>常駐本体。タスクトレイとフックと移動処理をつなぐ。</summary>
    internal sealed class App : Form
    {
        const string AppName = "WinTeleport";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        readonly string settingsPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), AppName + ".ini");
        readonly KeyEngine engine = new KeyEngine();
        readonly InputHook hook;
        readonly Preview preview;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer displayTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        readonly System.Windows.Forms.Timer recordTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        readonly LayoutMemory memory = new LayoutMemory();
        volatile bool recordQueued;
        // 応答の遅いアプリを動かしても操作が固まらないよう、移動は専用スレッドで順番に行う
        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
        volatile List<WindowSnapshot> undo;
        bool dialogOpen;

        public App()
        {
            Text = AppName;
            ShowInTaskbar = false;
            bool firstRun = !File.Exists(settingsPath);
            engine.Settings = Settings.Load(settingsPath);

            preview = new Preview(engine);
            preview.OnMove = (hwnd, target) => Enqueue(() => MoveWindow(hwnd, monitors => Find(monitors, target), true));
            preview.OnGather = target => Enqueue(() => Gather(monitors => Find(monitors, target)));

            engine.OnCommand = c => Post(() => Execute(c));
            engine.OnPreviewKey = (vk, shift) => Post(() => preview.HandleKey(vk, shift));
            engine.OnPreviewDismiss = () => Post(preview.Close);
            engine.CanMove = CanMoveForeground;

            hook = new InputHook(engine);
            hook.OnTitleBarClick = hwnd => Post(() => OpenPreview(hwnd));
            hook.OnMouseDown = p => { if (engine.PreviewOpen) Post(() => preview.HandleMouseDown(p)); };

            tray = new NotifyIcon { Icon = AppIcon.Load(), Text = AppName + (IsElevated ? " (管理者)" : ""), Visible = true };
            tray.ContextMenuStrip = new ContextMenuStrip();
            tray.ContextMenuStrip.Opening += (o, e) => { BuildMenu(tray.ContextMenuStrip); e.Cancel = false; };
            tray.DoubleClick += (o, e) => ShowOptions();

            CreateHandle();
            new Thread(() => { foreach (Action job in jobs.GetConsumingEnumerable()) RunJob(job); }) { IsBackground = true, Name = "Mover" }.Start();
            hook.Start();

            displayTimer.Tick += (o, e) => { displayTimer.Stop(); Enqueue(SettleDisplays); };
            recordTimer.Tick += (o, e) => QueueRecord();
            recordTimer.Start();
            QueueRecord();
            SystemEvents.SessionSwitch += OnSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;

            if (!hook.Installed) Notify("キー入力の監視を開始できませんでした。トレイメニューからの操作だけ使えます。", ToolTipIcon.Warning);
            else if (firstRun)
            {
                SaveSettings();
                Notify("常駐しました。右ALTを2回叩くとプレビュー、" + Hotkey.FromInt(engine.Settings.GatherHotkey) + "で全ウィンドウを回収します。", ToolTipIcon.Info);
            }
        }

        /// <summary>メッセージ受信専用なので、このフォーム自体は表示しない。</summary>
        protected override void SetVisibleCore(bool value) { base.SetVisibleCore(false); }

        // ---- 操作 ----

        void Execute(Command command)
        {
            switch (command)
            {
                case Command.TogglePreview:
                    if (preview.IsOpen) preview.Close(); else OpenPreview(Native.GetForegroundWindow());
                    break;
                case Command.MoveLeft: MoveForeground((m, s) => Geometry.Neighbor(m, s, Direction.Left)); break;
                case Command.MoveRight: MoveForeground((m, s) => Geometry.Neighbor(m, s, Direction.Right)); break;
                case Command.MoveUp: MoveForeground((m, s) => Geometry.Neighbor(m, s, Direction.Up)); break;
                case Command.MoveDown: MoveForeground((m, s) => Geometry.Neighbor(m, s, Direction.Down)); break;
                case Command.Cycle:
                    int order = engine.Settings.CycleOrder;
                    MoveForeground((m, s) => Geometry.Next(m, s, order));
                    break;
                case Command.Gather: Enqueue(() => Gather(MonitorInfo.AtCursor)); break;
            }
        }

        void OpenPreview(IntPtr target)
        {
            if (!dialogOpen) preview.Open(target, engine.Settings.FastPreview);
        }

        static bool CanMoveForeground(Direction direction)
        {
            IntPtr hwnd = Native.GetForegroundWindow();
            if (!WindowMover.IsMovable(hwnd)) return false;
            List<MonitorInfo> monitors = MonitorInfo.GetAll();
            return monitors.Count > 1 && Geometry.Neighbor(monitors, WindowMover.Capture(hwnd, monitors).Monitor, direction) != null;
        }

        void MoveForeground(Func<IList<MonitorInfo>, MonitorInfo, MonitorInfo> choose)
        {
            IntPtr hwnd = Native.GetForegroundWindow();
            Enqueue(() =>
            {
                if (!WindowMover.IsMovable(hwnd)) return;
                MoveWindow(hwnd, monitors => choose(monitors, WindowMover.Capture(hwnd, monitors).Monitor), false);
            });
        }

        // ここから「管理者モード」の節までは、QueueRecordを除いて移動専用スレッドで動く

        void MoveWindow(IntPtr hwnd, Func<List<MonitorInfo>, MonitorInfo> choose, bool activate)
        {
            List<MonitorInfo> monitors = MonitorInfo.GetAll();
            MonitorInfo target = choose(monitors);
            if (target == null) return;
            MoveResult result = WindowMover.Move(hwnd, target, monitors, engine.Settings.ScaleSize);
            if (result == MoveResult.AccessDenied) { Post(OfferElevation); return; }
            if (result == MoveResult.NotResponding) { Notify("応答していないアプリのため移動できませんでした: " + WindowMover.Title(hwnd), ToolTipIcon.Warning); return; }
            if (!activate) return;
            if (Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, Native.SW_RESTORE);
            WindowMover.Activate(hwnd);
        }

        void Gather(Func<List<MonitorInfo>, MonitorInfo> choose)
        {
            List<MonitorInfo> monitors = MonitorInfo.GetAll();
            MonitorInfo target = choose(monitors);
            if (target == null) return;
            MoveMany(WindowMover.EnumerateMovable().Select(h => WindowMover.Capture(h, monitors))
                .Where(s => s.Monitor != target || !s.Reachable).ToList(), target, true);
        }

        void QueueRecord()
        {
            if (recordQueued || !engine.Settings.AutoReturn) return;
            recordQueued = true;
            Enqueue(RecordLayout);
        }

        void RecordLayout()
        {
            recordQueued = false;
            List<MonitorInfo> monitors = MonitorInfo.GetAll();
            if (monitors.Count == 0) return;
            List<WindowSnapshot> windows = WindowMover.EnumerateMovable().Select(h => WindowMover.Capture(h, monitors)).ToList();
            if (!memory.Record(monitors, windows, MonitorInfo.GetAll())) Post(OnDisplayChange);
        }

        void SettleDisplays()
        {
            List<MonitorInfo> monitors = MonitorInfo.GetAll();
            List<WindowSnapshot> windows = memory.Settle(monitors);
            if (engine.Settings.AutoReturn) ReturnWindows(windows, monitors);
            if (engine.Settings.AutoRescue) RescueUnreachable();
        }

        void ReturnWindows(List<WindowSnapshot> windows, List<MonitorInfo> monitors)
        {
            IntPtr foreground = Native.GetForegroundWindow();
            int moved = 0, denied = 0, failed = 0;
            foreach (WindowSnapshot s in Enumerable.Reverse(windows))
            {
                MoveResult? r = WindowMover.Return(s, monitors);
                if (r == MoveResult.Ok) moved++;
                else if (r == MoveResult.AccessDenied) denied++;
                else if (r != null) failed++;
            }
            if (moved > 0)
            {
                if (foreground != IntPtr.Zero) WindowMover.Activate(foreground);
                undo = null; // 外れていた間の回収は、これで取り消し済みになる
            }
            if (moved + denied + failed > 0) NotifyMoved(moved + "個のウィンドウを元の画面に戻しました。", denied, failed);
        }

        void NotifyMoved(string message, int denied, int failed)
        {
            if (denied > 0) message += "\n管理者権限のウィンドウ" + denied + "個は動かせません。トレイの「管理者モードで起動し直す」を使ってください。";
            if (failed > 0) message += "\n応答のないウィンドウ" + failed + "個は動かせませんでした。";
            Notify(message, denied + failed == 0 ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }

        void RescueUnreachable()
        {
            List<MonitorInfo> monitors = MonitorInfo.GetAll();
            if (monitors.Count == 0) return;
            MoveMany(WindowMover.EnumerateMovable().Select(h => WindowMover.Capture(h, monitors))
                .Where(s => !s.Reachable).ToList(), MonitorInfo.AtCursor(monitors), false);
        }

        void MoveMany(List<WindowSnapshot> windows, MonitorInfo target, bool byUser)
        {
            IntPtr foreground = Native.GetForegroundWindow();
            var moved = new List<WindowSnapshot>();
            int denied = 0, failed = 0;
            // 奥から順に動かすと、最大化で手前に出る窓があっても重なり順が保たれる
            foreach (WindowSnapshot s in Enumerable.Reverse(windows))
            {
                MoveResult r = WindowMover.MoveOne(s, target, engine.Settings.ScaleSize);
                if (r == MoveResult.Ok) moved.Add(s);
                else if (r == MoveResult.AccessDenied) denied++;
                else failed++;
            }
            if (moved.Count > 0 && foreground != IntPtr.Zero) WindowMover.Activate(foreground);
            if (moved.Count > 0) undo = moved;

            if (byUser || moved.Count > 0) NotifyMoved(moved.Count + "個のウィンドウを画面" + target.Number + "に集めました。", denied, failed);
        }

        void UndoGather()
        {
            List<WindowSnapshot> windows = undo;
            undo = null;
            if (windows == null) return;
            List<MonitorInfo> monitors = MonitorInfo.GetAll();
            foreach (WindowSnapshot s in windows) WindowMover.Restore(s, monitors);
        }

        static MonitorInfo Find(IEnumerable<MonitorInfo> monitors, MonitorInfo wanted)
        {
            return monitors.FirstOrDefault(m => m.Device == wanted.Device);
        }

        // ---- 管理者モード ----

        static bool IsElevated
        {
            get { using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        void OfferElevation()
        {
            if (dialogOpen) return;
            if (engine.Settings.ConfirmAdmin)
            {
                DialogResult answer;
                dialogOpen = true;
                // メッセージが隠れた画面に出ないよう、マウスのある画面に出す
                MonitorInfo m = MonitorInfo.AtCursor(MonitorInfo.GetAll());
                using (var owner = new Form { StartPosition = FormStartPosition.Manual, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Opacity = 0, TopMost = true,
                    Bounds = Geometry.CenterIn(m.Work, new Size(10, 10)) })
                {
                    owner.Show();
                    answer = MessageBox.Show(owner, "このウィンドウは管理者権限で動いているため、通常モードでは移動できません。\n管理者モードで起動し直しますか?",
                        AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                }
                dialogOpen = false;
                if (answer != DialogResult.Yes) return;
            }
            RestartElevated();
        }

        void RestartElevated()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Application.ExecutablePath, Program.RestartArgument) { UseShellExecute = true, Verb = "runas" });
            }
            catch (Win32Exception e)
            {
                const int ERROR_CANCELLED = 1223; // UACで「いいえ」を選んだだけなら、そのまま通常モードを続ける
                if (e.NativeErrorCode != ERROR_CANCELLED) Notify("管理者モードで起動できませんでした: " + e.Message, ToolTipIcon.Error);
                return;
            }
            Quit();
        }

        // ---- トレイと設定 ----

        void BuildMenu(ContextMenuStrip menu)
        {
            menu.Items.Clear();
            menu.Items.Add("プレビューを開く", null, (o, e) => OpenPreview(IntPtr.Zero));
            foreach (MonitorInfo m in MonitorInfo.GetAll())
            {
                MonitorInfo target = m;
                menu.Items.Add("全ウィンドウを画面" + m.Number + (m.Primary ? "(メイン)" : "") + "に集める", null,
                    (o, e) => Enqueue(() => Gather(monitors => Find(monitors, target))));
            }
            menu.Items.Add("直前の回収を元に戻す", null, (o, e) => Enqueue(UndoGather)).Enabled = undo != null;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("オプション...", null, (o, e) => ShowOptions());
            if (!IsElevated) menu.Items.Add("管理者モードで起動し直す", null, (o, e) => RestartElevated());
            menu.Items.Add("終了", null, (o, e) => Quit());
        }

        OptionsForm options;

        public void ShowOptions()
        {
            if (options != null) { options.Activate(); return; }
            if (dialogOpen) return;
            preview.Close();
            // WinFormsの拡大縮小はシステムDPI前提なので、この画面だけWindowsに拡縮を任せる
            IntPtr old = Native.SetThreadDpiAwarenessContext(new IntPtr(-2));
            try
            {
                dialogOpen = true;
                bool wasAutoStart = AutoStartEnabled;
                using (options = new OptionsForm(engine, engine.Settings, wasAutoStart))
                {
                    options.Shown += (o, e) => WindowMover.Activate(options.Handle);
                    if (options.ShowDialog() != DialogResult.OK) return;
                    engine.Settings = options.Result;
                    SaveSettings();
                    if (options.AutoStart != wasAutoStart) SetAutoStart(options.AutoStart);
                }
            }
            finally
            {
                options = null;
                dialogOpen = false;
                Native.SetThreadDpiAwarenessContext(old);
            }
        }

        void SaveSettings()
        {
            try { engine.Settings.Save(settingsPath); }
            catch (IOException e) { Notify("設定を保存できませんでした: " + e.Message, ToolTipIcon.Error); }
            catch (UnauthorizedAccessException e) { Notify("設定を保存できませんでした: " + e.Message, ToolTipIcon.Error); }
        }

        static string AutoStartCommand { get { return "\"" + Application.ExecutablePath + "\""; } }

        static bool AutoStartEnabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && string.Equals(key.GetValue(AppName) as string, AutoStartCommand, StringComparison.OrdinalIgnoreCase);
            }
        }

        static void SetAutoStart(bool enable)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
                if (enable) key.SetValue(AppName, AutoStartCommand); else key.DeleteValue(AppName, false);
        }

        // ---- 土台 ----

        void Post(Action action)
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
        }

        void Enqueue(Action job) { if (!jobs.IsAddingCompleted) jobs.Add(job); }

        void RunJob(Action job)
        {
            // 1回の移動の失敗で常駐ごと落とさず、内容は必ず知らせる
            try { job(); }
            catch (Exception e) { Notify("移動中にエラーが起きました: " + e.Message, ToolTipIcon.Error); }
        }

        void Notify(string message, ToolTipIcon icon)
        {
            if (InvokeRequired) Post(() => Notify(message, icon));
            else tray.ShowBalloonTip(4000, AppName, message, icon);
        }

        void OnSessionSwitch(object sender, SessionSwitchEventArgs e) { if (e.Reason == SessionSwitchReason.SessionUnlock) hook.Reinstall(); }
        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) hook.Reinstall(); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x7E) OnDisplayChange(); // WM_DISPLAYCHANGE
            base.WndProc(ref m);
        }

        /// <summary>続けて何度も呼ばれるので、2秒間変化がなくなってから処理する。</summary>
        void OnDisplayChange()
        {
            memory.Changing(MonitorInfo.GetAll());
            Post(preview.Close);
            displayTimer.Stop();
            displayTimer.Start();
        }

        void Quit()
        {
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            recordTimer.Stop();
            displayTimer.Stop();
            preview.Close();
            hook.Dispose();
            jobs.CompleteAdding();
            tray.Visible = false;
            tray.Dispose();
            Application.ExitThread();
        }
    }

    internal static class Program
    {
        public const string RestartArgument = "--restart";

        [STAThread]
        static void Main(string[] args)
        {
            bool restarting = args.Contains(RestartArgument);
            using (var mutex = new Mutex(false, @"Local\WinTeleport.Instance"))
            using (var showOptions = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\WinTeleport.ShowOptions"))
            {
                bool owned;
                // 管理者モードへの切り替え時は、前の自分が終わるまで待つ
                try { owned = mutex.WaitOne(restarting ? 5000 : 0); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned) { showOptions.Set(); return; } // 二重起動したら、動いている方の設定画面を開く

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var app = new App();
                ThreadPool.RegisterWaitForSingleObject(showOptions, (s, timeout) => app.BeginInvoke(new Action(app.ShowOptions)), null, -1, false);
                Application.Run();
                mutex.ReleaseMutex();
            }
        }
    }
}
