using System;
using System.Collections;
using System.Collections.Generic;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Missing 修復（<see cref="MissingAssetEntryRepairService.Plan"/>）の Plan。削除対象（アセットが存在しないエントリ）、
    /// 取り込み待ちとして対象から外した件数、未解決パッケージの照合結果、指紋を持つ。何も書かずに作られる。
    /// 確認関数に渡す Plan が、そのまま対象の一覧としても読めるよう <see cref="IReadOnlyList{T}"/>（= <see cref="Targets"/>）を実装する。
    /// </summary>
    internal sealed class MissingAssetRepairPlan : IReadOnlyList<MissingAssetEntry>
    {
        /// <summary>設定ファイルを読み込めず評価できなかった Plan。対象は空、指紋は空文字。</summary>
        internal static MissingAssetRepairPlan ForSettingsLoadFailed(UnresolvedPackageCheck packageCheck, SettingsGateFailure gateFailure = null)
            => new MissingAssetRepairPlan(null, 0, packageCheck, null, string.Empty, settingsLoadFailed: true, gateFailure: gateFailure);

        /// <summary>同一 GUID が複数グループにあり、評価（Scan）を止めた Plan。対象は空、指紋は空文字。</summary>
        internal static MissingAssetRepairPlan ForDuplicates(UnresolvedPackageCheck packageCheck, IReadOnlyList<ValidationResult> duplicates)
            => new MissingAssetRepairPlan(null, 0, packageCheck, duplicates, string.Empty);

        internal MissingAssetRepairPlan(
            IReadOnlyList<MissingAssetEntry> targets,
            int pendingImportCount,
            UnresolvedPackageCheck packageCheck,
            IReadOnlyList<ValidationResult> duplicateDetails,
            string fingerprint,
            bool settingsLoadFailed = false,
            SettingsGateFailure gateFailure = null)
        {
            GateFailure = gateFailure;
            Targets = targets ?? Array.Empty<MissingAssetEntry>();
            PendingImportCount = pendingImportCount;
            PackageCheck = packageCheck ?? UnresolvedPackageCheck.Failed("The package check was not run.");
            DuplicateDetails = duplicateDetails ?? Array.Empty<ValidationResult>();
            Fingerprint = fingerprint ?? string.Empty;
            SettingsLoadFailed = settingsLoadFailed;
        }

        /// <summary>Plan の時点で設定ファイルを読み込めなかった（何も評価していない）。</summary>
        public bool SettingsLoadFailed { get; }

        /// <summary>設定ゲートの失敗の内訳（設定ファイルか台帳か）。<see cref="SettingsLoadFailed"/> でなければ null。</summary>
        public SettingsGateFailure GateFailure { get; }

        /// <summary>同一 GUID が複数グループにあるため止めたときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }

        /// <summary>アセットが存在しないエントリ（GroupName、Guid の Ordinal 昇順）。削除の対象。</summary>
        public IReadOnlyList<MissingAssetEntry> Targets { get; }

        /// <summary>取り込み待ち（Refresh すれば存在する）として対象から外したエントリの件数。</summary>
        public int PendingImportCount { get; }

        /// <summary>
        /// manifest.json に書かれているのに解決されていないパッケージの照合結果。<see cref="UnresolvedPackageCheck.Checked"/> が
        /// false のときは照合できておらず、「未解決は無い」とは言えない。
        /// </summary>
        public UnresolvedPackageCheck PackageCheck { get; }

        /// <summary>
        /// 操作種、削除対象の GUID・グループ（理由は Missing）、取り込み待ちとして外した件数、未解決パッケージ名と照合の可否から作った指紋
        /// （<see cref="PlanFingerprint"/>）。設定読み込み失敗・重複で止まった Plan は空文字。
        /// </summary>
        public string Fingerprint { get; }

        /// <summary>削除対象の件数（<see cref="Targets"/> の件数）。</summary>
        public int Count => Targets.Count;

        public MissingAssetEntry this[int index] => Targets[index];

        public IEnumerator<MissingAssetEntry> GetEnumerator() => Targets.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
