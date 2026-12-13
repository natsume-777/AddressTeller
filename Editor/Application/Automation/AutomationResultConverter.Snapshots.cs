using System;
using System.Collections.Generic;
using System.Linq;

namespace AddressTeller.Editor
{
    // Restore と Undo Last Apply の Plan / Result の変換。
    internal static partial class AutomationResultConverter
    {
        // ---------------------------------------------------------------------------------
        // Restore
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Restore の Plan をプレビューの結果にする。復元されるエントリの差分は PlannedChanges、スキップされるエントリは
        /// 理由つきの Items（RestoreSkipped）に載せる。アセットがディスクにあるのに未インポートで外れたエントリが
        /// あれば、<c>RefreshAssetDatabase</c> を呼んで再プレビューするよう Cautions で案内する。
        /// </summary>
        internal static AddressTellerOperationResult FromRestorePlan(SnapshotRestorePlan plan, int detailLimit)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(SnapshotRestoreOperation.OperationKind);

            if (plan.SettingsLoadFailed)
                return RefuseSettingsGate(result, plan.GateFailure);
            if (plan.DuplicateDetails.Count > 0)
            {
                SetIssues(result, plan.DuplicateDetails, limit);
                return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
            }
            if (plan.LoadError != null)
                return Refuse(result, AddressTellerRefusalReasons.SnapshotLoadFailed, plan.LoadError);

            result.PlannedChanges = ToChangeSet(plan.Diff, limit, result);
            SetItems(result, plan.Skipped.Select(RestoreSkippedItem).ToList(), limit);
            result.Details.SnapshotEntryCount = plan.EntryCount;

            var pendingImport = plan.Skipped.Count(s => s.Reason == AddressTellerSnapshotService.RestoreSkipReason.PendingImport);
            if (pendingImport > 0)
            {
                result.Cautions.Add(
                    $"{pendingImport} snapshot {Plural(pendingImport, "entry is", "entries are")} skipped because the asset is on disk but not imported yet. "
                    + "Call RefreshAssetDatabase and preview again to include them.");
            }
            // どちらの方式も、今のアドレス・グループをスナップショットの値で上書きし、実行前スナップショットは取らない。Exact はさらにラベルを外す。
            result.Cautions.Add(plan.Mode == SnapshotRestoreMode.Exact
                ? "Exact mode overwrites the address and group of the entries it restores and removes the labels that are not in the snapshot. "
                    + "No snapshot is taken first, so this cannot be undone through AddressTeller. Call SaveSnapshot first to keep the current state. Confirm with a human before executing."
                : "Additive mode overwrites the address and group of the entries it restores with the snapshot's. "
                    + "No snapshot is taken first, so this cannot be undone through AddressTeller. Call SaveSnapshot first to keep the current state. Confirm with a human before executing.");

            var changes = result.PlannedChanges;
            if (plan.Diff.IsEmpty)
            {
                result.Outcome = AddressTellerOutcomes.NoChanges;
                result.Summary.Text = $"RestoreSnapshot: nothing to change ({plan.Skipped.Count} of {plan.EntryCount} snapshot entries skipped).";
                return Finish(result);
            }

            result.Outcome = AddressTellerOutcomes.Previewed;
            result.PlanId = plan.Fingerprint;
            result.Summary.Text = $"RestoreSnapshot preview ({plan.Mode}): {changes.AddedCount} to add, {changes.ChangedCount} to change; "
                + $"{plan.Skipped.Count} of {plan.EntryCount} snapshot entries skipped.";
            return Finish(result);
        }

        /// <summary>
        /// Restore の実行結果。<paramref name="appliedDiff"/> は実行の前後に取ったスナップショットの差分（実測）。
        /// Plan が予告しなかった issue（Addressables に作成を拒否された分など）は Items（RestoreIssue）に載せる。
        /// <see cref="AddressTellerOperationResult.WriteStarted"/> の最終値は、ここでは決めない（呼び出し側の
        /// <see cref="AutomationTwoStep"/> が、結果ファイルへ Running を書いたかどうかで決める）。
        /// </summary>
        internal static AddressTellerOperationResult FromRestoreResult(SnapshotRestorePlan plan, SnapshotRestoreResult executed, SnapshotDiff appliedDiff, int detailLimit, string requestedPlanId)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (executed == null) throw new ArgumentNullException(nameof(executed));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(SnapshotRestoreOperation.OperationKind);
            result.PlanId = plan.Fingerprint;
            result.RequestedPlanId = requestedPlanId ?? string.Empty;

