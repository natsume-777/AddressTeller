using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 開発時専用の包含フィルタ実行。「このルールだけ」「このアセットだけ」「このグループだけ」を
    /// dry-run で確認できるようにする。いずれも <see cref="AddressTellerResultWindow"/> をプレビュー表示のみで開き、
    /// 即時 Apply は行わない。
    /// </summary>
    internal static class AddressTellerScopedPreview
    {
        /// <summary>
        /// 指定した1ルールのみを適用した場合の dry-run プレビューを表示する。
        /// 全アセットを対象とする（無効化中のルールでも、明示的に選択された場合は適用対象に含める）。
        /// </summary>
        public static void RunRulePreview(AddressableAssetSettings settings, AddressRuleBase rule)
        {
            if (!AddressTellerSettings.EnsureLoaded()) return;

            var dryRun = ScopedPreviewComputation.BuildRuleDryRun(settings, rule);

            var title = AddressTellerScopeBuilder.BuildScopeTitle(
                "AddressTeller Preview", $"Rule: {rule.GetType().Name}");
            var notice = AddressTellerScopeBuilder.BuildScopeNotice(isRuleFiltered: true);

            // ルールを絞っているので、絞ったルールにマッチしないだけのアセットを「未登録」として見せない。
            AddressTellerResultWindow.Show(dryRun, title, settings, notice: notice, showUnmatchedTab: false);
        }

        /// <summary>
        /// 選択アセット（フォルダ含む）に対し、有効な全ルールを適用した場合の dry-run プレビューを表示する。
        /// フォルダは配下アセットへ再帰展開する。
        /// </summary>
        public static void RunAssetPreview(AddressableAssetSettings settings, IReadOnlyList<string> selectedPaths)
        {
            if (!AddressTellerSettings.EnsureLoaded()) return;

            var paths = ScopedPreviewComputation.ExpandFoldersInProject(selectedPaths);

            var rules = RuleCollector.CollectEnabledRules();

            var dryRun = AddressTellerSnapshotService.BuildPredictedSnapshot(settings, paths, rules);

            var scopeLabel = paths.Count == 1 ? $"Asset: {paths[0]}" : $"Assets: {paths.Count}";
            var title = AddressTellerScopeBuilder.BuildScopeTitle("AddressTeller Preview", scopeLabel);

            AddressTellerResultWindow.Show(dryRun, title, settings, showUnmatchedTab: false);
        }

        /// <summary>
        /// 指定グループの現メンバー起点で、有効な全ルールを適用した場合の dry-run プレビューを表示する。
        /// グループにフォルダのエントリが含まれる場合も <see cref="AddressTellerScopeBuilder.ExpandFolders"/> で
        /// 配下アセットへ安全に展開する。
        /// </summary>
        public static void RunGroupPreview(AddressableAssetSettings settings, AddressableAssetGroup group)
        {
            if (!AddressTellerSettings.EnsureLoaded()) return;

            var memberPaths = ScopedPreviewComputation.CollectGroupMemberPaths(group, out _);
            var paths = ScopedPreviewComputation.ExpandFoldersInProject(memberPaths);

            var rules = RuleCollector.CollectEnabledRules();

            var dryRun = AddressTellerSnapshotService.BuildPredictedSnapshot(settings, paths, rules);

            var title = AddressTellerScopeBuilder.BuildScopeTitle(
                "AddressTeller Preview", $"Group: {group.Name} (current members)");

            AddressTellerResultWindow.Show(dryRun, title, settings, showUnmatchedTab: false);
        }
    }
}
