using System;
using System.Collections.Generic;

namespace WinTeleport
{
    internal enum Command { TogglePreview, MoveLeft, MoveRight, MoveUp, MoveDown, Cycle, Gather }

    /// <summary>
    /// キー入力から「どの操作か」「アプリへ渡さず止めるか」を決める。
    /// フックから切り離してあるので、実際のキーボードなしでテストできる。
    /// </summary>
    internal sealed class KeyEngine
    {
        const int TapHoldMs = 400, TapGapMs = 450;

        public volatile Settings Settings = new Settings();
        /// <summary>プレビュー表示中か。表示中は矢印や数字をプレビュー操作に使う。</summary>
        public volatile bool PreviewOpen;

        public Action<Command> OnCommand = c => { };
        /// <summary>プレビュー用のキー。戻り値なし。第2引数はShift。</summary>
        public Action<int, bool> OnPreviewKey = (vk, shift) => { };
        /// <summary>プレビュー中に関係ないキーが押された。</summary>
        public Action OnPreviewDismiss = () => { };
        /// <summary>その方向に移動先があるか。無ければWindows標準のスナップに任せる。</summary>
        public Func<Direction, bool> CanMove = d => true;
        /// <summary>キーを横取りした時、Win単独・Alt単独の押下と誤認されるのを防ぐダミー入力を送る。</summary>
        public Action SendMask = () => { };
        /// <summary>設定画面でのキー入力待ち。nullなら通常動作。</summary>
        public volatile Action<Hotkey> Capture;

        readonly HashSet<int> swallowed = new HashSet<int>();
        int tapDownVk, tapCount;
        uint tapDownTime, tapUpTime;

        /// <returns>trueならこのキー入力を止める</returns>
        public bool Process(int vk, bool down, Mods mods, uint time)
        {
            if (IsModifier(vk))
            {
                if (Capture == null) TrackTap(vk, down, time);
                return false;
            }
            if (!down) return swallowed.Remove(vk);
            ResetTap();

            // 押しっぱなしの自動連打では繰り返さない
            if (swallowed.Contains(vk)) return true;

            Action<Hotkey> capture = Capture;
            if (capture != null)
            {
                // 修飾なしのTab・Enter・Escは設定画面の操作に使う
                if (mods == Mods.None && (vk == 0x09 || vk == 0x0D || vk == 0x1B)) return false;
                bool clear = mods == Mods.None && (vk == 0x08 || vk == 0x2E);
                bool standalone = vk >= 0x70 && vk <= 0x87;
                if (clear) capture(new Hotkey());
                else if (standalone || (mods & ~Mods.Shift) != 0) capture(new Hotkey(mods, vk));
                return Swallow(vk, mods);
            }

            if (PreviewOpen)
            {
                if ((mods & ~Mods.Shift) == 0 && IsPreviewKey(vk))
                {
                    OnPreviewKey(vk, (mods & Mods.Shift) != 0);
                    return Swallow(vk, mods);
                }
                OnPreviewDismiss();
            }

            Command command;
            if (!Find(vk, mods, out command)) return false;
            OnCommand(command);
            return Swallow(vk, mods);
        }

        public void ResetTap() { tapCount = 0; tapDownVk = 0; }

        bool Find(int vk, Mods mods, out Command command)
        {
            Settings s = Settings;
            command = Command.TogglePreview;
            if (!s.UseTap && Hotkey.FromInt(s.PreviewHotkey).Matches(vk, mods)) return true;

            command = Command.Gather;
            if (Hotkey.FromInt(s.GatherHotkey).Matches(vk, mods)) return true;

            command = Command.Cycle;
            if (s.UseCycle && (s.CycleWithWin ? mods == Mods.Win && vk == s.CycleWinKey : Hotkey.FromInt(s.CycleHotkey).Matches(vk, mods))) return true;

            if (s.WinArrow && mods == Mods.Win)
            {
                switch (vk)
                {
                    case 0x25: command = Command.MoveLeft; return CanMove(Direction.Left);
                    case 0x26: command = Command.MoveUp; return CanMove(Direction.Up);
                    case 0x27: command = Command.MoveRight; return CanMove(Direction.Right);
                    case 0x28: command = Command.MoveDown; return CanMove(Direction.Down);
                }
            }
            return false;
        }

        void TrackTap(int vk, bool down, uint time)
        {
            Settings s = Settings;
            if (!s.UseTap || vk != s.TapKey) { ResetTap(); return; }
            if (down)
            {
                if (tapDownVk == vk) return;
                if (tapCount > 0 && time - tapUpTime > TapGapMs) tapCount = 0;
                tapDownVk = vk;
                tapDownTime = time;
                return;
            }
            if (tapDownVk != vk) return;
            tapDownVk = 0;
            if (time - tapDownTime > TapHoldMs) { tapCount = 0; return; }
            tapUpTime = time;
            if (++tapCount < s.TapCount) return;
            tapCount = 0;
            OnCommand(Command.TogglePreview);
        }

        bool Swallow(int vk, Mods mods)
        {
            swallowed.Add(vk);
            if ((mods & (Mods.Win | Mods.Alt)) != 0) SendMask();
            return true;
        }

        static bool IsPreviewKey(int vk)
        {
            return (vk >= 0x25 && vk <= 0x28) || (vk >= '1' && vk <= '9') || (vk >= 0x61 && vk <= 0x69)
                || vk == 0x09 || vk == 0x1B;
        }

        static bool IsModifier(int vk)
        {
            return (vk >= 0xA0 && vk <= 0xA5) || (vk >= 0x10 && vk <= 0x12) || vk == 0x5B || vk == 0x5C;
        }
    }
}
