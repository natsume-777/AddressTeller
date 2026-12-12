using System;
using System.Collections.Generic;

namespace AddressTeller.Editor
{
    /// <summary><see cref="MissingAssetEntryRepairService.Execute"/> の結末。</summary>
    internal enum MissingAssetRepairOutcome
    {
        /// <summary>1件以上のエントリを削除した。</summary>
        Removed = 0,

        /// <summary>
        /// 削除対象が無かった。列挙時に0件だった場合（確認もスナップショットも行わない）のほか、確認後の削除時点で
        /// 全対象が既にグループから外れていた場合も含む（後者はスナップショットを取得済みで、
        /// <see cref="MissingAssetRepairResult.SnapshotPath"/> に入る）。
        /// </summary>
        NothingToRemove = 1,

        /// <summary>確認で中止された（何も削除していない）。</summary>
        Cancelled = 2,

        /// <summary>同一 GUID が複数グループに存在するため中止した（何も削除していない）。</summary>
        AbortedDuplicateGuid = 3,

        /// <summary>削除前のスナップショット取得に失敗したため中止した（何も削除していない）。</summary>
        AbortedSnapshotFailed = 4,

        /// <summary>
        /// 確認とスナップショットを経たが、削除の時点で対象のアセットが戻っていた、または取り込み待ち
        /// （未インポート、または .meta を読めず判定できない）になっていて、何も削除せず全件を残した（<see cref="MissingAssetRepairResult.SkippedRestored"/> か
        /// <see cref="MissingAssetRepairResult.SkippedPendingImport"/> が1件以上）。
        /// </summary>
        AllKeptBeforeRemoval = 5,

        /// <summary>設定ファイルを読み込めず、何も評価も削除もしなかった。</summary>
        SettingsLoadFailed = 6,
    }

    /// <summary><see cref="MissingAssetEntryRepairService.Execute"/> の結果。</summary>
    internal sealed class MissingAssetRepairResult
    {
        public MissingAssetRepairOutcome Outcome { get; }

        /// <summary>削除したエントリ（GroupName、Guid の Ordinal 順）。</summary>
        public IReadOnlyList<MissingAssetEntry> Removed { get; }

        /// <summary>削除の時点でアセットが戻っていたため、削除せず残したエントリ。</summary>
        public IReadOnlyList<MissingAssetEntry> SkippedRestored { get; }

        /// <summary>削除の時点でファイルがディスクにあるが未インポートだったため、削除せず残したエントリ。</summary>
        public IReadOnlyList<MissingAssetEntry> SkippedPendingImport { get; }

        /// <summary>削除前に保存したスナップショットの絶対パス。取得していなければ null。</summary>
        public string SnapshotPath { get; }

        /// <summary>中止した場合の理由。それ以外は null。</summary>
        public string ErrorMessage { get; }

        /// <summary>取り込み待ち（Refresh すれば存在する）として削除対象から外したエントリの件数。</summary>
        public int PendingImportCount { get; }

        /// <summary>
        /// manifest.json に書かれているのに解決されていないパッケージの照合結果。<see cref="UnresolvedPackageCheck.Checked"/> が
        /// false のときは照合できておらず、「未解決は無い」とは言えない。未解決のパッケージ内のアセットは、パスを引けず
        /// 存在しないように見えるため、導入後に再実行した方がよい。
        /// </summary>
        public UnresolvedPackageCheck PackageCheck { get; }

        /// <summary><see cref="MissingAssetRepairOutcome.AbortedDuplicateGuid"/> のときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }

        public MissingAssetRepairResult(
            MissingAssetRepairOutcome outcome,
            IReadOnlyList<MissingAssetEntry> removed = null,
            IReadOnlyList<MissingAssetEntry> skippedRestored = null,
            string snapshotPath = null,
            string errorMessage = null,
            IReadOnlyList<ValidationResult> duplicateDetails = null,
            int pendingImportCount = 0,
            UnresolvedPackageCheck packageCheck = null,
            IReadOnlyList<MissingAssetEntry> skippedPendingImport = null)
        {
            Outcome = outcome;
            Removed = removed ?? Array.Empty<MissingAssetEntry>();
            SkippedRestored = skippedRestored ?? Array.Empty<MissingAssetEntry>();
            SnapshotPath = snapshotPath;
            ErrorMessage = errorMessage;
            DuplicateDetails = duplicateDetails ?? Array.Empty<ValidationResult>();
            PendingImportCount = pendingImportCount;
            SkippedPendingImport = skippedPendingImport ?? Array.Empty<MissingAssetEntry>();
            PackageCheck = packageCheck ?? UnresolvedPackageCheck.Failed("The package check was not run.");
        }
    }
}