            switch (executed.Outcome)
            {
                case SnapshotRestoreOutcome.SettingsLoadFailed:
                    return RefuseSettingsGate(result, plan.GateFailure);
                case SnapshotRestoreOutcome.DuplicateAssetEntry:
                    SetIssues(result, executed.DuplicateDetails, limit);
                    return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
                case SnapshotRestoreOutcome.LoadFailed:
                    return Refuse(result, AddressTellerRefusalReasons.SnapshotLoadFailed, executed.Error);
                case SnapshotRestoreOutcome.PlanBlocked:
                    return Fail(result, "The plan was stopped and cannot be executed.");
            }

            var planned = new HashSet<string>(plan.PlannedIssues, StringComparer.Ordinal);
            var items = plan.Skipped.Select(RestoreSkippedItem).ToList();
            items.AddRange(executed.Issues
                .Where(i => !planned.Contains(i))
                .Select(i => new AddressTellerResultItem { Kind = "RestoreIssue", Detail = i }));
            SetItems(result, items, limit);

            SetExecuted(result, plan.Diff, appliedDiff, limit);
            result.Details.SnapshotEntryCount = executed.EntryCount;
            var applied = result.AppliedChanges;

            // 書き込みには着手したが、実測の差分が空（Plan の後に状態が変わって既に同じだった、または作成を拒否された）。
            // 変えていないものを Executed と言わない。着手の事実は WriteStarted が持つ。
            if (IsEmpty(applied))
            {
                result.Outcome = AddressTellerOutcomes.NoChanges;
                result.Summary.Text = $"RestoreSnapshot: nothing changed ({plan.Skipped.Count} of {executed.EntryCount} snapshot entries skipped).";
                return Finish(result);
            }

