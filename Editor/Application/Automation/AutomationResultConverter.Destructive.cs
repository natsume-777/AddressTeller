using System;
using System.Collections.Generic;
using System.Linq;

namespace AddressTeller.Editor
{
    // Clear All と Missing 修復（Remove Entries for Missing Assets）の Plan / Result の変換。どちらもエントリを消す操作。
    internal static partial class AutomationResultConverter
    {
        // ---------------------------------------------------------------------------------
        // Clear All
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Clear All の Plan をプレビューの結果にする。消すエントリは PlannedChanges（Removed）に載せる。
        /// Managed で所有権を判定できないとき（ルール構成エラー）は <see cref="AddressTellerRefusalReasons.OwnershipUnknown"/>。
        /// </summary>
        internal static AddressTellerOperationResult FromClearPlan(ClearAllPlan plan, int detailLimit)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(ClearAllOperation.OperationKind);

            switch (plan.State)
            {
                case ClearAllPlanState.SettingsLoadFailed:
                    return RefuseSettingsGate(result, plan.GateFailure);
                case ClearAllPlanState.DuplicateAssetEntry:
                    SetIssues(result, plan.DuplicateDetails, limit);
                    return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
                case ClearAllPlanState.OwnershipUnreliable:
                    return Refuse(result, AddressTellerRefusalReasons.OwnershipUnknown, plan.OwnershipError);
            }

            result.PlannedChanges = ToChangeSet(RemovedDiff(plan.Targets), limit, result);

            if (plan.Targets.Count == 0)
            {
                result.Outcome = AddressTellerOutcomes.NoChanges;
                result.Summary.Text = $"ClearAll ({plan.Scope}): no entries to remove.";
                return Finish(result);
            }

            result.Cautions.Add(
                $"{plan.Targets.Count} {Plural(plan.Targets.Count, "entry", "entries")} will be removed. A snapshot is saved to the Clear folder first; "
                + "restore it with RestoreSnapshot (entries whose asset no longer exists are skipped by a restore). Confirm with a human before executing.");
            if (plan.Scope == ClearScope.All)
                result.Cautions.Add("Scope All removes every Addressables entry, including those AddressTeller does not own.");

            result.Outcome = AddressTellerOutcomes.Previewed;
            result.PlanId = plan.Fingerprint;
            result.Summary.Text = $"ClearAll preview ({plan.Scope}): {plan.Targets.Count} {Plural(plan.Targets.Count, "entry", "entries")} will be removed.";
            return Finish(result);
        }

        /// <summary>
        /// Clear All の実行結果。実行前に保存した Clear スナップショットのパスは PreExecutionSnapshotPath に載せる。
        /// 消した件数と AppliedChanges は、操作層の自己申告ではなく実行の前後の実測の差分（<paramref name="appliedDiff"/>）を使う。
        /// </summary>
        internal static AddressTellerOperationResult FromClearResult(ClearAllPlan plan, ClearAllResult executed, SnapshotDiff appliedDiff, int detailLimit, string requestedPlanId)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (executed == null) throw new ArgumentNullException(nameof(executed));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(ClearAllOperation.OperationKind);
            result.PlanId = plan.Fingerprint;
            result.RequestedPlanId = requestedPlanId ?? string.Empty;

            switch (executed.Outcome)
            {
                case ClearAllOutcome.SettingsLoadFailed:
                    return RefuseSettingsGate(result, plan.GateFailure);
                case ClearAllOutcome.DuplicateAssetEntry:
                    SetIssues(result, executed.DuplicateDetails, limit);
                    return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
                case ClearAllOutcome.SnapshotFailed:
                    return Refuse(result, AddressTellerRefusalReasons.SnapshotSaveFailed, executed.SnapshotError);
                case ClearAllOutcome.PlanNotReady:
                    return Fail(result, "The plan was stopped and cannot be executed.");
            }

