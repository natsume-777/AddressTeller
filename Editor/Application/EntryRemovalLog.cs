using System.Collections.Generic;

namespace AddressTeller.Editor
{
    /// <summary>
    /// エントリを消す・残す操作（Clear All、Missing 修復）が 1 件ずつ出す Warning の文面。メニューとファサードが同じ文面を出すために、
    /// 整形をここ 1 か所に持つ。出力（Debug.LogWarning）は呼び出し側が行う。
    /// </summary>
    internal static class EntryRemovalLog
    {
        /// <summary>Clear All が消したエントリ 1 件。</summary>
        internal static string Cleared(string guid, string groupName, string address, IEnumerable<string> labels)
            => $"[AddressTeller] Cleared entry: guid={guid}, group='{groupName}', address='{address}', labels=[{string.Join(", ", labels)}]";

        /// <summary>Missing 修復が消したエントリ 1 件。<paramref name="cachedPath"/> は Addressables がキャッシュしている旧パス。</summary>
        internal static string RemovedForMissingAsset(string guid, string groupName, string address, IEnumerable<string> labels, string cachedPath)
            => $"[AddressTeller] Removed entry for missing asset: guid={guid}, group='{groupName}', address='{address}', labels=[{string.Join(", ", labels)}], cachedPath='{cachedPath}'";

        /// <summary>Missing 修復が、削除の直前にアセットが戻っていたため残したエントリ 1 件。</summary>
        internal static string KeptBecauseAssetExistsAgain(string guid, string groupName, string address)
            => $"[AddressTeller] Kept entry because its asset exists again: guid={guid}, group='{groupName}', address='{address}'";

        /// <summary>Missing 修復が、アセットが取り込み待ちだったため残したエントリ 1 件。</summary>
        internal static string KeptBecauseAssetNotImportedYet(string guid, string groupName, string address)
            => $"[AddressTeller] Kept entry because its asset is on disk but not imported yet: guid={guid}, group='{groupName}', address='{address}' (or its .meta could not be read)";

        /// <summary>Restore（Exact）がエントリから外したラベル 1 件（外したラベルは戻せないので、1 件ずつ残す）。</summary>
        internal static string LabelRemovedFromEntry(string guid, string groupName, string address, string label)
            => $"[AddressTeller] Removed label from entry: guid={guid}, group='{groupName}', address='{address}', label='{label}'";

        /// <summary>削除したスナップショットのファイル 1 件（削除は戻せないので、1 件ずつ残す）。<paramref name="kind"/> は Manual / Auto / Clear。</summary>
        internal static string SnapshotDeleted(string path, string kind)
            => $"[AddressTeller] Deleted snapshot file: path='{path}', kind={kind}";

        /// <summary>Restore が報告した issue 1 件（管理ウィンドウの Restore と同じ文面）。</summary>
        internal static string RestoreIssue(string issue) => $"[AddressTeller] {issue}";
    }
}
