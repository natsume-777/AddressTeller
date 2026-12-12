using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// The entry point for driving AddressTeller from code that runs in the Editor, such as an AI agent or a script.
    /// Every operation returns an <see cref="AddressTellerOperationResult"/> (or, for <see cref="Describe"/> and
    /// <see cref="GetLastResultJson"/>, JSON text) and never throws: a precondition that is not met is reported as
    /// Outcome "Refused" with a RefusalReason (<see cref="AddressTellerRefusalReasons"/>), and an unexpected exception as "Failed".
    /// </summary>
    /// <remarks>
    /// <para>
    /// Start with <see cref="Describe"/>: it lists the operations, their parameters, the vocabulary of Outcome and
    /// RefusalReason with the recommended action for each, the recommended workflow, and the settings that matter.
    /// Call <see cref="RefreshAssetDatabase"/> first so that files changed outside the Editor are imported.
    /// </para>
    /// <para>
    /// The read operations (<see cref="Validate"/>, <see cref="ListUnmatchedAssets"/>, <see cref="PreviewAssets"/>,
    /// <see cref="PreviewGroup"/>, <see cref="PreviewRule"/>, <see cref="Explain"/>, <see cref="ListSnapshots"/>,
    /// <see cref="CompareSnapshots"/>, <see cref="CompareSnapshotWithCurrent"/>) never write. A completed read has Outcome
    /// "Executed", which only means the read finished. They refuse while the Editor is in Play Mode, compiling or importing
    /// assets, while another operation is running, and when the AddressTeller settings (or, for most of them, the Addressables
    /// settings) are not available. They open no dialog, window or progress bar. When the last script compilation failed,
    /// Unity still runs the previous assemblies, so a completed result of an operation that evaluates rules (all of them except
    /// the snapshot operations) carries a caution that the rules may be out of date.
    /// </para>
    /// <para>
    /// All operations must be called on the Editor's main thread. Arrays in a result are cut at <c>detailLimit</c> elements
    /// (<see cref="AddressTellerOperationResult.Truncated"/> is then true); the counts in the summary are always totals.
    /// </para>
    /// </remarks>
    public static partial class AddressTellerAutomation
    {
        // ---------------------------------------------------------------------------------
        // 読み取り系
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Evaluates every enabled rule against every asset in the project and reports the problems and notices, without writing.
        /// It runs the same dry-run as <c>CheckCLI</c>, so <see cref="AddressTellerOperationResult.Details"/>.CheckExitCode is the
        /// exit code <c>CheckCLI</c> would return for the same state: 0 no difference and no problems, 1 the rules would change
        /// Addressables, 2 problems.
        /// </summary>
        /// <param name="failOnUnmatched">
        /// When true, an asset under a folder some rule declared that no rule matched also makes CheckExitCode 2
        /// (the same as the <c>CheckCLI</c> option).
        /// </param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult Validate(bool failOnUnmatched = false, int? detailLimit = null)
            => AutomationGuard.Run(nameof(Validate), AutomationRequirements.RuleEvaluation, ctx =>
            {
                // CheckCLI と同じ計算（全アセット、フルスキャン）。終了コードの判定も同じ関数を使う。
                var dryRun = AddressTellerSnapshotService.BuildPredictedSnapshot(
                    ctx.Settings, AssetDatabase.GetAllAssetPaths(), AutomationGuard.s_collectEnabledRules(), isFullScan: true);
                var exitCode = AddressTellerReportBuilder.DetermineExitCode(dryRun, failOnUnmatched);
                return AutomationResultConverter.FromValidation(nameof(Validate), dryRun, exitCode, Limit(detailLimit));
            });

        /// <summary>
        /// Lists the assets under folders that rules declare but that no rule gave an address or a label. Without writing.
        /// When some rules or declared folders could not be evaluated the list is incomplete; the result says so in
        /// <see cref="AddressTellerOperationResult.Cautions"/>, and <see cref="Validate"/> shows why.
        /// </summary>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult ListUnmatchedAssets(int? detailLimit = null)
            => AutomationGuard.Run(nameof(ListUnmatchedAssets), AutomationRequirements.RuleEvaluation, ctx =>
            {
                // 計算は Show Unmatched Assets メニューと同じ（Validate と同じ評価で未登録アセットだけを集める）。
                var unmatched = new List<string>();
                var issues = AddressTellerService.ValidateAllCollectingUnmatched(ctx.Settings, AutomationGuard.s_collectEnabledRules(), unmatched);

                var result = AutomationResultConverter.FromUnmatchedPaths(nameof(ListUnmatchedAssets), unmatched, Limit(detailLimit));
                if (ScopedPreviewComputation.IsUnmatchedListIncomplete(issues))
                    result.Cautions.Add("The list is incomplete because some rules or declared folders could not be evaluated. Run Validate to see why.");
                return result;
            });

        /// <summary>
        /// Shows what applying all enabled rules would change for the given assets, without writing (a read-only preview;
        /// it returns no PlanId). The changes are in <see cref="AddressTellerOperationResult.PlannedChanges"/>.
        /// </summary>
        /// <param name="paths">
        /// Asset paths under Assets/ or Packages/, with '/' separators. A folder is expanded to the assets below it.
        /// Every path must exist in the AssetDatabase; a path that does not is refused with <c>PathOutOfScope</c>.
        /// </param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult PreviewAssets(IReadOnlyList<string> paths, int? detailLimit = null)
            => AutomationGuard.Run(nameof(PreviewAssets), AutomationRequirements.RuleEvaluation, ctx =>
            {
                if (!AutomationPaths.TryNormalizeAssetPaths(paths, out var normalized, out var error))
                    return AutomationResultConverter.Refused(nameof(PreviewAssets), AddressTellerRefusalReasons.PathOutOfScope, error);

                var dryRun = AddressTellerSnapshotService.BuildPredictedSnapshot(
                    ctx.Settings, ScopedPreviewComputation.ExpandFoldersInProject(normalized), AutomationGuard.s_collectEnabledRules());
                return AutomationResultConverter.FromDryRun(nameof(PreviewAssets), ScopedPreview(dryRun), Limit(detailLimit));
            });

        /// <summary>
        /// Shows what applying all enabled rules would change for the current members of one Addressables group, without
        /// writing (a read-only preview; it returns no PlanId). A folder entry in the group is expanded to the assets below it.
        /// </summary>
        /// <param name="groupName">Name of an existing Addressables group. An unknown name is refused with <c>InvalidArgument</c>.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult PreviewGroup(string groupName, int? detailLimit = null)
            => AutomationGuard.Run(nameof(PreviewGroup), AutomationRequirements.RuleEvaluation, ctx =>
            {
                var group = string.IsNullOrEmpty(groupName) ? null : ctx.Settings.FindGroup(groupName);
                if (group == null)
                    return AutomationResultConverter.Refused(nameof(PreviewGroup), AddressTellerRefusalReasons.InvalidArgument,
                        $"The Addressables group '{groupName}' does not exist.");

                // メニューのグループ指定プレビューと同じパスの組み立て（パスが引けないメンバーは外れるので、件数を知らせる）。
                var memberPaths = ScopedPreviewComputation.CollectGroupMemberPaths(group, out var unresolvedCount);

                var dryRun = AddressTellerSnapshotService.BuildPredictedSnapshot(
                    ctx.Settings, ScopedPreviewComputation.ExpandFoldersInProject(memberPaths), AutomationGuard.s_collectEnabledRules());
                var result = AutomationResultConverter.FromDryRun(nameof(PreviewGroup), ScopedPreview(dryRun), Limit(detailLimit));
                if (unresolvedCount > 0)
                    result.Cautions.Add($"{unresolvedCount} member(s) of the group could not be resolved to an asset path (not imported yet, or the asset was deleted) and were left out of the preview. "
                        + "Call RefreshAssetDatabase and retry; Validate lists entries whose assets are missing.");
                return result;
            });

        /// <summary>
        /// Shows what applying only one rule class would change across the project, without writing (a read-only preview;
        /// it returns no PlanId). A rule that is disabled in the project settings is previewed anyway, with a caution.
        /// Removals that other rules' entries would cause are not predicted, because only this rule is evaluated.
        /// </summary>
        /// <param name="ruleClassName">Full name (<see cref="Type.FullName"/>) of a rule class. An unknown name is refused with <c>InvalidArgument</c>.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult PreviewRule(string ruleClassName, int? detailLimit = null)
            => AutomationGuard.Run(nameof(PreviewRule), AutomationRequirements.RuleEvaluation, ctx =>
            {
                var allRules = AutomationGuard.s_collectAllRules();
                var rule = string.IsNullOrEmpty(ruleClassName)
                    ? null
                    : allRules.FirstOrDefault(r => string.Equals(r.GetType().FullName, ruleClassName, StringComparison.Ordinal));
                if (rule == null)
                {
                    var known = allRules.Select(r => r.GetType().FullName).OrderBy(n => n, StringComparer.Ordinal).Take(20).ToList();
                    return AutomationResultConverter.Refused(nameof(PreviewRule), AddressTellerRefusalReasons.InvalidArgument,
                        $"The rule class '{ruleClassName}' does not exist. Use the full name of a rule class"
                        + (known.Count > 0 ? $", for example: {string.Join(", ", known)}." : "."));
                }

                // メニューの「このルールだけプレビュー」と同じ計算（無効なルールも、明示した場合は対象に含める）。
                var dryRun = ScopedPreviewComputation.BuildRuleDryRun(ctx.Settings, rule);

                var result = AutomationResultConverter.FromDryRun(nameof(PreviewRule), ScopedPreview(dryRun), Limit(detailLimit));
                result.Cautions.Add(ScopedPreviewComputation.RuleFilterNotice);
                if (!AddressTellerSettings.IsRuleEnabled(ruleClassName))
                    result.Cautions.Add("This rule is disabled in the project settings, so applying would not run it. It is previewed because it was named explicitly.");
                return result;
            });

        /// <summary>
        /// Explains, for each given asset, which rules matched or did not and why, and the final verdict
        /// (the same computation as the Explain window), without writing. The assets are in
        /// <see cref="AddressTellerOperationResult.ExplainAssets"/>; rule configuration failures and declared-folder problems are in
        /// <see cref="AddressTellerOperationResult.Issues"/>.
        /// </summary>
        /// <param name="paths">
        /// Asset paths under Assets/ or Packages/, with '/' separators. A folder is not expanded: it is explained as one asset
        /// itself, and the assets below it are not. Pass the assets themselves to explain them.
        /// Every path must exist in the AssetDatabase; a path that does not is refused with <c>PathOutOfScope</c>.
        /// </param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult Explain(IReadOnlyList<string> paths, int? detailLimit = null)
            => AutomationGuard.Run(nameof(Explain), AutomationRequirements.RuleEvaluation, ctx =>
            {
                if (!AutomationPaths.TryNormalizeAssetPaths(paths, out var normalized, out var error))
                    return AutomationResultConverter.Refused(nameof(Explain), AddressTellerRefusalReasons.PathOutOfScope, error);

                var explanations = RuleExplainService.Explain(
                    normalized, ctx.Settings, AutomationGuard.s_collectEnabledRules(), out var configureFailures, out var declaredFolderIssues);
                var limit = Limit(detailLimit);

                var result = AutomationResultConverter.FromExplainReport(nameof(Explain), AddressTellerExplainReportBuilder.Build(explanations), limit);
                AutomationResultConverter.SetIssues(result, configureFailures.Concat(declaredFolderIssues).ToList(), limit);
                return result;
            });

        /// <summary>
        /// Lists the snapshot files under the snapshot folder, newest first. Each entry's Kind is "Manual" (saved by hand),
        /// "Auto" (taken automatically before an apply) or "Clear" (taken before a clear). A file that cannot be read is
        /// listed with its LoadError. Only files that follow the snapshot file naming rule (<c>AddressTellerSnapshot_*.json</c>)
        /// are listed, so every listed path is accepted by <see cref="CompareSnapshots"/> and <see cref="CompareSnapshotWithCurrent"/>.
        /// Without writing.
        /// </summary>
        /// <param name="includeAuto">When false, the automatic snapshots under <c>SnapshotFolder/Auto</c> are left out.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult ListSnapshots(bool includeAuto = true, int? detailLimit = null)
            => AutomationGuard.Run(nameof(ListSnapshots), AutomationRequirements.Settings, ctx =>
            {
                var folder = AddressTellerSettings.GetSnapshotFolderAbsolutePath();

                // メニューの一覧（*.json すべて）と違い、Compare が受け付ける命名規則のファイルだけを返す。
                // 返したパスが Compare に拒否されないようにするため。
                var files = SnapshotFileCatalog.Collect(folder, includeAuto)
                    .Where(f => AutomationPaths.IsSnapshotFileName(f.FileName))
                    .ToList();
                return AutomationResultConverter.FromSnapshotList(nameof(ListSnapshots), files, folder, Limit(detailLimit));
            });

        /// <summary>
        /// Compares two snapshot files. <see cref="AddressTellerOperationResult.PlannedChanges"/> is the change from the first
        /// snapshot to the second; <see cref="AddressTellerOperationResult.Snapshots"/> lists them in that order. Without writing.
        /// </summary>
        /// <param name="beforePath">Absolute path of the earlier snapshot, as returned by <see cref="ListSnapshots"/>. It must be inside the snapshot folder and follow the snapshot file naming rule, otherwise it is refused with <c>PathOutOfScope</c>.</param>
        /// <param name="afterPath">Absolute path of the later snapshot, with the same rules as <paramref name="beforePath"/>.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult CompareSnapshots(string beforePath, string afterPath, int? detailLimit = null)
            => AutomationGuard.Run(nameof(CompareSnapshots), AutomationRequirements.Settings, ctx =>
            {
                var folder = AddressTellerSettings.GetSnapshotFolderAbsolutePath();

                if (!AutomationPaths.TryResolveSnapshotPath(beforePath, folder, out var beforeFull, out var beforeScopeError))
                    return AutomationResultConverter.Refused(nameof(CompareSnapshots), AddressTellerRefusalReasons.PathOutOfScope, beforeScopeError);
                if (!AutomationPaths.TryResolveSnapshotPath(afterPath, folder, out var afterFull, out var afterScopeError))
                    return AutomationResultConverter.Refused(nameof(CompareSnapshots), AddressTellerRefusalReasons.PathOutOfScope, afterScopeError);

                if (!AddressTellerSnapshotService.LoadFromFile(beforeFull, out var before, out var beforeError))
                    return AutomationResultConverter.Refused(nameof(CompareSnapshots), AddressTellerRefusalReasons.SnapshotLoadFailed, beforeError);
                if (!AddressTellerSnapshotService.LoadFromFile(afterFull, out var after, out var afterError))
                    return AutomationResultConverter.Refused(nameof(CompareSnapshots), AddressTellerRefusalReasons.SnapshotLoadFailed, afterError);

                var compared = new[]
                {
                    AutomationResultConverter.ToSnapshotInfo(beforeFull, before, AutomationResultConverter.SnapshotKindOf(beforeFull, folder)),
                    AutomationResultConverter.ToSnapshotInfo(afterFull, after, AutomationResultConverter.SnapshotKindOf(afterFull, folder)),
                };
                return AutomationResultConverter.FromSnapshotDiff(
                    nameof(CompareSnapshots), AddressTellerSnapshotService.Diff(before, after), compared, Limit(detailLimit));
            });

        /// <summary>
        /// Compares a snapshot file with the current Addressables state. <see cref="AddressTellerOperationResult.PlannedChanges"/>
        /// is the change from the snapshot to the current state; <see cref="AddressTellerOperationResult.Snapshots"/> holds the
        /// snapshot. If an asset has an entry in two or more groups at once, the comparison is refused with
        /// <c>DuplicateAssetEntry</c>, because the current state would not be reliable. Without writing.
        /// </summary>
        /// <param name="snapshotPath">Absolute path of the snapshot, as returned by <see cref="ListSnapshots"/>. It must be inside the snapshot folder and follow the snapshot file naming rule, otherwise it is refused with <c>PathOutOfScope</c>.</param>
        /// <param name="detailLimit">Maximum number of elements per detail array. <c>null</c> uses <see cref="AddressTellerOperationResult.DefaultDetailLimit"/>.</param>
        public static AddressTellerOperationResult CompareSnapshotWithCurrent(string snapshotPath, int? detailLimit = null)
            => AutomationGuard.Run(nameof(CompareSnapshotWithCurrent), AutomationRequirements.Addressables, ctx =>
            {
                var folder = AddressTellerSettings.GetSnapshotFolderAbsolutePath();

                if (!AutomationPaths.TryResolveSnapshotPath(snapshotPath, folder, out var full, out var scopeError))
                    return AutomationResultConverter.Refused(nameof(CompareSnapshotWithCurrent), AddressTellerRefusalReasons.PathOutOfScope, scopeError);
                if (!AddressTellerSnapshotService.LoadFromFile(full, out var before, out var loadError))
                    return AutomationResultConverter.Refused(nameof(CompareSnapshotWithCurrent), AddressTellerRefusalReasons.SnapshotLoadFailed, loadError);

                var limit = Limit(detailLimit);
                var duplicates = DuplicateAssetEntryDetector.Detect(ctx.Settings);
                if (duplicates.Count > 0)
                {
                    var refused = AutomationResultConverter.Begin(nameof(CompareSnapshotWithCurrent));
                    AutomationResultConverter.SetIssues(refused, duplicates, limit);
                    return AutomationResultConverter.Refuse(refused, AddressTellerRefusalReasons.DuplicateAssetEntry,
                        "The same asset has an entry in two or more Addressables groups at once.");
                }

                var current = AddressTellerSnapshotService.Capture(ctx.Settings);
                var compared = new[]
                {
                    AutomationResultConverter.ToSnapshotInfo(full, before, AutomationResultConverter.SnapshotKindOf(full, folder)),
                };
                return AutomationResultConverter.FromSnapshotDiff(
                    nameof(CompareSnapshotWithCurrent), AddressTellerSnapshotService.Diff(before, current), compared, limit);
            });

        // ---------------------------------------------------------------------------------
        // 共通の補助
        // ---------------------------------------------------------------------------------

        /// <summary>表示用の件数上限。null は既定値。</summary>
        private static int Limit(int? detailLimit) => detailLimit ?? AddressTellerOperationResult.DefaultDetailLimit;

        /// <summary>
        /// 範囲を絞ったプレビューの結果から、宣言フォルダ内の未登録アセットを外す。絞った範囲では「どのルールにもマッチしない」を
        /// 未登録と言い切れないので、メニューのプレビューも未登録のタブを出さない。
        /// </summary>
        private static DryRunResult ScopedPreview(DryRunResult dryRun)
            => new DryRunResult(dryRun.Diff, dryRun.Issues, dryRun.GroupsToCreate, dryRun.After, null, dryRun.Overlaps);
    }
}
