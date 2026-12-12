using System;
using UnityEditor;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 欠落アセットの判定に頼る操作（修復メニュー、Undo Last Apply、Snapshot Manager の Restore）が、確認ダイアログより前に
    /// AssetDatabase を最新にするための共通手順。Unity の外で追加・変更されたファイル（Git の checkout 等）は
    /// Refresh するまで反映されず、未インポートのアセットが「存在しない」と判定されてしまうため。
    /// Auto-apply on import が ON のときは、Refresh の時点で ApplyAll が走り、確認より前に書き込みが起きうる。
    /// Refresh と isCompiling は注入できる（テストで実際の Refresh を走らせないため）。
    /// </summary>
    internal static class AssetDatabaseRefreshGate
    {
        /// <summary>本番の Refresh。</summary>
        public static readonly Action DefaultRefresh = () => AssetDatabase.Refresh();

        /// <summary>本番のコンパイル中判定。</summary>
        public static readonly Func<bool> DefaultIsCompiling = () => EditorApplication.isCompiling;

        /// <summary>
        /// <paramref name="refresh"/> を呼ぶ。その後コンパイル中なら、再実行を促すログを出して false を返す
        /// （呼び出し側は何もせず中止すること）。<paramref name="refresh"/> が null なら何もせず true を返す。
        /// </summary>
        public static bool TryRefresh(string operation, Action refresh, Func<bool> isCompiling)
        {
            if (refresh == null) return true;

            refresh();

            if (isCompiling != null && isCompiling())
            {
                Debug.LogWarning($"[AddressTeller] {operation} was not run: scripts are compiling after the AssetDatabase refresh. Run it again after compilation finishes.");
                return false;
            }

            return true;
        }
    }
}
