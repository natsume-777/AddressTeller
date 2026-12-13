using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// アセットが存在しなくなったエントリを取り除く修復の安全手順をまとめたサービス。<see cref="Plan"/> は何も書かずに
    /// 重複 GUID の検出 → 列挙 → 未解決パッケージの照合を行い、<see cref="Execute"/> は渡された Plan を、スナップショット → 削除の順でそのまま実行する。
    /// ダイアログには依存せず、確認は呼び出し側が Plan と Execute の間で行う。ログは出力しない（削除ごとの Warning などは呼び出し側が結果から出す）。
    /// </summary>
    internal static class MissingAssetEntryRepairService
    {
        /// <summary>スナップショットの説明文。</summary>
        internal const string SnapshotDescription = "Before Remove Entries for Missing Assets";

        /// <summary>指紋に入れる操作種。</summary>
        internal const string OperationKind = "RemoveEntriesForMissingAssets";

        /// <summary>
        /// 修復の Plan を作る。何も書かない。設定ゲート（ログを出さない）→ 重複 GUID の検出 → <see cref="MissingAssetEntryFinder.Scan"/> →
        /// 未解決パッケージの照合の順に進み、設定ファイルを読み込めない、または重複 GUID があるときは、そこで止めて
        /// <see cref="MissingAssetRepairPlan.SettingsLoadFailed"/> / <see cref="MissingAssetRepairPlan.DuplicateDetails"/> に載せて返す。
        /// </summary>
        /// <remarks>
        /// この中では <c>AssetDatabase.Refresh()</c> を呼ばない。呼び出し側が事前に Refresh すること
        /// （Unity の外で追加・変更されたファイルは Refresh するまで反映されず、パスの無い未インポート GUID は
        /// Missing と判定される）。ファイルと .meta がディスクにある取り込み待ちのエントリは対象から外し、
        /// 件数を <see cref="MissingAssetRepairPlan.PendingImportCount"/> に載せる。
        /// </remarks>
        /// <param name="packageCheck">
        /// 解決されていないパッケージの照合結果。null なら <see cref="UnresolvedPackageChecker.Find"/> で調べる
        /// （確認ダイアログの警告に使うため、呼び出し側が先に調べて渡してもよい）。Plan にそのまま載る。
        /// </param>
        public static MissingAssetRepairPlan Plan(AddressableAssetSettings settings, UnresolvedPackageCheck packageCheck = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            // 設定が読み込めない間は何も評価しない。ログを出さないゲートを使う
            // （ログと通知は呼び出し側のゲートが行うので、二重にならない）。
            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            if (!gate.Success)
                return MissingAssetRepairPlan.ForSettingsLoadFailed(packageCheck, SettingsGateFailure.From(gate));

            // 同一 guid が複数グループにあると、どのエントリが対象か AddressTeller には決められない。
            // スナップショットも重複 guid を含むと読み込めなくなるため、Plan の段階で止める。
            // ログは出さず Plan に詳細を載せる（出力は呼び出し側の責務）。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
                return MissingAssetRepairPlan.ForDuplicates(packageCheck, duplicates);

            var scan = MissingAssetEntryFinder.Scan(settings);
            packageCheck ??= UnresolvedPackageChecker.Find();

            // 削除対象の GUID とグループ（理由は Missing）、取り込み待ちとして外した件数（Refresh すれば Missing 扱いが変わるため）、
            // 未解決パッケージ名と、照合できたかどうかから作る。
            var lines = scan.Missing
                .Select(e => PlanFingerprint.Line("Missing", e.Guid, e.GroupName))
                .ToList();
            lines.AddRange(packageCheck.Names.Select(n => PlanFingerprint.Line("UnresolvedPackage", n)));
            var fingerprint = PlanFingerprint.Compute(
                OperationKind,
                new[]
                {
                    new KeyValuePair<string, string>("pendingImportCount", scan.PendingImportCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    new KeyValuePair<string, string>("packageChecked", packageCheck.Checked ? "true" : "false"),
                },
                lines,
                inputHash: string.Empty);

            return new MissingAssetRepairPlan(scan.Missing, scan.PendingImportCount, packageCheck, null, fingerprint);
        }

        /// <summary>
        /// 渡された <paramref name="plan"/> の <see cref="MissingAssetRepairPlan.Targets"/> を削除する。Plan は作り直さず、照合もしない。
        /// 再検査するのは設定ゲート（ログ付き）と、書く直前の重複 GUID だけ。確認は呼び出し側が Execute の前に済ませる。
        /// </summary>
        /// <remarks>
        /// 前の呼び出しで得た Plan を実行するときは、呼び出し側が Plan を作り直して Fingerprint を照合し、作り直した Plan を渡す。
        /// 事前の <c>AssetDatabase.Refresh()</c> はしない（<see cref="Plan"/> の remarks を参照）。ただし削除前のスナップショット保存で、
        /// SnapshotFolder が Assets 配下で、<c>refreshAssetDatabase</c> が true（既定）なら <see cref="SnapshotFileHelper.RefreshIfInsideAssets"/> が Refresh を呼ぶ。
        /// Plan の作成後に対象のアセットが戻っていても、削除の直前に Remover が 1 件ずつ再判定して残す。
        /// </remarks>
        /// <param name="beforeWrite">
        /// 削除前スナップショットの保存後、最初の Addressables への書き込み（エントリの削除）に進む直前に 1 回呼ぶ（引数は保存したスナップショットのパス）。
        /// 途中で止めた場合・削除対象が無い場合は呼ばない。ファサードが、書き込みに着手したことを結果ファイルへ残すために使う。メニューは渡さない。
        /// </param>
        /// <param name="refreshAssetDatabase">false なら、削除前スナップショットの保存先が Assets 配下でも AssetDatabase.Refresh を呼ばない。メニューは既定の true。</param>
        public static MissingAssetRepairResult Execute(AddressableAssetSettings settings, MissingAssetRepairPlan plan, Action<string> beforeWrite = null, bool refreshAssetDatabase = true)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            // Plan のゲートはログを出さない。ここでログ付きのゲートを通しておけば、失敗時のログは1回だけになる。
            if (!AddressTellerSettings.EnsureLoaded().Success)
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.SettingsLoadFailed,
                    packageCheck: plan.PackageCheck);
            }

            if (plan.SettingsLoadFailed)
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.SettingsLoadFailed,
                    packageCheck: plan.PackageCheck);
            }

            if (plan.DuplicateDetails.Count > 0)
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.AbortedDuplicateGuid,
                    errorMessage: "The same asset has an entry in two or more Addressables groups at once.",
                    duplicateDetails: plan.DuplicateDetails,
                    packageCheck: plan.PackageCheck);
            }

            // Plan の作成後に重複 GUID ができていないかを、書く直前に再確認する
            // （重複を含む状態ではスナップショットが読み込めなくなるため、書かずに止める）。
            var currentDuplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (currentDuplicates.Count > 0)
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.AbortedDuplicateGuid,
                    errorMessage: "The same asset has an entry in two or more Addressables groups at once.",
                    duplicateDetails: currentDuplicates,
                    packageCheck: plan.PackageCheck);
            }

            var targets = plan.Targets;
            if (targets.Count == 0)
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.NothingToRemove,
                    pendingImportCount: plan.PendingImportCount,
                    packageCheck: plan.PackageCheck);
            }

            // Clear と同じく、削除前の状態を全件保持の Clear フォルダへ保存する（Snapshot Manager から Restore できる）。
            // 取得に失敗したら、戻せない削除をしないよう中止する。
            var snapshotPath = AddressTellerClearSnapshotService.CaptureAndSave(settings, SnapshotDescription, out var snapshotError, refreshAssetDatabase);
            if (snapshotPath == null)
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.AbortedSnapshotFailed,
                    errorMessage: snapshotError,
                    pendingImportCount: plan.PendingImportCount,
                    packageCheck: plan.PackageCheck);
            }

            beforeWrite?.Invoke(snapshotPath);

            var (removed, skippedRestored, skippedPendingImport) = MissingAssetEntryRemover.Remove(targets);
            // Remover は既にグループから外れていた要素を、Removed / SkippedRestored / SkippedPendingImport の
            // どの一覧にも入れない。全件がそうだった場合
            // （確認の間に別経路で消えた等）は、削除も復活もないので NothingToRemove とする。
            var outcome = removed.Count > 0
                ? MissingAssetRepairOutcome.Removed
                : skippedRestored.Count > 0 || skippedPendingImport.Count > 0
                    ? MissingAssetRepairOutcome.AllKeptBeforeRemoval
                    : MissingAssetRepairOutcome.NothingToRemove;

            return new MissingAssetRepairResult(
                outcome, removed, skippedRestored, snapshotPath,
                pendingImportCount: plan.PendingImportCount,
                packageCheck: plan.PackageCheck,
                skippedPendingImport: skippedPendingImport);
        }
    }
}
