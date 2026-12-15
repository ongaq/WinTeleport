using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace WinTeleport
{
    /// <summary>
    /// キーボードとマウスの低レベルフック。画面描画などで遅れるとWindowsにフックを外されるため、専用スレッドで動かす。
    /// </summary>
    internal sealed class InputHook : IDisposable
    {
        const uint WM_QUIT = 0x12, WM_APP_REINSTALL = 0x8001;
        static readonly IntPtr OwnInput = new IntPtr(0x57544C50);

        readonly KeyEngine engine;
        readonly Thread thread;
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        Native.HookProc keyProc, mouseProc;
        IntPtr keyHook, mouseHook;
        uint threadId;
        uint swallowedUp;

        /// <summary>タイトルバーが設定のボタンで押された。</summary>
        public Action<IntPtr> OnTitleBarClick = h => { };
        /// <summary>いずれかのボタンが押された(画面座標)。</summary>
        public Action<Point> OnMouseDown = p => { };

        public bool Installed { get { return keyHook != IntPtr.Zero && mouseHook != IntPtr.Zero; } }

        public InputHook(KeyEngine engine)
        {
            this.engine = engine;
            engine.SendMask = SendMask;
            thread = new Thread(Run) { IsBackground = true, Name = "InputHook", Priority = ThreadPriority.AboveNormal };
        }

        public void Start() { thread.Start(); ready.WaitOne(); }

        /// <summary>スリープ復帰やロック解除の後に、外れているかもしれないフックを張り直す。</summary>
        public void Reinstall() { Native.PostThreadMessage(threadId, WM_APP_REINSTALL, IntPtr.Zero, IntPtr.Zero); }

        public void Dispose()
        {
            Native.PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            thread.Join(1000);
        }

        void Run()
        {
            threadId = Native.GetCurrentThreadId();
            keyProc = KeyProc;
            mouseProc = MouseProc;
            Native.MSG msg;
            Native.PeekMessage(out msg, IntPtr.Zero, 0, 0, 0);
            Install();
            ready.Set();
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
                if (msg.Message == WM_APP_REINSTALL) { Uninstall(); Install(); }
            Uninstall();
        }

        void Install()
        {
            IntPtr module = Native.GetModuleHandle(null);
            keyHook = Native.SetWindowsHookEx(13, keyProc, module, 0);
            mouseHook = Native.SetWindowsHookEx(14, mouseProc, module, 0);
        }

        void Uninstall()
        {
            if (keyHook != IntPtr.Zero) Native.UnhookWindowsHookEx(keyHook);
            if (mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(mouseHook);
            keyHook = mouseHook = IntPtr.Zero;
        }

        IntPtr KeyProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code == 0)
            {
                var data = (Native.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.KBDLLHOOKSTRUCT));
                if (data.ExtraInfo != OwnInput)
                {
                    int msg = wParam.ToInt32();
                    bool down = msg == 0x100 || msg == 0x104;
                    if (engine.Process((int)data.VkCode, down, CurrentMods(), data.Time)) return new IntPtr(1);
                }
            }
            return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
        {
            uint msg = (uint)wParam.ToInt32();
            if (code == 0 && msg != 0x200) // WM_MOUSEMOVEは即座に通す
            {
                var data = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                uint button = msg | (data.MouseData & 0xFFFF0000);
                if (msg == 0x201 || msg == 0x204 || msg == 0x207 || msg == 0x20B)
                {
                    engine.ResetTap();
                    OnMouseDown(new Point(data.Point.X, data.Point.Y));
                    if (button == TriggerDown(engine.Settings.Mouse))
                    {
                        IntPtr hwnd = TitleBarAt(data.Point);
                        if (hwnd != IntPtr.Zero)
                        {
                            swallowedUp = button + 1;
                            OnTitleBarClick(hwnd);
                            return new IntPtr(1);
                        }
                    }
                }
                else if (swallowedUp != 0 && button == swallowedUp)
                {
                    swallowedUp = 0;
                    return new IntPtr(1);
                }
            }
            return Native.CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        static uint TriggerDown(int trigger)
        {
            switch ((MouseTrigger)trigger)
            {
                case MouseTrigger.Middle: return 0x207;
                case MouseTrigger.X1: return 0x20B | 0x10000;
                case MouseTrigger.X2: return 0x20B | 0x20000;
                default: return 0;
            }
        }

        /// <summary>座標がタイトルバー上なら、そのトップレベルウィンドウを返す。</summary>
        public static IntPtr TitleBarAt(Native.POINT point)
        {
            const uint WM_NCHITTEST = 0x84, SMTO_ABORTIFHUNG = 2;
            const int HTTRANSPARENT = -1, HTCAPTION = 2;
            IntPtr hwnd = Native.WindowFromPoint(point);
            IntPtr lParam = new IntPtr((point.Y << 16) | (point.X & 0xFFFF));
            while (hwnd != IntPtr.Zero)
            {
                IntPtr result;
                if (Native.SendMessageTimeout(hwnd, WM_NCHITTEST, IntPtr.Zero, lParam, SMTO_ABORTIFHUNG, 60, out result) == IntPtr.Zero) return IntPtr.Zero;
                int hit = (int)result.ToInt64();
                if (hit == HTCAPTION)
                {
                    IntPtr root = Native.GetAncestor(hwnd, 2);
                    return WindowMover.IsMovable(root) ? root : IntPtr.Zero;
                }
                if (hit != HTTRANSPARENT) return IntPtr.Zero;
                hwnd = Native.GetAncestor(hwnd, 1);
            }
            return IntPtr.Zero;
        }

        static Mods CurrentMods()
        {
            Mods mods = Mods.None;
            if (IsDown(0x11)) mods |= Mods.Ctrl;
            if (IsDown(0x12)) mods |= Mods.Alt;
            if (IsDown(0x10)) mods |= Mods.Shift;
            if (IsDown(0x5B) || IsDown(0x5C)) mods |= Mods.Win;
            return mods;
        }

        static bool IsDown(int vk) { return (Native.GetAsyncKeyState(vk) & 0x8000) != 0; }

        static void SendMask()
        {
            var inputs = new Native.INPUT[2];
            for (int i = 0; i < 2; i++)
            {
                inputs[i].Type = 1;
                inputs[i].U.Keyboard.Vk = 0xE8; // どのキーにも割り当てられていない仮想キー
                inputs[i].U.Keyboard.Flags = i == 0 ? 0u : 2u;
                inputs[i].U.Keyboard.ExtraInfo = OwnInput;
            }
            Native.SendInput(2, inputs, Marshal.SizeOf(typeof(Native.INPUT)));
        }
    }
}
