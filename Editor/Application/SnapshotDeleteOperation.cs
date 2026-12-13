using System;
using System.Collections.Generic;
using System.IO;

namespace AddressTeller.Editor
{
    /// <summary>
    /// スナップショットファイルの削除の操作層。<see cref="Plan"/> は何も書かずにファイルの状態（サイズ・内容のハッシュ・読み込めるか）を
    /// 取って指紋を作り、<see cref="Execute"/> は Plan を受けてファイルを消す。どちらも <c>EditorUtility.Display*</c>・ウィンドウ・
    /// 進捗バーを呼ばない。Addressables は変えない（実行前スナップショットも取らない。消す対象そのものがスナップショットのため）。
    /// 消せるパスの範囲（スナップショットフォルダ内・命名規則）と、Auto を API から守る方針は呼び出し側が決める
    /// （管理ウィンドウは Auto も消せる）。ログと通知も呼び出し側の責務。
    /// ファイルは <see cref="File.Delete(string)"/> で消し、スナップショットフォルダが Assets 配下なら .meta も一緒に消す。
    /// <c>AssetDatabase.DeleteAsset</c> は使わない: 取り込み前のファイルは消せず、取り込みの副作用（Postprocessor など）を
    /// 操作の途中に持ち込むため。Refresh は <c>refreshAssetDatabase</c> が true のときだけ、消した後に呼ぶ。
    /// </summary>
    internal static class SnapshotDeleteOperation
    {
        /// <summary>指紋に入れる操作種。</summary>
        internal const string OperationKind = "DeleteSnapshot";

        /// <summary>
        /// 削除の Plan を作る。何も書かない。<paramref name="fullPath"/> は範囲の検査（<see cref="AutomationPaths.TryResolveSnapshotPath"/>）
        /// を通した絶対パス。ファイルが無ければ <see cref="SnapshotDeletePlanState.NotFound"/>、読めなければ
        /// <see cref="SnapshotDeletePlanState.ReadFailed"/>。スナップショットとして壊れていても（JSON が読めなくても）削除はできる。
        /// </summary>
        public static SnapshotDeletePlan Plan(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) throw new ArgumentException("The path is empty.", nameof(fullPath));

            if (!File.Exists(fullPath))
                return SnapshotDeletePlan.Stopped(SnapshotDeletePlanState.NotFound, fullPath);

            // 表示用に中身を読む。壊れたファイル（JSON として読めない）は LoadError に理由を残し、削除は妨げない。
            // 内容のハッシュは、パースしたものと同じ読み込みから取る。ファイルを読めなかったときは空文字で、削除の指紋を作れない。
            AddressTellerSnapshotService.LoadFromFile(fullPath, out var snapshot, out var loadError, out var contentHash);
            if (string.IsNullOrEmpty(contentHash))
                return SnapshotDeletePlan.Stopped(SnapshotDeletePlanState.ReadFailed, fullPath, loadError);

            long size;
            try
            {
                size = new FileInfo(fullPath).Length;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return SnapshotDeletePlan.Stopped(SnapshotDeletePlanState.ReadFailed, fullPath, $"Failed to read '{fullPath}': {e.Message}");
            }

            // パスと内容（ハッシュ）とサイズから作る。プレビューの後にファイルが書き換わっていれば指紋が変わる。
            var fingerprint = PlanFingerprint.Compute(
                OperationKind,
                new[] { new KeyValuePair<string, string>("path", fullPath) },
                new[] { PlanFingerprint.Line("Size", size.ToString(System.Globalization.CultureInfo.InvariantCulture)) },
                contentHash);

            return new SnapshotDeletePlan(
                SnapshotDeletePlanState.Ready, fullPath, snapshot, loadError, size, SnapshotFileHelper.IsInsideAssets(fullPath), fingerprint, null);
        }

        /// <summary>
        /// Plan のファイルを消す。Plan が止まっていた・ファイルが既に無ければ書かずに理由を結果で返す。消す失敗は例外にせず結果で返す。
        /// Plan をそのまま消す。指紋の照合は呼び出し側の責務で、Execute は Plan を再計算しない
        /// （再検査するのはファイルの存在だけ）。
        /// </summary>
        /// <param name="beforeWrite">最初の削除の直前に 1 回呼ぶ。止めた場合は呼ばない。ファサードが、削除に着手したことを結果ファイルへ残すために使う。メニューは渡さない。</param>
        /// <param name="refreshAssetDatabase">false なら、保存先が Assets 配下でも AssetDatabase.Refresh を呼ばない（ファサードは実行中に取り込みを走らせず、結果の Caution で RefreshAssetDatabase を案内する）。管理ウィンドウは既定の true。</param>
        public static SnapshotDeleteResult Execute(SnapshotDeletePlan plan, Action beforeWrite = null, bool refreshAssetDatabase = true)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            if (plan.State != SnapshotDeletePlanState.Ready)
                return SnapshotDeleteResult.Stopped(SnapshotDeleteOutcome.PlanNotReady);

            // Plan の後に消えていないかを、書く直前にもう一度確かめる。
            if (!File.Exists(plan.Path))
                return SnapshotDeleteResult.Stopped(SnapshotDeleteOutcome.NotFound);

            beforeWrite?.Invoke();

