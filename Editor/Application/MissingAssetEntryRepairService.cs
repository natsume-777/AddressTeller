using System;
using System.Collections.Generic;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// アセットが存在しなくなったエントリを取り除く修復の安全手順（重複 GUID の検査 → 列挙 → 確認 →
    /// スナップショット → 削除）をまとめたサービス。ダイアログには依存せず、確認は関数で注入する。
    /// ログは出力しない（削除ごとの Warning などは呼び出し側が結果から出す）。
    /// </summary>
    internal static class MissingAssetEntryRepairService
    {
        /// <summary>スナップショットの説明文。</summary>
        internal const string SnapshotDescription = "Before Remove Entries for Missing Assets";

        /// <summary>
        /// 修復を実行する。<paramref name="confirm"/> には列挙した対象が渡され、false を返すと何も削除せず
        /// <see cref="MissingAssetRepairOutcome.Cancelled"/> を返す。
        /// </summary>
        /// <remarks>
        /// この中では <c>AssetDatabase.Refresh()</c> を呼ばない。呼び出し側が事前に Refresh すること
        /// （Unity の外で追加・変更されたファイルは Refresh するまで反映されず、パスの無い未インポート GUID は
        /// Missing と判定される）。ファイルと .meta がディスクにある取り込み待ちのエントリは対象から外し、
        /// 件数を <see cref="MissingAssetRepairResult.PendingImportCount"/> に載せる。
        /// </remarks>
        /// <param name="unresolvedPackages">
        /// 解決されていないパッケージ名。null なら <see cref="UnresolvedPackageChecker.Find"/> で調べる
        /// （確認ダイアログの警告に使うため、呼び出し側が先に調べて渡してもよい）。結果にそのまま載る。
        /// </param>
        public static MissingAssetRepairResult Execute(
            AddressableAssetSettings settings,
            Func<IReadOnlyList<MissingAssetEntry>, bool> confirm,
            IReadOnlyList<string> unresolvedPackages = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (confirm == null) throw new ArgumentNullException(nameof(confirm));

            unresolvedPackages ??= UnresolvedPackageChecker.Find();

            // 同一 guid が複数グループにあると、どのエントリが対象か AddressTeller には決められない。
            // スナップショットも重複 guid を含むと読み込めなくなるため、取得より前に中止する。
            // ログは出さず結果に詳細を載せる（出力は呼び出し側の責務）。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.AbortedDuplicateGuid,
                    errorMessage: "The same asset has an entry in two or more Addressables groups at once.",
                    duplicateDetails: duplicates,
                    unresolvedPackages: unresolvedPackages);
            }

            var scan = MissingAssetEntryFinder.Scan(settings);
            var targets = scan.Missing;
            if (targets.Count == 0)
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.NothingToRemove,
                    pendingImportCount: scan.PendingImportCount,
                    unresolvedPackages: unresolvedPackages);
            }

            if (!confirm(targets))
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.Cancelled,
                    pendingImportCount: scan.PendingImportCount,
                    unresolvedPackages: unresolvedPackages);
            }

            // Clear と同じく、削除前の状態を全件保持の Clear フォルダへ保存する（Snapshot Manager から Restore できる）。
            // 取得に失敗したら、戻せない削除をしないよう中止する。
            var snapshotPath = AddressTellerClearSnapshotService.CaptureAndSave(settings, SnapshotDescription, out var snapshotError);
            if (snapshotPath == null)
            {
                return new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.AbortedSnapshotFailed,
                    errorMessage: snapshotError,
                    pendingImportCount: scan.PendingImportCount,
                    unresolvedPackages: unresolvedPackages);
            }

            var (removed, skippedRestored, skippedPendingImport) = MissingAssetEntryRemover.Remove(targets);
            // Remover は既にグループから外れていた要素をどちらの一覧にも入れない。全件がそうだった場合
            // （確認の間に別経路で消えた等）は、削除も復活もないので NothingToRemove とする。
            var outcome = removed.Count > 0
                ? MissingAssetRepairOutcome.Removed
                : skippedRestored.Count > 0 || skippedPendingImport.Count > 0
                    ? MissingAssetRepairOutcome.AllRestoredBeforeRemoval
                    : MissingAssetRepairOutcome.NothingToRemove;

            return new MissingAssetRepairResult(
                outcome, removed, skippedRestored, snapshotPath,
                pendingImportCount: scan.PendingImportCount,
                unresolvedPackages: unresolvedPackages,
                skippedPendingImport: skippedPendingImport);
        }
    }
}
