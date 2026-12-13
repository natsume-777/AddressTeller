using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace AddressTeller.Editor
{
    // 書き込み系（SaveSnapshot と、planId によるプレビュー→実行の 2 段階操作 ApplyAll / UndoLastApply / ClearAll /
    // RestoreSnapshot / RemoveUnusedManagedLabels / RemoveEntriesForMissingAssets）。
    public static partial class AddressTellerAutomation
    {
        /// <summary>自動スナップショットの Comment。人の Apply All と、API 経由の ApplyAll が残したものを見分けるため。</summary>
        internal const string ApplyAllSnapshotComment = "AddressTellerAutomation.ApplyAll";

        /// <summary>
        /// Saves the current Addressables state as a new snapshot file under the snapshot folder (Kind "Manual"), and returns the
        /// file in <see cref="AddressTellerOperationResult.Snapshots"/>. It only adds a file: Addressables is not changed
        /// (<see cref="AddressTellerOperationResult.WriteStarted"/> stays false), so it takes no <c>planId</c>.
        /// An open Snapshot Manager window refreshes its list. It does not write the last-result file.
        /// </summary>
        /// <remarks>
        /// Refused with <c>DuplicateAssetEntry</c> when the same asset has an entry in two or more groups, because the file could not be
        /// read back; and with <c>SettingsLoadFailed</c>, <c>LedgerLoadFailed</c> or <c>AddressablesNotConfigured</c> like the other operations.
        /// A failure to write the file is a "Failed" result. Take a snapshot before an operation that cannot be undone
        /// (<see cref="UndoLastApply"/>, restoring in Exact mode) to keep a way back.
        /// </remarks>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult SaveSnapshot(int? detailLimit = null)
            => AutomationGuard.Run(nameof(SaveSnapshot), AutomationRequirements.Addressables, ctx =>
            {
                var limit = Limit(detailLimit);

                var plan = SnapshotSaveOperation.Plan(ctx.Settings);
                var preview = AutomationResultConverter.FromSnapshotSavePlan(plan, limit);
                if (preview.Outcome != AddressTellerOutcomes.Previewed) return preview;

                var executed = SnapshotSaveOperation.Execute(ctx.Settings, plan, refreshAssetDatabase: false);
                var result = AutomationResultConverter.FromSnapshotSaveResult(plan, executed, limit, requestedPlanId: null);
                result.OperationId = ctx.OperationId;

                if (executed.Outcome == SnapshotSaveOutcome.Saved)
                {
                    // 保存先が Assets 配下でも Refresh は呼ばない（取り込みの副作用を持ち込まない）。必要なら呼び出し側が RefreshAssetDatabase を呼ぶ。
                    if (SnapshotFileHelper.IsInsideAssets(executed.Path))
                        result.Cautions.Add(AutomationTwoStep.SnapshotInsideAssetsCaution);
                    Debug.Log($"[AddressTeller] SaveSnapshot Executed (operation {ctx.OperationId}): {executed.EntryCount} entries saved to {executed.Path}.");
                    SnapshotFilesChanged.Notify();
                }
                else if (executed.Outcome == SnapshotSaveOutcome.WriteFailed)
                {
                    Debug.LogError($"[AddressTeller] SaveSnapshot Failed (operation {ctx.OperationId}): {executed.Exception}");
                }

                return result;
            });

        /// <summary>
        /// Applies all enabled rules to the whole project, in two steps. Called without <paramref name="planId"/> it is a preview:
        /// nothing is written, and the result carries a <c>PlanId</c> with what would change in
        /// <see cref="AddressTellerOperationResult.PlannedChanges"/>. Show <c>Summary.Text</c> and <c>Cautions</c> to a human, then call it
        /// again with that <c>PlanId</c>: the plan is computed again, and only if it is the same one is it applied
        /// (<see cref="AddressTellerOperationResult.AppliedChanges"/> is what was changed, measured after the writes;
        /// <see cref="AddressTellerOperationResult.PlannedMatchesActual"/> says whether it equals the preview).
        /// A <c>PlanId</c> proves only that the state is unchanged since the preview; it is not a human's approval.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The preview reports, in <see cref="AddressTellerOperationResult.Details"/>, <c>StaleRemovalCount</c> (entries the apply would remove),
        /// <c>MaxStaleRemovalsPerRun</c>, <c>ExceedsConfiguredLimit</c> and <c>UndoAvailable</c> (whether
        /// <see cref="UndoLastApply"/> can return to the state before this apply). The limit <c>MaxStaleRemovalsPerRun</c> does not stop a
        /// confirmed run: when <c>ExceedsConfiguredLimit</c> is true, or entries would be removed, ask a human before executing.
        /// </para>
        /// <para>
        /// When <c>AutoSnapshotBeforeApplyAll</c> is on, an automatic snapshot is saved under <c>SnapshotFolder/Auto</c> before the writes (its
        /// Comment is "AddressTellerAutomation.ApplyAll") and returned in <see cref="AddressTellerOperationResult.PreExecutionSnapshotPath"/>;
        /// if it cannot be saved the apply is refused with <c>SnapshotSaveFailed</c>. These snapshots share the
        /// <c>Auto</c> folder and its rotation with the menu. Only the Addressables settings asset and the groups that changed are saved to disk
        /// (not every unsaved asset). Each removed entry is logged as a warning, and each run as one line.
        /// </para>
        /// <para>
        /// A <c>NoChanges</c> preview has no <c>PlanId</c>, and executing a previewed plan whose difference turns out to be empty also returns
        /// <c>NoChanges</c> without writing or taking a snapshot. A refused preview has none either: for example <c>RuleConfigureFailed</c>,
        /// <c>DuplicateAssetEntry</c>, or <c>ValidationFailed</c> (see <paramref name="validateFirst"/>). If the state changed after the preview,
        /// the result is Refused with <c>PlanMismatch</c> and carries the new plan and how it differs; present that to a human instead of retrying
        /// with the new <c>PlanId</c>. Running the same <c>PlanId</c> twice never applies twice: the second call is <c>PlanMismatch</c> or <c>NoChanges</c>.
        /// A call with a <c>planId</c> also writes its result to the last-result file (<see cref="GetLastResultJson"/>).
        /// </para>
        /// </remarks>
        /// <param name="planId">The <c>PlanId</c> of a preview of this operation with the same <paramref name="validateFirst"/>. <c>null</c> or empty previews.</param>
        /// <param name="validateFirst">
        /// When true (the default), a blocking validation problem (the ones the Apply with Validate menu item stops for) makes the preview and
        /// the execution Refused with <c>ValidationFailed</c>. Pass false only when a human decided to apply despite such problems.
        /// It is part of the plan: a <c>PlanId</c> from a preview with another value is a <c>PlanMismatch</c>.
        /// </param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult ApplyAll(string planId = null, bool validateFirst = true, int? detailLimit = null)
        {
            var requested = NormalizePlanId(planId);
            return AutomationGuard.Run(nameof(ApplyAll), AutomationRequirements.RuleEvaluation, ctx =>
                AutomationTwoStep.Run(
                    ctx,
                    Limit(detailLimit),
                    // 評価対象はプロジェクト全体（paths=null）。ルールはここで集めて Plan に渡す（Execute も同じルールで書く）。
                    buildPlan: () => ApplyAllOperation.Plan(ctx.Settings, null, AutomationGuard.s_collectEnabledRules(), validateFirst),
                    toPreview: (plan, limit) => ApplyAllPreview(plan, limit, validateFirst),
                    // 差分 0 件で、止まらない種類の問題だけが残る Previewed を実行しても、書くものは無い。
                    hasNothingToExecute: AutomationResultConverter.HasNoPlannedChanges,
                    execute: (plan, markWriteStarted) =>
                    {
                        // 進捗は渡さない（キャンセル可能な進捗バーを開かない）。確認ダイアログも出さない。
                        var executed = ApplyAllOperation.Execute(ctx.Settings, plan, null, markWriteStarted, ApplyAllSnapshotComment, refreshAssetDatabase: false);
                        return (applied, limit) => AutomationResultConverter.FromApplyAllResult(plan, executed, applied, limit, requested);
                    }),
                requested);
        }

        /// <summary>
        /// Returns the Addressables state to the latest automatic snapshot (<c>SnapshotFolder/Auto</c>, taken before the last
        /// <see cref="ApplyAll"/> or Apply All menu run), in two steps: without <paramref name="planId"/> it is a preview that writes nothing
        /// and returns a <c>PlanId</c>; with that <c>PlanId</c> the plan is computed again and applied only if it is the same one.
        /// Entries the apply added are removed only from groups AddressTeller owns, entries in other groups are kept, and labels added since the
        /// snapshot may be removed (Exact restore). The target snapshot (path and capture time) is in
        /// <see cref="AddressTellerOperationResult.Snapshots"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// No snapshot is taken before an undo, so it cannot itself be undone through AddressTeller: the preview says so in
        /// <c>Cautions</c>. Call <see cref="SaveSnapshot"/> first to keep the current state. When <c>AutoSnapshotBeforeApplyAll</c> is off,
        /// the latest automatic snapshot may be older than the last apply, and the undo goes back to that older state; the preview warns about it.
        /// </para>
        /// <para>
        /// Refused with <c>NoUndoTarget</c> when there is no automatic snapshot, with <c>RuleConfigureFailed</c> when a rule failed to configure
        /// (group ownership then cannot be trusted), and with <c>DuplicateAssetEntry</c>, <c>SnapshotLoadFailed</c> or the common reasons.
        /// It is <c>NoChanges</c> when nothing would actually change. The same <c>PlanId</c>, <c>PlanMismatch</c>, saving, logging and
        /// last-result file behavior as <see cref="ApplyAll"/> applies.
        /// </para>
        /// </remarks>
        /// <param name="planId">The <c>PlanId</c> of a preview of this operation. <c>null</c> or empty previews.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult UndoLastApply(string planId = null, int? detailLimit = null)
        {
            var requested = NormalizePlanId(planId);
            return AutomationGuard.Run(nameof(UndoLastApply), AutomationRequirements.RuleEvaluation, ctx =>
                AutomationTwoStep.Run(
                    ctx,
                    Limit(detailLimit),
                    // 所有権の判定には、無効なものも含めた全ルールを使う（メニューの Undo Last Apply と同じ）。
                    buildPlan: () => UndoLastApplyOperation.Plan(ctx.Settings, AutomationGuard.s_collectAllRules()),
                    toPreview: UndoPreview,
                    // 戻しの Previewed は、実際に変わるものがあるときだけ返る（変換が保証済み）。
                    hasNothingToExecute: _ => false,
                    execute: (plan, markWriteStarted) =>
                    {
                        var executed = UndoLastApplyOperation.Execute(ctx.Settings, plan, () => markWriteStarted(null));
                        return (applied, limit) => AutomationResultConverter.FromUndoResult(plan, executed, applied, limit, requested);
                    },
                    // 消したエントリの Warning は操作層が消す直前に出す。外したラベルは出さないので、実測の差分から 1 件ずつ（Restore の Exact と同じ）。
                    logApplied: (_, applied) => LogRemovedLabels(applied)),
                requested);
        }

        /// <summary>
        /// Removes Addressables entries (and so their addresses and labels), in two steps: without <paramref name="planId"/> it is a preview
        /// that writes nothing and lists the entries in <see cref="AddressTellerOperationResult.PlannedChanges"/>; with that <c>PlanId</c> the plan
        /// is computed again and applied only if it is the same one. Always confirm the preview with a human before executing.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Before it removes anything it saves a snapshot under <c>SnapshotFolder/Clear</c> and returns its path in
        /// <see cref="AddressTellerOperationResult.PreExecutionSnapshotPath"/>; <see cref="RestoreSnapshot"/> can return to it (entries whose asset
        /// no longer exists are skipped by a restore). If it cannot be saved, nothing is removed and the result is Refused with
        /// <c>SnapshotSaveFailed</c>. Clear snapshots are never deleted automatically. Each removed entry is logged as a warning, and each run as one line.
        /// </para>
        /// <para>
        /// With <see cref="ClearScope.Managed"/> only entries in groups AddressTeller owns (groups a rule declares) are removed; it is Refused with
        /// <c>OwnershipUnknown</c> when a rule failed to configure, because ownership cannot be trusted then. <see cref="ClearScope.All"/> removes every entry,
        /// including those AddressTeller does not own; the preview says so in <c>Cautions</c>. The scope is part of the plan: a <c>PlanId</c> from a
        /// preview with another scope is a <c>PlanMismatch</c>. It is <c>NoChanges</c> when there is nothing to remove. The same <c>PlanId</c>, <c>PlanMismatch</c>,
        /// saving and last-result file behavior as <see cref="ApplyAll"/> applies.
        /// </para>
        /// </remarks>
        /// <param name="planId">The <c>PlanId</c> of a preview of this operation with the same <paramref name="scope"/>. <c>null</c> or empty previews.</param>
        /// <param name="scope">Which entries to remove. The default is the safer <see cref="ClearScope.Managed"/>.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult ClearAll(string planId = null, ClearScope scope = ClearScope.Managed, int? detailLimit = null)
        {
            var requested = NormalizePlanId(planId);
            // 所有権の判定にルールを使うのは Managed だけ。All はルールを評価しないので、古いルールの注意（EvaluatesRules）も付けない。
            var requirements = scope == ClearScope.All ? AutomationRequirements.Addressables : AutomationRequirements.RuleEvaluation;
            return AutomationGuard.Run(nameof(ClearAll), requirements, ctx =>
            {
                if (!Enum.IsDefined(typeof(ClearScope), scope))
                    return AutomationResultConverter.Refused(nameof(ClearAll), AddressTellerRefusalReasons.InvalidArgument,
                        $"The scope '{(int)scope}' is not a ClearScope. Use Managed or All.");

                return AutomationTwoStep.Run(
                    ctx,
                    Limit(detailLimit),
                    // 所有権の判定には、無効なものも含めた全ルールを使う（メニューの Clear All と同じ）。All は所有権を使わないので集めない。
                    buildPlan: () => ClearAllOperation.Plan(ctx.Settings, scope, scope == ClearScope.Managed ? AutomationGuard.s_collectAllRules() : null),
                    toPreview: AutomationResultConverter.FromClearPlan,
                    hasNothingToExecute: AutomationResultConverter.HasNoPlannedChanges,
                    execute: (plan, markWriteStarted) =>
                    {
                        // Clear スナップショットの保存後、削除の直前に Running を書く。保存先が Assets 配下でも Refresh は呼ばない。
                        var executed = ClearAllOperation.Execute(ctx.Settings, plan, markWriteStarted, refreshAssetDatabase: false);
                        return (applied, limit) => AutomationResultConverter.FromClearResult(plan, executed, applied, limit, requested);
                    },
                    // 消えたエントリの Warning は、実測の差分から 1 件ずつ（途中で例外が出ても、消えた分は残る）。
                    logApplied: (_, applied) => LogRemovedEntries(applied, null));
            }, requested);
        }

        /// <summary>
        /// Restores a snapshot file into the current Addressables state, in two steps: without <paramref name="planId"/> it is a preview that writes
        /// nothing (the entries it would add or change are in <see cref="AddressTellerOperationResult.PlannedChanges"/>, the snapshot entries it
        /// would skip, with the reason, in <see cref="AddressTellerOperationResult.Items"/>); with that <c>PlanId</c> the plan is computed again and
        /// applied only if it is the same one.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Both modes overwrite the address and group of the entries they restore with the snapshot's.
        /// <see cref="SnapshotRestoreMode.Additive"/> adds the snapshot's labels to the current ones; <see cref="SnapshotRestoreMode.Exact"/> makes
        /// the labels equal to the snapshot's, so labels added since are removed (each removed label is logged as a warning). No snapshot is taken
        /// first, so neither can itself be undone through AddressTeller (<c>PreExecutionSnapshotPath</c> stays empty): call <see cref="SaveSnapshot"/>
        /// first to keep the current state. The preview says so in <c>Cautions</c> for both modes; confirm with a human before executing. A restore
        /// never removes entries. Each issue the restore reports is logged as a warning.
        /// </para>
        /// <para>
        /// Snapshot entries whose asset no longer exists, whose group is missing, or whose asset is on disk but not imported yet are skipped (call
        /// <see cref="RefreshAssetDatabase"/> and preview again for the last kind). Refused with <c>PathOutOfScope</c> when <paramref name="path"/>
        /// is not a snapshot file inside the snapshot folder, <c>SnapshotLoadFailed</c> when it cannot be read, <c>InvalidArgument</c> for an
        /// unknown mode, and <c>DuplicateAssetEntry</c> or the common reasons. It is <c>NoChanges</c> when nothing would change, and also when the
        /// executed restore turns out to have changed nothing (<c>WriteStarted</c> is then still true). The mode and the
        /// snapshot's path and content are part of the plan. The same <c>PlanId</c>, <c>PlanMismatch</c>, saving, logging and last-result file behavior
        /// as <see cref="ApplyAll"/> applies.
        /// </para>
        /// </remarks>
        /// <param name="path">Absolute path of the snapshot, as returned by <see cref="ListSnapshots"/>. It must be inside the snapshot folder and follow the snapshot file naming rule.</param>
        /// <param name="mode">How to treat labels that are not in the snapshot. There is no default: choose it deliberately.</param>
        /// <param name="planId">The <c>PlanId</c> of a preview of this operation with the same <paramref name="path"/> and <paramref name="mode"/>. <c>null</c> or empty previews.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult RestoreSnapshot(string path, SnapshotRestoreMode mode, string planId = null, int? detailLimit = null)
        {
            var requested = NormalizePlanId(planId);
            return AutomationGuard.Run(nameof(RestoreSnapshot), AutomationRequirements.Addressables, ctx =>
            {
                if (!Enum.IsDefined(typeof(SnapshotRestoreMode), mode))
                    return AutomationResultConverter.Refused(nameof(RestoreSnapshot), AddressTellerRefusalReasons.InvalidArgument,
                        $"The mode '{(int)mode}' is not a SnapshotRestoreMode. Use Additive or Exact.");

                if (!AutomationPaths.TryResolveSnapshotPath(path, AddressTellerSettings.GetSnapshotFolderAbsolutePath(), out var full, out var scopeError))
                    return AutomationResultConverter.Refused(nameof(RestoreSnapshot), AddressTellerRefusalReasons.PathOutOfScope, scopeError);

                return AutomationTwoStep.Run(
                    ctx,
                    Limit(detailLimit),
                    buildPlan: () => SnapshotRestoreOperation.Plan(ctx.Settings, full, mode),
                    toPreview: AutomationResultConverter.FromRestorePlan,
                    hasNothingToExecute: AutomationResultConverter.HasNoPlannedChanges,
                    execute: (plan, markWriteStarted) =>
                    {
                        // 実行前スナップショットは取らない（現行仕様）ので、渡すパスは無い。
                        var executed = SnapshotRestoreOperation.Execute(ctx.Settings, plan, () => markWriteStarted(null));
                        // 復元が報告した issue は、管理ウィンドウの Restore と同じく 1 件ずつ Warning にする。
                        foreach (var issue in executed.Issues)
                            Debug.LogWarning(EntryRemovalLog.RestoreIssue(issue));
                        return (applied, limit) => AutomationResultConverter.FromRestoreResult(plan, executed, applied, limit, requested);
                    },
                    // Exact が外したラベルは戻せないので、実測の差分から 1 件ずつ Warning にする（Additive は外さないので出ない）。
                    logApplied: (_, applied) => LogRemovedLabels(applied));
            }, requested);
        }

        /// <summary>
        /// Removes the definitions of labels that AddressTeller wrote earlier and that no entry uses now, in two steps: without
        /// <paramref name="planId"/> it is a preview that writes nothing and lists the label definitions in
        /// <see cref="AddressTellerOperationResult.Items"/> (kind <c>UnusedLabel</c>); with that <c>PlanId</c> the plan is computed again and applied
        /// only if it is the same one (the removed ones are the items of kind <c>RemovedLabel</c>). Label definitions that AddressTeller did not write
        /// are never touched.
        /// </summary>
        /// <remarks>
        /// No entry changes, so <see cref="AddressTellerOperationResult.PlannedChanges"/> and <see cref="AddressTellerOperationResult.AppliedChanges"/>
        /// stay empty. No snapshot is taken first (the definitions are not part of a snapshot), so it cannot be undone through AddressTeller; the preview
        /// says so in <c>Cautions</c>. It is <c>NoChanges</c> when there is no such label. Each removed definition is logged as a warning, and each run as one line.
        /// The same <c>PlanId</c>, <c>PlanMismatch</c>, saving and last-result file behavior as <see cref="ApplyAll"/> applies.
        /// </remarks>
        /// <param name="planId">The <c>PlanId</c> of a preview of this operation. <c>null</c> or empty previews.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult RemoveUnusedManagedLabels(string planId = null, int? detailLimit = null)
        {
            var requested = NormalizePlanId(planId);
            return AutomationGuard.Run(nameof(RemoveUnusedManagedLabels), AutomationRequirements.Addressables, ctx =>
                AutomationTwoStep.Run(
                    ctx,
                    Limit(detailLimit),
                    buildPlan: () => RemoveUnusedManagedLabelsOperation.Plan(ctx.Settings),
                    toPreview: AutomationResultConverter.FromRemoveUnusedManagedLabelsPlan,
                    // この操作の差分はラベル定義（Items）で、エントリの差分（PlannedChanges）は常に空。Items の全件数（切り詰め前）で判定する。
                    hasNothingToExecute: preview => preview.Summary.ItemCount == 0,
                    execute: (plan, markWriteStarted) =>
                    {
                        var executed = RemoveUnusedManagedLabelsOperation.Execute(ctx.Settings, plan, () => markWriteStarted(null));
                        return (applied, limit) => AutomationResultConverter.FromRemoveUnusedManagedLabelsResult(plan, executed, limit, requested);
                    }),
                requested);
        }

        /// <summary>
        /// Removes the Addressables entries whose asset no longer exists (Missing entries), in two steps: without <paramref name="planId"/> it is a
        /// preview that writes nothing and lists them in <see cref="AddressTellerOperationResult.PlannedChanges"/> (each entry's <c>Path</c> is the
        /// path Addressables cached, which may be empty, and <c>Note</c> classifies it as <c>UnderAssets</c>, <c>UnderPackages</c> or
        /// <c>NoCachedPath</c>); with that <c>PlanId</c> the plan is computed again and applied only if it is the same one. Always confirm the preview
        /// with a human before executing: an asset may only be temporarily unavailable.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Details: <c>PendingImportCount</c> is the number of entries whose asset is on disk but not imported yet; they are left out, so call
        /// <see cref="RefreshAssetDatabase"/> and preview again when it is above 0. <c>PackageCheck</c> is the result of comparing the packages in
        /// <c>Packages/manifest.json</c> with those the Package Manager resolved. When a Missing entry exists and some package is not resolved, the preview is
        /// Refused with <c>UnresolvedPackages</c> (assets inside it look missing): ask a human to install or repair the packages. When the check could not
        /// be performed (<c>PackageCheck.Checked</c> is false), the preview is not refused, and <c>Cautions</c> carries the reason.
        /// </para>
        /// <para>
        /// Before it removes anything it saves a snapshot under <c>SnapshotFolder/Clear</c> and returns its path in
        /// <see cref="AddressTellerOperationResult.PreExecutionSnapshotPath"/>; <see cref="RestoreSnapshot"/> can return to it (an entry whose asset is
        /// still missing is skipped by a restore, so it does not come back). If it cannot be saved, nothing is removed and the result is Refused with
        /// <c>SnapshotSaveFailed</c>. An entry whose asset came back, or is waiting to be imported, by the time of the removal is kept and listed in
        /// <see cref="AddressTellerOperationResult.Items"/> as <c>KeptBecauseExists</c> or <c>KeptBecausePendingImport</c>. It is <c>NoChanges</c> when nothing
        /// is removed. The unresolved packages are part of the plan, and the same <c>PlanId</c>, <c>PlanMismatch</c>, saving, logging and last-result file
        /// behavior as <see cref="ApplyAll"/> applies.
        /// </para>
        /// </remarks>
        /// <param name="planId">The <c>PlanId</c> of a preview of this operation. <c>null</c> or empty previews.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult RemoveEntriesForMissingAssets(string planId = null, int? detailLimit = null)
        {
            var requested = NormalizePlanId(planId);
            return AutomationGuard.Run(nameof(RemoveEntriesForMissingAssets), AutomationRequirements.Addressables, ctx =>
                AutomationTwoStep.Run(
                    ctx,
                    Limit(detailLimit),
                    // 実行呼び出しでも Plan を作り直すので、未解決パッケージの照合も実行の直前に取り直す（指紋に入る）。
                    buildPlan: () => MissingAssetEntryRepairService.Plan(ctx.Settings, AutomationGuard.s_findUnresolvedPackages()),
                    toPreview: AutomationResultConverter.FromMissingRepairPlan,
                    hasNothingToExecute: AutomationResultConverter.HasNoPlannedChanges,
                    execute: (plan, markWriteStarted) =>
                    {
                        // 削除前スナップショット（Clear）の保存後、削除の直前に Running を書く。保存先が Assets 配下でも Refresh は呼ばない。
                        var executed = MissingAssetEntryRepairService.Execute(ctx.Settings, plan, markWriteStarted, refreshAssetDatabase: false);
                        LogMissingKept(executed);
                        return (applied, limit) => AutomationResultConverter.FromMissingRepairResult(plan, executed, applied, limit, requested);
                    },
                    // 消えたエントリの Warning は、実測の差分から 1 件ずつ（途中で例外が出ても、消えた分は残る）。
                    // 旧パスのキャッシュは、実測の差分に無い補足なので Plan の対象から引く。
                    logApplied: (plan, applied) => LogRemovedEntries(applied, CachedPathsByGuid(plan.Targets))),
                requested);
        }

        /// <summary>
        /// Deletes one snapshot file, in two steps: without <paramref name="planId"/> it is a preview that writes nothing and returns a <c>PlanId</c>
        /// (the file is in <see cref="AddressTellerOperationResult.Snapshots"/>); with that <c>PlanId</c> the plan is computed again and the file is
        /// deleted only if it is the same one. Always confirm the preview with a human before executing: the deletion cannot be undone.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Addressables is neither changed nor saved (unsaved Addressables settings stay unsaved), so <see cref="AddressTellerOperationResult.PlannedChanges"/> and
        /// <see cref="AddressTellerOperationResult.AppliedChanges"/> stay empty, and no snapshot is taken first (the file is the snapshot):
        /// <c>PreExecutionSnapshotPath</c> stays empty. The plan covers the path and the file's content, so a file that changed after the preview
        /// is a <c>PlanMismatch</c>. The deleted file is logged as a warning, and each run as one line. The same <c>PlanId</c>, saving and
        /// last-result file behavior as <see cref="ApplyAll"/> applies; its <c>WriteStarted</c> turns true just before the file is deleted.
        /// </para>
        /// <para>
        /// Refused with <c>PathOutOfScope</c> when <paramref name="path"/> is not a snapshot file inside the snapshot folder, and with
        /// <c>AutoSnapshotProtected</c> for a file under <c>SnapshotFolder/Auto</c>: automatic snapshots are rotated by AddressTeller (a human can
        /// delete them in the Snapshot Manager window). A snapshot under <c>SnapshotFolder/Clear</c> is the way back from a Clear or a Missing repair; the
        /// preview says so in <c>Cautions</c>. A file that cannot be read as a snapshot can still be deleted. It is <c>NoChanges</c> when the file
        /// does not exist (so a retry after it is gone is safe). When the snapshot folder is inside <c>Assets</c> the <c>.meta</c> file is deleted too; the
        /// AssetDatabase is not refreshed, so call <see cref="RefreshAssetDatabase"/> afterwards. An open Snapshot Manager window refreshes its list.
        /// </para>
        /// </remarks>
        /// <param name="path">Absolute path of the snapshot, as returned by <see cref="ListSnapshots"/>. It must be inside the snapshot folder and follow the snapshot file naming rule.</param>
        /// <param name="planId">The <c>PlanId</c> of a preview of this operation with the same <paramref name="path"/>. <c>null</c> or empty previews.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult DeleteSnapshot(string path, string planId = null, int? detailLimit = null)
        {
            var requested = NormalizePlanId(planId);
            // Addressables は触らないので、設定ファイルとラベル台帳が読めることだけを要求する。
            return AutomationGuard.Run(nameof(DeleteSnapshot), AutomationRequirements.Settings, ctx =>
            {
                var folder = AddressTellerSettings.GetSnapshotFolderAbsolutePath();

                if (!AutomationPaths.TryResolveSnapshotPath(path, folder, out var full, out var scopeError))
                    return AutomationResultConverter.Refused(nameof(DeleteSnapshot), AddressTellerRefusalReasons.PathOutOfScope, scopeError);

                // 自動スナップショットはローテーションが管理する。API からは消さない（人間は管理ウィンドウから消せる）。
                if (AutomationResultConverter.SnapshotKindOf(full, folder) == AutomationResultConverter.SnapshotKindAuto)
                    return AutomationResultConverter.Refused(nameof(DeleteSnapshot), AddressTellerRefusalReasons.AutoSnapshotProtected,
                        $"'{Path.GetFileName(full)}' is an automatic snapshot. AddressTeller rotates them, so they are not deleted through the API.");

                return AutomationTwoStep.Run(
                    ctx,
                    Limit(detailLimit),
                    buildPlan: () => SnapshotDeleteOperation.Plan(full),
                    toPreview: (plan, limit) => AutomationResultConverter.FromSnapshotDeletePlan(plan, folder, limit),
                    // Previewed の Plan は、ファイルがあることを確かめて作ってある。実行時に無ければ操作層が NoChanges にする。
                    hasNothingToExecute: _ => false,
                    execute: (plan, markWriteStarted) =>
                    {
                        // 実行前スナップショットは取らない（消す対象がスナップショット）。削除の直前に Running を書く。Refresh は呼ばない。
                        var executed = SnapshotDeleteOperation.Execute(plan, () => markWriteStarted(null), refreshAssetDatabase: false);
                        // 本体を消したなら（.meta の削除で失敗した場合も）、消したことを Warning で残す。
                        if (executed.FileDeleted)
                            Debug.LogWarning(EntryRemovalLog.SnapshotDeleted(plan.Path, AutomationResultConverter.SnapshotKindOf(plan.Path, folder)));
                        // 削除の途中で失敗しても、ファイルは消えているかもしれない。一覧を作り直させる。
                        if (executed.Outcome == SnapshotDeleteOutcome.Deleted || executed.Outcome == SnapshotDeleteOutcome.WriteFailed)
                            SnapshotFilesChanged.Notify();
                        return (applied, limit) => AutomationResultConverter.FromSnapshotDeleteResult(plan, executed, folder, requested);
                    },
                    // スナップショットのファイルだけを消す。Addressables は読まず、保存もしない。
                    touchesAddressables: false);
            }, requested);
        }

        // ---------------------------------------------------------------------------------
        // 書き込み系の補助
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// 実測の差分で消えたエントリを 1 件ずつ Warning でログする（GroupName、Guid の Ordinal 昇順）。Clear と Missing 修復の操作層は
        /// 何もログしない（呼び出し側の責務）ので、ファサードが出す。<paramref name="cachedPaths"/> が null なら Clear の文面
        /// （メニューの Clear All と同じ）、あれば Missing 修復の文面（メニューと同じ。旧パスは GUID から引く）。
        /// </summary>
        private static void LogRemovedEntries(SnapshotDiff applied, IReadOnlyDictionary<string, string> cachedPaths)
        {
            foreach (var entry in applied.Removed.OrderBy(e => e.GroupName, StringComparer.Ordinal).ThenBy(e => e.Guid, StringComparer.Ordinal))
            {
                if (cachedPaths == null)
                {
                    Debug.LogWarning(EntryRemovalLog.Cleared(entry.Guid, entry.GroupName, entry.Address, entry.Labels));
                    continue;
                }

                cachedPaths.TryGetValue(entry.Guid ?? string.Empty, out var cachedPath);
                Debug.LogWarning(EntryRemovalLog.RemovedForMissingAsset(entry.Guid, entry.GroupName, entry.Address, entry.Labels, cachedPath ?? string.Empty));
            }
        }

        /// <summary>
        /// Missing 修復の対象の旧パスを GUID から引く表にする。GUID が空・重複していても例外にしない（重複は先頭を採る）。
        /// </summary>
        private static Dictionary<string, string> CachedPathsByGuid(IEnumerable<MissingAssetEntry> targets)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var target in targets)
            {
                var guid = target.Guid ?? string.Empty;
                if (!map.ContainsKey(guid)) map[guid] = target.CachedPath ?? string.Empty;
            }
            return map;
        }

        /// <summary>
        /// 実測の差分で、エントリから外れたラベルを 1 件ずつ Warning でログする（Restore の Exact）。
        /// エントリごとに GroupName、Guid の Ordinal 昇順、ラベルは Ordinal 昇順。
        /// </summary>
        private static void LogRemovedLabels(SnapshotDiff applied)
        {
            foreach (var (before, after) in applied.Changed.OrderBy(c => c.After.GroupName, StringComparer.Ordinal).ThenBy(c => c.After.Guid, StringComparer.Ordinal))
            {
                foreach (var label in before.Labels.Except(after.Labels, StringComparer.Ordinal).OrderBy(l => l, StringComparer.Ordinal))
                    Debug.LogWarning(EntryRemovalLog.LabelRemovedFromEntry(after.Guid, after.GroupName, after.Address, label));
            }
        }

        /// <summary>
        /// Missing 修復が残したエントリ（削除の直前にアセットが戻っていた・取り込み待ちだった）を 1 件ずつ Warning でログする。
        /// 消したエントリの Warning は実測の差分から別に出す（<see cref="LogRemovedEntries"/>）。メニューと同じ文面。
        /// </summary>
        private static void LogMissingKept(MissingAssetRepairResult executed)
        {
            foreach (var entry in executed.SkippedRestored)
                Debug.LogWarning(EntryRemovalLog.KeptBecauseAssetExistsAgain(entry.Guid, entry.GroupName, entry.Address));
            foreach (var entry in executed.SkippedPendingImport)
                Debug.LogWarning(EntryRemovalLog.KeptBecauseAssetNotImportedYet(entry.Guid, entry.GroupName, entry.Address));
        }

        /// <summary>空・空白だけの planId は「なし」（プレビュー）として扱う。前後の空白は除く。</summary>
        private static string NormalizePlanId(string planId)
            => string.IsNullOrWhiteSpace(planId) ? null : planId.Trim();

        /// <summary>
        /// Apply All の Plan をプレビューの結果にする。<paramref name="validateFirst"/> が true で、検証が止める種類の問題
        /// （Apply with Validate メニューの <c>IsBlocking</c>）があれば <see cref="AddressTellerRefusalReasons.ValidationFailed"/> の
        /// Refused にする（PlanId を返さない）。判定は Plan の dry-run の問題をそのまま使う（ValidateAll と同じ計算の結果なので、検証をもう一度走らせない）。
        /// プレビューと実行呼び出しの両方がこれを通るので、実行時にだけ新しい問題が出ても止まる。
        /// </summary>
        private static AddressTellerOperationResult ApplyAllPreview(ApplyAllPlan plan, int limit, bool validateFirst)
        {
            // 設定が読めない Plan は評価していない。設定値を読まずに、変換へ Refused（SettingsLoadFailed / LedgerLoadFailed）にさせる。
            var loaded = !plan.SettingsLoadFailed;
            var result = AutomationResultConverter.FromApplyAllPlan(
                plan,
                limit,
                loaded ? AddressTellerSettings.MaxStaleRemovalsPerRun : 0,
                loaded && AddressTellerSettings.AutoSnapshotBeforeApplyAll);

            if (!validateFirst || result.Outcome == AddressTellerOutcomes.Refused) return result;

            var blocking = 0;
            foreach (var issue in plan.DryRun.Issues)
                if (issue.IsBlocking) blocking++;
            if (blocking == 0) return result;

            var refused = AutomationResultConverter.Begin(ApplyAllOperation.OperationKind);
            AutomationResultConverter.SetIssues(refused, plan.DryRun.Issues, limit);
            return AutomationResultConverter.Refuse(
                refused,
                AddressTellerRefusalReasons.ValidationFailed,
                $"validateFirst found {blocking} blocking problem(s), so nothing was written. Show the Validate result to a human.");
        }

        /// <summary>
        /// Undo Last Apply の Plan をプレビューの結果にする。実行できるプレビューには、戻した後にさらに戻す先が無いことと、
        /// <c>AutoSnapshotBeforeApplyAll</c> が OFF のときは戻す先が古い時点になりうることを注意として添える。
        /// </summary>
        private static AddressTellerOperationResult UndoPreview(UndoLastApplyPlan plan, int limit)
        {
            var result = AutomationResultConverter.FromUndoPlan(plan, limit);
            if (result.Outcome != AddressTellerOutcomes.Previewed) return result;

            result.Cautions.Add("No snapshot is taken before the undo, so it cannot itself be undone through AddressTeller. Call SaveSnapshot first to keep the current state.");
            if (!AddressTellerSettings.AutoSnapshotBeforeApplyAll)
                result.Cautions.Add("AutoSnapshotBeforeApplyAll is off. If an apply ran while it was off, the latest automatic snapshot is older than that apply and this undo goes back further than the last apply. "
                    + "Check Snapshots[0].CapturedAtIso before executing.");
            return result;
        }
    }
}