            var metaDeleted = false;
            try
            {
                File.Delete(plan.Path);

                // Assets 配下なら .meta も一緒に消す（残すと Unity が「対応するアセットの無い .meta」を警告する）。
                if (plan.InsideAssets)
                {
                    var metaPath = plan.Path + ".meta";
                    if (File.Exists(metaPath))
                    {
                        File.Delete(metaPath);
                        metaDeleted = true;
                    }
                }
            }
            catch (Exception e)
            {
                var fileGone = !File.Exists(plan.Path);
                var error = $"Failed to delete '{plan.Path}': {e.Message}"
                    + (fileGone ? " The snapshot file itself was deleted, but its .meta file remains." : string.Empty);
                return new SnapshotDeleteResult(SnapshotDeleteOutcome.WriteFailed, metaDeleted, error, e, fileDeleted: fileGone);
            }

            if (refreshAssetDatabase) SnapshotFileHelper.RefreshIfInsideAssets(plan.Path);
            return new SnapshotDeleteResult(SnapshotDeleteOutcome.Deleted, metaDeleted, null, null, fileDeleted: true);
        }
    }

    /// <summary><see cref="SnapshotDeletePlan"/> の状態。<see cref="Ready"/> 以外は、実行できない理由。</summary>
    internal enum SnapshotDeletePlanState
    {
        /// <summary>消すファイルが確定し、実行できる。</summary>
        Ready,

        /// <summary>ファイルが存在しない（既に消えた、またはパスの誤り）。</summary>
        NotFound,

        /// <summary>ファイルを読めなかった（使用中・権限など）。</summary>
        ReadFailed,
    }

    /// <summary>スナップショットの削除の Plan。消すファイルのパス・中身の要約・指紋を持つ。</summary>
    internal sealed class SnapshotDeletePlan
    {
        internal static SnapshotDeletePlan Stopped(SnapshotDeletePlanState state, string path, string error = null)
            => new SnapshotDeletePlan(state, path, null, null, 0, false, string.Empty, error);

        internal SnapshotDeletePlan(
            SnapshotDeletePlanState state,
            string path,
            AddressTellerSnapshot snapshot,
            string loadError,
            long sizeBytes,
            bool insideAssets,
            string fingerprint,
            string error)
        {
            State = state;
            Path = path;
            Snapshot = snapshot;
            LoadError = loadError;
            SizeBytes = sizeBytes;
            InsideAssets = insideAssets;
            Fingerprint = fingerprint ?? string.Empty;
            Error = error;
        }

        public SnapshotDeletePlanState State { get; }

        /// <summary>消すファイルの絶対パス。</summary>
        public string Path { get; }

        /// <summary>スナップショットとして読めた中身（表示用）。読めなかったときは null。</summary>
        public AddressTellerSnapshot Snapshot { get; }

        /// <summary>スナップショットとして読めなかった理由。読めたときは null。読めなくても削除はできる。</summary>
        public string LoadError { get; }

        public long SizeBytes { get; }

        /// <summary>ファイルが Assets 配下にあるか（.meta も消す）。</summary>
        public bool InsideAssets { get; }

        /// <summary>
        /// 操作種・パス・サイズ・内容のハッシュから作った指紋（<see cref="PlanFingerprint"/>）。<see cref="SnapshotDeletePlanState.Ready"/> 以外は空文字。
        /// </summary>
        public string Fingerprint { get; }

        /// <summary><see cref="SnapshotDeletePlanState.ReadFailed"/> のときの理由。それ以外は null。</summary>
        public string Error { get; }
    }

    /// <summary><see cref="SnapshotDeleteOperation.Execute"/> の結末。</summary>
    internal enum SnapshotDeleteOutcome
    {
        /// <summary>ファイルを消した。</summary>
        Deleted,

        /// <summary>Plan が実行できる状態ではなく、何も消さなかった。</summary>
        PlanNotReady,

        /// <summary>実行の時点でファイルが既に無く、何も消さなかった。</summary>
        NotFound,

        /// <summary>削除に失敗した（ファイルだけ消えて .meta が残った場合も含む）。</summary>
        WriteFailed,
    }

    /// <summary><see cref="SnapshotDeleteOperation.Execute"/> の結果。</summary>
    internal sealed class SnapshotDeleteResult
    {
        internal SnapshotDeleteResult(SnapshotDeleteOutcome outcome, bool metaDeleted, string error, Exception exception, bool fileDeleted = false)
        {
            Outcome = outcome;
            FileDeleted = fileDeleted;
            MetaDeleted = metaDeleted;
            Error = error;
            Exception = exception;
        }

        internal static SnapshotDeleteResult Stopped(SnapshotDeleteOutcome outcome)
            => new SnapshotDeleteResult(outcome, false, null, null);

        public SnapshotDeleteOutcome Outcome { get; }

        /// <summary>
        /// スナップショットのファイル本体を消したか。<see cref="SnapshotDeleteOutcome.Deleted"/> では true、
        /// <see cref="SnapshotDeleteOutcome.WriteFailed"/> では本体だけ消えて .meta の削除で失敗した場合に true。
        /// </summary>
        public bool FileDeleted { get; }

        /// <summary>.meta も消したか。</summary>
        public bool MetaDeleted { get; }

        /// <summary>削除に失敗した理由。それ以外は null。</summary>
        public string Error { get; }

        /// <summary>失敗の元例外。ログにスタックトレース込みで出すために持つ。それ以外は null。</summary>
        public Exception Exception { get; }
    }
}
