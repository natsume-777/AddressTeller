using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>Menu items under Tools/AddressTeller/Snapshot. Saves, restores, and compares snapshots.</summary>
    public static class AddressTellerSnapshotMenu
    {
        /// <summary>Captures the current Addressables state and writes it to a timestamped file under SnapshotFolder.</summary>
        [MenuItem("Tools/AddressTeller/Snapshot/Save Snapshot")]
        public static void SaveSnapshot()
        {
            if (!AddressTellerSettings.EnsureLoaded()) return;

            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null)
            {
                Debug.LogError("[AddressTeller] AddressableAssetSettings not found. Please initialize Addressables.");
                return;
            }

            SaveSnapshot(settings);
        }

        /// <summary>
        /// <see cref="SaveSnapshot()"/> のコア処理。settings を注入可能にしたオーバーロード（internal）。
        /// テストから、本番の <see cref="AddressableAssetSettingsDefaultObject.Settings"/> に一切触れずに
        /// 重複 guid 検出による中止経路を検証できるようにする（<see cref="AddressTellerMenu.ClearAll(AddressableAssetSettings, System.Collections.Generic.IReadOnlyList{AddressRuleBase})"/>
        /// と同じ意図）。計算と書き込みは <see cref="SnapshotSaveOperation"/> が担い、ここはログと通知だけを行う。
        /// </summary>
        internal static void SaveSnapshot(AddressableAssetSettings settings)
        {
            // 同一 guid が2つ以上のグループにまたがって存在する状態のまま保存すると、Entries に同じ guid が
            // 複数件入ったファイルができる。AddressTellerSnapshotService.LoadFromFile は重複 guid を
            // 明示的に拒否するため、そのファイルは以後 Restore にも Undo Last Apply にも使えない
            // （「読めないファイルを作らない」ため、保存自体を Plan の段階で止める）。
            var plan = SnapshotSaveOperation.Plan(settings);
            if (plan.SettingsLoadFailed)
            {
                // Plan のゲートはログを出さない。ここで1回だけログする。
                AddressTellerSettings.EnsureLoaded();
                return;
            }

            if (plan.DuplicateDetails.Count > 0)
            {
                DuplicateAssetEntryDetector.LogDuplicates(plan.DuplicateDetails, "Save Snapshot");
                return;
            }

            var result = SnapshotSaveOperation.Execute(settings, plan);
            switch (result.Outcome)
            {
                case SnapshotSaveOutcome.SettingsLoadFailed:
                    // Execute のゲートが EnsureLoaded でログ済み。
                    return;

                case SnapshotSaveOutcome.DuplicateAssetEntry:
                    DuplicateAssetEntryDetector.LogDuplicates(result.DuplicateDetails, "Save Snapshot");
                    return;

                case SnapshotSaveOutcome.PlanBlocked:
                    return;

                case SnapshotSaveOutcome.WriteFailed:
                    // フォルダ作成（無効な SnapshotFolder 設定等）・ファイル書き込みいずれの失敗も
                    // メニュー操作の未処理例外として漏らさず、ダイアログとログの両方で明確に伝える。
                    // ダイアログには要点（対象フォルダ・簡潔な理由）、ログには調査用にスタックトレース込みの全体を出す。
                    AddressTellerDialogs.s_notify(
                        "AddressTeller - Save Snapshot",
                        $"Failed to save snapshot.\n\n{result.Error}");
                    Debug.LogError($"[AddressTeller] Save Snapshot: Failed to write snapshot: {result.Exception}");
                    return;

                case SnapshotSaveOutcome.Saved:
                    Debug.Log($"[AddressTeller] Snapshot saved: {result.Path} ({result.EntryCount} entries)");
                    return;

                default:
                    throw new InvalidOperationException($"Unhandled outcome: {result.Outcome}");
            }
        }

        /// <summary>
        /// スナップショットをファイルへ書き込む。実体は <see cref="SnapshotSaveOperation.TryWriteSnapshotFile"/>。
        /// UI（EditorUtility.DisplayDialog）を経由せずテストから直接検証できるよう、このクラスにも入口を残している。
        /// </summary>
        internal static bool TryWriteSnapshotFile(AddressTellerSnapshot snapshot, out string path, out string error, out Exception exception)
            => SnapshotSaveOperation.TryWriteSnapshotFile(snapshot, out path, out error, out exception);

        /// <summary>
        /// Restores the Addressables state from the latest automatic snapshot (saved immediately before
        /// running the Apply All / Apply with Validate menu items). Undoes address changes and label
        /// assignments made by Apply, as well as removing entries that Apply newly added (limited to
        /// entries in groups AddressTeller owns; manually created entries in groups it does not own are
        /// excluded from removal by the ownership check, and their count is shown in the confirmation
        /// dialog). Uses the dedicated path that also removes entries
        /// (<see cref="AddressTellerSnapshotService.RestoreExactWithRemoval"/>).
        /// </summary>
        [MenuItem("Tools/AddressTeller/Undo Last Apply")]
        public static void UndoLastApply()
        {
            if (!AddressTellerSettings.EnsureLoaded()) return;

            var settings = AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null)
            {
                Debug.LogError("[AddressTeller] AddressableAssetSettings not found. Please initialize Addressables.");
                return;
            }

            UndoLastApply(settings, AssetDatabaseRefreshGate.DefaultRefresh, AssetDatabaseRefreshGate.DefaultIsCompiling);
        }

        /// <summary>
        /// <see cref="UndoLastApply()"/> のコア処理。settings を注入可能にしたオーバーロード（internal）。
        /// テストから、本番の <see cref="AddressableAssetSettingsDefaultObject.Settings"/> に一切触れずに
        /// 重複 guid 検出による中止経路を検証できるようにする（<see cref="SaveSnapshot(AddressableAssetSettings)"/>
        /// と同じ意図）。計算と書き込みは <see cref="UndoLastApplyOperation"/> が担い、ここは Refresh・確認・ログだけを行う。
        /// </summary>
        /// <param name="refresh">
        /// ダイアログより前に呼ぶ AssetDatabase.Refresh の注入点。null なら Refresh しない（テスト用）。
        /// 欠落アセットのスキップ件数を正しく数えるため、Unity の外で変更されたファイルを先に取り込む。
        /// </param>
        /// <param name="isCompiling">Refresh の後のコンパイル中判定。コンパイル中なら何もせず中止する。</param>
        /// <param name="rules">
        /// 所有権判定（ownedGroups）に使うルール。null なら <see cref="RuleCollector.CollectRules"/>。
        /// テストがプロジェクトの実ルールに依存せずに、削除対象と「残すエントリ」の件数を決定的に検証するための注入点。
        /// </param>
        internal static void UndoLastApply(
            AddressableAssetSettings settings,
            Action refresh = null,
            Func<bool> isCompiling = null,
            IReadOnlyList<AddressRuleBase> rules = null)
        {
            if (!AssetDatabaseRefreshGate.TryRefresh("Undo Last Apply", refresh, isCompiling))
                return;

            var plan = UndoLastApplyOperation.Plan(settings, rules);
            switch (plan.State)
            {
                case UndoLastApplyPlanState.SettingsLoadFailed:
                    // Plan のゲートはログを出さない。ここで1回だけログする。
                    AddressTellerSettings.EnsureLoaded();
                    return;

                case UndoLastApplyPlanState.DuplicateAssetEntry:
                    DuplicateAssetEntryDetector.LogDuplicates(plan.DuplicateDetails, "Undo Last Apply");
                    return;

                case UndoLastApplyPlanState.NoAutoSnapshot:
                    Debug.LogWarning("[AddressTeller] No auto snapshot found. Run Apply All or Apply with Validate once to create one.");
                    return;

                case UndoLastApplyPlanState.LoadFailed:
                    Debug.LogWarning($"[AddressTeller] AutoSnapshot: {plan.LoadError}");
                    return;

                case UndoLastApplyPlanState.NoChanges:
                    Debug.Log("[AddressTeller] No changes since the last Apply.");
                    return;
            }

            var skippedCount = plan.SkippedAddedCount + plan.SkippedChangedCount;
            var message =
                $"Restore state before the last Apply ({plan.SnapshotFileName}).\n\n" +
                $"Entries to add: {plan.Diff.Added.Count - plan.SkippedAddedCount}\n" +
                $"Entries to remove: {plan.Removable.Count}\n" +
                $"Entries to change: {plan.Diff.Changed.Count - plan.SkippedChangedCount}\n\n" +
                (skippedCount > 0 ? $"{skippedCount} entry/entries will be skipped (asset no longer exists or is not imported yet, or the group is missing).\n\n" : "") +
                "The AssetDatabase was refreshed first; if auto-apply on import is ON, that refresh may already have run the automatic apply for changed assets.\n\n" +
                (plan.KeptCount > 0 ? $"{plan.KeptCount} entry/entries in unowned groups will be kept.\n\n" : "") +
                // ルールの Configure() が1件でも失敗していると ownedGroups が不完全な可能性がある
                // （本来所有しているはずのグループが「未検出」として扱われうる）ことをユーザーに明示する。
                // RuleCollector.CollectRules() は無効化中のルールも含むため、Project Settings で無効化しても
                // この警告は解除されない（ルールの Configure() 自体を修正する必要がある）旨も添える。
                (plan.ConfigureFailures.Count > 0
                    ? $"Warning: {plan.ConfigureFailures.Count} rule(s) failed to configure; some groups may not be recognized as managed.\n"
                        + $"{string.Join("; ", plan.ConfigureFailures)}\n"
                        + "Disabling the rule in Project Settings will not resolve this; fix the rule's Configure() instead.\n\n"
                    : "") +
                "Restores in Exact mode; labels added after the snapshot was taken may be removed.";

            if (!AddressTellerDialogs.s_confirm("Undo Last Apply", message, "Restore", "Cancel"))
                return;

            var result = UndoLastApplyOperation.Execute(settings, plan);
            switch (result.Outcome)
            {
                case UndoLastApplyOutcome.SettingsLoadFailed:
                    // Execute のゲートが EnsureLoaded でログ済み。
                    return;

                case UndoLastApplyOutcome.DuplicateAssetEntry:
                    DuplicateAssetEntryDetector.LogDuplicates(result.DuplicateDetails, "Undo Last Apply");
                    return;

                case UndoLastApplyOutcome.PlanNotReady:
                    return;
            }

            foreach (var issue in result.Issues)
                Debug.LogWarning($"[AddressTeller] {issue}");

            Debug.Log($"[AddressTeller] Last Apply undone ({plan.SnapshotFileName}): {result.RestoredCount} of {result.EntryCount} entries, {result.RemovedCount} removed, {result.Issues.Count} issue(s)");
        }
    }
}
