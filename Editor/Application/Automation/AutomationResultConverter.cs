using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 各操作の Plan / Result を、公開の結果 DTO（<see cref="AddressTellerOperationResult"/>）へ変換する層。
    /// 変換は Plan / Result を読むだけで何も書かない。<c>detailLimit</c> は DTO の配列の長さだけを切り詰める表示用の引数で、
    /// Plan とその指紋（<c>PlanId</c>）の計算には入らない（配列の合計件数は Summary と変更セットの件数に常に残る）。
    /// 識別情報（OperationId・StartedAtUtc など）は <see cref="Begin"/> が入れる。呼び出し側（ファサード）が
    /// 実行の開始時刻などを持つ場合は、変換後に上書きしてよい。
    /// </summary>
    internal static partial class AutomationResultConverter
    {
        /// <summary>配列を切り詰めない <c>detailLimit</c>。</summary>
        internal const int NoLimit = int.MaxValue;

        /// <summary>GUID からアセットパスを引く関数。AssetDatabase への依存をここに閉じ、テストでは差し替える。</summary>
        internal static Func<string, string> s_guidToPath = AssetDatabase.GUIDToAssetPath;

        // パッケージ版・PID は 1 回の Editor セッションの間は変わらないので、初回だけ求めてキャッシュする。
        private static string s_packageVersion;
        private static int s_editorPid;

        // ---------------------------------------------------------------------------------
        // 識別情報と共通の組み立て
        // ---------------------------------------------------------------------------------

        /// <summary>識別情報（スキーマ版・パッケージ版・操作名・OperationId・開始時刻・PID）を入れた空の結果を作る。</summary>
        internal static AddressTellerOperationResult Begin(string operation)
        {
            s_packageVersion ??= AddressTellerSnapshotService.GetPackageVersion();

            return new AddressTellerOperationResult
            {
                PackageVersion = s_packageVersion,
                Operation = operation,
                OperationId = Guid.NewGuid().ToString("N"),
                StartedAtUtc = NowUtc(),
                EditorPid = EditorPid,
            };
        }

        /// <summary>この Editor のプロセス ID。</summary>
        internal static int EditorPid
        {
            get
            {
                if (s_editorPid == 0) s_editorPid = Process.GetCurrentProcess().Id;
                return s_editorPid;
            }
        }

        /// <summary>終了時刻を入れる。</summary>
        internal static AddressTellerOperationResult Finish(AddressTellerOperationResult result)
        {
            result.FinishedAtUtc = NowUtc();
            return result;
        }

        /// <summary>何も書かずに前提違反で止めた結果にする（<see cref="AddressTellerOutcomes.Refused"/>）。</summary>
        internal static AddressTellerOperationResult Refuse(AddressTellerOperationResult result, string reason, string message)
        {
            result.Outcome = AddressTellerOutcomes.Refused;
            result.RefusalReason = reason;
            result.Message = message ?? string.Empty;
            result.Summary.Text = $"{result.Operation} was refused ({reason}): {result.Message}";
            return Finish(result);
        }

        /// <summary>
        /// 設定ゲートの失敗で止めた結果にする。ラベル台帳の失敗は <see cref="AddressTellerRefusalReasons.LedgerLoadFailed"/>、
        /// それ以外（設定ファイル。内訳が無いときも）は <see cref="AddressTellerRefusalReasons.SettingsLoadFailed"/>。
        /// Message にはゲートが返した失敗理由を入れる。
        /// </summary>
        internal static AddressTellerOperationResult RefuseSettingsGate(AddressTellerOperationResult result, SettingsGateFailure gate)
        {
            var reason = gate != null && gate.IsLedger ? AddressTellerRefusalReasons.LedgerLoadFailed : AddressTellerRefusalReasons.SettingsLoadFailed;
            var message = gate != null && !string.IsNullOrEmpty(gate.Error)
                ? gate.Error
                : (reason == AddressTellerRefusalReasons.LedgerLoadFailed
                    ? "The AddressTeller label ledger could not be loaded."
                    : "The AddressTeller settings file could not be loaded.");
            return Refuse(result, reason, message);
        }

        /// <summary>操作を始める前に前提違反で止めた結果を、変換元なしで作る（Play 中・コンパイル中など、ファサードが判定する理由用）。</summary>
        internal static AddressTellerOperationResult Refused(string operation, string reason, string message)
            => Refuse(Begin(operation), reason, message);

        /// <summary>例外・キャンセルなどで終わった結果にする（<see cref="AddressTellerOutcomes.Failed"/>）。</summary>
        internal static AddressTellerOperationResult Fail(AddressTellerOperationResult result, string message)
        {
            result.Outcome = AddressTellerOutcomes.Failed;
            result.Message = message ?? string.Empty;
            result.Summary.Text = $"{result.Operation} failed: {result.Message}";
            return Finish(result);
        }

        /// <summary>表示用の件数上限を正規化する（負は 0 として扱う）。</summary>
        internal static int NormalizeLimit(int detailLimit) => Math.Max(0, detailLimit);

        /// <summary>現在時刻（UTC、ISO 8601）。ファサードが呼び出しの開始時刻を取るときにも使う。</summary>
        internal static string NowUtc() => DateTime.UtcNow.ToString("o");

        // ---------------------------------------------------------------------------------
        // 部品への変換（切り詰めはここで行う）
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// 差分を変更セットにする。件数は全件、<see cref="AddressTellerChangeSet.Entries"/> は Removed → Changed → Added の順に GUID の
        /// Ordinal 昇順で並べて <paramref name="limit"/> 件までにする（切り詰めると結果の <c>Truncated</c> を立てる）。
        /// アセットパスは残した分だけ引く（全件に AssetDatabase を呼ばない）。
        /// </summary>
        /// <param name="overrides">GUID ごとのパスとヒントの上書き。null なら <see cref="s_guidToPath"/> で引く。</param>
        internal static AddressTellerChangeSet ToChangeSet(
            SnapshotDiff diff,
            int limit,
            AddressTellerOperationResult result,
            IReadOnlyDictionary<string, (string Path, string Note)> overrides = null)
        {
            var set = new AddressTellerChangeSet();
            if (diff == null) return set;

            set.AddedCount = diff.Added.Count;
            set.RemovedCount = diff.Removed.Count;
            set.ChangedCount = diff.Changed.Count;

            var rows = new List<(int Rank, string Guid, string Type, SnapshotEntry Before, SnapshotEntry After)>();
            rows.AddRange(diff.Removed.Select(e => (0, e.Guid ?? string.Empty, "Removed", e, (SnapshotEntry)null)));
            rows.AddRange(diff.Changed.Select(c => (1, c.After.Guid ?? string.Empty, "Changed", c.Before, c.After)));
            rows.AddRange(diff.Added.Select(e => (2, e.Guid ?? string.Empty, "Added", (SnapshotEntry)null, e)));

            var ordered = rows
                .OrderBy(r => r.Rank)
                .ThenBy(r => r.Guid, StringComparer.Ordinal)
                .ToList();
            if (ordered.Count > limit)
            {
                result.Truncated = true;
                ordered = ordered.Take(limit).ToList();
            }

            foreach (var row in ordered)
            {
                var path = string.Empty;
                var note = string.Empty;
                if (overrides != null && overrides.TryGetValue(row.Guid, out var over))
                {
                    path = over.Path ?? string.Empty;
                    note = over.Note ?? string.Empty;
                }
                else if (row.Guid.Length > 0)
                {
                    path = s_guidToPath(row.Guid) ?? string.Empty;
                }

                set.Entries.Add(new AddressTellerEntryChange
                {
                    Guid = row.Guid,
                    Path = path,
                    ChangeType = row.Type,
                    Before = ToState(row.Before),
                    After = ToState(row.After),
                    Note = note,
                });
            }

            return set;
        }

        private static AddressTellerEntryState ToState(SnapshotEntry entry)
        {
            if (entry == null) return new AddressTellerEntryState();

            return new AddressTellerEntryState
            {
                Address = entry.Address ?? string.Empty,
                GroupName = entry.GroupName ?? string.Empty,
                Labels = (entry.Labels ?? new List<string>()).OrderBy(l => l, StringComparer.Ordinal).ToList(),
            };
        }

        /// <summary>
        /// 項目を結果に載せる。Summary には全件数と種別ごとの件数を残し、<see cref="AddressTellerOperationResult.Items"/> は
        /// 種別・Id の Ordinal 順に並べて <paramref name="limit"/> 件までにする。
        /// </summary>
        internal static void SetItems(AddressTellerOperationResult result, IReadOnlyList<AddressTellerResultItem> items, int limit)
        {
            result.Summary.ItemCount = items.Count;
            result.Summary.ItemCounts = items
                .GroupBy(i => i.Kind, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new AddressTellerResultCount { Name = g.Key, Count = g.Count() })
                .ToList();

            var ordered = items
                .OrderBy(i => i.Kind, StringComparer.Ordinal)
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .ThenBy(i => i.Reason, StringComparer.Ordinal)
                .ThenBy(i => i.Name, StringComparer.Ordinal)
                .ToList();
            if (ordered.Count > limit)
            {
                result.Truncated = true;
                ordered = ordered.Take(limit).ToList();
            }

            result.Items = ordered;
        }

        /// <summary>
        /// 検証結果を結果の Issues にする。問題（Ok=false）を先に、パス・状態・メッセージの Ordinal 順に並べ、
        /// 件数（問題と通知）は全件で Summary に残してから <paramref name="limit"/> 件に切り詰める。
        /// </summary>
        internal static void SetIssues(AddressTellerOperationResult result, IReadOnlyList<ValidationResult> issues, int limit)
        {
            issues ??= Array.Empty<ValidationResult>();

            var mapped = issues
                .Select(i => new AddressTellerResultIssue
                {
                    Path = i.Context?.Path ?? string.Empty,
                    Status = i.Status.ToString(),
                    Message = i.Message ?? string.Empty,
                    Blocking = i.IsBlocking,
                    Ok = i.IsOk,
                })
                .OrderBy(i => i.Ok)
                .ThenBy(i => i.Path, StringComparer.Ordinal)
                .ThenBy(i => i.Status, StringComparer.Ordinal)
                .ThenBy(i => i.Message, StringComparer.Ordinal)
                .ToList();

            result.Summary.IssueCount = mapped.Count(i => !i.Ok);
            result.Summary.NoticeCount = mapped.Count - result.Summary.IssueCount;

            if (mapped.Count > limit)
            {
                result.Truncated = true;
                mapped = mapped.Take(limit).ToList();
            }

            result.Issues = mapped;
        }

        /// <summary>スナップショットのファイルを、種別（Manual / Auto / Clear）つきの情報にする。</summary>
        internal static AddressTellerSnapshotInfo ToSnapshotInfo(SnapshotFileInfo info, string snapshotFolderAbsolute)
            => new AddressTellerSnapshotInfo
            {
                Path = info.Path ?? string.Empty,
                FileName = info.FileName ?? string.Empty,
                Kind = SnapshotKindOf(info.Path, snapshotFolderAbsolute),
                CapturedAtIso = info.CapturedAtIso ?? string.Empty,
                Comment = info.Comment ?? string.Empty,
                EntryCount = info.EntryCount,
                LoadError = info.LoadError ?? string.Empty,
            };

        /// <summary>メモリ上のスナップショットと保存先から、スナップショットの情報を作る。</summary>
        internal static AddressTellerSnapshotInfo ToSnapshotInfo(string path, AddressTellerSnapshot snapshot, string kind)
            => new AddressTellerSnapshotInfo
            {
                Path = path ?? string.Empty,
                FileName = string.IsNullOrEmpty(path) ? string.Empty : Path.GetFileName(path),
                Kind = kind,
                CapturedAtIso = snapshot?.CapturedAtIso ?? string.Empty,
                Comment = snapshot?.Comment ?? string.Empty,
                EntryCount = snapshot?.Entries?.Count ?? 0,
                LoadError = string.Empty,
            };

        /// <summary>
        /// スナップショットの種別。SnapshotFolder 直下以下の Auto / Clear サブフォルダなら "Auto" / "Clear"、それ以外は "Manual"。
        /// </summary>
        internal static string SnapshotKindOf(string path, string snapshotFolderAbsolute)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(snapshotFolderAbsolute)) return SnapshotKindManual;

            // 不正な文字を含むパスなどで GetFullPath が投げても、種別の判定のために結果の組み立てを止めない（Manual 扱い）。
            try
            {
                var full = Path.GetFullPath(path);
                if (IsUnder(full, Path.Combine(snapshotFolderAbsolute, AddressTellerAutoSnapshotService.AutoFolderName))) return SnapshotKindAuto;
                if (IsUnder(full, Path.Combine(snapshotFolderAbsolute, AddressTellerClearSnapshotService.ClearFolderName))) return SnapshotKindClear;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException || e is System.Security.SecurityException)
            {
            }
            return SnapshotKindManual;
        }

        internal const string SnapshotKindManual = "Manual";
        internal const string SnapshotKindAuto = "Auto";
        internal const string SnapshotKindClear = "Clear";

        private static bool IsUnder(string fullPath, string folder)
            => fullPath.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 2 つの差分が同じ内容か（Plan と実行後の実測の一致、<see cref="AddressTellerOperationResult.PlannedMatchesActual"/> 用）。
        /// 並び順に依存しない。null は差分なしとして扱う。
        /// </summary>
        internal static bool SameDiff(SnapshotDiff planned, SnapshotDiff applied)
        {
            var a = PlanFingerprint.DiffLines(planned, null).Select(l => l.Key + "\n" + l.Value).OrderBy(s => s, StringComparer.Ordinal);
            var b = PlanFingerprint.DiffLines(applied, null).Select(l => l.Key + "\n" + l.Value).OrderBy(s => s, StringComparer.Ordinal);
            return a.SequenceEqual(b, StringComparer.Ordinal);
        }

        /// <summary>削除されるエントリだけの差分を作る（Clear・Missing 修復の Plan と実測）。</summary>
        private static SnapshotDiff RemovedDiff(IEnumerable<SnapshotEntry> entries)
        {
            var diff = new SnapshotDiff();
            foreach (var entry in entries) diff.AddRemoved(entry);
            return diff;
        }

        private static string Plural(int count, string singular, string plural) => count == 1 ? singular : plural;

        // ---------------------------------------------------------------------------------
        // 読み取り系の操作
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// 読み取り系のプレビュー（PreviewAssets / PreviewGroup / PreviewRule）の結果。Apply した場合の差分を
        /// <see cref="AddressTellerOperationResult.PlannedChanges"/> に載せる。読み取り系は完了すれば <see cref="AddressTellerOutcomes.Executed"/>。
        /// </summary>
        internal static AddressTellerOperationResult FromDryRun(string operation, DryRunResult dryRun, int detailLimit)
        {
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(operation);

            SetIssues(result, dryRun.Issues, limit);
            result.PlannedChanges = ToChangeSet(dryRun.Diff, limit, result);

            SetItems(result, DryRunItems(dryRun), limit);

            var changes = result.PlannedChanges;
            result.Outcome = AddressTellerOutcomes.Executed;
            result.Summary.Text = $"{operation}: {changes.AddedCount} to add, {changes.RemovedCount} to remove, {changes.ChangedCount} to change; "
                + $"{result.Summary.IssueCount} {Plural(result.Summary.IssueCount, "issue", "issues")}.";
            return Finish(result);
        }

        /// <summary>Validate の結果。<paramref name="checkExitCode"/> は <c>CheckCLI</c> と同じ判定の終了コード。</summary>
        internal static AddressTellerOperationResult FromValidation(string operation, IReadOnlyList<ValidationResult> issues, int checkExitCode, int detailLimit)
        {
            var result = Begin(operation);
            SetIssues(result, issues, NormalizeLimit(detailLimit));

            result.Details.CheckExitCode = checkExitCode;
            result.Outcome = AddressTellerOutcomes.Executed;
            result.Summary.Text = $"{operation}: {result.Summary.IssueCount} {Plural(result.Summary.IssueCount, "issue", "issues")}, "
                + $"{result.Summary.NoticeCount} {Plural(result.Summary.NoticeCount, "notice", "notices")} (check exit code {checkExitCode}).";
            return Finish(result);
        }

        /// <summary>
        /// Validate の結果（dry-run 版）。問題と通知は <paramref name="dryRun"/> の Issues から、作成予定のグループと宣言フォルダ内の
        /// 未登録アセットは Items（GroupToCreate / UnmatchedAsset）に、ルールを適用したときの変更は PlannedChanges に載せる。
        /// <c>CheckCLI</c> と同じ dry-run の結果を使うので、<paramref name="checkExitCode"/>（<c>CheckCLI</c> と同じ判定）と食い違わない
        /// （終了コード 1 の「ルールを適用すると Addressables が変わる」の中身が PlannedChanges）。
        /// </summary>
        internal static AddressTellerOperationResult FromValidation(string operation, DryRunResult dryRun, int checkExitCode, int detailLimit)
        {
            var limit = NormalizeLimit(detailLimit);
            var result = FromValidation(operation, dryRun.Issues, checkExitCode, limit);

            result.PlannedChanges = ToChangeSet(dryRun.Diff, limit, result);
            SetItems(result, DryRunItems(dryRun), limit);
            return result;
        }

        /// <summary>dry-run の結果のうち、変更でも問題でもない項目（作成予定のグループ、宣言フォルダ内の未登録アセット）。</summary>
        private static List<AddressTellerResultItem> DryRunItems(DryRunResult dryRun)
        {
            var items = new List<AddressTellerResultItem>();
            items.AddRange((dryRun.GroupsToCreate ?? Array.Empty<string>()).Select(GroupToCreateItem));
            items.AddRange((dryRun.UnmatchedInDeclaredFolders ?? Array.Empty<string>()).Select(UnmatchedAssetItem));
            return items;
        }

        /// <summary>宣言フォルダの下にあるのにどのルールにもマッチしなかったアセット（ListUnmatchedAssets）の結果。</summary>
        internal static AddressTellerOperationResult FromUnmatchedPaths(string operation, IReadOnlyList<string> paths, int detailLimit)
        {
            var result = Begin(operation);
            SetItems(result, (paths ?? Array.Empty<string>()).Select(UnmatchedAssetItem).ToList(), NormalizeLimit(detailLimit));

            result.Outcome = AddressTellerOutcomes.Executed;
            result.Summary.Text = $"{operation}: {result.Summary.ItemCount} unmatched {Plural(result.Summary.ItemCount, "asset", "assets")}.";
            return Finish(result);
        }

        /// <summary>
        /// 2 つのスナップショットの比較（CompareSnapshots / CompareSnapshotWithCurrent）の結果。
        /// 最初の状態から 2 番目の状態へ移るための差分を <see cref="AddressTellerOperationResult.PlannedChanges"/> に載せる。
        /// </summary>
        internal static AddressTellerOperationResult FromSnapshotDiff(string operation, SnapshotDiff diff, IReadOnlyList<AddressTellerSnapshotInfo> compared, int detailLimit)
        {
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(operation);
            result.PlannedChanges = ToChangeSet(diff, limit, result);
            result.Snapshots = (compared ?? Array.Empty<AddressTellerSnapshotInfo>()).ToList();
            result.Summary.ItemCount = result.Snapshots.Count;

            var changes = result.PlannedChanges;
            result.Outcome = AddressTellerOutcomes.Executed;
            result.Summary.Text = $"{operation}: {changes.AddedCount} added, {changes.RemovedCount} removed, {changes.ChangedCount} changed.";
            return Finish(result);
        }

        /// <summary>スナップショットの一覧（ListSnapshots）の結果。新しい順に並べ、<paramref name="detailLimit"/> 件までにする。</summary>
        internal static AddressTellerOperationResult FromSnapshotList(string operation, IReadOnlyList<SnapshotFileInfo> files, string snapshotFolderAbsolute, int detailLimit)
        {
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(operation);

            var sorted = SnapshotFileCatalog.SortByCapturedDesc(files ?? Array.Empty<SnapshotFileInfo>());
            var all = sorted.Select(f => ToSnapshotInfo(f, snapshotFolderAbsolute)).ToList();
            if (all.Count > limit)
            {
                result.Truncated = true;
                all = all.Take(limit).ToList();
            }

            result.Snapshots = all;
            result.Outcome = AddressTellerOutcomes.Executed;
            result.Summary.ItemCount = sorted.Count;
            result.Summary.Text = $"{operation}: {sorted.Count} {Plural(sorted.Count, "snapshot", "snapshots")}.";
            return Finish(result);
        }

        /// <summary>Explain の結果。アセットは <paramref name="detailLimit"/> 件までにする。</summary>
        internal static AddressTellerOperationResult FromExplainReport(string operation, AddressTellerExplainReport report, int detailLimit)
        {
            var limit = NormalizeLimit(detailLimit);
            var result = Begin(operation);

            var assets = report?.Assets ?? new List<AddressTellerExplainAsset>();
            // JsonUtility で読んだ Assets は null にならないが、手で組んだレポートでは null がありうる。
            var total = assets.Count;
            if (assets.Count > limit)
            {
                result.Truncated = true;
                assets = assets.Take(limit).ToList();
            }

            result.ExplainAssets = assets.ToList();
            result.Outcome = AddressTellerOutcomes.Executed;
            result.Summary.ItemCount = total;
            result.Summary.Text = $"{operation}: {result.Summary.ItemCount} {Plural(result.Summary.ItemCount, "asset", "assets")} explained.";
            return Finish(result);
        }

        // ---------------------------------------------------------------------------------
        // 項目の種別（Kind）ごとの組み立て
        // ---------------------------------------------------------------------------------

        private static AddressTellerResultItem GroupToCreateItem(string groupName)
            => new AddressTellerResultItem { Kind = "GroupToCreate", Id = groupName ?? string.Empty, GroupName = groupName ?? string.Empty };

        private static AddressTellerResultItem UnmatchedAssetItem(string path)
            => new AddressTellerResultItem { Kind = "UnmatchedAsset", Id = path ?? string.Empty, Path = path ?? string.Empty };
    }
}
