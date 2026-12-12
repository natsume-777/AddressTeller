using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 範囲指定のプレビュー（アセット・グループ・ルール）と未登録アセット一覧の計算のうち、メニュー（EntryPoints）と
    /// 自動化 API（Application）が共有する部分。層の依存は EntryPoints → Application なので、共有する計算は
    /// ここ（Application）に置き、どちらからも呼ぶ。ここを変えると両方の結果が同時に変わる。
    /// </summary>
    internal static class ScopedPreviewComputation
    {
        /// <summary>ルールを絞ったプレビューに添える注意文。</summary>
        internal const string RuleFilterNotice =
            "Rule filtering is active; entry removal predictions for entries under other rules are not shown. " +
            "Use Apply All / Validate to see the final result across all rules.";

        /// <summary>
        /// 選択パス群を展開する。フォルダは <paramref name="findAssetsUnderFolder"/> で配下アセットに再帰展開し、
        /// ファイルはそのまま含める。フォルダ自身のパスも含める（Apply All の評価対象と揃えるため。
        /// Apply All は AssetDatabase.GetAllAssetPaths() が返すフォルダも評価対象に含んでおり、
        /// IncludeFolders() を宣言したルールはフォルダ自体にマッチしうる）。結果は重複排除し、
        /// Ordinal 順で決定的にソートして返す。
        /// </summary>
        /// <param name="selectedPaths">選択された資産パス（フォルダ・ファイル混在可）。</param>
        /// <param name="isFolder">パスがフォルダかどうかを判定する関数。</param>
        /// <param name="findAssetsUnderFolder">フォルダ配下の全アセットパスを返す関数。</param>
        internal static IReadOnlyList<string> ExpandFolders(
            IEnumerable<string> selectedPaths,
            Func<string, bool> isFolder,
            Func<string, IEnumerable<string>> findAssetsUnderFolder)
        {
            var expanded = new HashSet<string>(StringComparer.Ordinal);

            foreach (var path in selectedPaths ?? Array.Empty<string>())
            {
                if (string.IsNullOrEmpty(path)) continue;

                if (isFolder(path))
                {
                    expanded.Add(path);

                    foreach (var assetPath in findAssetsUnderFolder(path) ?? Array.Empty<string>())
                    {
                        if (!string.IsNullOrEmpty(assetPath))
                            expanded.Add(assetPath);
                    }
                }
                else
                {
                    expanded.Add(path);
                }
            }

            return expanded.OrderBy(p => p, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// 選択パスのフォルダを配下のアセットへ展開する（フォルダ自身も含む、重複排除、Ordinal 順）。
        /// </summary>
        internal static IReadOnlyList<string> ExpandFoldersInProject(IEnumerable<string> paths)
            => ExpandFolders(
                paths,
                AssetDatabase.IsValidFolder,
                folder => AssetDatabase.FindAssets("", new[] { folder })
                    .Select(AssetDatabase.GUIDToAssetPath));

        /// <summary>
        /// グループの現メンバーのアセットパス。GUID からパスが引けないメンバー（取り込み前・削除済みなど）は
        /// 評価できないので外し、外した件数を <paramref name="unresolvedCount"/> に返す。
        /// </summary>
        internal static List<string> CollectGroupMemberPaths(AddressableAssetGroup group, out int unresolvedCount)
        {
            var all = group.entries
                .Select(e => AssetDatabase.GUIDToAssetPath(e.guid))
                .ToList();
            var resolved = all.Where(p => !string.IsNullOrEmpty(p)).ToList();
            unresolvedCount = all.Count - resolved.Count;
            return resolved;
        }

        /// <summary>
        /// 指定した1ルールだけを全アセットへ適用した場合の dry-run（無効化中のルールでも、明示した場合は対象に含める）。
        /// </summary>
        internal static DryRunResult BuildRuleDryRun(AddressableAssetSettings settings, AddressRuleBase rule)
            => AddressTellerSnapshotService.BuildPredictedSnapshot(settings, AssetDatabase.GetAllAssetPaths(), new[] { rule });

        /// <summary>
        /// 未登録アセットの一覧が不完全か。評価が行われない（DuplicateAssetEntry / SettingsUnavailable）、宣言が抜ける
        /// （RuleConfigureFailed）、配下を数えない（DeclaredFolderMissing）ときは、0 件と言い切れない。
        /// </summary>
        internal static bool IsUnmatchedListIncomplete(IReadOnlyList<ValidationResult> issues)
            => issues.Any(i => i.Status == ValidationStatus.DuplicateAssetEntry
                || i.Status == ValidationStatus.SettingsUnavailable
                || i.Status == ValidationStatus.RuleConfigureFailed
                || i.Status == ValidationStatus.DeclaredFolderMissing);
    }
}
