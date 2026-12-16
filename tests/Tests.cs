using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace WinTeleport
{
    /// <summary>外部ライブラリなしの小さなテスト。統合テストは自分で開いたウィンドウだけを動かす。</summary>
    internal static class Tests
    {
        static int failures, passes;

        [STAThread]
        static int Main()
        {
            LayoutTests();
            KeyTests();
            SettingsTests();
            MemoryTests();
            WindowTests();
            ReturnTests();
            Console.WriteLine("\n" + passes + " passed, " + failures + " failed");
            return failures == 0 ? 0 : 1;
        }

        static void Check(string name, bool ok, object detail = null)
        {
            if (ok) passes++; else failures++;
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + name + (ok || detail == null ? "" : "  -> " + detail));
        }

        static MonitorInfo Mon(string name, int x, int y, int w, int h, int barTop = 0)
        {
            return new MonitorInfo { Device = name, Id = name, Bounds = new Rectangle(x, y, w, h), Work = new Rectangle(x, y + barTop, w, h - barTop) };
        }

        static void LayoutTests()
        {
            Console.WriteLine("[Layout]");
            var a = Mon("a", 0, 0, 3840, 2160);
            var b = Mon("b", 3840, -6, 1920, 1080);
            var c = Mon("c", 0, -1440, 2560, 1440);
            var two = new List<MonitorInfo> { b, a };
            var three = new List<MonitorInfo> { a, b, c };

            Check("右隣", Geometry.Neighbor(two, a, Direction.Right) == b);
            Check("左隣", Geometry.Neighbor(two, b, Direction.Left) == a);
            Check("端では移動先なし", Geometry.Neighbor(two, a, Direction.Left) == null);
            Check("6pxのずれを上下と誤認しない", Geometry.Neighbor(two, a, Direction.Up) == null && Geometry.Neighbor(two, b, Direction.Down) == null);
            Check("上の画面", Geometry.Neighbor(three, a, Direction.Up) == c);
            Check("順次移動は一周する", Geometry.Next(two, a, 0) == b && Geometry.Next(two, b, 0) == a);
            Check("逆順の順次移動", Geometry.Next(three, b, 1) == a && Geometry.Next(three, a, 1) == c);
            Check("1画面なら順次移動なし", Geometry.Next(new[] { a }, a, 0) == null);

            Check("画面外の窓は最寄りに属する", Geometry.MonitorOf(two, new Rectangle(9000, 100, 500, 500)) == b);
            Check("画面外は到達不能", !Geometry.IsReachable(two, new Rectangle(9000, 100, 500, 500)));
            Check("5pxだけ見えていても到達不能", !Geometry.IsReachable(two, new Rectangle(5755, 100, 500, 500)));
            Check("半分見えていれば到達可能", Geometry.IsReachable(two, new Rectangle(5500, 100, 500, 500)));
            Check("小さい窓でも全部見えていれば到達可能", Geometry.IsReachable(two, new Rectangle(10, 10, 20, 10)));

            Check("拡縮あり", Geometry.MapSize(new Size(1920, 1080), a.Work, b.Work, true, true) == new Size(960, 540));
            Check("拡縮なしでも画面には収める", Geometry.MapSize(new Size(3000, 500), a.Work, b.Work, false, true) == new Size(1920, 500));
            Check("サイズ固定の窓は変えない", Geometry.MapSize(new Size(3000, 500), a.Work, b.Work, true, false) == new Size(3000, 500));
            Check("右下に寄せた窓は右下のまま",
                Geometry.MapPosition(new Rectangle(3440, 1860, 400, 300), a.Work, b.Work, new Size(400, 300)) == new Rectangle(5360, 774, 400, 300));
            Rectangle wild = Geometry.MapPosition(new Rectangle(-5000, 9000, 400, 300), a.Work, b.Work, new Size(400, 300));
            Check("はみ出していた窓も画面内に収まる", b.Work.Contains(wild), wild);
        }

        sealed class Keys2
        {
            public readonly KeyEngine Engine = new KeyEngine();
            public readonly List<string> Log = new List<string>();
            uint now = 1000;
            public int Masks;
            public Keys2()
            {
                Engine.OnCommand = c => Log.Add(c.ToString());
                Engine.OnPreviewKey = (vk, shift) => Log.Add("key" + vk + (shift ? "s" : ""));
                Engine.OnPreviewDismiss = () => Log.Add("dismiss");
                Engine.SendMask = () => Masks++;
            }
            public bool Down(int vk, Mods m = Mods.None, uint wait = 50) { now += wait; return Engine.Process(vk, true, m, now); }
            public bool Up(int vk, Mods m = Mods.None, uint wait = 50) { now += wait; return Engine.Process(vk, false, m, now); }
            public void Tap(int vk, uint gap = 50, uint hold = 50) { Down(vk, Mods.None, gap); Up(vk, Mods.None, hold); }
            public string Take() { string s = string.Join(",", Log); Log.Clear(); return s; }
        }

        static void KeyTests()
        {
            Console.WriteLine("[Keys]");
            const int RAlt = 0xA5, LWin = 0x5B, Right = 0x27, Esc = 0x1B, Home = 0x24;
            string got;

            var k = new Keys2();
            k.Tap(RAlt); Check("1回では発動しない", k.Take() == "");
            k.Tap(RAlt); Check("右ALT2回でプレビュー", k.Take() == "TogglePreview");
            k.Tap(RAlt); k.Tap(RAlt, 900); Check("間隔が空いたら発動しない", k.Take() == "");
            k = new Keys2(); k.Tap(RAlt); k.Tap('A'); k.Tap(RAlt); Check("間に別のキーが入れば発動しない", k.Take() == "");
            k = new Keys2(); k.Tap(RAlt, 50, 800); k.Tap(RAlt); Check("長押しは数えない", k.Take() == "");
            k = new Keys2(); k.Tap(0xA4); k.Tap(0xA4); Check("左ALTでは発動しない", k.Take() == "");
            k = new Keys2(); k.Down(RAlt); k.Down(RAlt, Mods.Alt); k.Down(RAlt, Mods.Alt); k.Up(RAlt); Check("自動連打は1回と数える", k.Take() == "");
            k = new Keys2(); k.Tap(RAlt); k.Engine.ResetTap(); k.Tap(RAlt); Check("間にクリックが入れば発動しない", k.Take() == "");

            k = new Keys2();
            k.Down(LWin);
            bool down = k.Down(Right, Mods.Win), repeat = k.Down(Right, Mods.Win), up = k.Up(Right, Mods.Win), win = k.Up(LWin);
            got = k.Take();
            Check("Win+→は1回だけ発動", got == "MoveRight", got);
            Check("矢印だけ止めてWinは通す", down && repeat && up && !win);
            Check("スタートメニュー抑止の入力を送る", k.Masks == 1, k.Masks);
            Check("Win+Shift+→は触らない", !k.Down(Right, Mods.Win | Mods.Shift) && k.Take() == "");
            k.Engine.CanMove = d => false;
            k.Up(Right);
            Check("移動先が無ければWindowsに任せる", !k.Down(Right, Mods.Win) && k.Take() == "");

            k = new Keys2();
            Check("Win+Escで順次移動", k.Down(Esc, Mods.Win) && k.Take() == "Cycle");
            k.Up(Esc);
            Check("Esc単独は通す", !k.Down(Esc) && k.Take() == "");
            Check("Ctrl+Alt+Homeで回収", k.Down(Home, Mods.Ctrl | Mods.Alt) && k.Take() == "Gather");
            Check("連打設定中はCtrl+Shift+Xを奪わない", !k.Down('X', Mods.Ctrl | Mods.Shift) && k.Take() == "");
            k.Up('X');
            k.Engine.Settings = new Settings { UseTap = false, WinArrow = false, UseCycle = false };
            Check("組み合わせ設定ならCtrl+Shift+X", k.Down('X', Mods.Ctrl | Mods.Shift) && k.Take() == "TogglePreview");
            k.Tap(RAlt); k.Tap(RAlt); Check("組み合わせ設定中は連打を見ない", k.Take() == "");
            Check("無効にした機能は触らない", !k.Down(Right, Mods.Win) && !k.Down(Esc, Mods.Win) && k.Take() == "");

            k = new Keys2(); k.Engine.PreviewOpen = true;
            Check("プレビュー中の矢印", k.Down(Right) && k.Take() == "key39");
            Check("プレビュー中のShift+数字", k.Down('2', Mods.Shift) && k.Take() == "key50s");
            Check("関係ないキーは閉じて通す", !k.Down('Q') && k.Take() == "dismiss");

            k = new Keys2();
            var captured = new Hotkey();
            k.Engine.Capture = h => captured = h;
            Check("登録中はWin+→を記録し発動しない", k.Down(Right, Mods.Win) && k.Take() == "" && captured.ToString() == "Windows + →", captured);
            k.Down('A'); Check("修飾なしの文字は登録しない", captured.Vk == Right);
            k.Down(0x08); Check("BackSpaceでなし", captured.IsNone && captured.ToString() == "なし");
            Check("Escは設定画面へ通す", !k.Down(Esc));
        }

        static void SettingsTests()
        {
            Console.WriteLine("[Settings]");
            string path = Path.Combine(Path.GetTempPath(), "winteleport-test-" + Guid.NewGuid().ToString("N") + ".ini");
            try
            {
                Check("ファイルなしは既定値", Settings.Load(path).TapKey == 0xA5);
                new Settings { TapCount = 3, ScaleSize = false, CycleHotkey = new Hotkey(Mods.Win | Mods.Ctrl, 'Z').ToInt() }.Save(path);
                Settings s = Settings.Load(path);
                Check("保存して読み戻せる", s.TapCount == 3 && !s.ScaleSize && Hotkey.FromInt(s.CycleHotkey).ToString() == "Ctrl + Windows + Z");
                File.WriteAllText(path, "TapCount=999\nTapKey=1\nMouse=abc\nUnknown=1\nCycleOrder=-4\nWinArrow=False");
                s = Settings.Load(path);
                Check("壊れた値は補正する", s.TapCount == 10 && s.TapKey == 0xA5 && s.Mouse == 1 && s.CycleOrder == 0 && !s.WinArrow);
            }
            finally { File.Delete(path); }
        }

        static void MemoryTests()
        {
            Console.WriteLine("[LayoutMemory]");
            var a = Mon("a", 0, 0, 1920, 1080);
            var b = Mon("b", 1920, 0, 1920, 1080);
            var c = Mon("c", 1920, 0, 1920, 1080);
            MonitorInfo[] ab = { a, b }, onlyA = { a }, onlyB = { b }, ac = { a, c }, none = { };
            Func<int, MonitorInfo, WindowSnapshot> win = (id, m) => new WindowSnapshot { Hwnd = new IntPtr(id), Monitor = m };
            Func<List<WindowSnapshot>, string> ids = l => string.Join(",", l.Select(w => w.Hwnd.ToInt32()));
            var both = new List<WindowSnapshot> { win(1, a), win(2, b), win(3, b) };
            var reduced = new List<WindowSnapshot> { win(1, a), win(2, a), win(3, a) };
            string got;

            var m1 = new LayoutMemory();
            m1.Record(ab, both, ab);
            m1.Changing(onlyA);
            Check("外れた時は何も戻さない", m1.Settle(onlyA).Count == 0);
            m1.Record(onlyA, reduced, onlyA);
            m1.Changing(ab);
            got = ids(m1.Settle(ab));
            Check("戻ったモニターの窓だけを返す", got == "2,3", got);
            m1.Changing(ab);
            Check("構成が同じなら何も戻さない", m1.Settle(ab).Count == 0);
            m1.Changing(onlyB); m1.Settle(onlyB); m1.Changing(ab);
            got = ids(m1.Settle(ab));
            Check("メイン側が外れて戻る場合", got == "1", got);

            var m2 = new LayoutMemory();
            m2.Record(ab, both, ab);
            m2.Changing(onlyA);
            m2.Record(ab, reduced, ab);
            m2.Changing(ab);
            got = ids(m2.Settle(ab));
            Check("落ち着く前に戻っても復帰し、途中の配置は記録しない", got == "2,3", got);

            var m3 = new LayoutMemory();
            m3.Record(ab, both, ab);
            m3.Record(ab, reduced, onlyA);
            m3.Changing(onlyA); m3.Settle(onlyA); m3.Changing(ab);
            got = ids(m3.Settle(ab));
            Check("調べている途中で外れた記録は捨てる", got == "2,3", got);

            var m4 = new LayoutMemory();
            m4.Record(ab, both, ab);
            m4.Changing(none); m4.Settle(none);
            m4.Changing(onlyA); m4.Settle(onlyA);
            m4.Changing(ab);
            got = ids(m4.Settle(ab));
            Check("全部消えてから1枚ずつ戻る場合", got == "2,3", got);

            var m5 = new LayoutMemory();
            m5.Record(ab, both, ab);
            m5.Changing(onlyA); m5.Settle(onlyA); m5.Changing(ac);
            Check("別のモニターをつないだ時は戻さない", m5.Settle(ac).Count == 0);
            Check("通知なしの構成変化に気づく", m5.Record(ac, both, ac) && !m5.Record(onlyA, reduced, onlyA));
            Check("記録がなくても落ちない", new LayoutMemory().Settle(ab).Count == 0);
        }

        // ---- 実ウィンドウでの統合テスト ----

        /// <summary>実際のモニターは外さず、一覧から片方を除いた状態を作って、外れて戻る流れを再現する。</summary>
        static void ReturnTests()
        {
            Console.WriteLine("[Return]");
            List<MonitorInfo> all = MonitorInfo.GetAll();
            Check("モニターの識別子が重複しない", all.Select(m => m.Id).Distinct().Count() == all.Count && all.All(m => m.Id.StartsWith(@"\\?\")), string.Join(" ", all.Select(m => m.Id)));
            if (all.Count < 2) { Console.WriteLine("  (1画面のため省略)"); return; }
            foreach (var gone in all.Take(2))
            {
                MonitorInfo stay = all.First(m => m != gone);
                string label = "画面" + gone.Number + "が外れて戻る: ";
                var rest = new List<MonitorInfo> { stay };
                Func<int, Rectangle> at = i => new Rectangle(gone.Work.X + 150 * i, gone.Work.Y + 120 * i, 900, 600);
                Form normal = OpenForm(at(1), FormBorderStyle.Sizable, new IntPtr(-4)), max = OpenForm(at(2), FormBorderStyle.Sizable, new IntPtr(-4)),
                    min = OpenForm(at(3), FormBorderStyle.Sizable, new IntPtr(-4)), opened = OpenForm(at(4), FormBorderStyle.Sizable, new IntPtr(-4)),
                    closed = OpenForm(at(5), FormBorderStyle.Sizable, new IntPtr(-4)), other = OpenForm(new Rectangle(stay.Work.X + 100, stay.Work.Y + 100, 900, 600), FormBorderStyle.Sizable, new IntPtr(-4));
                OnForm(max, () => max.WindowState = FormWindowState.Maximized);
                OnForm(min, () => min.WindowState = FormWindowState.Minimized);
                OnForm(opened, () => opened.WindowState = FormWindowState.Minimized);
                Thread.Sleep(150);

                IntPtr[] hwnds = new[] { normal, max, min, opened, closed, other }.Select(Handle).ToArray();
                List<WindowSnapshot> before = hwnds.Select(h => WindowMover.Capture(h, all)).ToList();
                var memory = new LayoutMemory();
                memory.Record(all, before, all);

                // 外れた: 全部が残った画面へ寄せられ、その間に表示状態も変わる
                memory.Changing(rest);
                memory.Settle(rest);
                foreach (IntPtr h in hwnds) WindowMover.MoveOne(WindowMover.Capture(h, all), stay, true);
                OnForm(normal, () => normal.WindowState = FormWindowState.Minimized);
                OnForm(max, () => max.WindowState = FormWindowState.Normal);
                OnForm(opened, () => opened.WindowState = FormWindowState.Normal);
                Close(closed);
                Thread.Sleep(150);
                Rectangle otherFrame = WindowMover.VisibleFrame(hwnds[5]);

                memory.Changing(all);
                List<WindowSnapshot> back = memory.Settle(all);
                Check(label + "対象は外れた画面の窓だけ", back.Count == 5 && back.All(s => s.Hwnd != hwnds[5]), back.Count);
                MoveResult?[] results = back.Select(s => WindowMover.Return(s, all)).ToArray();
                Thread.Sleep(250);
                Check(label + "閉じた窓は飛ばす", results[4] == null && results.Take(4).All(r => r == MoveResult.Ok), string.Join(",", results));

                WindowSnapshot n = WindowMover.Capture(hwnds[0], all), x = WindowMover.Capture(hwnds[1], all), i1 = WindowMover.Capture(hwnds[2], all), o = WindowMover.Capture(hwnds[3], all);
                Check(label + "位置と大きさが完全に戻る", n.State == ShowState.Normal && n.Frame == before[0].Frame, n.State + " " + n.Frame + " want " + before[0].Frame);
                Check(label + "最大化も戻る", x.State == ShowState.Maximized && x.Monitor == gone && Near(x.Frame.X, before[1].Frame.X, 14) && Near(x.Frame.Width, before[1].Frame.Width, 20), x.State + " " + x.Frame + " want " + before[1].Frame);
                Check(label + "最小化のまま位置だけ戻る", i1.State == ShowState.Minimized && i1.Frame == before[2].Frame, i1.State + " " + i1.Frame + " want " + before[2].Frame);
                Check(label + "途中で開いた窓は開いたまま戻る", o.State == ShowState.Normal && o.Monitor == gone, o.State + " " + o.Frame);
                Check(label + "残っていた画面の窓は動かない", WindowMover.VisibleFrame(hwnds[5]) == otherFrame);
                Check(label + "戻し終えた窓は二度動かさない", WindowMover.Return(before[0], all) == null);

                // 戻ってきた時に並びが変わっていた場合
                var moved = new MonitorInfo { Id = gone.Id, Device = gone.Device, Work = gone.Work, Bounds = gone.Bounds };
                var old = new MonitorInfo { Id = gone.Id, Device = gone.Device, Work = gone.Work, Bounds = gone.Bounds };
                old.Work.Offset(5000, 700); old.Bounds.Offset(5000, 700);
                Rectangle shifted = before[0].Frame; shifted.Offset(5000, 700);
                WindowMover.Restore(new WindowSnapshot { Hwnd = hwnds[0], Thread = before[0].Thread, Frame = shifted, Monitor = old }, new List<MonitorInfo> { stay, moved });
                Thread.Sleep(80);
                Rectangle f = WindowMover.VisibleFrame(hwnds[0]);
                Check(label + "並びが変わっても画面内の同じ位置", Near(f.X, before[0].Frame.X) && Near(f.Y, before[0].Frame.Y) && Near(f.Width, before[0].Frame.Width), f + " want " + before[0].Frame);
                foreach (Form w in new[] { normal, max, min, opened, other }) Close(w);
            }
        }

        static T OnForm<T>(Form f, Func<T> action) { return (T)f.Invoke(action); }

        static Form OpenForm(Rectangle bounds, FormBorderStyle style, IntPtr dpiContext, Form owner = null)
        {
            Form form = null;
            var ready = new ManualResetEvent(false);
            ThreadStart create = () =>
            {
                Native.SetThreadDpiAwarenessContext(dpiContext);
                form = new Form { Text = "WinTeleport test window", StartPosition = FormStartPosition.Manual, FormBorderStyle = style, ShowInTaskbar = true };
                if (owner != null) form.Owner = owner;
                form.Shown += (o, e) => ready.Set();
            };
            if (owner != null)
            {
                owner.Invoke(new Action(() => { create(); form.Show(); }));
            }
            else
            {
                var t = new Thread(() => { create(); Application.Run(form); }) { IsBackground = true };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
            ready.WaitOne(5000);
            Native.SetWindowPos(Handle(form), IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            Native.SetWindowPos(Handle(form), IntPtr.Zero, bounds.X, bounds.Y, bounds.Width, bounds.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
            return form;
        }

        static IntPtr Handle(Form f) { return OnForm(f, () => f.Handle); }
        static void Close(Form f) { f.Invoke(new Action(f.Close)); }
        static bool Near(int a, int b, int tolerance = 3) { return Math.Abs(a - b) <= tolerance; }

        static void WindowTests()
        {
            Console.WriteLine("[Windows]");
            List<MonitorInfo> monitors = MonitorInfo.GetAll();
            foreach (var m in monitors) Console.WriteLine("  画面" + m.Number + " " + m.Device + " " + m.Bounds + " work " + m.Work + " dpi " + m.Dpi + (m.Primary ? " primary" : ""));
            if (monitors.Count < 2) { Console.WriteLine("  (1画面のため省略)"); return; }

            foreach (var context in new[] { new { Name = "PMv2", Value = new IntPtr(-4) }, new { Name = "DPI非対応", Value = new IntPtr(-1) } })
                foreach (var src in monitors)
                {
                    MonitorInfo dst = Geometry.Next(monitors, src, 0);
                    string label = context.Name + " 画面" + src.Number + "→" + dst.Number + " ";
                    var start = new Rectangle(src.Work.X + 200, src.Work.Y + 150, 1000, 700);
                    Form f = OpenForm(start, FormBorderStyle.Sizable, context.Value);
                    IntPtr h = Handle(f);

                    WindowSnapshot before = WindowMover.Capture(h, monitors);
                    Check(label + "現在の画面を正しく判定", before.Monitor == src, before.Frame);
                    MoveResult r = WindowMover.Move(h, dst, monitors, true);
                    Thread.Sleep(80);
                    WindowSnapshot after = WindowMover.Capture(h, monitors);
                    Size want = Geometry.MapSize(before.Frame.Size, src.Work, dst.Work, true, true);
                    Check(label + "移動して画面内", r == MoveResult.Ok && after.Monitor == dst && dst.Work.Contains(after.Frame), r + " " + after.Frame);
                    Check(label + "サイズ換算", Near(after.Frame.Width, want.Width) && Near(after.Frame.Height, want.Height), after.Frame.Size + " want " + want);

                    WindowMover.Restore(before, monitors);
                    Thread.Sleep(80);
                    Rectangle back = WindowMover.Capture(h, monitors).Frame;
                    Check(label + "元に戻す", Near(back.X, before.Frame.X) && Near(back.Y, before.Frame.Y) && Near(back.Width, before.Frame.Width), back + " want " + before.Frame);

                    OnForm(f, () => f.WindowState = FormWindowState.Maximized);
                    Thread.Sleep(80);
                    WindowSnapshot max = WindowMover.Capture(h, monitors);
                    Check(label + "最大化中の復元位置を読める", max.Monitor == src && Near(max.Frame.X, back.X, 14) && Near(max.Frame.Y, back.Y, 14), max.Frame + " want " + back);
                    WindowMover.Move(h, dst, monitors, true);
                    Thread.Sleep(150);
                    Rectangle frame = WindowMover.VisibleFrame(h);
                    Check(label + "最大化のまま移動", Native.IsZoomed(h) && Near(frame.X, dst.Work.X, 12) && Near(frame.Y, dst.Work.Y, 12)
                        && Near(frame.Width, dst.Work.Width, 24) && Near(frame.Height, dst.Work.Height, 24), frame);
                    WindowMover.Restore(max, monitors);
                    Thread.Sleep(150);
                    Check(label + "最大化を元に戻す", Native.IsZoomed(h) && WindowMover.Capture(h, monitors).Monitor == src);

                    OnForm(f, () => f.WindowState = FormWindowState.Normal);
                    OnForm(f, () => f.WindowState = FormWindowState.Minimized);
                    Thread.Sleep(80);
                    Check(label + "最小化中の所属画面", WindowMover.Capture(h, monitors).Monitor == src);
                    WindowMover.Move(h, dst, monitors, true);
                    Check(label + "最小化のまま移動", Native.IsIconic(h));
                    Native.ShowWindow(h, Native.SW_RESTORE);
                    Thread.Sleep(250);
                    after = WindowMover.Capture(h, monitors);
                    Check(label + "復元すると移動先に出る", after.Monitor == dst && dst.Work.Contains(after.Frame), after.Frame);
                    Close(f);
                }

            MonitorInfo first = monitors[0], second = monitors[1];

            Form lost = OpenForm(new Rectangle(monitors.Max(m => m.Bounds.Right) + 3000, 300, 900, 600), FormBorderStyle.Sizable, new IntPtr(-4));
            WindowSnapshot gone = WindowMover.Capture(Handle(lost), monitors);
            Check("画面外の窓を検出", !gone.Reachable, gone.Frame);
            Check("画面外の窓を回収", WindowMover.Move(Handle(lost), first, monitors, true) == MoveResult.Ok);
            Thread.Sleep(80);
            Check("回収後は画面内", first.Work.Contains(WindowMover.VisibleFrame(Handle(lost))), WindowMover.VisibleFrame(Handle(lost)));
            Close(lost);

            Form fixedForm = OpenForm(new Rectangle(first.Work.X + 300, first.Work.Y + 300, 500, 400), FormBorderStyle.FixedDialog, new IntPtr(-4));
            WindowMover.Move(Handle(fixedForm), second, monitors, true);
            Thread.Sleep(80);
            Check("サイズ固定の窓も画面内へ", second.Work.Contains(WindowMover.VisibleFrame(Handle(fixedForm))));
            Close(fixedForm);

            Form full = OpenForm(first.Bounds, FormBorderStyle.None, new IntPtr(-4));
            WindowMover.Move(Handle(full), second, monitors, true);
            Thread.Sleep(80);
            Check("全画面の窓は全画面のまま", WindowMover.VisibleFrame(Handle(full)) == second.Bounds, WindowMover.VisibleFrame(Handle(full)));
            Close(full);

            Form parent = OpenForm(new Rectangle(first.Work.X + 200, first.Work.Y + 200, 900, 700), FormBorderStyle.Sizable, new IntPtr(-4));
            Form child = OpenForm(new Rectangle(first.Work.X + 300, first.Work.Y + 300, 400, 300), FormBorderStyle.FixedDialog, new IntPtr(-4), parent);
            WindowMover.Move(Handle(child), second, monitors, true);
            Thread.Sleep(80);
            Check("ダイアログと親が一緒に動く", WindowMover.Capture(Handle(parent), monitors).Monitor == second && WindowMover.Capture(Handle(child), monitors).Monitor == second);
            Check("一覧に含まれる", WindowMover.EnumerateMovable().Contains(Handle(parent)));
            Rectangle pf = WindowMover.VisibleFrame(Handle(parent));
            OnForm(parent, () => { parent.TopMost = true; return 0; });
            Thread.Sleep(80);
            Check("タイトルバー判定", InputHook.TitleBarAt(new Native.POINT { X = pf.X + pf.Width / 2, Y = pf.Y + 14 }) == Handle(parent));
            Check("中身はタイトルバーではない", InputHook.TitleBarAt(new Native.POINT { X = pf.X + 20, Y = pf.Bottom - 30 }) == IntPtr.Zero);
            Close(parent);
        }
    }
}
