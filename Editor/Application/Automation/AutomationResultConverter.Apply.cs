using System;
using System.Collections.Generic;
using System.Linq;

namespace AddressTeller.Editor
{
    // Apply All・Save Snapshot・Remove Unused Managed Labels の Plan / Result の変換。
    internal static partial class AutomationResultConverter
    {
        // ---------------------------------------------------------------------------------
        // Apply All
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Apply All の Plan をプレビューの結果にする。何も書かない。設定が読めない・重複エントリ・ルール構成エラーは
        /// <see cref="AddressTellerOutcomes.Refused"/>。<c>validateFirst</c> の検証による止め方は、呼び出し側が決める。
        /// Details の <c>StaleRemovalCount</c> は Plan の削除件数、<c>MaxStaleRemovalsPerRun</c> と <c>UndoAvailable</c> は
        /// 引数で受け取った設定値（上限、実行前の自動スナップショット）。<c>ExceedsConfiguredLimit</c> は上限が 1 以上で削除件数がそれを超えたとき。
        /// 上限を超えても Plan 自体は止めない（上限を適用するのは非対話の経路で、この値は確認の材料）。
        /// </summary>
        internal static AddressTellerOperationResult FromApplyAllPlan(ApplyAllPlan plan, int detailLimit, int maxStaleRemovalsPerRun, bool autoSnapshotBeforeApplyAll)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(ApplyAllOperation.OperationKind);

            if (plan.SettingsLoadFailed)
                return RefuseSettingsGate(result, plan.GateFailure);

            var issues = plan.DryRun.Issues ?? Array.Empty<ValidationResult>();
            SetIssues(result, issues, limit);

            if (issues.Any(i => i.Status == ValidationStatus.DuplicateAssetEntry))
                return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
            if (issues.Any(i => i.Status == ValidationStatus.RuleConfigureFailed))
                return Refuse(result, AddressTellerRefusalReasons.RuleConfigureFailed, "A rule failed to configure, so the preview cannot be trusted.");

            result.PlannedChanges = ToChangeSet(plan.DryRun.Diff, limit, result);
            SetItems(result, (plan.DryRun.GroupsToCreate ?? Array.Empty<string>()).Select(GroupToCreateItem).ToList(), limit);

            // Details は設定の値（上限・自動スナップショット）を呼び出し側から受け取って埋める。0 以下の上限は無制限。
            result.Details.StaleRemovalCount = plan.RemovedCount;
            result.Details.MaxStaleRemovalsPerRun = Math.Max(0, maxStaleRemovalsPerRun);
            result.Details.ExceedsConfiguredLimit = maxStaleRemovalsPerRun > 0 && plan.RemovedCount > maxStaleRemovalsPerRun;
            result.Details.UndoAvailable = autoSnapshotBeforeApplyAll;

            if (plan.RemovedCount > 0)
                result.Cautions.Add($"The apply removes {plan.RemovedCount} {Plural(plan.RemovedCount, "entry", "entries")}. Confirm with a human before executing.");
            if (plan.EntriesLosingLabelsCount > 0)
                result.Cautions.Add($"{plan.EntriesLosingLabelsCount} {Plural(plan.EntriesLosingLabelsCount, "entry loses", "entries lose")} labels.");

            if (plan.HasNoChanges)
            {
                result.Outcome = AddressTellerOutcomes.NoChanges;
                result.Summary.Text = "ApplyAll: nothing to change.";
                return Finish(result);
            }

            var changes = result.PlannedChanges;
            result.Outcome = AddressTellerOutcomes.Previewed;
            result.PlanId = plan.Fingerprint;
            result.Summary.Text = $"ApplyAll preview: {changes.AddedCount} to add, {changes.RemovedCount} to remove, {changes.ChangedCount} to change; "
                + $"{result.Summary.IssueCount} {Plural(result.Summary.IssueCount, "issue", "issues")}.";
            return Finish(result);
        }

