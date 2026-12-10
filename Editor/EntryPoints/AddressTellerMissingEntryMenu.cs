using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>アセットが存在しなくなったエントリの修復メニュー（Tools/AddressTeller/Remove Entries for Missing Assets...）。</summary>
    internal static class AddressTellerMissingEntryMenu
    {
        /// <summary>確認ダイアログに列挙するエントリの最大件数。超過分は残り件数だけを表示する。</summary>
        private const int MaxListedEntries = 20;

        /// <summary>
        /// 確認ダイアログで強めに注意する件数の閾値。単発の「作り直された」ケースで出る件数は数件のため、
        /// 10件以上は、ブランチ切替の途中やパッケージの未導入・解決失敗のような一時的な欠落の可能性が高いとみなす。
        /// </summary>
        private const int LargeRemovalThreshold = 10;

        private const string DialogTitle = "AddressTeller - Remove Entries for Missing Assets";

        /// <summary>
        /// アセットが存在しなくなったエントリを、確認ダイアログとスナップショット取得を経て Addressables から削除する。
        /// </summary>
        [MenuItem("Tools/AddressTeller/Remove Entries for Missing Assets...")]
        public static void RemoveEntriesForMissingAssets()
        {
            if (!AddressTellerSettings.EnsureLoaded()) return;

            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null)
            {
                Debug.LogError("[AddressTeller] AddressableAssetSettings not found. Please initialize Addressables.");
                return;
            }

            Run(
                settings,
                ConfirmWithDialog,
                AssetDatabaseRefreshGate.DefaultRefresh,
                AssetDatabaseRefreshGate.DefaultIsCompiling);
        }

        /// <summary>
        /// <see cref="Run(AddressableAssetSettings, Func{IReadOnlyList{MissingAssetEntry}, string[], bool}, Action, Func{bool}, Func{string[]})"/>
        /// の、確認が解決されていないパッケージ名を必要としない版。
        /// </summary>
        internal static IReadOnlyList<MissingAssetEntry> Run(
            AddressableAssetSettings settings,
            Func<IReadOnlyList<MissingAssetEntry>, bool> confirm,
            Action refresh = null,
            Func<bool> isCompiling = null,
            Func<string[]> findUnresolvedPackages = null)
        {
            if (confirm == null) throw new ArgumentNullException(nameof(confirm));
            return Run(settings, (entries, _) => confirm(entries), refresh, isCompiling, findUnresolvedPackages);
        }

        /// <summary>
        /// メニューのコア処理。安全手順は <see cref="MissingAssetEntryRepairService"/> が持ち、ここでは
        /// 結果をログに出すだけ。確認を <paramref name="confirm"/> に委ねる（EditMode テストが実モーダルを開かずに
        /// 検証できるようにするための注入点）。
        /// </summary>
        /// <returns>削除したエントリ（GroupName、Guid の Ordinal 順）。対象が無い・中止した場合は空。</returns>
        /// <param name="confirm">対象と、解決されていないパッケージ名を受け取る確認関数。</param>
        /// <param name="refresh">
        /// 判定より前に呼ぶ AssetDatabase.Refresh の注入点。null なら Refresh しない（テスト用）。
        /// </param>
        /// <param name="isCompiling">Refresh の後のコンパイル中判定。コンパイル中なら何もせず中止する。</param>
        /// <param name="findUnresolvedPackages">
        /// 解決されていないパッケージ名を調べる関数。Refresh の後に一度だけ呼ぶ（Refresh 前だと、取り込み前の
        /// 状態で照合してしまうため）。null なら <see cref="UnresolvedPackageChecker.Find"/>。
        /// </param>
        internal static IReadOnlyList<MissingAssetEntry> Run(
            AddressableAssetSettings settings,
            Func<IReadOnlyList<MissingAssetEntry>, string[], bool> confirm,
            Action refresh = null,
            Func<bool> isCompiling = null,
            Func<string[]> findUnresolvedPackages = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (confirm == null) throw new ArgumentNullException(nameof(confirm));

            if (!AssetDatabaseRefreshGate.TryRefresh("Remove Entries for Missing Assets", refresh, isCompiling))
                return Array.Empty<MissingAssetEntry>();

            var unresolvedPackages = (findUnresolvedPackages != null
                ? findUnresolvedPackages()
                : UnresolvedPackageChecker.Find().ToArray());

            var result = MissingAssetEntryRepairService.Execute(settings, entries => confirm(entries, unresolvedPackages), unresolvedPackages);

            switch (result.Outcome)
            {
                case MissingAssetRepairOutcome.NothingToRemove:
                    Debug.Log(result.PendingImportCount > 0
                        ? $"[AddressTeller] No entries for missing assets were found ({result.PendingImportCount} entry/entries skipped because their assets are on disk but not imported yet)."
                        : "[AddressTeller] No entries for missing assets were found.");
                    break;

                case MissingAssetRepairOutcome.Cancelled:
                    break;

                case MissingAssetRepairOutcome.AbortedDuplicateGuid:
                    DuplicateAssetEntryDetector.LogDuplicates(result.DuplicateDetails, "Remove Entries for Missing Assets");
                    break;

                case MissingAssetRepairOutcome.AbortedSnapshotFailed:
                    Debug.LogError($"[AddressTeller] Remove Entries for Missing Assets aborted: {result.ErrorMessage}");
                    break;

                case MissingAssetRepairOutcome.Removed:
                case MissingAssetRepairOutcome.AllRestoredBeforeRemoval:
                    foreach (var entry in result.Removed)
                        Debug.LogWarning($"[AddressTeller] Removed entry for missing asset: guid={entry.Guid}, group='{entry.GroupName}', address='{entry.Address}', labels=[{string.Join(", ", entry.Labels)}], cachedPath='{entry.CachedPath}'");
                    foreach (var entry in result.SkippedRestored)
                        Debug.LogWarning($"[AddressTeller] Kept entry because its asset exists again: guid={entry.Guid}, group='{entry.GroupName}', address='{entry.Address}'");
                    foreach (var entry in result.SkippedPendingImport)
                        Debug.LogWarning($"[AddressTeller] Kept entry because its asset is on disk but not imported yet: guid={entry.Guid}, group='{entry.GroupName}', address='{entry.Address}'");

                    Debug.Log($"[AddressTeller] Removed {result.Removed.Count} entry/entries for missing assets ({result.SkippedRestored.Count} kept because the asset exists again, {result.SkippedPendingImport.Count} kept because the asset is not imported yet){(result.PendingImportCount > 0 ? $" ({result.PendingImportCount} more skipped before confirmation because the asset is not imported yet)" : "")}. Snapshot: {result.SnapshotPath}");
                    break;

                default:
                    throw new InvalidOperationException($"Unhandled outcome: {result.Outcome}");
            }

            return result.Removed;
        }

        private static bool ConfirmWithDialog(IReadOnlyList<MissingAssetEntry> entries, string[] unresolvedPackages)
        {
            // ダイアログに載せきれない分も確認できるよう、全件を確認の前に Console へ出す。
            foreach (var entry in entries)
                Debug.Log($"[AddressTeller] Entry for missing asset (not removed yet): guid={entry.Guid}, group='{entry.GroupName}', address='{entry.Address}', cachedPath='{entry.CachedPath}'");

            var groupCount = entries.Select(e => e.GroupName).Distinct(StringComparer.Ordinal).Count();
            var sb = new StringBuilder();
            if (unresolvedPackages.Length > 0)
            {
                sb.Append($"WARNING: unresolved packages in Packages/manifest.json: {string.Join(", ", unresolvedPackages)}. "
                    + "Entries for assets in those packages are listed below as missing. Install or fix the packages, then run this command again.\n\n");
            }

            if (entries.Count >= LargeRemovalThreshold || groupCount > 1)
            {
                sb.Append($"WARNING: {entries.Count} entries in {groupCount} group(s) are about to be removed. "
                    + "A large number of missing assets, or missing assets across several groups, often means the assets are only temporarily unavailable "
                    + "(for example a branch switch in progress, or a package not installed or failed to resolve). "
                    + "Check the full list in the Console before you proceed.\n\n");
            }

            sb.Append($"This removes {entries.Count} Addressables entry/entries whose assets no longer exist:\n\n");
            foreach (var entry in entries.Take(MaxListedEntries))
            {
                var path = string.IsNullOrEmpty(entry.CachedPath) ? "(no cached path)" : entry.CachedPath;
                sb.Append($"[{entry.GroupName}] {entry.Address} (guid={entry.Guid}, {path})\n");
            }

            if (entries.Count > MaxListedEntries)
                sb.Append($"... and {entries.Count - MaxListedEntries} more (all entries are listed in the Console).\n");

            sb.Append("\nThe AssetDatabase was refreshed before this list was built, so files added or changed outside Unity are already imported "
                + "(if auto-apply on import is ON, that refresh may already have written changes). "
                + "Cancel if you are in the middle of switching branches. If a package is not installed or failed to resolve, install it and run this command again. "
                + "Git LFS files that are not fetched yet remain as broken assets, so they do not appear here.\n\n"
                + "A snapshot will be saved to SnapshotFolder/Clear/ before removal. Once the assets are back, you can Restore it from the Snapshot Manager "
                + "(Restore skips entries whose assets still do not exist). Proceed?");

            return EditorUtility.DisplayDialog(DialogTitle, sb.ToString(), "Remove", "Cancel");
        }
    }
}
