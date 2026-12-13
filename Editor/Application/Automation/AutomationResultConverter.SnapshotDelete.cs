using System;

namespace AddressTeller.Editor
{
    // スナップショットの削除（DeleteSnapshot）の Plan / Result の変換。Addressables は変えないので、変更セットは空のまま。
    internal static partial class AutomationResultConverter
    {
        /// <summary>保存先が Assets 配下のスナップショットを消すとき、取り込みの更新を案内する注意。</summary>
        internal const string DeleteInsideAssetsCaution =
            "The snapshot folder is inside Assets, so the .meta file is deleted with the snapshot file, and the AssetDatabase is not refreshed. "
            + "Call RefreshAssetDatabase so the Project window drops it.";

        /// <summary>スナップショットのファイル本体は消えたが .meta の削除に失敗したとき、後始末を案内する注意。</summary>
        internal const string DeleteMetaRemainsCaution =
            "The snapshot file itself was deleted (it is listed in Snapshots), but its .meta file could not be deleted and remains. "
            + "Delete the .meta file by hand, then call RefreshAssetDatabase so the Project window drops it.";

        /// <summary>
        /// スナップショット削除の Plan をプレビューの結果にする。消すファイルは Snapshots に載せる（読めなかったときも LoadError つきで載せる。
        /// 壊れたファイルも消せる）。ファイルが無ければ NoChanges（PlanId なし）。
        /// </summary>
        /// <param name="snapshotFolderAbsolute">種別（Manual / Auto / Clear）の判定に使うスナップショットフォルダ。</param>
        internal static AddressTellerOperationResult FromSnapshotDeletePlan(SnapshotDeletePlan plan, string snapshotFolderAbsolute, int detailLimit)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            var result = Begin(SnapshotDeleteOperation.OperationKind);

            switch (plan.State)
            {
                case SnapshotDeletePlanState.NotFound:
                    result.Message = $"'{plan.Path}' does not exist.";
                    result.Outcome = AddressTellerOutcomes.NoChanges;
                    result.Summary.Text = "DeleteSnapshot: nothing to delete, the file does not exist (it may already be deleted, or the path is wrong).";
                    return Finish(result);
                case SnapshotDeletePlanState.ReadFailed:
                    return Refuse(result, AddressTellerRefusalReasons.SnapshotLoadFailed, plan.Error);
            }

            var kind = SnapshotKindOf(plan.Path, snapshotFolderAbsolute);
            var info = ToDeleteTarget(plan, kind);
            result.Snapshots.Add(info);
            result.Summary.ItemCount = result.Snapshots.Count;

            result.Cautions.Add(
                "The snapshot file is deleted for good: no snapshot is taken first (it is the snapshot), so this cannot be undone through AddressTeller. "
                + "Confirm with a human before executing.");
            if (kind == SnapshotKindClear)
            {
                result.Cautions.Add(
                    "This is a Clear snapshot: it was taken before a Missing repair or a Clear, and it is the way back from that operation (RestoreSnapshot). "
                    + "Deleting it removes that way back.");
            }
            if (plan.LoadError != null)
                result.Cautions.Add($"The file cannot be read as a snapshot ({plan.LoadError}); it can still be deleted.");
            if (plan.InsideAssets)
                result.Cautions.Add(DeleteInsideAssetsCaution);

            result.Outcome = AddressTellerOutcomes.Previewed;
            result.PlanId = plan.Fingerprint;
            result.Summary.Text = $"DeleteSnapshot preview: deletes {info.FileName} ({kind}).";
            return Finish(result);
        }

        /// <summary>
        /// スナップショット削除の実行結果。実行の時点でファイルが既に無ければ NoChanges（<c>WriteStarted</c> は呼び出し側が決める）。
        /// <see cref="AddressTellerOperationResult.WriteStarted"/> の最終値はここでは決めない（呼び出し側の <see cref="AutomationTwoStep"/> が、
        /// 結果ファイルへ Running を書いたかどうかで決める。この操作では、ファイルの削除に着手したことだけを表す）。
        /// </summary>
        internal static AddressTellerOperationResult FromSnapshotDeleteResult(
            SnapshotDeletePlan plan, SnapshotDeleteResult executed, string snapshotFolderAbsolute, string requestedPlanId)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (executed == null) throw new ArgumentNullException(nameof(executed));
            var result = Begin(SnapshotDeleteOperation.OperationKind);
            result.PlanId = plan.Fingerprint;
            result.RequestedPlanId = requestedPlanId ?? string.Empty;

            switch (executed.Outcome)
            {
                case SnapshotDeleteOutcome.PlanNotReady:
                    return Fail(result, "The plan was stopped and cannot be executed.");
                case SnapshotDeleteOutcome.WriteFailed:
                    // 本体は消えて .meta だけ残った失敗では、消えた対象を載せ、後始末（残った .meta の削除と取り込みの更新）を案内する。
                    if (executed.FileDeleted)
                    {
                        result.Snapshots.Add(ToDeleteTarget(plan, SnapshotKindOf(plan.Path, snapshotFolderAbsolute)));
                        result.Summary.ItemCount = result.Snapshots.Count;
                        result.Cautions.Add(DeleteMetaRemainsCaution);
                    }
                    return Fail(result, executed.Error);
                case SnapshotDeleteOutcome.NotFound:
                    result.Outcome = AddressTellerOutcomes.NoChanges;
                    result.Message = $"'{plan.Path}' no longer exists.";
                    result.Summary.Text = "DeleteSnapshot: nothing to delete, the file no longer exists.";
                    return Finish(result);
            }

            var kind = SnapshotKindOf(plan.Path, snapshotFolderAbsolute);
            var info = ToDeleteTarget(plan, kind);
            result.Snapshots.Add(info);
            result.Summary.ItemCount = result.Snapshots.Count;
            if (plan.InsideAssets) result.Cautions.Add(DeleteInsideAssetsCaution);

            // 変えるのはファイルだけで、Plan も実測もエントリの差分は空。両者は一致する。
            result.PlannedMatchesActual = true;
            result.Outcome = AddressTellerOutcomes.Executed;
            result.Summary.Text = $"DeleteSnapshot executed: deleted {info.FileName} ({kind}).";
            return Finish(result);
        }

        private static AddressTellerSnapshotInfo ToDeleteTarget(SnapshotDeletePlan plan, string kind)
        {
            var info = ToSnapshotInfo(plan.Path, plan.Snapshot, kind);
            info.LoadError = plan.LoadError ?? string.Empty;
            return info;
        }
    }
}