            result.Outcome = AddressTellerOutcomes.Executed;
            result.Summary.Text = $"RestoreSnapshot executed ({plan.Mode}): {applied.AddedCount} added, {applied.ChangedCount} changed; "
                + $"{plan.Skipped.Count} of {executed.EntryCount} snapshot entries skipped.";
            return Finish(result);
        }

        private static AddressTellerResultItem RestoreSkippedItem(RestoreSkippedEntry skipped)
            => new AddressTellerResultItem
            {
                Kind = "RestoreSkipped",
                Id = skipped.Guid ?? string.Empty,
                GroupName = skipped.GroupName ?? string.Empty,
                Reason = skipped.Reason.ToString(),
                Detail = skipped.Message ?? string.Empty,
            };

        // ---------------------------------------------------------------------------------
        // Undo Last Apply
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Undo Last Apply の Plan をプレビューの結果にする。戻す先の Auto スナップショット（パスと取得時刻）は Snapshots に載せる。
        /// PlannedChanges は、実際に作用するもの（所有グループの削除、Restore がスキップしない復元）だけの差分。
        /// ルール構成エラーがあると所有権の判定が不完全なので <see cref="AddressTellerRefusalReasons.RuleConfigureFailed"/> で止める。
        /// </summary>
        internal static AddressTellerOperationResult FromUndoPlan(UndoLastApplyPlan plan, int detailLimit)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(UndoLastApplyOperation.OperationKind);

            if (plan.SnapshotPath != null)
                result.Snapshots.Add(ToUndoTarget(plan));

            switch (plan.State)
            {
                case UndoLastApplyPlanState.SettingsLoadFailed:
                    return RefuseSettingsGate(result, plan.GateFailure);
                case UndoLastApplyPlanState.DuplicateAssetEntry:
                    SetIssues(result, plan.DuplicateDetails, limit);
                    return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
                case UndoLastApplyPlanState.NoAutoSnapshot:
                    return Refuse(result, AddressTellerRefusalReasons.NoUndoTarget, "There is no automatic snapshot to undo to.");
                case UndoLastApplyPlanState.LoadFailed:
                    return Refuse(result, AddressTellerRefusalReasons.SnapshotLoadFailed, plan.LoadError);
                case UndoLastApplyPlanState.NoChanges:
                    result.Outcome = AddressTellerOutcomes.NoChanges;
                    result.Summary.Text = "UndoLastApply: the current state already matches the last automatic snapshot.";
                    return Finish(result);
            }

            if (plan.ConfigureFailures.Count > 0)
                return Refuse(result, AddressTellerRefusalReasons.RuleConfigureFailed,
                    $"{plan.ConfigureFailures.Count} rule(s) failed to configure, so group ownership cannot be trusted: {string.Join("; ", plan.ConfigureFailures)}");

            result.PlannedChanges = ToChangeSet(UndoEffect(plan), limit, result);
            SetItems(result, plan.Skipped.Select(RestoreSkippedItem).ToList(), limit);

            if (plan.KeptCount > 0)
                result.Cautions.Add($"{plan.KeptCount} {Plural(plan.KeptCount, "entry", "entries")} added since the snapshot {Plural(plan.KeptCount, "is", "are")} in groups AddressTeller does not own and will be kept.");
            if (plan.Skipped.Any(s => s.Reason == AddressTellerSnapshotService.RestoreSkipReason.PendingImport))
                result.Cautions.Add("Some snapshot entries are skipped because the asset is on disk but not imported yet. Call RefreshAssetDatabase and preview again to include them.");

            var changes = result.PlannedChanges;
            // 作用（実際に戻る内容）が空なら、差分があっても確認する対象が無い。Cautions と Items は残して NoChanges にする。
            if (IsEmpty(changes))
            {
                result.Outcome = AddressTellerOutcomes.NoChanges;
                result.Summary.Text = "UndoLastApply: nothing would change (the differences from the last automatic snapshot are entries it keeps or skips).";
                return Finish(result);
            }

            result.Outcome = AddressTellerOutcomes.Previewed;
            result.PlanId = plan.Fingerprint;
            result.Summary.Text = $"UndoLastApply preview: returns to the state of {plan.SnapshotCapturedAtIso} ({plan.SnapshotFileName}): "
                + $"{changes.AddedCount} to add, {changes.RemovedCount} to remove, {changes.ChangedCount} to change.";
            return Finish(result);
        }

        /// <summary>
        /// Undo Last Apply の実行結果。<paramref name="appliedDiff"/> は実行の前後に取ったスナップショットの差分（実測）。
        /// </summary>
        internal static AddressTellerOperationResult FromUndoResult(UndoLastApplyPlan plan, UndoLastApplyResult executed, SnapshotDiff appliedDiff, int detailLimit, string requestedPlanId)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (executed == null) throw new ArgumentNullException(nameof(executed));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(UndoLastApplyOperation.OperationKind);
            result.PlanId = plan.Fingerprint;
            result.RequestedPlanId = requestedPlanId ?? string.Empty;

            switch (executed.Outcome)
            {
                case UndoLastApplyOutcome.SettingsLoadFailed:
                    return RefuseSettingsGate(result, plan.GateFailure);
                case UndoLastApplyOutcome.DuplicateAssetEntry:
                    SetIssues(result, executed.DuplicateDetails, limit);
                    return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
                case UndoLastApplyOutcome.PlanNotReady:
                    return Fail(result, "The plan was stopped and cannot be executed.");
            }

            var planned = new HashSet<string>(plan.Skipped.Select(s => s.Message), StringComparer.Ordinal);
            var items = plan.Skipped.Select(RestoreSkippedItem).ToList();
            items.AddRange(executed.Issues
                .Where(i => !planned.Contains(i))
                .Select(i => new AddressTellerResultItem { Kind = "RestoreIssue", Detail = i }));
            SetItems(result, items, limit);

            result.Snapshots.Add(ToUndoTarget(plan));
            SetExecuted(result, UndoEffect(plan), appliedDiff, limit);
            result.Outcome = AddressTellerOutcomes.Executed;
            var applied = result.AppliedChanges;
            result.Summary.Text = $"UndoLastApply executed: {applied.AddedCount} added, {applied.RemovedCount} removed, {applied.ChangedCount} changed.";
            return Finish(result);
        }

        private static AddressTellerSnapshotInfo ToUndoTarget(UndoLastApplyPlan plan)
        {
            var info = ToSnapshotInfo(plan.SnapshotPath, plan.Snapshot, SnapshotKindAuto);
            info.LoadError = plan.LoadError ?? string.Empty;
            return info;
        }

        /// <summary>
        /// Undo が実際に作用する差分。Added と Changed からは Restore がスキップするエントリを除き、Removed は所有グループのもの
        /// （<see cref="UndoLastApplyPlan.Removable"/>）だけにする。
        /// </summary>
        private static SnapshotDiff UndoEffect(UndoLastApplyPlan plan)
        {
            var skipped = new HashSet<string>(plan.Skipped.Select(s => s.Guid ?? string.Empty), StringComparer.Ordinal);
            var diff = new SnapshotDiff();
            foreach (var entry in plan.Diff.Added.Where(e => !skipped.Contains(e.Guid ?? string.Empty))) diff.AddAdded(entry);
            foreach (var entry in plan.Removable) diff.AddRemoved(entry);
            foreach (var (before, after) in plan.Diff.Changed.Where(c => !skipped.Contains(c.After.Guid ?? string.Empty))) diff.AddChanged(before, after);
            return diff;
        }
    }
}
