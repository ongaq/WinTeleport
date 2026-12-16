using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace WinTeleport
{
    [Flags]
    internal enum Mods { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

    /// <summary>修飾キーと通常キーの組み合わせ。0は「なし」。</summary>
    internal struct Hotkey
    {
        public readonly Mods Mods;
        public readonly int Vk;
        public Hotkey(Mods mods, int vk) { Mods = mods; Vk = vk; }
        public bool IsNone { get { return Vk == 0; } }
        public bool Matches(int vk, Mods mods) { return Vk != 0 && vk == Vk && mods == Mods; }
        public int ToInt() { return ((int)Mods << 16) | Vk; }
        public static Hotkey FromInt(int value) { return new Hotkey((Mods)((value >> 16) & 15), value & 0xFFFF); }

        public override string ToString()
        {
            if (IsNone) return "なし";
            var parts = new List<string>();
            if ((Mods & Mods.Ctrl) != 0) parts.Add("Ctrl");
            if ((Mods & Mods.Alt) != 0) parts.Add("Alt");
            if ((Mods & Mods.Shift) != 0) parts.Add("Shift");
            if ((Mods & Mods.Win) != 0) parts.Add("Windows");
            parts.Add(KeyNames.Of(Vk));
            return string.Join(" + ", parts);
        }
    }

    internal static class KeyNames
    {
        static readonly Dictionary<int, string> Names = new Dictionary<int, string>
        {
            { 0x08, "BackSpace" }, { 0x09, "Tab" }, { 0x0D, "Enter" }, { 0x13, "Pause" }, { 0x1B, "Esc" }, { 0x1C, "変換" },
            { 0x1D, "無変換" }, { 0x20, "Space" }, { 0x21, "PageUp" }, { 0x22, "PageDown" }, { 0x23, "End" }, { 0x24, "Home" },
            { 0x25, "←" }, { 0x26, "↑" }, { 0x27, "→" }, { 0x28, "↓" }, { 0x2C, "PrintScreen" }, { 0x2D, "Insert" }, { 0x2E, "Delete" }
        };

        public static string Of(int vk)
        {
            string name;
            if (Names.TryGetValue(vk, out name)) return name;
            if ((vk >= '0' && vk <= '9') || (vk >= 'A' && vk <= 'Z')) return ((char)vk).ToString();
            if (vk >= 0x60 && vk <= 0x69) return "テンキー" + (vk - 0x60);
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
            return ((System.Windows.Forms.Keys)vk).ToString();
        }
    }

    internal enum MouseTrigger { None, Middle, X1, X2 }

    internal sealed class Settings
    {
        // 既定値は元のWindowTeleportの設定画面に合わせてある
        public bool UseTap = true;
        public int TapKey = 0xA5;
        public int TapCount = 2;
        public int PreviewHotkey = new Hotkey(Mods.Ctrl | Mods.Shift, 'X').ToInt();
        public bool WinArrow = true;
        public bool UseCycle = true;
        public bool CycleWithWin = true;
        public int CycleWinKey = 0x1B;
        public int CycleHotkey = 0;
        public int CycleOrder = 0;
        public int GatherHotkey = new Hotkey(Mods.Ctrl | Mods.Alt, 0x24).ToInt();
        public bool AutoRescue = true;
        public bool AutoReturn = true;
        public int Mouse = (int)MouseTrigger.Middle;
        public bool ScaleSize = true;
        public bool FastPreview = false;
        public bool ConfirmAdmin = true;

        public static readonly int[] TapKeys = { 0xA2, 0xA3, 0xA0, 0xA1, 0xA4, 0xA5 };
        public static readonly string[] TapKeyNames = { "左CTRL", "右CTRL", "左SHIFT", "右SHIFT", "左ALT", "右ALT" };

        public Settings Clone() { return (Settings)MemberwiseClone(); }

        public static Settings Load(string path)
        {
            var settings = new Settings();
            if (!File.Exists(path)) return settings;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq < 1 || line.StartsWith("#")) continue;
                var field = typeof(Settings).GetField(line.Substring(0, eq).Trim());
                if (field == null || field.IsStatic) continue;
                string value = line.Substring(eq + 1).Trim();
                int number; bool flag;
                // 手で編集されて読めない値は、その項目だけ既定値のままにする
                if (field.FieldType == typeof(int) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) field.SetValue(settings, number);
                else if (field.FieldType == typeof(bool) && bool.TryParse(value, out flag)) field.SetValue(settings, flag);
            }
            settings.Normalize();
            return settings;
        }

        public void Save(string path)
        {
            var lines = new List<string> { "# WinTeleportの設定。オプション画面から変更できます。" };
            lines.AddRange(typeof(Settings).GetFields().Where(f => !f.IsStatic)
                .Select(f => f.Name + "=" + Convert.ToString(f.GetValue(this), CultureInfo.InvariantCulture)));
            File.WriteAllLines(path, lines, new UTF8Encoding(false));
        }

        void Normalize()
        {
            var defaults = new Settings();
            if (Array.IndexOf(TapKeys, TapKey) < 0) TapKey = defaults.TapKey;
            TapCount = Math.Max(2, Math.Min(10, TapCount));
            if (CycleOrder < 0 || CycleOrder >= Geometry.OrderNames.Length) CycleOrder = defaults.CycleOrder;
            if (Mouse < 0 || Mouse > (int)MouseTrigger.X2) Mouse = defaults.Mouse;
            if (CycleWinKey <= 0 || CycleWinKey > 0xFE) CycleWinKey = defaults.CycleWinKey;
        }
    }
}
