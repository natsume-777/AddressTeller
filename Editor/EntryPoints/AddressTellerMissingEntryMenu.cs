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

            Run(settings, ConfirmWithDialog);
        }

        /// <summary>
        /// メニューのコア処理。安全手順は <see cref="MissingAssetEntryRepairService"/> が持ち、ここでは
        /// 結果をログに出すだけ。確認を <paramref name="confirm"/> に委ねる（EditMode テストが実モーダルを開かずに
        /// 検証できるようにするための注入点）。
        /// </summary>
        /// <returns>削除したエントリ（GroupName、Guid の Ordinal 順）。対象が無い・中止した場合は空。</returns>
        internal static IReadOnlyList<MissingAssetEntry> Run(
            AddressableAssetSettings settings,
            Func<IReadOnlyList<MissingAssetEntry>, bool> confirm)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (confirm == null) throw new ArgumentNullException(nameof(confirm));

            var result = MissingAssetEntryRepairService.Execute(settings, confirm);

            switch (result.Outcome)
            {
                case MissingAssetRepairOutcome.NothingToRemove:
                    Debug.Log("[AddressTeller] No entries for missing assets were found.");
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
                        Debug.LogWarning($"[AddressTeller] Removed entry for missing asset: guid={entry.Guid}, group='{entry.GroupName}', address='{entry.Address}', cachedPath='{entry.CachedPath}'");
                    foreach (var entry in result.SkippedRestored)
                        Debug.LogWarning($"[AddressTeller] Kept entry because its asset exists again: guid={entry.Guid}, group='{entry.GroupName}', address='{entry.Address}'");

                    Debug.Log($"[AddressTeller] Removed {result.Removed.Count} entry/entries for missing assets ({result.SkippedRestored.Count} kept because the asset exists again). Snapshot: {result.SnapshotPath}");
                    break;

                default:
                    throw new InvalidOperationException($"Unhandled outcome: {result.Outcome}");
            }

            return result.Removed;
        }

        private static bool ConfirmWithDialog(IReadOnlyList<MissingAssetEntry> entries)
        {
            var sb = new StringBuilder();
            sb.Append($"This removes {entries.Count} Addressables entry/entries whose assets no longer exist:\n\n");
            foreach (var entry in entries.Take(MaxListedEntries))
            {
                var path = string.IsNullOrEmpty(entry.CachedPath) ? "(no cached path)" : entry.CachedPath;
                sb.Append($"[{entry.GroupName}] {entry.Address} (guid={entry.Guid}, {path})\n");
            }

            if (entries.Count > MaxListedEntries)
                sb.Append($"... and {entries.Count - MaxListedEntries} more (see the Console after removal).\n");

            sb.Append("\nIf Git LFS files are not pulled yet, you are in the middle of switching branches, or a package is not installed, "
                + "the assets may only be temporarily unavailable. Cancel in that case.\n\n"
                + "A snapshot will be saved to SnapshotFolder/Clear/ before removal. Once the assets are back, you can Restore it from the Snapshot Manager "
                + "(Restore skips entries whose assets still do not exist). Proceed?");

            return EditorUtility.DisplayDialog(DialogTitle, sb.ToString(), "Remove", "Cancel");
        }
    }
}
