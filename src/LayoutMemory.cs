using System.Collections.Generic;
using System.Linq;

namespace WinTeleport
{
    /// <summary>
    /// モニターの組み合わせごとにウィンドウの配置を覚え、外れたモニターが戻った時に復帰させるべき窓を答える。
    /// 変更の通知が届いた時点ではWindowsが窓を動かし終えているため、平常時から記録し続けておく必要がある。
    /// </summary>
    internal sealed class LayoutMemory
    {
        readonly object gate = new object();
        readonly Dictionary<string, List<WindowSnapshot>> saved = new Dictionary<string, List<WindowSnapshot>>();
        readonly HashSet<string> lost = new HashSet<string>();
        HashSet<string> settled;
        bool settling;

        /// <summary>
        /// 現在の配置を記録する。beforeとafterは、窓を調べる直前と直後のモニター一覧。
        /// </summary>
        /// <returns>falseなら、通知を受けないままモニター構成が変わっている</returns>
        public bool Record(IList<MonitorInfo> before, List<WindowSnapshot> windows, IList<MonitorInfo> after)
        {
            lock (gate)
            {
                // 切り替え中の乱れた配置で、正しい記録を上書きしない
                if (settling || before.Count == 0) return true;
                HashSet<string> current = Ids(before);
                if (!current.SetEquals(Ids(after))) return true;
                if (settled == null) settled = current;
                if (!settled.SetEquals(current)) return false;
                saved[Key(current)] = windows;
                return true;
            }
        }

        /// <summary>モニター構成の変化が始まった。Settleまで記録を止める。</summary>
        public void Changing(IList<MonitorInfo> monitors)
        {
            lock (gate)
            {
                settling = true;
                if (settled == null) return;
                // すぐ元に戻った場合も「一度外れた」ことを忘れないよう、その都度ためておく
                lost.UnionWith(settled.Except(Ids(monitors)));
            }
        }

        /// <summary>構成が落ち着いた。戻ってきたモニターに載っていた窓を、手前から順に返す。</summary>
        public List<WindowSnapshot> Settle(IList<MonitorInfo> monitors)
        {
            lock (gate)
            {
                var none = new List<WindowSnapshot>();
                if (monitors.Count == 0) return none; // 全モニターが消えている間は、次の変化を待つ
                HashSet<string> current = Ids(monitors);
                var returned = new HashSet<string>(settled == null ? lost : lost.Union(current.Except(settled)));
                returned.IntersectWith(current);
                settled = current;
                settling = false;
                lost.Clear();

                List<WindowSnapshot> windows;
                return returned.Count > 0 && saved.TryGetValue(Key(current), out windows)
                    ? windows.Where(w => returned.Contains(w.Monitor.Id)).ToList() : none;
            }
        }

        static HashSet<string> Ids(IEnumerable<MonitorInfo> monitors) { return new HashSet<string>(monitors.Select(m => m.Id)); }
        static string Key(IEnumerable<string> ids) { return string.Join("\n", ids.OrderBy(i => i, System.StringComparer.Ordinal)); }
    }
}
