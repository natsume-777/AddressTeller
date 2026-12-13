using System;
using System.Linq;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 変更系の 2 段階操作（<c>planId</c> なしがプレビュー、ありが実行）がファサードで共有する実行経路。
    /// 操作ごとに違うのは、Plan の作り方・Plan の結果への変換・書き込み本体だけで、順序と共通の副作用はここに 1 本で持つ。
    /// 順序: Plan を作り直す → 停止状態なら Refused → 変更なしなら NoChanges → <c>planId</c> なしならプレビューを返す
    /// （何も書かない）→ <c>planId</c> が不一致なら PlanMismatch（新しい Plan と差分要約）→ 作り直した Plan を実行する
    /// （書き込み着手の直前に結果ファイルへ Running、終了時に最終結果）。
    /// 「実行時の追加の Refused」（設定ゲート・重複 GUID・実行前スナップショットの失敗）は、書き込み本体（Execute）が
    /// 書き込みに着手する前に返し、変換が Refused の結果にする。Running はその後にだけ書かれる。
    /// 実行後は、実測の差分（実行の前後に取ったスナップショットの差）を結果に載せ、変えた Addressables のアセットを
    /// <see cref="AutomationAssetSaver"/> で保存し、1 行の要約を Log に出し、
    /// スナップショットを保存していれば管理ウィンドウへ知らせる。
    /// 削除したものの 1 件ずつの Warning は、出す層が操作で分かれる。stale 削除・ラベル定義の除去・戻しで消すエントリは書き込みを行う既存の層が出すので、ここでは出さない
    /// （二重にしない）。Clear・Missing 修復・復元（外したラベル）・戻し（外したラベル）の層は出さないので、呼び出し側が渡す <c>logApplied</c> を、実測の差分から（例外で途中終了した
    /// ときも含めて）1 回呼ぶ。実際に消えたものだけが記録に残り、消えていないものは出ない。
    /// </summary>
    internal static class AutomationTwoStep
    {
        /// <summary>保存先が Assets 配下のスナップショットを、取り込むよう案内する注意。</summary>
        internal const string SnapshotInsideAssetsCaution =
            "The snapshot folder is inside Assets, so the saved snapshot file is not imported yet. Call RefreshAssetDatabase when it should appear in the Project window.";

        /// <summary>書き込みの後に、実測の差分と表示用の件数上限から、実行呼び出しの結果を組み立てる。</summary>
        internal delegate AddressTellerOperationResult AppliedResultBuilder(SnapshotDiff applied, int detailLimit);

        /// <summary>
        /// 2 段階操作を 1 回の呼び出しとして実行する。<see cref="AutomationGuard.Run"/> の本体から呼ぶ（<paramref name="ctx"/> は
        /// <see cref="AutomationContext.RequestedPlanId"/> を持ち、空ならプレビュー）。例外は投げない:
        /// 書き込み本体の例外は Failed の結果にし、それ以外は <see cref="AutomationGuard.Run"/> が Failed にする。
        /// </summary>
        /// <typeparam name="TPlan">操作層の Plan の型。</typeparam>
        /// <param name="buildPlan">Plan を作る（何も書かない）。実行呼び出しでも毎回作り直し、プレビュー後の状態の変化を拾う。</param>
        /// <param name="toPreview">
        /// Plan をプレビューの結果にする（<c>detailLimit</c> を受ける）。停止状態は Refused、変更なしは NoChanges、実行できる Plan は
        /// Previewed（PlanId を持つ）にして返す。
        /// </param>
        /// <param name="hasNothingToExecute">
        /// 照合を通った Previewed の Plan が、実行しても書くものが無いか。操作ごとに決める（Plan の差分を <c>PlannedChanges</c> に載せる操作だけが、
        /// その空を見られる。載せない操作は常に false）。true なら書き込みに進まず NoChanges を返す。
        /// </param>
        /// <param name="execute">
        /// 作り直した Plan を書く。最初の Addressables への書き込みの直前（実行前スナップショットの保存後）に、渡された
        /// <c>markWriteStarted</c> を 1 回呼ぶ（引数は実行前スナップショットのパス。無ければ null）。戻り値は、実測の差分を受けて結果を
        /// 組み立てる関数。
        /// </param>
        /// <param name="logApplied">
        /// 実行の後に、作り直した Plan と実測の差分を受けて、消したもの 1 件ずつの Warning を出す（任意）。
        /// 書き込み本体が例外で終わった場合も呼ぶ（実測の差分は、そこまでに実際に変わったものだけ）。
        /// </param>
        /// <param name="touchesAddressables">
        /// false なら Addressables を触らない操作（スナップショットファイルの削除など）として実行する: 実行の前後の Capture と実測の差分を取らず
        /// （<c>AppliedChanges</c> は空）、Addressables のアセットも保存しない（利用者の未保存の設定を、この操作が書き出さないため）。
        /// このとき <c>ctx.Settings</c> は null でもよい。
        /// </param>
        internal static AddressTellerOperationResult Run<TPlan>(
            AutomationContext ctx,
            int detailLimit,
            Func<TPlan> buildPlan,
            Func<TPlan, int, AddressTellerOperationResult> toPreview,
            Func<AddressTellerOperationResult, bool> hasNothingToExecute,
            Func<TPlan, Action<string>, AppliedResultBuilder> execute,
            Action<TPlan, SnapshotDiff> logApplied = null,
            bool touchesAddressables = true)
        {
            var operation = ctx.Operation;

            // Plan は実行呼び出しでも作り直す（古い Plan を実行しない）。変換は表示用の件数上限で行う。
            var plan = buildPlan();
            var shown = toPreview(plan, detailLimit);

            // 停止状態（設定・重複・ルール構成エラー・戻す先なしなど）は Refused、変更なしは NoChanges。どちらも PlanId を持たず、何も書かない。
            if (shown.Outcome != AddressTellerOutcomes.Previewed) return shown;

            // 差分要約と覚える内容には、切り詰めていない結果が要る。切り詰めていなければそのまま使い、切り詰めたときだけ変換し直す
            // （件数上限の切り詰めは変換層が一手に持つので、結果を後から切る補助は持たない）。
            AddressTellerOperationResult FullPreview()
                => shown.Truncated ? toPreview(plan, AutomationResultConverter.NoLimit) : shown;

            if (!ctx.RecordsResult)
            {
                AutomationPlanMemory.Remember(operation, shown.PlanId, FullPreview());
                return shown;
            }

            var planId = ctx.RequestedPlanId;
            if (!string.Equals(shown.PlanId, planId, StringComparison.Ordinal))
            {
                // 状態が変わった。新しい Plan と、覚えている前回の Plan との差分要約を返す（実行しない）。
                // 要約は ToRefusal が shown を書き換える前に計算する（切り詰めなしの結果が shown 自身のことがあるため）。
                var full = FullPreview();
                var mismatch = PlanMismatchCalculator.Compute(
                    planId, AutomationPlanMemory.Find(operation, planId), full, detailLimit);

                // 返す新しい Plan も覚える。呼び出し側が人に見せて承認を得た後、その新しい PlanId で実行したときに、
                // さらに状態が変わっていれば、その新しい Plan との差分要約を出せるようにする。
                // （Rows が読むのは PlannedChanges と Items だけで、ToRefusal はそれらを変えない。）
                AutomationPlanMemory.Remember(operation, shown.PlanId, full);
                return PlanMismatchCalculator.ToRefusal(shown, mismatch);
            }

            // 実行しても書くものが無い Previewed（例: ApplyAll の差分 0 件で、止まらない種類の問題だけが残る状態）は、
            // 同じ PlanId で何度も Executed になり、実行前スナップショットを消費しないよう、書き込みに進まず NoChanges にする
            // （Issues はそのまま付ける。プレビュー側の Previewed は変えない。PlanId は照合を通った Plan のものを残す）。
            if (hasNothingToExecute(shown))
            {
                shown.Outcome = AddressTellerOutcomes.NoChanges;
                shown.Summary.Text = $"{operation}: nothing to change.";
                // プレビューの Details は「実行したらどうなるか」の値。実行していないので、戻せる状態が残ったように読めないよう外す。
                shown.Details.UndoAvailable = false;
                return AutomationResultConverter.Finish(shown);
            }

            return ExecutePlan(ctx, plan, planId, detailLimit, execute, logApplied, touchesAddressables);
        }

        private static AddressTellerOperationResult ExecutePlan<TPlan>(
            AutomationContext ctx,
            TPlan plan,
            string planId,
            int detailLimit,
            Func<TPlan, Action<string>, AppliedResultBuilder> execute,
            Action<TPlan, SnapshotDiff> logApplied,
            bool touchesAddressables)
        {
            var operation = ctx.Operation;
            var settings = ctx.Settings;

            // 実行の前後のスナップショットの差が、実際に反映した変更（AppliedChanges）。Addressables を触らない操作は取らない。
            var before = touchesAddressables ? AddressTellerSnapshotService.Capture(settings) : null;
            // 実行で新しく作られたグループ（AutoCreateMissingGroups）を、保存の対象に含めるために実行前の名前を覚える。
            var groupNamesBefore = touchesAddressables
                ? new System.Collections.Generic.HashSet<string>(settings.groups.Where(g => g != null).Select(g => g.Name), StringComparer.Ordinal)
                : null;

            AppliedResultBuilder buildResult = null;
            Exception failure = null;
            try
            {
                buildResult = execute(plan, ctx.MarkWriteStarted);
            }
            catch (Exception e)
            {
                // 握りつぶさない: 結果は Failed にし、スタックトレースは Console に残す。書き込み後なら実測の差分を載せる。
                Debug.LogException(e);
                failure = e;
            }

            var applied = new SnapshotDiff();
            string measureError = null;
            try
            {
                if (touchesAddressables) applied = AddressTellerSnapshotService.Diff(before, AddressTellerSnapshotService.Capture(settings));
                ctx.RecordMeasuredChanges(applied);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                measureError = e.Message;
            }

            // 実測の差分から、消したもの 1 件ずつを記録する。例外で途中終了していても、実際に消えた分は残す。
            if (logApplied != null)
            {
                try
                {
                    logApplied(plan, applied);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }

            AddressTellerOperationResult result = null;
            if (failure == null)
            {
                try
                {
                    result = buildResult(applied, detailLimit);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                    failure = e;
                }
            }

            if (failure != null)
                result = AutomationResultConverter.FromExecutionException(
                    operation, planId, ctx.WriteStarted, ctx.PreExecutionSnapshotPath, applied, failure, detailLimit);

            // 「書き込みに着手した」は、Running を書いた時点で true（結果が NoChanges でも、全件が削除の直前に残された場合でも）。
            // 変換は操作層の結果しか知らないので、ここでそろえる。
            if (ctx.WriteStarted) result.WriteStarted = true;

            if (measureError != null)
                result.Cautions.Add($"The changes made could not be measured after the operation ({measureError}), so AppliedChanges may be incomplete. Check the state with Validate.");

            // 書き込みに着手していれば（失敗・途中終了でも）、変えた Addressables のアセットだけを保存する。
            // Addressables を触らない操作は保存しない（未保存の設定を、無関係な操作がディスクへ書き出さない）。
            if (touchesAddressables && (ctx.WriteStarted || result.WriteStarted))
            {
                var createdGroups = settings.groups.Where(g => g != null && !groupNamesBefore.Contains(g.Name)).Select(g => g.Name).ToList();
                var saveError = AutomationAssetSaver.SaveIfDirty(settings, applied, createdGroups);
                if (saveError != null)
                    result.Cautions.Add($"The changes were applied in the Editor, but saving the Addressables assets to disk failed ({saveError}). They are not on disk yet.");
            }

            // 実行前スナップショットが Assets 配下に保存されたとき、このあと取り込みが要る。実行中は AssetDatabase.Refresh を呼ばない
            // （取り込みの副作用を操作の途中に持ち込まない）ので、呼び出し側へ案内する。
            if (!string.IsNullOrEmpty(result.PreExecutionSnapshotPath) && SnapshotFileHelper.IsInsideAssets(result.PreExecutionSnapshotPath))
                result.Cautions.Add(SnapshotInsideAssetsCaution);

            LogSummary(operation, ctx.OperationId, planId, result);

            // 実行前スナップショットを保存していれば、開いている管理ウィンドウの一覧を作り直させる。
            if (!string.IsNullOrEmpty(result.PreExecutionSnapshotPath)) SnapshotFilesChanged.Notify();

            // 実行した Plan は古くなる（同じ PlanId の再実行は PlanMismatch か NoChanges になる）。覚えているプレビューは捨てる。
            AutomationPlanMemory.Forget(operation, planId);
            return result;
        }

        /// <summary>実行 1 回につき 1 行の要約（操作名・OperationId・PlanId・実際の件数・実行前スナップショット）。</summary>
        private static void LogSummary(string operation, string operationId, string planId, AddressTellerOperationResult result)
        {
            var applied = result.AppliedChanges;
            var line = $"[AddressTeller] {operation} {result.Outcome} (operation {operationId}, plan {planId}): "
                + $"{applied.AddedCount} added, {applied.RemovedCount} removed, {applied.ChangedCount} changed; "
                + $"snapshot before: {(string.IsNullOrEmpty(result.PreExecutionSnapshotPath) ? "none" : result.PreExecutionSnapshotPath)}.";

            // ラベル定義の削除はエントリを変えないので、上の件数は 0 のまま。消した定義の数を足して、行だけで規模が分かるようにする。
            var removedLabels = result.Summary.ItemCounts.FirstOrDefault(c => c.Name == "RemovedLabel");
            if (removedLabels != null) line += $" {removedLabels.Count} label {(removedLabels.Count == 1 ? "definition" : "definitions")} removed.";

            if (result.Outcome == AddressTellerOutcomes.Executed) Debug.Log(line);
            else if (result.Outcome == AddressTellerOutcomes.Failed) Debug.LogError($"{line} {result.Message}");
            else Debug.LogWarning($"{line} {result.Message}");
        }
    }
}
