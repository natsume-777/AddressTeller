using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Snapshot の Restore（Additive / Exact）の操作層。<see cref="Plan"/> は何も書かずに、スナップショットを読み込んで
    /// 「復元されるエントリ」と「スキップされるエントリ（理由つき）」に分け、<see cref="Execute"/> は Plan を受けて書く。
    /// どちらも <c>EditorUtility.Display*</c>・ウィンドウ・進捗バーを呼ばず、AssetDatabase を Refresh しない
    /// （欠落アセットの判定は呼び出し側が事前に Refresh した状態に基づく）。ログと通知は呼び出し側の責務。
    /// スナップショットの読み込み失敗は例外にせず Plan に載せる（確認ダイアログの後に通知する既存の流れを保つため）。
    /// </summary>
    internal static class SnapshotRestoreOperation
    {
        /// <summary>指紋に入れる操作種。</summary>
        internal const string OperationKind = "RestoreSnapshot";

        /// <summary>
        /// Restore のプレビューを作る。何も書かない。設定ゲート → 重複エントリ検出 → スナップショットの読み込み →
        /// エントリごとの分類の順に進み、途中で止まった場合は <see cref="SnapshotRestorePlan"/> に理由を載せて返す
        /// （重複エントリがあれば、スナップショットは読み込まない）。
        /// </summary>
        /// <param name="snapshotPath">復元するスナップショットファイルの絶対パス。</param>
        /// <param name="mode">復元の方式（Additive / Exact）。</param>
        public static SnapshotRestorePlan Plan(AddressableAssetSettings settings, string snapshotPath, SnapshotRestoreMode mode)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (snapshotPath == null) throw new ArgumentNullException(nameof(snapshotPath));

            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            if (!gate.Success)
                return SnapshotRestorePlan.ForSettingsLoadFailed(snapshotPath, mode, SettingsGateFailure.From(gate));

            // 同一 guid が2つ以上のグループにまたがって存在する状態のまま Restore まで進めると、
            // settings.FindAssetEntry の先勝ちで片方だけに作用してしまう。Plan の段階で止める。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
                return SnapshotRestorePlan.ForDuplicates(snapshotPath, mode, duplicates);

            if (!AddressTellerSnapshotService.LoadFromFile(snapshotPath, out var snapshot, out var error, out var contentHash))
                return SnapshotRestorePlan.ForLoadFailed(snapshotPath, mode, error);

            // Restore 本体と同じ分類（ClassifyRestoreEntry）をエントリごとに事前に行う。
            var neededGroupNames = new HashSet<string>(
                snapshot.Entries
                    .Where(e => e != null && !string.IsNullOrEmpty(e.GroupName))
                    .Select(e => e.GroupName));
            var groupIssues = new List<string>();
            var groupsByName = AddressTellerSnapshotService.BuildGroupsByName(settings, neededGroupNames, groupIssues);

            var restorable = new List<SnapshotEntry>();
            var skipped = new List<RestoreSkippedEntry>();
            var diff = new SnapshotDiff();
            foreach (var entry in snapshot.Entries)
            {
                var classification = AddressTellerSnapshotService.ClassifyRestoreEntry(entry, groupsByName);
                if (classification.SkipIssue != null)
                {
                    skipped.Add(new RestoreSkippedEntry(entry?.Guid, entry?.GroupName, classification.Reason, classification.SkipIssue));
                    continue;
                }

                restorable.Add(entry);

                // 復元後の状態を、現在のエントリとスナップショットのエントリから予測する（Restore と同じ規則）。
                var before = CaptureCurrent(settings, entry.Guid);
                var after = PredictRestored(entry, before, mode);
                if (before == null)
                    diff.AddAdded(after);
                else if (!IsSame(before, after))
                    diff.AddChanged(before, after);
            }

            // スナップショットのパスと内容のハッシュ、方式、復元される GUID、予測される差分の全件、
            // スキップされる GUID と理由、グループ名の重複から作る。
            var lines = PlanFingerprint.DiffLines(diff, null);
            lines.AddRange(restorable.Select(e => PlanFingerprint.Line("Restore", e.Guid)));
            lines.AddRange(skipped.Select(s => PlanFingerprint.Line("Skip", s.Reason.ToString(), s.Guid, s.GroupName)));
            // 同名グループの重複は、報告文ではなくグループ名で表す（スナップショットが使うグループ名のうち、同名が複数あるもの）。
            lines.AddRange(settings.groups
                .Where(g => g != null && neededGroupNames.Contains(g.Name))
                .GroupBy(g => g.Name, StringComparer.Ordinal)
                .Where(g => g.Count() > 1)
                .Select(g => PlanFingerprint.Line("DuplicateGroupName", g.Key)));
            var fingerprint = PlanFingerprint.Compute(
                OperationKind,
                new[]
                {
                    new KeyValuePair<string, string>("snapshotPath", snapshotPath),
                    new KeyValuePair<string, string>("mode", mode.ToString()),
                },
                lines,
                contentHash);

            return new SnapshotRestorePlan(snapshotPath, mode, snapshot, restorable, skipped, groupIssues, diff, fingerprint);
        }

        /// <summary>
        /// Plan を実行する。設定ゲート → 重複エントリ検出 → Restore の順に進み、途中で止めた場合は書き込まずに理由を結果で返す。
        /// 確認ダイアログは呼び出し側の責務。復元件数は、書き込みで状態が変わる前に数える。
        /// Plan が読み込んだスナップショットをそのまま書く（ファイルは再読込しない）。指紋の照合は呼び出し側の責務で、
        /// Execute は Plan を再計算しない（再検査するのは設定ゲートと重複 GUID だけ）。
        /// 前の呼び出しで得た Plan を実行するときは、呼び出し側が Plan を作り直して Fingerprint を照合し、作り直した Plan を渡す。
        /// </summary>
        /// <param name="beforeWrite">
        /// 設定ゲート・Plan の状態・重複 GUID の再検査を通り、最初の Addressables への書き込みに進む直前に 1 回呼ぶ。途中で止めた場合は呼ばない。
        /// ファサードが、書き込みに着手したことを結果ファイルへ残すために使う。管理ウィンドウは渡さない。
        /// </param>
        public static SnapshotRestoreResult Execute(AddressableAssetSettings settings, SnapshotRestorePlan plan, Action beforeWrite = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            // 前半はログ付きのゲート。後半（plan.SettingsLoadFailed）はログを出さずに返す。メニューからは到達しない
            // （Plan が設定読み込み失敗なら、メニューは Execute を呼ばずに Plan の段階で 1 回ログして止まる）。
            // 設定が読めなかった Plan を、呼び出し側が古いまま Execute に渡したときの安全網。
            if (!AddressTellerSettings.EnsureLoaded().Success || plan.SettingsLoadFailed)
                return SnapshotRestoreResult.Stopped(SnapshotRestoreOutcome.SettingsLoadFailed);

            if (plan.LoadError != null)
                return SnapshotRestoreResult.LoadFailed(plan.LoadError);

            // Plan の後に重複が混ざっていないかを、書く直前にもう一度確かめる（Plan が重複で止まっていた場合も、ここで止まる）。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
                return SnapshotRestoreResult.Duplicates(duplicates);
            if (plan.Snapshot == null)
                return SnapshotRestoreResult.Stopped(SnapshotRestoreOutcome.PlanBlocked);

            // スキップされたエントリを「復元した」件数に数えない（Restore 後は状態が変わるため事前に数える）。
            var entryCount = plan.Snapshot.Entries.Count;
            var restoredCount = entryCount - AddressTellerSnapshotService.CountSkippedOnRestore(plan.Snapshot.Entries, settings);

            beforeWrite?.Invoke();

            var issues = AddressTellerSnapshotService.Restore(plan.Snapshot, settings, plan.Mode);
            return new SnapshotRestoreResult(SnapshotRestoreOutcome.Restored, restoredCount, entryCount, issues, null, null);
        }

        // 現在のエントリを、スナップショットのエントリと同じ形（ラベルは Ordinal 順）で返す。無ければ null。
        private static SnapshotEntry CaptureCurrent(AddressableAssetSettings settings, string guid)
        {
            var current = settings.FindAssetEntry(guid);
            if (current?.parentGroup == null) return null;

            return new SnapshotEntry
            {
                Guid = current.guid,
                Address = current.address,
                GroupName = current.parentGroup.Name,
                Labels = current.labels.OrderBy(l => l, StringComparer.Ordinal).ToList(),
            };
        }

        // Restore の書き込み規則: アドレスとグループはスナップショットの値。Additive は現在のラベルを残してスナップショットの
        // ラベルを足し、Exact は現在のラベルのうちスナップショットに無いものを外す（結果はスナップショットのラベルと同じ）。
        private static SnapshotEntry PredictRestored(SnapshotEntry snapshotEntry, SnapshotEntry current, SnapshotRestoreMode mode)
        {
            var labels = new HashSet<string>(snapshotEntry.Labels, StringComparer.Ordinal);
            if (mode == SnapshotRestoreMode.Additive && current != null)
                labels.UnionWith(current.Labels);

            return new SnapshotEntry
            {
                Guid = snapshotEntry.Guid,
                Address = snapshotEntry.Address,
                GroupName = snapshotEntry.GroupName,
                Labels = labels.OrderBy(l => l, StringComparer.Ordinal).ToList(),
            };
        }

        private static bool IsSame(SnapshotEntry a, SnapshotEntry b)
            => a.Address == b.Address && a.GroupName == b.GroupName && a.Labels.SequenceEqual(b.Labels);
    }

    /// <summary>Restore が事前にスキップするエントリ1件と、その理由。</summary>
    internal readonly struct RestoreSkippedEntry
    {
        public RestoreSkippedEntry(string guid, string groupName, AddressTellerSnapshotService.RestoreSkipReason reason, string message)
        {
            Guid = guid;
            GroupName = groupName;
            Reason = reason;
            Message = message;
        }

        /// <summary>スキップするエントリの GUID。エントリ自体が null のときは null。</summary>
        public string Guid { get; }

        /// <summary>スナップショットに記録されたグループ名。欠けているときは null か空。</summary>
        public string GroupName { get; }

        /// <summary>スキップの理由。</summary>
        public AddressTellerSnapshotService.RestoreSkipReason Reason { get; }

        /// <summary>Restore が issue として報告する文言（<see cref="SnapshotRestoreResult.Issues"/> と同じもの）。</summary>
        public string Message { get; }
    }

    /// <summary>
    /// Restore の Plan（プレビュー）。復元されるエントリ、スキップされるエントリ（理由つき）、復元後に予測される差分を持つ。
    /// スナップショットを読み込めなかった Plan は <see cref="LoadError"/> を持ち、他は空。
    /// </summary>
    internal sealed class SnapshotRestorePlan
    {
        internal static SnapshotRestorePlan ForSettingsLoadFailed(string snapshotPath, SnapshotRestoreMode mode, SettingsGateFailure gateFailure = null)
            => new SnapshotRestorePlan(snapshotPath, mode, null, null, null, null, null, string.Empty, settingsLoadFailed: true, gateFailure: gateFailure);

        internal static SnapshotRestorePlan ForDuplicates(string snapshotPath, SnapshotRestoreMode mode, IReadOnlyList<ValidationResult> duplicates)
            => new SnapshotRestorePlan(snapshotPath, mode, null, null, null, null, null, string.Empty, duplicateDetails: duplicates);

        internal static SnapshotRestorePlan ForLoadFailed(string snapshotPath, SnapshotRestoreMode mode, string error)
            => new SnapshotRestorePlan(snapshotPath, mode, null, null, null, null, null, string.Empty, loadError: error);

        internal SnapshotRestorePlan(
            string snapshotPath,
            SnapshotRestoreMode mode,
            AddressTellerSnapshot snapshot,
            IReadOnlyList<SnapshotEntry> restorable,
            IReadOnlyList<RestoreSkippedEntry> skipped,
            IReadOnlyList<string> groupIssues,
            SnapshotDiff diff,
            string fingerprint,
            bool settingsLoadFailed = false,
            IReadOnlyList<ValidationResult> duplicateDetails = null,
            string loadError = null,
            SettingsGateFailure gateFailure = null)
        {
            GateFailure = gateFailure;
            SnapshotPath = snapshotPath;
            Mode = mode;
            Snapshot = snapshot;
            Restorable = restorable ?? Array.Empty<SnapshotEntry>();
            Skipped = skipped ?? Array.Empty<RestoreSkippedEntry>();
            GroupIssues = groupIssues ?? Array.Empty<string>();
            Diff = diff;
            Fingerprint = fingerprint ?? string.Empty;
            SettingsLoadFailed = settingsLoadFailed;
            DuplicateDetails = duplicateDetails ?? Array.Empty<ValidationResult>();
            LoadError = loadError;
        }

        /// <summary>復元するスナップショットファイルの絶対パス。</summary>
        public string SnapshotPath { get; }

        public SnapshotRestoreMode Mode { get; }

        /// <summary>Plan の時点で設定ファイルを読み込めなかった（何も評価していない）。</summary>
        public bool SettingsLoadFailed { get; }

        /// <summary>設定ゲートの失敗の内訳（設定ファイルか台帳か）。<see cref="SettingsLoadFailed"/> でなければ null。</summary>
        public SettingsGateFailure GateFailure { get; }

        /// <summary>同一アセットが複数グループにあるため止めたときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }

        /// <summary>スナップショットを読み込めなかったときの理由。それ以外は null。</summary>
        public string LoadError { get; }

        /// <summary>読み込んだスナップショット。止まった Plan は null。</summary>
        public AddressTellerSnapshot Snapshot { get; }

        /// <summary>スナップショットのエントリ数。止まった Plan は 0。</summary>
        public int EntryCount => Snapshot?.Entries.Count ?? 0;

        /// <summary>復元を試みるエントリ（Restore が <c>CreateOrMoveEntry</c> を呼ぶ対象。Addressables が作成を拒否した分は実行時にしか分からない）。</summary>
        public IReadOnlyList<SnapshotEntry> Restorable { get; }

        /// <summary>事前にスキップするエントリと、その理由（無効なエントリ・グループなし・アセットなし・取り込み待ち）。</summary>
        public IReadOnlyList<RestoreSkippedEntry> Skipped { get; }

        /// <summary>
        /// スナップショットが使うグループ名のうち、同名のグループが複数あるものの報告文言
        /// （最初に見つかったグループを使う）。<see cref="SnapshotRestoreResult.Issues"/> の先頭に並ぶ。
        /// </summary>
        public IReadOnlyList<string> GroupIssues { get; }

        /// <summary>
        /// 復元後に予測される差分（Added は現在無いエントリが作られる、Changed はアドレス・グループ・ラベルが変わる）。
        /// Restore はエントリを削除しないので、Removed は空。止まった Plan は null。
        /// </summary>
        public SnapshotDiff Diff { get; }

        /// <summary>
        /// Restore が報告すると予測される issue（<see cref="GroupIssues"/> の後に、スキップするエントリの文言をスナップショットの順に並べたもの）。
        /// 実際の <see cref="SnapshotRestoreResult.Issues"/> は、これに加えて、作成を Addressables に拒否された分を含みうる。
        /// </summary>
        public IReadOnlyList<string> PlannedIssues => GroupIssues.Concat(Skipped.Select(s => s.Message)).ToList();

        /// <summary>
        /// 操作種、スナップショットのパスと内容のハッシュ、方式、復元される GUID、予測される差分の全件、
        /// スキップされる GUID と理由から作った指紋（<see cref="PlanFingerprint"/>）。重複・設定読み込み失敗・スナップショット読込失敗で止まった Plan は空文字。
        /// </summary>
        public string Fingerprint { get; }
    }

    /// <summary><see cref="SnapshotRestoreOperation.Execute"/> の結末。</summary>
    internal enum SnapshotRestoreOutcome
    {
        /// <summary>Restore を実行した。</summary>
        Restored,

        /// <summary>設定ファイルを読み込めず、何も書かなかった。</summary>
        SettingsLoadFailed,

        /// <summary>同一アセットのエントリが複数グループにあり、何も書かなかった。</summary>
        DuplicateAssetEntry,

        /// <summary>スナップショットを読み込めず、何も書かなかった。</summary>
        LoadFailed,

        /// <summary>Plan が止まっていて（復元するスナップショットが無く）、何も書かなかった。</summary>
        PlanBlocked,
    }

    /// <summary><see cref="SnapshotRestoreOperation.Execute"/> の結果。</summary>
    internal sealed class SnapshotRestoreResult
    {
        internal SnapshotRestoreResult(
            SnapshotRestoreOutcome outcome,
            int restoredCount,
            int entryCount,
            IReadOnlyList<string> issues,
            string error,
            IReadOnlyList<ValidationResult> duplicateDetails)
        {
            Outcome = outcome;
            RestoredCount = restoredCount;
            EntryCount = entryCount;
            Issues = issues ?? Array.Empty<string>();
            Error = error;
            DuplicateDetails = duplicateDetails ?? Array.Empty<ValidationResult>();
        }

        internal static SnapshotRestoreResult Stopped(SnapshotRestoreOutcome outcome)
            => new SnapshotRestoreResult(outcome, 0, 0, null, null, null);

        internal static SnapshotRestoreResult LoadFailed(string error)
            => new SnapshotRestoreResult(SnapshotRestoreOutcome.LoadFailed, 0, 0, null, error, null);

        internal static SnapshotRestoreResult Duplicates(IReadOnlyList<ValidationResult> duplicates)
            => new SnapshotRestoreResult(SnapshotRestoreOutcome.DuplicateAssetEntry, 0, 0, null, null, duplicates);

        public SnapshotRestoreOutcome Outcome { get; }

        /// <summary>スナップショットのエントリのうち、復元を試みた件数（事前判定でスキップした分を除く）。</summary>
        public int RestoredCount { get; }

        /// <summary>スナップショットのエントリ数。</summary>
        public int EntryCount { get; }

        /// <summary>Restore が報告した issue（スキップ・失敗の文言）。</summary>
        public IReadOnlyList<string> Issues { get; }

        /// <summary>読み込み失敗の理由。それ以外は null。</summary>
        public string Error { get; }

        /// <summary><see cref="SnapshotRestoreOutcome.DuplicateAssetEntry"/> のときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }
    }
}
