using System;
using System.Collections.Generic;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 1アセットに対する Explain の結果。除外対象かどうかと、評価詳細・最終的な検証結果を持つ。
    /// </summary>
    internal sealed class AssetExplanation
    {
        public string AssetPath { get; }

        /// <summary>AssetFilter.ShouldExclude により評価対象外と判定された場合 true。</summary>
        public bool IsExcluded { get; }

        /// <summary>ルールごとの評価詳細。除外時は null。</summary>
        internal RuleExplanation Explanation { get; }

        /// <summary>Apply/Validate と同一ロジックによる結論。除外時は null。</summary>
        public ValidationResult Validation { get; }

        /// <summary>
        /// <see cref="AddressTellerApplier.Validate"/> が確定させた勝者候補。<see cref="Validation"/> の
        /// Status が Ok/GroupWillBeCreated のときのみ意味を持つ（それ以外は既定値のまま）。
        /// AddressTellerExplainWindow が採用アドレス／(adopted) 表示を、独自に勝者を選び直さずここから読む。
        /// </summary>
        internal AddressCandidate Winner { get; }

        internal AssetExplanation(string assetPath, bool isExcluded, RuleExplanation explanation, ValidationResult validation, AddressCandidate winner = default)
        {
            AssetPath = assetPath;
            IsExcluded = isExcluded;
            Explanation = explanation;
            Validation = validation;
            Winner = winner;
        }
    }

    /// <summary>
    /// 指定したアセットについて、どのルールがマッチ／非マッチ／エラーになったかと
    /// 最終的な検証結果（ConflictingAddress, GroupNotFound 等）をまとめて返す。
    /// 書き込みは行わない読み取り専用処理。
    /// </summary>
    internal static class RuleExplainService
    {
        /// <summary>
        /// settings が null の場合はプロジェクトのデフォルト設定を使う。Addressables 未設定の場合は空リストを返す。
        /// </summary>
        public static IReadOnlyList<AssetExplanation> Explain(IReadOnlyList<string> assetPaths, AddressableAssetSettings settings = null)
        {
            return Explain(assetPaths, settings, RuleCollector.CollectEnabledRules());
        }

        /// <summary>
        /// <see cref="Explain(IReadOnlyList{string}, AddressableAssetSettings)"/> に
        /// 評価対象ルールの注入を追加したオーバーロード。リフレクションによるルール収集
        /// （<see cref="RuleCollector.CollectEnabledRules()"/>）を経由せず、呼び出し側が用意した
        /// ルール一覧をそのまま評価に使う（テスト等での利用を想定）。
        /// </summary>
        public static IReadOnlyList<AssetExplanation> Explain(IReadOnlyList<string> assetPaths, AddressableAssetSettings settings, IReadOnlyList<AddressRuleBase> rules)
            => Explain(assetPaths, settings, rules, out _, out _);

        /// <summary>
        /// <see cref="Explain(IReadOnlyList{string}, AddressableAssetSettings, IReadOnlyList{AddressRuleBase})"/> に
        /// <paramref name="configureFailures"/> を追加したオーバーロード。ルールクラスの Configure() が例外を
        /// 送出した場合、そのルールはどのアセットの評価にも一切寄与しない（Details に現れない）ため、
        /// 呼び出し側 UI（Explain ウィンドウ等）が「N 件のルールが構成エラーでスキップされた」ことを
        /// 提示できるよう、失敗一覧を別途返す。
        /// </summary>
        public static IReadOnlyList<AssetExplanation> Explain(IReadOnlyList<string> assetPaths, AddressableAssetSettings settings, IReadOnlyList<AddressRuleBase> rules, out IReadOnlyList<ValidationResult> configureFailures)
            => Explain(assetPaths, settings, rules, out configureFailures, out _);

        /// <summary>
        /// <see cref="Explain(IReadOnlyList{string}, AddressableAssetSettings, IReadOnlyList{AddressRuleBase}, out IReadOnlyList{ValidationResult})"/>
        /// に <paramref name="declaredFolderIssues"/> を追加したオーバーロード。ルールが宣言したフォルダの検査結果
        /// （<see cref="ValidationStatus.DeclaredFolderMissing"/> / <see cref="ValidationStatus.DeclaredFolderCaseMismatch"/>）を、
        /// 呼び出し側 UI がウィンドウ先頭で提示できるよう別途返す（フォルダが無いルールは何にもマッチしないため、
        /// アセットごとの結果には現れない）。
        /// </summary>
        public static IReadOnlyList<AssetExplanation> Explain(IReadOnlyList<string> assetPaths, AddressableAssetSettings settings, IReadOnlyList<AddressRuleBase> rules, out IReadOnlyList<ValidationResult> configureFailures, out IReadOnlyList<ValidationResult> declaredFolderIssues)
        {
            settings ??= AddressableAssetSettingsDefaultObject.Settings;
            if (settings == null)
            {
                configureFailures = Array.Empty<ValidationResult>();
                declaredFolderIssues = Array.Empty<ValidationResult>();
                return Array.Empty<AssetExplanation>();
            }
            rules ??= Array.Empty<AddressRuleBase>();

            var setup = RuleEvaluationPipeline.BuildSetup(settings, rules);
            configureFailures = setup.ConfigureFailures;
            declaredFolderIssues = setup.DeclaredFolderIssues;

            var results = new List<AssetExplanation>(assetPaths.Count);

            foreach (var path in assetPaths)
            {
                if (AssetFilter.ShouldExcludeByPath(path, setup.ConfigFolder))
                {
                    // パス上は除外対象だが、BuildContext が null（GUID/型が取得不能=解決不能パス）の場合は
                    // 旧経路と同じく結果に含めない（「除外」として積まない）。
                    var earlyCtx = RuleEvaluationPipeline.BuildContext(path);
                    if (earlyCtx == null) continue;

                    results.Add(new AssetExplanation(path, isExcluded: true, explanation: null, validation: null));
                    continue;
                }

                var ctx = RuleEvaluationPipeline.BuildContext(path, out var typeUnresolved);
                if (ctx == null)
                {
                    // 型未解決のアセットは評価できないが、無言で落とさず通知を1行の結果として返す
                    // （評価詳細は無いので Explanation は null、Validation に通知を載せる）。
                    if (typeUnresolved != null)
                        results.Add(new AssetExplanation(path, isExcluded: false, explanation: null, validation: typeUnresolved));
                    continue;
                }

                if (AssetFilter.ShouldExclude(ctx, setup.ConfigFolder))
                {
                    results.Add(new AssetExplanation(path, isExcluded: true, explanation: null, validation: null));
                    continue;
                }

                var explanation = RuleEvaluator.Explain(ctx, setup.Entries);
                var validation = AddressTellerApplier.Validate(ctx, explanation.Resolution, setup.ExistingGroupNames, setup.AutoCreateMissingGroups, out var winner, setup.CanCreateGroups);

                results.Add(new AssetExplanation(path, isExcluded: false, explanation, validation, winner));
            }

            return results;
        }
    }
}
