using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Apply All の操作層。<see cref="Plan"/> は何も書かずに dry-run だけを行い、<see cref="Execute"/> は Plan を受けて書く。
    /// どちらも <c>EditorUtility.Display*</c>・ウィンドウ・進捗バーを直接呼ばない。確認・通知・進捗は呼び出し側が
    /// 注入する（メニューは <see cref="AddressTellerApplyFlow"/>、進捗は <see cref="IProgressReporter"/>）。
    /// 検証（Apply with Validate の ValidateAll）は呼び出し側の責務。Plan は <c>validateFirst</c> を指紋に入れるだけで、
    /// Execute は検証しない。
    /// </summary>
    internal static class ApplyAllOperation
    {
        /// <summary>指紋に入れる操作種。</summary>
        internal const string OperationKind = "ApplyAll";

        /// <summary>
        /// dry-run を行い、Plan を作る。何も書かない。先頭で設定ファイルの読み込みを（ログを出さずに）確認し、
        /// 読み込めなければ何も評価せず <see cref="ApplyAllPlan.SettingsLoadFailed"/> が true の Plan を返す
        /// （ログと通知は呼び出し側の責務）。
        /// </summary>
        /// <param name="settings">対象の Addressables 設定。</param>
        /// <param name="paths">評価対象のパス。null ならプロジェクト全体（<c>AssetDatabase.GetAllAssetPaths()</c>）。</param>
        /// <param name="rules">評価するルール。null なら有効なルールを収集する。</param>
        /// <param name="validateFirst">
        /// 実行前に呼び出し側が検証して止める経路かどうか。検証は呼び出し側の責務で、Plan は dry-run の計算を変えず、
        /// このフラグを指紋に入れるだけ（Execute は検証しない）。
        /// </param>
        public static ApplyAllPlan Plan(
            AddressableAssetSettings settings,
            IReadOnlyList<string> paths,
            IReadOnlyList<AddressRuleBase> rules,
            bool validateFirst)
        {
            // 設定が読み込めない間は、直前まで残っていた古いメモリ上の値でルール収集・評価をしない。
            // ログを出さないゲートを使う（ログと通知は呼び出し側のゲートが行うので、二重にならない）。
            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            if (!gate.Success)
                return ApplyAllPlan.ForSettingsLoadFailed(paths, rules, validateFirst, SettingsGateFailure.From(gate));

            // 母集合を1回確定し、dry-run と実 Apply で同じ対象パスを使う（Plan が保持して Execute へ渡す）。
            paths ??= AssetDatabase.GetAllAssetPaths();

            // paths はプロジェクト全体なので、1件もマッチしないルールの通知（RuleMatchedNothing）も含めて計算する。
            var dryRun = AddressTellerSnapshotService.BuildPredictedSnapshot(settings, paths, rules ?? RuleCollector.CollectEnabledRules(), isFullScan: true);

            var fingerprint = PlanFingerprint.Compute(
                OperationKind,
                new[]
                {
                    new KeyValuePair<string, string>("validateFirst", validateFirst ? "true" : "false"),
                    // 実行前の自動スナップショットを取るか（Undo の戻す先ができるか）は、実行すると何が起きるかを左右する。
                    // プレビュー後に切り替えたら PlanMismatch にする。
                    new KeyValuePair<string, string>("autoSnapshot", AddressTellerSettings.AutoSnapshotBeforeApplyAll ? "true" : "false"),
                },
                dryRun.Diff,
                dryRun.GroupsToCreate,
                inputSnapshotHash: string.Empty); // Apply All は入力スナップショットを持たない

            return new ApplyAllPlan(dryRun, paths, rules, validateFirst, fingerprint);
        }

        /// <summary>
        /// Plan を実行する。設定ゲート → 重複エントリ検出 → 自動スナップショット → ApplyAllConfirmed の順に進み、
        /// 途中で止めた場合は書き込まずに理由を結果で返す。確認ダイアログで件数を見せた上での実行なので、
        /// stale 削除の件数上限は適用しない。ダイアログでの通知は呼び出し側が結果を見て行う。
        /// 前の呼び出しで得た Plan を実行するときは、呼び出し側が Plan を作り直して Fingerprint を照合し、作り直した Plan を渡す。
        /// </summary>
        /// <param name="progress">進捗の通知先。null なら通知しない。キャンセル（Report が false）は結果に記録される。</param>
        /// <param name="beforeWrite">
        /// 自動スナップショットの保存が済み、最初の Addressables への書き込みに進む直前に 1 回呼ぶ（引数は保存したスナップショットの
        /// パス。保存しなかったときは null）。途中で止めた場合（ゲート・重複・スナップショット失敗）は呼ばない。
        /// ファサードが、書き込みに着手したことを結果ファイルへ残すために使う。メニューは渡さない。
        /// </param>
        /// <param name="snapshotComment">自動スナップショットの Comment に入れる由来の識別。メニューは渡さない（空）。</param>
        /// <param name="refreshAssetDatabase">false なら、自動スナップショットの保存先が Assets 配下でも AssetDatabase.Refresh を呼ばない。メニューは既定の true。</param>
        public static ApplyAllResult Execute(
            AddressableAssetSettings settings,
            ApplyAllPlan plan,
            IProgressReporter progress,
            Action<string> beforeWrite = null,
            string snapshotComment = null,
            bool refreshAssetDatabase = true)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            if (!AddressTellerSettings.EnsureLoaded().Success)
                return ApplyAllResult.Stopped(ApplyAllOutcome.SettingsLoadFailed);

            // 同一 guid が2つ以上のグループにまたがって存在する状態のまま自動スナップショットを保存すると、
            // 重複 guid 入りの読み込み不能なファイル（AddressTellerSnapshotService.LoadFromFile が拒否する）を
            // 作ってしまう。ApplyAll 自体もこの状態を検出して何も書かないが、それより前の自動スナップショット
            // 保存を止めるため、ここでも検出する。
            if (DuplicateAssetEntryDetector.LogAndReturnTrueIfDuplicates(settings, "Apply"))
                return ApplyAllResult.Stopped(ApplyAllOutcome.DuplicateAssetEntry);

            string snapshotPath = null;
            if (AddressTellerSettings.AutoSnapshotBeforeApplyAll)
            {
                snapshotPath = AddressTellerAutoSnapshotService.CaptureAndSave(settings, snapshotComment, refreshAssetDatabase);
                // CleanupStaleEntries が有効な場合、Apply は managed グループのエントリを削除しうる。
                // その後ろ盾となる Undo Last Apply 用スナップショットが保存できていない状態のまま
                // 破壊的操作を進めない（失敗理由は CaptureAndSave がログ済み）。
                if (snapshotPath == null)
                    return ApplyAllResult.Stopped(ApplyAllOutcome.AutoSnapshotFailed);
            }

            beforeWrite?.Invoke(snapshotPath);

            var tracker = new CancellationTrackingReporter(progress);
            var issues = AddressTellerService.ApplyAllConfirmed(plan.Paths, settings, tracker, plan.Rules);
            return new ApplyAllResult(ApplyAllOutcome.Executed, issues, tracker.WasCancelled, snapshotPath);
        }

        /// <summary>
        /// dry-run の結果が「変化なし」（＝確認なしで終えてよい）かどうか。差分が空で、書き込みを見送るべき問題
        /// （IsOk=false）が1件も無ければ true。<see cref="ValidationStatus.UndeclaredRuleOverlap"/> は数えない
        /// （Apply All は検証しないので、この issue で適用は止まらない）。
        /// </summary>
        internal static bool HasNoChanges(DryRunResult dryRun) =>
            dryRun.Diff.IsEmpty && !dryRun.Issues.Any(i => !i.IsOk && i.Status != ValidationStatus.UndeclaredRuleOverlap);

        /// <summary>
        /// dry-run の Changed のうち、適用前にあったラベルが適用後に無くなるエントリの数
        /// （<see cref="AddressTellerSettings.RemoveStaleManagedLabels"/> による除去）。
        /// </summary>
        internal static int CountEntriesLosingLabels(DryRunResult dryRun)
            => dryRun.Diff.Changed.Count(c => c.Before.Labels.Except(c.After.Labels).Any());

        /// <summary>注入された進捗の戻り値を中継し、false が返ったこと（キャンセル）を記録する。</summary>
        private sealed class CancellationTrackingReporter : IProgressReporter
        {
            private readonly IProgressReporter _inner;

            public CancellationTrackingReporter(IProgressReporter inner) => _inner = inner;

            public bool WasCancelled { get; private set; }

            public bool Report(int current, int total, string description)
            {
                if (_inner == null) return true;
                if (_inner.Report(current, total, description)) return true;
                WasCancelled = true;
                return false;
            }
        }
    }

    /// <summary>
    /// Apply All の Plan。dry-run の結果と、実行に必要な入力・指紋を持つ。
    /// <see cref="ValidateFirst"/> は指紋に入る引数であって、Execute が検証を強制するわけではない
    /// （検証は呼び出し側の責務）。
    /// </summary>
    internal sealed class ApplyAllPlan
    {
        /// <summary>設定ファイルを読み込めず評価できなかった Plan。DryRun は空、指紋は空文字。</summary>
        internal static ApplyAllPlan ForSettingsLoadFailed(IReadOnlyList<string> paths, IReadOnlyList<AddressRuleBase> rules, bool validateFirst, SettingsGateFailure gateFailure = null)
            => new ApplyAllPlan(
                new DryRunResult(new SnapshotDiff(), new List<ValidationResult>()),
                paths, rules, validateFirst, string.Empty, settingsLoadFailed: true, gateFailure: gateFailure);

        internal ApplyAllPlan(DryRunResult dryRun, IReadOnlyList<string> paths, IReadOnlyList<AddressRuleBase> rules, bool validateFirst, string fingerprint, bool settingsLoadFailed = false, SettingsGateFailure gateFailure = null)
        {
            SettingsLoadFailed = settingsLoadFailed;
            GateFailure = gateFailure;
            DryRun = dryRun;
            Paths = paths;
            Rules = rules;
            ValidateFirst = validateFirst;
            Fingerprint = fingerprint;
        }

        /// <summary>Plan の時点で設定ファイルを読み込めなかった（何も評価していない）。</summary>
        public bool SettingsLoadFailed { get; }

        /// <summary>設定ゲートの失敗の内訳（設定ファイルか台帳か）。<see cref="SettingsLoadFailed"/> でなければ null。</summary>
        public SettingsGateFailure GateFailure { get; }

        public DryRunResult DryRun { get; }

        /// <summary>Plan が確定した評価対象のパス。Execute もこのパスだけを書く。</summary>
        public IReadOnlyList<string> Paths { get; }

        /// <summary>Plan に注入されたルール。null は収集に任せたことを表す（再計算でも収集し直す）。</summary>
        public IReadOnlyList<AddressRuleBase> Rules { get; }

        public bool ValidateFirst { get; }

        /// <summary>操作種・引数・計画差分から作った指紋（<see cref="PlanFingerprint"/>）。</summary>
        public string Fingerprint { get; }

        public bool HasNoChanges => ApplyAllOperation.HasNoChanges(DryRun);

        public int AddedCount => DryRun.Diff.Added.Count;

        public int ChangedCount => DryRun.Diff.Changed.Count;

        public int RemovedCount => DryRun.Diff.Removed.Count;

        /// <summary>適用でラベルを失うエントリの数。</summary>
        public int EntriesLosingLabelsCount => ApplyAllOperation.CountEntriesLosingLabels(DryRun);

        /// <summary>書き込みを見送る問題（IsOk=false）の件数。</summary>
        public int IssueCount => DryRun.Issues.Count(i => !i.IsOk);

        /// <summary>通知のみの issue（IsOk=true）の件数。</summary>
        public int NoticeCount => DryRun.Issues.Count - IssueCount;
    }

    /// <summary><see cref="ApplyAllOperation.Execute"/> の結末。</summary>
    internal enum ApplyAllOutcome
    {
        /// <summary>ApplyAll を実行した（キャンセルによる途中終了を含む）。</summary>
        Executed,

        /// <summary>設定ファイルを読み込めず、何も書かなかった。</summary>
        SettingsLoadFailed,

        /// <summary>同一アセットのエントリが複数グループにあり、何も書かなかった。</summary>
        DuplicateAssetEntry,

        /// <summary>自動スナップショットを保存できず、何も書かなかった。</summary>
        AutoSnapshotFailed,
    }

    /// <summary><see cref="ApplyAllOperation.Execute"/> の結果。</summary>
    internal sealed class ApplyAllResult
    {
        internal ApplyAllResult(ApplyAllOutcome outcome, IReadOnlyList<ValidationResult> issues, bool wasCancelled, string autoSnapshotPath)
        {
            Outcome = outcome;
            Issues = issues ?? Array.Empty<ValidationResult>();
            WasCancelled = wasCancelled;
            AutoSnapshotPath = autoSnapshotPath;
        }

        internal static ApplyAllResult Stopped(ApplyAllOutcome outcome) => new ApplyAllResult(outcome, null, false, null);

        public ApplyAllOutcome Outcome { get; }

        public IReadOnlyList<ValidationResult> Issues { get; }

        /// <summary>進捗のキャンセルで途中終了した（処理済み分は書き込み済みの部分適用）。</summary>
        public bool WasCancelled { get; }

        /// <summary>実行前に保存した自動スナップショットの絶対パス。保存しなかったときは null。</summary>
        public string AutoSnapshotPath { get; }
    }
}