            SetExecuted(result, RemovedDiff(plan.Targets), appliedDiff, limit);
            result.PreExecutionSnapshotPath = executed.SnapshotPath ?? string.Empty;
            result.Outcome = AddressTellerOutcomes.Executed;
            var removed = result.AppliedChanges.RemovedCount;
            result.Summary.Text = $"ClearAll executed: {removed} {Plural(removed, "entry", "entries")} removed.";
            return Finish(result);
        }

        // ---------------------------------------------------------------------------------
        // Remove Entries for Missing Assets
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Missing 修復の Plan をプレビューの結果にする。削除対象は PlannedChanges（Removed）に載せ、各エントリの Path は
        /// Addressables がキャッシュしている旧パス（空のことがある）、Note はその分類（UnderAssets / UnderPackages / NoCachedPath）。
        /// 取り込み待ちの件数・未解決パッケージの照合結果は Details に載せる。Missing が 1 件以上あり、照合できて未解決パッケージがあるときは
        /// <see cref="AddressTellerRefusalReasons.UnresolvedPackages"/> で止める。照合できなかったときは止めずに、Cautions に理由を出す。
        /// </summary>
        internal static AddressTellerOperationResult FromMissingRepairPlan(MissingAssetRepairPlan plan, int detailLimit)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(MissingAssetEntryRepairService.OperationKind);

            if (plan.SettingsLoadFailed)
                return RefuseSettingsGate(result, plan.GateFailure);
            if (plan.DuplicateDetails.Count > 0)
            {
                SetIssues(result, plan.DuplicateDetails, limit);
                return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
            }

            result.PlannedChanges = ToChangeSet(RemovedDiff(plan.Targets.Select(ToSnapshotEntry)), limit, result, MissingOverrides(plan.Targets));
            SetPackageDetails(result, plan.PendingImportCount, plan.PackageCheck);

            if (plan.PendingImportCount > 0)
            {
                result.Cautions.Add(
                    $"{plan.PendingImportCount} {Plural(plan.PendingImportCount, "entry whose asset is", "entries whose assets are")} on disk but not imported yet and {Plural(plan.PendingImportCount, "is", "are")} excluded. "
                    + "Call RefreshAssetDatabase and preview again.");
            }

            if (plan.Targets.Count == 0)
            {
                result.Outcome = AddressTellerOutcomes.NoChanges;
                result.Summary.Text = "RemoveEntriesForMissingAssets: no entries for missing assets.";
                return Finish(result);
            }

            if (plan.PackageCheck.Checked && plan.PackageCheck.Names.Count > 0)
                return Refuse(result, AddressTellerRefusalReasons.UnresolvedPackages,
                    $"Packages listed in the manifest are not resolved: {string.Join(", ", plan.PackageCheck.Names)}. Assets inside them look missing. "
                    + "Install or repair the packages, then call RefreshAssetDatabase and preview again.");

            result.Cautions.Add(
                "These entries are listed because their asset was not found. The asset may only be temporarily unavailable "
                + "(a branch switch in progress, no Refresh yet, an unresolved package). Confirm with a human before executing.");
            if (!plan.PackageCheck.Checked)
                result.Cautions.Add($"The unresolved-package check could not be performed: {plan.PackageCheck.Error}. Entries inside packages that are not installed may look missing.");

            result.Outcome = AddressTellerOutcomes.Previewed;
            result.PlanId = plan.Fingerprint;
            result.Summary.Text = $"RemoveEntriesForMissingAssets preview: {plan.Targets.Count} {Plural(plan.Targets.Count, "entry", "entries")} will be removed.";
            return Finish(result);
        }

        /// <summary>
        /// Missing 修復の実行結果。削除前に保存した Clear スナップショットのパスは PreExecutionSnapshotPath に載せる。
        /// 削除の時点でアセットが戻っていた・取り込み待ちだったエントリは、Items の KeptBecauseExists / KeptBecausePendingImport に載せる。
        /// 消した件数と AppliedChanges は実行の前後の実測の差分（<paramref name="appliedDiff"/>）を使い、操作層の自己申告
        /// （<c>executed.Removed</c>）は Path / Note の補足にだけ使う。
        /// <see cref="AddressTellerOperationResult.WriteStarted"/> の最終値は、ここでは決めない（呼び出し側の
        /// <see cref="AutomationTwoStep"/> が、結果ファイルへ Running を書いたかどうかで決める。ここで立てるのは、削除を実行した結果の目印）。
        /// </summary>
        internal static AddressTellerOperationResult FromMissingRepairResult(MissingAssetRepairPlan plan, MissingAssetRepairResult executed, SnapshotDiff appliedDiff, int detailLimit, string requestedPlanId)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (executed == null) throw new ArgumentNullException(nameof(executed));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(MissingAssetEntryRepairService.OperationKind);
            result.PlanId = plan.Fingerprint;
            result.RequestedPlanId = requestedPlanId ?? string.Empty;
            SetPackageDetails(result, executed.PendingImportCount, executed.PackageCheck);

            switch (executed.Outcome)
            {
                case MissingAssetRepairOutcome.SettingsLoadFailed:
                    return RefuseSettingsGate(result, plan.GateFailure);
                case MissingAssetRepairOutcome.AbortedDuplicateGuid:
                    SetIssues(result, executed.DuplicateDetails, limit);
                    return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
                case MissingAssetRepairOutcome.AbortedSnapshotFailed:
                    return Refuse(result, AddressTellerRefusalReasons.SnapshotSaveFailed, executed.ErrorMessage);
            }

            var overrides = MissingOverrides(plan.Targets);
            foreach (var pair in MissingOverrides(executed.Removed)) overrides[pair.Key] = pair.Value;
            var plannedDiff = RemovedDiff(plan.Targets.Select(ToSnapshotEntry));
            result.PlannedChanges = ToChangeSet(plannedDiff, limit, result, overrides);
            result.AppliedChanges = ToChangeSet(appliedDiff, limit, result, overrides);
            result.PlannedMatchesActual = SameDiff(plannedDiff, appliedDiff);
            result.PreExecutionSnapshotPath = executed.SnapshotPath ?? string.Empty;

            var items = executed.SkippedRestored.Select(e => KeptItem("KeptBecauseExists", e)).ToList();
            items.AddRange(executed.SkippedPendingImport.Select(e => KeptItem("KeptBecausePendingImport", e)));
            SetItems(result, items, limit);

            if (executed.Outcome == MissingAssetRepairOutcome.Removed)
            {
                result.WriteStarted = true;
                result.Outcome = AddressTellerOutcomes.Executed;
                var removed = result.AppliedChanges.RemovedCount;
                result.Summary.Text = $"RemoveEntriesForMissingAssets executed: {removed} {Plural(removed, "entry", "entries")} removed, "
                    + $"{items.Count} kept.";
                return Finish(result);
            }

            // 何も削除しなかった（対象が既に無い、または全件が削除の直前に戻っていた・取り込み待ちになっていた）。
            result.Outcome = AddressTellerOutcomes.NoChanges;
            result.Summary.Text = items.Count > 0
                ? $"RemoveEntriesForMissingAssets: nothing was removed; {items.Count} {Plural(items.Count, "entry was", "entries were")} kept because the asset came back or is waiting to be imported."
                : "RemoveEntriesForMissingAssets: nothing to remove.";
            return Finish(result);
        }

        /// <summary>キャッシュ済みのアセットパスの分類（UnderAssets / UnderPackages / NoCachedPath）。</summary>
        internal static string MissingEntryHint(string cachedPath)
        {
            if (string.IsNullOrEmpty(cachedPath)) return "NoCachedPath";
            return cachedPath.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase) ? "UnderPackages" : "UnderAssets";
        }

        private static void SetPackageDetails(AddressTellerOperationResult result, int pendingImportCount, UnresolvedPackageCheck check)
        {
            result.Details.PendingImportCount = pendingImportCount;
            result.Details.PackageCheck = new AddressTellerPackageCheckInfo
            {
                Checked = check.Checked,
                Names = check.Names.OrderBy(n => n, StringComparer.Ordinal).ToList(),
                Error = check.Error ?? string.Empty,
            };
        }

        private static SnapshotEntry ToSnapshotEntry(MissingAssetEntry entry)
            => new SnapshotEntry
            {
                Guid = entry.Guid,
                Address = entry.Address,
                GroupName = entry.GroupName,
                Labels = entry.Labels.ToList(),
            };

        // 削除済みのアセットは GUID からパスを引けないことがあるので、Addressables がキャッシュしている旧パスを使う。
        private static Dictionary<string, (string Path, string Note)> MissingOverrides(IEnumerable<MissingAssetEntry> entries)
        {
            var map = new Dictionary<string, (string Path, string Note)>(StringComparer.Ordinal);
            foreach (var entry in entries)
                map[entry.Guid ?? string.Empty] = (entry.CachedPath ?? string.Empty, MissingEntryHint(entry.CachedPath));
            return map;
        }

        private static AddressTellerResultItem KeptItem(string kind, MissingAssetEntry entry)
            => new AddressTellerResultItem
            {
                Kind = kind,
                Id = entry.Guid ?? string.Empty,
                Name = entry.Address ?? string.Empty,
                GroupName = entry.GroupName ?? string.Empty,
                Path = entry.CachedPath ?? string.Empty,
                Labels = entry.Labels.ToList(),
            };
    }
}
