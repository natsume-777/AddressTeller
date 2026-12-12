using UnityEngine;

namespace AddressTeller.Editor
{
    // 書き込み系（SaveSnapshot と、planId によるプレビュー→実行の 2 段階操作 ApplyAll / UndoLastApply）。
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
                    hasNothingToExecute: preview => preview.PlannedChanges.AddedCount == 0
                        && preview.PlannedChanges.RemovedCount == 0
                        && preview.PlannedChanges.ChangedCount == 0,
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
                    }),
                requested);
        }

        // ---------------------------------------------------------------------------------
        // 書き込み系の補助
        // ---------------------------------------------------------------------------------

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
