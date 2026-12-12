using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Save Snapshot の操作層。<see cref="Plan"/> は何も書かずに保存するスナップショットを取り、<see cref="Execute"/> は
    /// それをファイルへ書く。どちらも <c>EditorUtility.Display*</c>・ウィンドウ・進捗バーを呼ばず、AssetDatabase を
    /// 事前の Refresh はしない。ただし SnapshotFolder が Assets 配下のときは、Execute の書き込みの中で
    /// <see cref="SnapshotFileHelper.RefreshIfInsideAssets"/> が AssetDatabase.Refresh を呼ぶ（保存したファイルを取り込むため）。
    /// ログと通知は呼び出し側の責務。
    /// 追加のみの操作（既存の状態を壊さない）なので、指紋は 2 段階の照合に必須ではない。それでも「保存されるエントリ集合」から作って
    /// Plan に持たせ、他の操作と同じ形で扱えるようにしてある。
    /// </summary>
    internal static class SnapshotSaveOperation
    {
        /// <summary>指紋に入れる操作種。</summary>
        internal const string OperationKind = "SaveSnapshot";

        /// <summary>
        /// 保存するスナップショットを取り、Plan を作る。何も書かない。設定ファイルを読み込めなければ（ログを出さずに）
        /// <see cref="SnapshotSavePlan.SettingsLoadFailed"/> が true の Plan を返す。同一 GUID が複数グループにあれば、
        /// 読み込めないファイルを作らないよう、スナップショットを取らずに <see cref="SnapshotSavePlan.DuplicateDetails"/> を載せて返す。
        /// </summary>
        public static SnapshotSavePlan Plan(AddressableAssetSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            if (!gate.Success)
                return SnapshotSavePlan.ForSettingsLoadFailed(SettingsGateFailure.From(gate));

            // 同一 guid が複数グループにあるまま保存すると、LoadFromFile が拒否する（Restore にも Undo にも使えない）
            // ファイルができてしまう。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
                return SnapshotSavePlan.ForDuplicates(duplicates);

            var snapshot = AddressTellerSnapshotService.Capture(settings);

            // 保存されるエントリ集合だけから作る（取得時刻・Unity のバージョン等は含めない。同じ状態なら一致する）。
            var lines = snapshot.Entries
                .Select(e => new KeyValuePair<string, string>("Entry", PlanFingerprint.DescribeEntry(e)))
                .ToList();
            var fingerprint = PlanFingerprint.Compute(OperationKind, null, lines, inputHash: string.Empty);

            return new SnapshotSavePlan(snapshot, fingerprint);
        }

        /// <summary>
        /// Plan のスナップショットを SnapshotFolder へ書く。設定ゲート → 重複エントリ検出 → 書き込みの順に進み、
        /// 途中で止めた場合は書き込まずに理由を結果で返す。書き込みの失敗は例外にせず結果で返す。
        /// Plan をそのまま書く。指紋の照合は呼び出し側の責務で、Execute は Plan を再計算しない
        /// （再検査するのは設定ゲートと重複 GUID だけ）。
        /// 前の呼び出しで得た Plan を実行するときは、呼び出し側が Plan を作り直して Fingerprint を照合し、作り直した Plan を渡す。
        /// </summary>
        /// <param name="refreshAssetDatabase">false なら、保存先が Assets 配下でも AssetDatabase.Refresh を呼ばない（ファサードは実行中に取り込みを走らせず、結果の Caution で RefreshAssetDatabase を案内する）。メニューは既定の true。</param>
        public static SnapshotSaveResult Execute(AddressableAssetSettings settings, SnapshotSavePlan plan, bool refreshAssetDatabase = true)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            // plan.SettingsLoadFailed 側はログを出さずに返す。メニューからは到達しない（Plan が失敗ならメニューは
            // Plan の段階で 1 回ログして止まる）。設定が読めなかった古い Plan を再利用する呼び出し側への安全網。
            if (!AddressTellerSettings.EnsureLoaded().Success || plan.SettingsLoadFailed)
                return SnapshotSaveResult.Stopped(SnapshotSaveOutcome.SettingsLoadFailed);

            // Plan の後に重複が混ざっていないかを、書く直前にもう一度確かめる（Plan が重複で止まっていた場合も、ここで止まる）。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
                return SnapshotSaveResult.Duplicates(duplicates);
            if (plan.Snapshot == null)
                return SnapshotSaveResult.Stopped(SnapshotSaveOutcome.PlanBlocked);

            if (!TryWriteSnapshotFile(plan.Snapshot, out var path, out var error, out var exception, refreshAssetDatabase))
                return SnapshotSaveResult.WriteFailed(error, exception);

            return new SnapshotSaveResult(SnapshotSaveOutcome.Saved, path, plan.Snapshot.Entries.Count, null, null, Array.Empty<ValidationResult>());
        }

        /// <summary>
        /// スナップショットをファイルへ書き込む。フォルダ作成（<see cref="GetSnapshotFolder"/> 経由の
        /// Directory.CreateDirectory）・ファイル書き込みのいずれの失敗も例外として外へ漏らさず、
        /// false と <paramref name="error"/>（対象フォルダを含む簡潔な理由）・<paramref name="exception"/>
        /// （呼び出し側がログにスタックトレース込みで出すための元例外）に理由を返す。
        /// </summary>
        internal static bool TryWriteSnapshotFile(AddressTellerSnapshot snapshot, out string path, out string error, out Exception exception, bool refreshAssetDatabase = true)
        {
            // GetSnapshotFolderAbsolutePath() 自体が Path.GetFullPath/Path.Combine を経由するため、
            // SnapshotFolder が不正な文字列の場合は catch 節内で再呼び出ししても同じ例外を投げうる
            // （Try...と名乗りながら例外を外に漏らしてしまう）。folder を try 内で確定できた場合のみ使い、
            // 確定できなかった場合は catch 内で生の設定値（SnapshotFolder）にフォールバックする。
            string folder = null;
            try
            {
                folder = GetSnapshotFolder();
                // 同じ秒に2回保存されても上書きされないよう、Auto/Clear スナップショットと同じ一意化ロジックを使う。
                path = SnapshotFileHelper.ResolveUniquePath(folder, DateTime.Now);
                File.WriteAllText(path, snapshot.ToJson());
                // 兄弟実装(AddressTellerAutoSnapshotService.CaptureAndSave等)と対称に、try 内で行う
                // （AssetDatabase.Refresh 自体が投げうる例外も同じ catch でエラーとして扱うため）。
                if (refreshAssetDatabase) SnapshotFileHelper.RefreshIfInsideAssets(path);
                error = null;
                exception = null;
                return true;
            }
            catch (Exception e)
            {
                path = null;
                error = $"Failed to save snapshot to '{folder ?? AddressTellerSettings.SnapshotFolder}': {e.Message}";
                exception = e;
                return false;
            }
        }

        /// <summary>AddressTellerSettings.SnapshotFolder を絶対パスに解決し、フォルダがなければ作成する。</summary>
        private static string GetSnapshotFolder()
        {
            var path = AddressTellerSettings.GetSnapshotFolderAbsolutePath();
            Directory.CreateDirectory(path);
            return path;
        }
    }

    /// <summary>Save Snapshot の Plan。保存するスナップショットと指紋を持つ。</summary>
    internal sealed class SnapshotSavePlan
    {
        internal static SnapshotSavePlan ForSettingsLoadFailed(SettingsGateFailure gateFailure = null)
            => new SnapshotSavePlan(null, string.Empty, settingsLoadFailed: true, gateFailure: gateFailure);

        internal static SnapshotSavePlan ForDuplicates(IReadOnlyList<ValidationResult> duplicates)
            => new SnapshotSavePlan(null, string.Empty, duplicateDetails: duplicates);

        internal SnapshotSavePlan(
            AddressTellerSnapshot snapshot,
            string fingerprint,
            bool settingsLoadFailed = false,
            IReadOnlyList<ValidationResult> duplicateDetails = null,
            SettingsGateFailure gateFailure = null)
        {
            GateFailure = gateFailure;
            Snapshot = snapshot;
            Fingerprint = fingerprint;
            SettingsLoadFailed = settingsLoadFailed;
            DuplicateDetails = duplicateDetails ?? Array.Empty<ValidationResult>();
        }

        /// <summary>Plan の時点で設定ファイルを読み込めなかった（何も取っていない）。</summary>
        public bool SettingsLoadFailed { get; }

        /// <summary>設定ゲートの失敗の内訳（設定ファイルか台帳か）。<see cref="SettingsLoadFailed"/> でなければ null。</summary>
        public SettingsGateFailure GateFailure { get; }

        /// <summary>同一アセットが複数グループにあるため止めたときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }

        /// <summary>保存するスナップショット。Plan が止まったときは null。</summary>
        public AddressTellerSnapshot Snapshot { get; }

        /// <summary>保存されるエントリ数。止まった Plan は 0。</summary>
        public int EntryCount => Snapshot?.Entries.Count ?? 0;

        /// <summary>操作種と、保存されるエントリ集合から作った指紋（<see cref="PlanFingerprint"/>）。止まった Plan は空文字。</summary>
        public string Fingerprint { get; }
    }

    /// <summary><see cref="SnapshotSaveOperation.Execute"/> の結末。</summary>
    internal enum SnapshotSaveOutcome
    {
        /// <summary>ファイルを書いた。</summary>
        Saved,

        /// <summary>設定ファイルを読み込めず、何も書かなかった。</summary>
        SettingsLoadFailed,

        /// <summary>同一アセットのエントリが複数グループにあり、何も書かなかった。</summary>
        DuplicateAssetEntry,

        /// <summary>Plan が止まっていて（保存するスナップショットが無く）、何も書かなかった。</summary>
        PlanBlocked,

        /// <summary>フォルダ作成またはファイル書き込みに失敗した。</summary>
        WriteFailed,
    }

    /// <summary><see cref="SnapshotSaveOperation.Execute"/> の結果。</summary>
    internal sealed class SnapshotSaveResult
    {
        internal SnapshotSaveResult(
            SnapshotSaveOutcome outcome,
            string path,
            int entryCount,
            string error,
            Exception exception,
            IReadOnlyList<ValidationResult> duplicateDetails)
        {
            Outcome = outcome;
            Path = path;
            EntryCount = entryCount;
            Error = error;
            Exception = exception;
            DuplicateDetails = duplicateDetails ?? Array.Empty<ValidationResult>();
        }

        internal static SnapshotSaveResult Stopped(SnapshotSaveOutcome outcome)
            => new SnapshotSaveResult(outcome, null, 0, null, null, null);

        internal static SnapshotSaveResult Duplicates(IReadOnlyList<ValidationResult> duplicates)
            => new SnapshotSaveResult(SnapshotSaveOutcome.DuplicateAssetEntry, null, 0, null, null, duplicates);

        internal static SnapshotSaveResult WriteFailed(string error, Exception exception)
            => new SnapshotSaveResult(SnapshotSaveOutcome.WriteFailed, null, 0, error, exception, null);

        public SnapshotSaveOutcome Outcome { get; }

        /// <summary>保存先の絶対パス。保存していなければ null。</summary>
        public string Path { get; }

        public int EntryCount { get; }

        /// <summary>書き込み失敗の理由（対象フォルダを含む）。それ以外は null。</summary>
        public string Error { get; }

        /// <summary>書き込み失敗の元例外。ログにスタックトレース込みで出すために持つ。それ以外は null。</summary>
        public Exception Exception { get; }

        /// <summary><see cref="SnapshotSaveOutcome.DuplicateAssetEntry"/> のときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }
    }
}