        /// <summary>
        /// Apply All の実行結果。<paramref name="appliedDiff"/> は実行の前後に取ったスナップショットの差分（実測）。
        /// 進捗のキャンセルで途中終了したときは <see cref="AddressTellerOutcomes.Failed"/> と
        /// <see cref="AddressTellerOperationResult.PartiallyApplied"/>。
        /// </summary>
        internal static AddressTellerOperationResult FromApplyAllResult(ApplyAllPlan plan, ApplyAllResult executed, SnapshotDiff appliedDiff, int detailLimit, string requestedPlanId)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (executed == null) throw new ArgumentNullException(nameof(executed));
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(ApplyAllOperation.OperationKind);
            result.PlanId = plan.Fingerprint;
            result.RequestedPlanId = requestedPlanId ?? string.Empty;

            switch (executed.Outcome)
            {
                case ApplyAllOutcome.SettingsLoadFailed:
                    return RefuseSettingsGate(result, plan.GateFailure);
                case ApplyAllOutcome.DuplicateAssetEntry:
                    return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
                case ApplyAllOutcome.AutoSnapshotFailed:
                    return Refuse(result, AddressTellerRefusalReasons.SnapshotSaveFailed, "The snapshot taken before the apply could not be saved, so nothing was written.");
            }

            SetIssues(result, executed.Issues, limit);
            SetExecuted(result, plan.DryRun.Diff, appliedDiff, limit);
            result.PreExecutionSnapshotPath = executed.AutoSnapshotPath ?? string.Empty;

            if (executed.WasCancelled)
            {
                // 途中で止まっても、実測の差分が空なら何も反映されていないので部分適用ではない。
                result.PartiallyApplied = !IsEmpty(result.AppliedChanges);
                return Fail(result, result.PartiallyApplied
                    ? "The apply was cancelled after it started writing; only part of it was applied."
                    : "The apply was cancelled after it started writing; nothing had been applied yet.");
            }

