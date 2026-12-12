using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>操作を始める前に満たしておくべき前提（Editor の状態に加えて必要なもの）。</summary>
    [Flags]
    internal enum AutomationRequirements
    {
        /// <summary>Editor の状態（Play 中・コンパイル中・インポート中・再入）だけを確かめる。</summary>
        None = 0,

        /// <summary>AddressTeller の設定ファイルとラベル台帳が読めること。</summary>
        Settings = 1,

        /// <summary>Addressables の設定が存在すること（<see cref="Settings"/> も含む）。</summary>
        Addressables = 2 | Settings,

        /// <summary>
        /// ルール（利用者のコード）を評価する操作。スクリプトのコンパイルが失敗したままなら、評価に使ったルールが
        /// 古いアセンブリのものでありうるので、結果に注意を付ける。評価しない操作（スナップショットの一覧・比較、Refresh）には付けない。
        /// </summary>
        EvaluatesRules = 4,

        /// <summary>ルールを評価する操作の前提（Addressables の設定が要り、ルールを評価する）。</summary>
        RuleEvaluation = Addressables | EvaluatesRules,
    }

    /// <summary>ガードを通った操作の本体に渡す、前提の確認で得た値。</summary>
    internal sealed class AutomationContext
    {
        internal AutomationContext(AddressableAssetSettings settings) => Settings = settings;

        /// <summary><see cref="AutomationRequirements.Addressables"/> を要求した操作でだけ非 null。</summary>
        public AddressableAssetSettings Settings { get; }
    }

    /// <summary>
    /// ファサードの各操作に共通する前提の確認・再入の防止・例外の変換。前提違反は <see cref="AddressTellerOutcomes.Refused"/>、
    /// 操作本体の例外は <see cref="AddressTellerOutcomes.Failed"/> にして、どちらも呼び出し側へ例外を投げない。
    /// ダイアログ・ウィンドウ・進捗バーは開かない。Editor の状態を見る関数と、Addressables 設定・ルールの取得は
    /// 注入できる（テストで実際の Editor の状態に左右されないため。差し替えたら TearDown で必ず既定値へ戻すこと）。
    /// </summary>
    internal static class AutomationGuard
    {
        /// <summary>Play 中（または Play の開始・終了へ移る途中）か。</summary>
        internal static Func<bool> s_isPlaying = () => EditorApplication.isPlayingOrWillChangePlaymode;

        /// <summary>スクリプトのコンパイル中か。</summary>
        internal static Func<bool> s_isCompiling = AssetDatabaseRefreshGate.DefaultIsCompiling;

        /// <summary>AssetDatabase のインポート・更新中か。</summary>
        internal static Func<bool> s_isUpdating = () => EditorApplication.isUpdating;

        /// <summary>
        /// 直近のスクリプトのコンパイルが失敗したままか。失敗した間は Unity が古いアセンブリを使い続けるので、
        /// ルール（利用者のコード）が今のファイルの内容と食い違っているかもしれない。
        /// </summary>
        internal static Func<bool> s_scriptCompilationFailed = () => EditorUtility.scriptCompilationFailed;

        /// <summary>AssetDatabase の Refresh。</summary>
        internal static Action s_refresh = AssetDatabaseRefreshGate.DefaultRefresh;

        /// <summary>対象の Addressables 設定。無ければ null。</summary>
        internal static Func<AddressableAssetSettings> s_getAddressableSettings = () => AddressableAssetSettingsDefaultObject.Settings;

        /// <summary>有効なルール（プロジェクト設定で無効にされたものを除く）。</summary>
        internal static Func<IReadOnlyList<AddressRuleBase>> s_collectEnabledRules = RuleCollector.CollectEnabledRules;

        /// <summary>無効なものも含めた全ルール。</summary>
        internal static Func<IReadOnlyList<AddressRuleBase>> s_collectAllRules = RuleCollector.CollectRules;

        // ファサードの操作の再入を止める。操作本体の中（ルールの Configure や Where など利用者のコード）から
        // 別の操作が呼ばれても、評価を入れ子で走らせない。Postprocessor と ApplyAll のガードとは別で、
        // ここはファサードの入口だけを守る。
        private static bool s_running;

        /// <summary>いま操作の本体を実行中か（テスト用）。</summary>
        internal static bool IsRunning => s_running;

        /// <summary>
        /// 前提を確かめて <paramref name="body"/> を実行する。前提を満たさなければ本体を呼ばずに Refused の結果を返し、
        /// 本体と前提の確認（注入された関数を含む）が例外を投げたら Failed の結果にする（例外は Console にも出す）。
        /// 開始時刻は呼び出しの入口の時刻にそろえる。本体が Refused と Failed 以外で終わったときは、
        /// <paramref name="requirements"/> に <see cref="AutomationRequirements.EvaluatesRules"/> があり、スクリプトの
        /// コンパイルが失敗したままなら、結果の Cautions に古いルールで評価した可能性を書き足す。
        /// </summary>
        internal static AddressTellerOperationResult Run(
            string operation,
            AutomationRequirements requirements,
            Func<AutomationContext, AddressTellerOperationResult> body)
        {
            string startedAt = null;
            try
            {
                startedAt = AutomationResultConverter.NowUtc();

                var refusal = CheckEditorState(operation);
                AddressableAssetSettings settings = null;

                if (refusal == null && s_running)
                    refusal = AutomationResultConverter.Refused(operation, AddressTellerRefusalReasons.Reentrant,
                        "Another AddressTeller automation operation is already running. Wait and retry.");

                if (refusal == null && (requirements & AutomationRequirements.Settings) != 0)
                {
                    var gate = AddressTellerSettingsAsset.EnsureLoaded();
                    if (!gate.Success)
                        refusal = AutomationResultConverter.RefuseSettingsGate(AutomationResultConverter.Begin(operation), SettingsGateFailure.From(gate));
                }

                if (refusal == null && (requirements & AutomationRequirements.Addressables) == AutomationRequirements.Addressables)
                {
                    settings = s_getAddressableSettings();
                    if (settings == null)
                        refusal = AutomationResultConverter.Refused(operation, AddressTellerRefusalReasons.AddressablesNotConfigured,
                            "AddressableAssetSettings not found. Ask a human to set up Addressables for this project.");
                }

                if (refusal != null)
                {
                    refusal.StartedAtUtc = startedAt;
                    return refusal;
                }

                // 再入のガード。本体が終わったら（例外でも）必ず外す。
                s_running = true;
                try
                {
                    var result = body(new AutomationContext(settings));
                    result.StartedAtUtc = startedAt;
                    if ((requirements & AutomationRequirements.EvaluatesRules) != 0) AddStaleScriptsCaution(result);
                    return result;
                }
                finally
                {
                    s_running = false;
                }
            }
            catch (Exception e)
            {
                // 握りつぶさない: 結果にはメッセージを載せ、スタックトレースは Console に残す。
                // 前提の確認の段階（注入された関数など）で投げた場合もここで Failed にする。
                Debug.LogException(e);
                var failed = AutomationResultConverter.Fail(AutomationResultConverter.Begin(operation), $"{e.GetType().Name}: {e.Message}");
                if (startedAt != null) failed.StartedAtUtc = startedAt;
                return failed;
            }
        }

        /// <summary>
        /// スクリプトのコンパイルが失敗したままのとき、評価に使ったルールが古いアセンブリのものでありうることを Cautions に足す
        /// （呼び出し側が、ルールを評価する操作だけに限る）。Refused と Failed の結果には足さない（評価していない）。
        /// </summary>
        private static void AddStaleScriptsCaution(AddressTellerOperationResult result)
        {
            if (result.Outcome == AddressTellerOutcomes.Refused || result.Outcome == AddressTellerOutcomes.Failed) return;
            if (!s_scriptCompilationFailed()) return;

            result.Cautions.Add("The last script compilation failed, so Unity is still running the previous assemblies. "
                + "The rules used here may be from before the latest edits and may not match the files on disk. "
                + "Ask a human to fix the compile errors before relying on this result.");
        }

        /// <summary>
        /// Editor の状態による前提違反（Play 中・コンパイル中・インポート中）。満たしていれば null。
        /// Refresh のように Addressables 設定を要らない操作も使う。
        /// </summary>
        internal static AddressTellerOperationResult CheckEditorState(string operation)
        {
            if (s_isPlaying())
                return AutomationResultConverter.Refused(operation, AddressTellerRefusalReasons.PlayMode,
                    "The Editor is in Play Mode. Ask a human to stop it.");
            if (s_isCompiling())
                return AutomationResultConverter.Refused(operation, AddressTellerRefusalReasons.Compiling,
                    "The Editor is compiling scripts. Wait for it to finish and retry.");
            if (s_isUpdating())
                return AutomationResultConverter.Refused(operation, AddressTellerRefusalReasons.Updating,
                    "The Editor is importing assets. Wait for it to finish and retry.");
            return null;
        }
    }
}
