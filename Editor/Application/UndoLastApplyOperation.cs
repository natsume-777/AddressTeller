using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Undo Last Apply の操作層。<see cref="Plan"/> は何も書かずに、戻す先（最新の Auto スナップショット）を解決して差分を計算し、
    /// <see cref="Execute"/> は Plan を受けて書く。どちらも <c>EditorUtility.Display*</c>・ウィンドウ・進捗バーを呼ばず、
    /// AssetDatabase を Refresh しない（欠落アセットの判定は呼び出し側が事前に Refresh した状態に基づく）。
    /// ログと通知は呼び出し側が Plan の状態と結果を見て行う。
    /// </summary>
    internal static class UndoLastApplyOperation
    {
        /// <summary>指紋に入れる操作種。</summary>
        internal const string OperationKind = "UndoLastApply";

        /// <summary>
        /// 戻す先のスナップショットを解決し、Plan を作る。何も書かない。
        /// 設定ゲート → 重複エントリ検出 → 最新の Auto スナップショットの解決と読み込み → 現在との差分 →
        /// 所有権判定の順に進み、途中で止まった場合は <see cref="UndoLastApplyPlan.State"/> に理由を載せて返す
        /// （ログは出さない。ただし所有権判定のルール構成エラーは、ルール評価基盤が Error をログする）。
        /// </summary>
        /// <param name="rules">
        /// 所有権判定（ownedGroups）に使うルール。null なら <see cref="RuleCollector.CollectRules"/>
        /// （有効・無効を問わず全ルール。ルールが Off でも過去に付与されたエントリの所属グループを所有下として扱うため）。
        /// </param>
        public static UndoLastApplyPlan Plan(AddressableAssetSettings settings, IReadOnlyList<AddressRuleBase> rules = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            if (!gate.Success)
                return UndoLastApplyPlan.Stopped(UndoLastApplyPlanState.SettingsLoadFailed, gateFailure: SettingsGateFailure.From(gate));

            // 同一 guid が2つ以上のグループにまたがって存在する状態のまま Diff/RestoreExactWithRemoval まで
            // 進めると、settings.FindAssetEntry の先勝ちで片方だけに作用してしまう（Diff 自体は重複耐性化済みだが、
            // それは「例外を出さない」だけで、この状態のまま復元してよいという意味ではない）。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
                return UndoLastApplyPlan.Stopped(UndoLastApplyPlanState.DuplicateAssetEntry, duplicateDetails: duplicates);

            var path = AddressTellerAutoSnapshotService.FindLatestAuto();
            if (string.IsNullOrEmpty(path))
                return UndoLastApplyPlan.Stopped(UndoLastApplyPlanState.NoAutoSnapshot);

            if (!AddressTellerSnapshotService.LoadFromFile(path, out var snapshot, out var error, out var contentHash))
                return UndoLastApplyPlan.Stopped(UndoLastApplyPlanState.LoadFailed, snapshotPath: path, loadError: error);

            var current = AddressTellerSnapshotService.Capture(settings);
            var diff = AddressTellerSnapshotService.Diff(current, snapshot);
            if (diff.IsEmpty)
                return UndoLastApplyPlan.Stopped(UndoLastApplyPlanState.NoChanges, snapshotPath: path, snapshot: snapshot);

            // 削除追従の所有権判定（ownedGroups）は、有効/無効に関わらず全ルールを対象にする。
            // ルールが Off でも過去に付与されたエントリの所属グループは一貫して所有下として扱うため
            // （RemoveEntriesForDeletedAssets と同じ考え方）。
            var setup = RuleEvaluationPipeline.BuildSetup(settings, rules ?? RuleCollector.CollectRules());
            var ownedGroups = setup.OwnedGroups;
            var removable = diff.Removed.Where(e => ownedGroups.Contains(e.GroupName)).ToList();
            var keptCount = diff.Removed.Count - removable.Count;

            // Restore は存在しないアセットなどをスキップするため、スキップされる分は件数に含めず別に示す。
            var skippedAdded = AddressTellerSnapshotService.CountSkippedOnRestore(diff.Added, settings);
            var skippedChanged = AddressTellerSnapshotService.CountSkippedOnRestore(diff.Changed.Select(c => c.After), settings);

            var configureFailures = setup.ConfigureFailures.Select(f => f.Message).ToList();

            // 戻す先の解決結果（パスと内容のハッシュ）、現在との差分の全件、実際に消すエントリ、Restore がスキップするエントリと理由、
            // ルール構成エラー（失敗したルールの型名）から作る。取得時刻（CapturedAtIso）は内容に含まれるのでハッシュに反映される。
            // スキップの分類（アセットの有無・取り込み待ち・グループの有無）は現在の状態で変わるため、指紋に入れる。
            var lines = PlanFingerprint.DiffLines(diff, null);
            lines.AddRange(removable.Select(e => PlanFingerprint.Line("Remove", e.Guid)));
            var groupsByName = AddressTellerSnapshotService.BuildGroupsByName(settings, new HashSet<string>(), null);
            var skippedEntries = new List<RestoreSkippedEntry>();
            foreach (var entry in diff.Added.Concat(diff.Changed.Select(c => c.After)))
            {
                var classification = AddressTellerSnapshotService.ClassifyRestoreEntry(entry, groupsByName);
                if (classification.SkipIssue == null) continue;

                lines.Add(PlanFingerprint.Line("Skip", classification.Reason.ToString(), entry?.Guid, entry?.GroupName));
                skippedEntries.Add(new RestoreSkippedEntry(entry?.Guid, entry?.GroupName, classification.Reason, classification.SkipIssue));
            }
            // ルール構成エラーは、メッセージの文面ではなく、影響する所有グループ（消す対象の判定）と失敗件数で表す。
            lines.AddRange(ownedGroups.Select(g => PlanFingerprint.Line("OwnedGroup", g)));
            lines.Add(PlanFingerprint.Line("ConfigureFailureCount", configureFailures.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var fingerprint = PlanFingerprint.Compute(
                OperationKind,
                new[] { new KeyValuePair<string, string>("snapshotPath", path) },
                lines,
                contentHash);

            return new UndoLastApplyPlan(
                UndoLastApplyPlanState.Ready, path, snapshot, diff, removable, keptCount,
                skippedAdded, skippedChanged, configureFailures, fingerprint, skipped: skippedEntries);
        }

        /// <summary>
        /// Plan を実行する。設定ゲート → 重複エントリ検出 → 所有グループのエントリ削除と Exact 復元の順に進み、
        /// 途中で止めた場合は書き込まずに理由を結果で返す。確認ダイアログは呼び出し側の責務。
        /// Plan をそのまま書く。指紋の照合は呼び出し側の責務で、Execute は Plan を再計算しない
        /// （再検査するのは設定ゲートと重複 GUID だけ）。
        /// 前の呼び出しで得た Plan を実行するときは、呼び出し側が Plan を作り直して Fingerprint を照合し、作り直した Plan を渡す。
        /// </summary>
        /// <param name="beforeWrite">
        /// 設定ゲート・Plan の状態・重複 GUID の再検査を通り、最初の Addressables への書き込みに進む直前に 1 回呼ぶ。途中で止めた場合は呼ばない。
        /// ファサードが、書き込みに着手したことを結果ファイルへ残すために使う。メニューは渡さない。
        /// </param>
        public static UndoLastApplyResult Execute(AddressableAssetSettings settings, UndoLastApplyPlan plan, Action beforeWrite = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            if (!AddressTellerSettings.EnsureLoaded().Success)
                return UndoLastApplyResult.Stopped(UndoLastApplyOutcome.SettingsLoadFailed);

            if (plan.State != UndoLastApplyPlanState.Ready)
                return UndoLastApplyResult.Stopped(UndoLastApplyOutcome.PlanNotReady);

            // Plan の後に重複が混ざっていないかを、書く直前にもう一度確かめる。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
                return UndoLastApplyResult.Stopped(UndoLastApplyOutcome.DuplicateAssetEntry, duplicates);

            // スキップされるエントリを「復元した」件数に数えない（復元後は状態が変わるため事前に数える）。
            var restoredCount = plan.Snapshot.Entries.Count - AddressTellerSnapshotService.CountSkippedOnRestore(plan.Snapshot.Entries, settings);

            beforeWrite?.Invoke();

            var issues = AddressTellerSnapshotService.RestoreExactWithRemoval(plan.Snapshot, settings, plan.Removable.Select(e => e.Guid));
            return new UndoLastApplyResult(
                UndoLastApplyOutcome.Executed, restoredCount, plan.Snapshot.Entries.Count, plan.Removable.Count, issues, null);
        }
    }

    /// <summary><see cref="UndoLastApplyPlan"/> の状態。<see cref="Ready"/> 以外は、実行できない理由。</summary>
    internal enum UndoLastApplyPlanState
    {
        /// <summary>戻す先と差分が確定し、実行できる。</summary>
        Ready,

        /// <summary>設定ファイルを読み込めず、何も評価しなかった。</summary>
        SettingsLoadFailed,

        /// <summary>同一アセットのエントリが複数グループにあり、評価を止めた。</summary>
        DuplicateAssetEntry,

        /// <summary>Auto スナップショットが無い。</summary>
        NoAutoSnapshot,

        /// <summary>最新の Auto スナップショットを読み込めなかった。</summary>
        LoadFailed,

        /// <summary>最後の Apply 以降、現在の状態とスナップショットに差分が無い。</summary>
        NoChanges,
    }

    /// <summary>
    /// Undo Last Apply の Plan。戻す先のスナップショット（パスと取得時刻）、現在との差分、実際に消すエントリを持つ。
    /// </summary>
    internal sealed class UndoLastApplyPlan
    {
        internal static UndoLastApplyPlan Stopped(
            UndoLastApplyPlanState state,
            string snapshotPath = null,
            AddressTellerSnapshot snapshot = null,
            string loadError = null,
            IReadOnlyList<ValidationResult> duplicateDetails = null,
            SettingsGateFailure gateFailure = null)
            => new UndoLastApplyPlan(state, snapshotPath, snapshot, null, null, 0, 0, 0, null, string.Empty, loadError, duplicateDetails, gateFailure: gateFailure);

        internal UndoLastApplyPlan(
            UndoLastApplyPlanState state,
            string snapshotPath,
            AddressTellerSnapshot snapshot,
            SnapshotDiff diff,
            IReadOnlyList<SnapshotEntry> removable,
            int keptCount,
            int skippedAddedCount,
            int skippedChangedCount,
            IReadOnlyList<string> configureFailures,
            string fingerprint,
            string loadError = null,
            IReadOnlyList<ValidationResult> duplicateDetails = null,
            IReadOnlyList<RestoreSkippedEntry> skipped = null,
            SettingsGateFailure gateFailure = null)
        {
            GateFailure = gateFailure;
            State = state;
            SnapshotPath = snapshotPath;
            Snapshot = snapshot;
            Diff = diff;
            Removable = removable ?? Array.Empty<SnapshotEntry>();
            KeptCount = keptCount;
            SkippedAddedCount = skippedAddedCount;
            SkippedChangedCount = skippedChangedCount;
            ConfigureFailures = configureFailures ?? Array.Empty<string>();
            Fingerprint = fingerprint ?? string.Empty;
            LoadError = loadError;
            DuplicateDetails = duplicateDetails ?? Array.Empty<ValidationResult>();
            Skipped = skipped ?? Array.Empty<RestoreSkippedEntry>();
        }

        public UndoLastApplyPlanState State { get; }

        /// <summary>設定ゲートの失敗の内訳（設定ファイルか台帳か）。<see cref="UndoLastApplyPlanState.SettingsLoadFailed"/> でなければ null。</summary>
        public SettingsGateFailure GateFailure { get; }

        /// <summary>解決した最新の Auto スナップショットの絶対パス。見つからなかったときは null。</summary>
        public string SnapshotPath { get; }

        /// <summary><see cref="SnapshotPath"/> のファイル名。パスが無いときは null。</summary>
        public string SnapshotFileName => string.IsNullOrEmpty(SnapshotPath) ? null : Path.GetFileName(SnapshotPath);

        /// <summary>戻す先のスナップショット。読み込めなかったときは null。</summary>
        public AddressTellerSnapshot Snapshot { get; }

        /// <summary>戻す先のスナップショットの取得時刻（UTC、ISO 8601）。取得時刻を持たない古い形式や、読み込めなかったときは null か空文字。</summary>
        public string SnapshotCapturedAtIso => Snapshot?.CapturedAtIso;

        /// <summary>スナップショットを読み込めなかったときの理由。それ以外は null。</summary>
        public string LoadError { get; }

        /// <summary><see cref="UndoLastApplyPlanState.DuplicateAssetEntry"/> のときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }

        /// <summary>現在の状態からスナップショットへの差分（Added は戻すエントリ、Removed は消す候補）。<see cref="UndoLastApplyPlanState.Ready"/> 以外は null。</summary>
        public SnapshotDiff Diff { get; }

        /// <summary>消すエントリ（差分の Removed のうち、所有グループにあるもの）。</summary>
        public IReadOnlyList<SnapshotEntry> Removable { get; }

        /// <summary>差分の Removed のうち、所有外のグループにあるため残すエントリの数。</summary>
        public int KeptCount { get; }

        /// <summary>差分の Added のうち、Restore がスキップする（アセットが無い・未インポート・グループが無い）エントリの数。</summary>
        public int SkippedAddedCount { get; }

        /// <summary>差分の Changed のうち、Restore がスキップするエントリの数。</summary>
        public int SkippedChangedCount { get; }

        /// <summary>
        /// Restore がスキップするエントリ（差分の Added と Changed の戻し先のうち、理由つき）。
        /// <see cref="SkippedAddedCount"/> と <see cref="SkippedChangedCount"/> の合計と同じ件数。
        /// </summary>
        public IReadOnlyList<RestoreSkippedEntry> Skipped { get; }

        /// <summary>ルールの Configure() の失敗メッセージ。1件でもあれば所有権判定が不完全な可能性がある。</summary>
        public IReadOnlyList<string> ConfigureFailures { get; }

        /// <summary>
        /// 操作種、解決したスナップショットのパスと内容のハッシュ、差分の全件、消すエントリから作った指紋
        /// （<see cref="PlanFingerprint"/>）。<see cref="UndoLastApplyPlanState.Ready"/> 以外は空文字。
        /// </summary>
        public string Fingerprint { get; }
    }

    /// <summary><see cref="UndoLastApplyOperation.Execute"/> の結末。</summary>
    internal enum UndoLastApplyOutcome
    {
        /// <summary>消す・戻す処理を実行した。</summary>
        Executed,

        /// <summary>設定ファイルを読み込めず、何も書かなかった。</summary>
        SettingsLoadFailed,

        /// <summary>Plan が実行できる状態ではなく（<see cref="UndoLastApplyPlanState.Ready"/> ではない）、何も書かなかった。</summary>
        PlanNotReady,

        /// <summary>同一アセットのエントリが複数グループにあり、何も書かなかった。</summary>
        DuplicateAssetEntry,
    }

    /// <summary><see cref="UndoLastApplyOperation.Execute"/> の結果。</summary>
    internal sealed class UndoLastApplyResult
    {
        internal UndoLastApplyResult(
            UndoLastApplyOutcome outcome,
            int restoredCount,
            int entryCount,
            int removedCount,
            IReadOnlyList<string> issues,
            IReadOnlyList<ValidationResult> duplicateDetails)
        {
            Outcome = outcome;
            RestoredCount = restoredCount;
            EntryCount = entryCount;
            RemovedCount = removedCount;
            Issues = issues ?? Array.Empty<string>();
            DuplicateDetails = duplicateDetails ?? Array.Empty<ValidationResult>();
        }

        internal static UndoLastApplyResult Stopped(UndoLastApplyOutcome outcome, IReadOnlyList<ValidationResult> duplicateDetails = null)
            => new UndoLastApplyResult(outcome, 0, 0, 0, null, duplicateDetails);

        public UndoLastApplyOutcome Outcome { get; }

        /// <summary>スナップショットのエントリのうち、復元を試みた件数（事前判定でスキップした分を除く）。</summary>
        public int RestoredCount { get; }

        /// <summary>スナップショットのエントリ数。</summary>
        public int EntryCount { get; }

        /// <summary>消したエントリの数（所有グループの、Apply が足したエントリ）。</summary>
        public int RemovedCount { get; }

        /// <summary>Restore が報告した issue（スキップ・失敗の文言）。</summary>
        public IReadOnlyList<string> Issues { get; }

        /// <summary><see cref="UndoLastApplyOutcome.DuplicateAssetEntry"/> のときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }
    }
}