            result.Outcome = AddressTellerOutcomes.Executed;
            var applied = result.AppliedChanges;
            result.Summary.Text = $"ApplyAll executed: {applied.AddedCount} added, {applied.RemovedCount} removed, {applied.ChangedCount} changed.";
            return Finish(result);
        }

        private static bool IsEmpty(AddressTellerChangeSet set)
            => set == null || (set.AddedCount == 0 && set.RemovedCount == 0 && set.ChangedCount == 0);

        /// <summary>
        /// プレビューの <see cref="AddressTellerOperationResult.PlannedChanges"/> が空か。差分を PlannedChanges に載せる操作
        /// （ApplyAll・ClearAll・RestoreSnapshot・RemoveEntriesForMissingAssets）が、照合を通った Previewed の Plan を実行しても
        /// 書くものが無いかの判定（<see cref="AutomationTwoStep.Run{TPlan}"/> の <c>hasNothingToExecute</c>）に使う。
        /// 差分を Items に載せる操作（RemoveUnusedManagedLabels）には使えない（PlannedChanges は常に空になる）。
        /// </summary>
        internal static bool HasNoPlannedChanges(AddressTellerOperationResult result)
            => result == null || IsEmpty(result.PlannedChanges);

        /// <summary>
        /// 2 段階操作の実行中に例外が出て終わった結果（<see cref="AddressTellerOutcomes.Failed"/>）。書き込みに着手していて、
        /// 実測の差分（<paramref name="appliedDiff"/>）が空でなければ <see cref="AddressTellerOperationResult.PartiallyApplied"/>。
        /// 計画した差分は載せない（どの操作でも、例外の後に残る事実は実測だけ）。
        /// </summary>
        /// <param name="planId">呼び出し側が渡し、照合を通った planId（Plan の PlanId と同じ）。</param>
        internal static AddressTellerOperationResult FromExecutionException(
            string operation,
            string planId,
            bool writeStarted,
            string preExecutionSnapshotPath,
            SnapshotDiff appliedDiff,
            Exception exception,
            int detailLimit)
        {
            if (exception == null) throw new ArgumentNullException(nameof(exception));
            var result = Begin(operation);
            result.PlanId = planId ?? string.Empty;
            result.RequestedPlanId = planId ?? string.Empty;
            result.WriteStarted = writeStarted;
            result.PreExecutionSnapshotPath = preExecutionSnapshotPath ?? string.Empty;
            result.AppliedChanges = ToChangeSet(appliedDiff, NormalizeLimit(detailLimit), result);
            result.PartiallyApplied = writeStarted && !IsEmpty(result.AppliedChanges);

            var message = $"{exception.GetType().Name}: {exception.Message}";
            if (result.PartiallyApplied)
                message += ". The operation stopped after it started writing; only part of it was applied (AppliedChanges lists what was). Tell a human, and check the state with Validate.";
            return Fail(result, message);
        }

        /// <summary>実行後の結果に、書き込みに着手したことと、計画した差分・実測の差分・その一致を入れる。</summary>
        private static void SetExecuted(AddressTellerOperationResult result, SnapshotDiff planned, SnapshotDiff applied, int limit)
        {
            result.WriteStarted = true;
            result.PlannedChanges = ToChangeSet(planned, limit, result);
            result.AppliedChanges = ToChangeSet(applied, limit, result);
            result.PlannedMatchesActual = SameDiff(planned, applied);
        }

        // ---------------------------------------------------------------------------------
        // Save Snapshot
        // ---------------------------------------------------------------------------------

        /// <summary>Save Snapshot の Plan をプレビューの結果にする。保存するエントリ数は Details に載せる。</summary>
        internal static AddressTellerOperationResult FromSnapshotSavePlan(SnapshotSavePlan plan, int detailLimit)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var result = Begin(SnapshotSaveOperation.OperationKind);

            if (plan.SettingsLoadFailed)
                return RefuseSettingsGate(result, plan.GateFailure);
            if (plan.DuplicateDetails.Count > 0)
            {
                SetIssues(result, plan.DuplicateDetails, NormalizeLimit(detailLimit));
                return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
            }

            result.Outcome = AddressTellerOutcomes.Previewed;
            // この PlanId はファサードの外へは出ない（SaveSnapshot は planId を受け取らない 1 段階の操作で、
            // ファサードはこの結果を内部の中間値として使い、実行結果だけを返す）。
            result.PlanId = plan.Fingerprint;
            result.Details.SnapshotEntryCount = plan.EntryCount;
            result.Summary.Text = $"SaveSnapshot preview: {plan.EntryCount} {Plural(plan.EntryCount, "entry", "entries")} will be saved. Nothing in Addressables changes.";
            return Finish(result);
        }

        /// <summary>Save Snapshot の実行結果。保存したファイルは Snapshots に載せる（種別は Manual）。</summary>
        internal static AddressTellerOperationResult FromSnapshotSaveResult(SnapshotSavePlan plan, SnapshotSaveResult executed, int detailLimit)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (executed == null) throw new ArgumentNullException(nameof(executed));
            var result = Begin(SnapshotSaveOperation.OperationKind);
            // SaveSnapshot は planId を受け取らない 1 段階の操作で、確認するプランが無いので PlanId / RequestedPlanId は空のまま。

            switch (executed.Outcome)
            {
                case SnapshotSaveOutcome.SettingsLoadFailed:
                    return RefuseSettingsGate(result, plan.GateFailure);
                case SnapshotSaveOutcome.DuplicateAssetEntry:
                    SetIssues(result, executed.DuplicateDetails, NormalizeLimit(detailLimit));
                    return Refuse(result, AddressTellerRefusalReasons.DuplicateAssetEntry, "The same asset has an entry in two or more Addressables groups at once.");
                case SnapshotSaveOutcome.PlanBlocked:
                    return Fail(result, "The plan was stopped and cannot be executed.");
                case SnapshotSaveOutcome.WriteFailed:
                    return Fail(result, executed.Error);
            }

            // スナップショットのファイルを書くだけで Addressables には書かないので、WriteStarted は立てない。
            result.Outcome = AddressTellerOutcomes.Executed;
            result.Snapshots = new List<AddressTellerSnapshotInfo> { ToSnapshotInfo(executed.Path, plan.Snapshot, SnapshotKindManual) };
            result.Details.SnapshotEntryCount = executed.EntryCount;
            result.Summary.Text = $"SaveSnapshot executed: {executed.EntryCount} {Plural(executed.EntryCount, "entry", "entries")} saved to {executed.Path}.";
            return Finish(result);
        }

        // ---------------------------------------------------------------------------------
        // Remove Unused Managed Labels
        // ---------------------------------------------------------------------------------

        /// <summary>Remove Unused Managed Labels の Plan をプレビューの結果にする。消すラベル定義は Items（UnusedLabel）に載せる。</summary>
        internal static AddressTellerOperationResult FromRemoveUnusedManagedLabelsPlan(RemoveUnusedManagedLabelsPlan plan, int detailLimit)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var result = Begin(RemoveUnusedManagedLabelsOperation.OperationKind);

            if (plan.SettingsLoadFailed)
                return RefuseSettingsGate(result, plan.GateFailure);

            SetItems(result, plan.Labels.Select(l => LabelItem("UnusedLabel", l)).ToList(), NormalizeLimit(detailLimit));

            if (plan.Labels.Count == 0)
            {
                result.Outcome = AddressTellerOutcomes.NoChanges;
                result.Summary.Text = "RemoveUnusedManagedLabels: no unused managed labels.";
                return Finish(result);
            }

            result.Outcome = AddressTellerOutcomes.Previewed;
            result.PlanId = plan.Fingerprint;
            result.Cautions.Add("The label definitions are deleted and no snapshot is taken first, so this cannot be undone through AddressTeller.");
            result.Summary.Text = $"RemoveUnusedManagedLabels preview: {plan.Labels.Count} unused {Plural(plan.Labels.Count, "label definition", "label definitions")} will be removed.";
            return Finish(result);
        }

        /// <summary>Remove Unused Managed Labels の実行結果。消したラベル定義は Items（RemovedLabel）に載せる。</summary>
        internal static AddressTellerOperationResult FromRemoveUnusedManagedLabelsResult(RemoveUnusedManagedLabelsPlan plan, RemoveUnusedManagedLabelsResult executed, int detailLimit, string requestedPlanId)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (executed == null) throw new ArgumentNullException(nameof(executed));
            var result = Begin(RemoveUnusedManagedLabelsOperation.OperationKind);
            result.PlanId = plan.Fingerprint;
            result.RequestedPlanId = requestedPlanId ?? string.Empty;

            if (executed.Outcome == RemoveUnusedManagedLabelsOutcome.SettingsLoadFailed)
                return RefuseSettingsGate(result, plan.GateFailure);

            SetItems(result, executed.Removed.Select(l => LabelItem("RemovedLabel", l)).ToList(), NormalizeLimit(detailLimit));
            result.WriteStarted = true;
            result.PlannedMatchesActual = plan.Labels.OrderBy(l => l, StringComparer.Ordinal)
                .SequenceEqual(executed.Removed.OrderBy(l => l, StringComparer.Ordinal), StringComparer.Ordinal);
            result.Outcome = AddressTellerOutcomes.Executed;
            result.Summary.Text = $"RemoveUnusedManagedLabels executed: {executed.Removed.Count} label {Plural(executed.Removed.Count, "definition", "definitions")} removed.";
            return Finish(result);
        }

        private static AddressTellerResultItem LabelItem(string kind, string label)
            => new AddressTellerResultItem { Kind = kind, Id = label ?? string.Empty, Name = label ?? string.Empty };
    }
}
