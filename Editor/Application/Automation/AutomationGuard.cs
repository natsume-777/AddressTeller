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
        internal AutomationContext(
            AddressableAssetSettings settings,
            string operation = null,
            string operationId = null,
            string startedAtUtc = null,
            string requestedPlanId = null)
        {
            Settings = settings;
            Operation = operation ?? string.Empty;
            OperationId = operationId ?? string.Empty;
            StartedAtUtc = startedAtUtc ?? string.Empty;
            RequestedPlanId = requestedPlanId ?? string.Empty;
        }

        /// <summary><see cref="AutomationRequirements.Addressables"/> を要求した操作でだけ非 null。</summary>
        public AddressableAssetSettings Settings { get; }

        /// <summary>操作名。</summary>
        public string Operation { get; }

        /// <summary>この呼び出しの識別子。結果ファイルの Running と最終結果、ログ行を突き合わせるために、結果に同じ値を入れる。</summary>
        public string OperationId { get; }

        /// <summary>呼び出しの入口の時刻（UTC、ISO 8601）。</summary>
        public string StartedAtUtc { get; }

        /// <summary>呼び出し側が渡した planId。プレビュー・読み取り系は空。</summary>
        public string RequestedPlanId { get; }

        /// <summary>この呼び出しの結果を結果ファイルへ残すか（2 段階操作の実行呼び出し、つまり planId ありだけ）。</summary>
        public bool RecordsResult => !string.IsNullOrEmpty(RequestedPlanId);

        /// <summary>Addressables への書き込みに着手したか（<see cref="MarkWriteStarted"/> が呼ばれた）。</summary>
        public bool WriteStarted { get; private set; }

        /// <summary>書き込みの後に実測できた差分（実行の前後のスナップショットの差）。実測できていなければ null。</summary>
        public SnapshotDiff MeasuredChanges { get; private set; }

        /// <summary>実測の差分を記録する（本体が例外で終わったとき、<see cref="PartiallyApplied"/> の判定に使う）。</summary>
        internal void RecordMeasuredChanges(SnapshotDiff applied) => MeasuredChanges = applied;

        /// <summary>書き込みに着手するときに知らされた、実行前のスナップショットのパス。無ければ空。</summary>
        public string PreExecutionSnapshotPath { get; private set; } = string.Empty;

        /// <summary>
        /// 最初の Addressables への書き込みの直前（実行前スナップショットの保存後）に 1 回呼ぶ。結果ファイルに Running（Outcome と
        /// FinishedAtUtc が空、WriteStarted=true）を書く。書き込み中に Editor が止まったとき、呼び出し側が書き込みに着手したことと
        /// 戻す先を知るための記録。ファイルの書き込み失敗は操作に影響させない。
        /// </summary>
        internal void MarkWriteStarted(string preExecutionSnapshotPath)
        {
            WriteStarted = true;
            PreExecutionSnapshotPath = preExecutionSnapshotPath ?? string.Empty;
            if (!RecordsResult) return;

            var running = AutomationResultConverter.Begin(Operation);
            running.OperationId = OperationId;
            running.StartedAtUtc = StartedAtUtc;
            running.PlanId = RequestedPlanId;
            running.RequestedPlanId = RequestedPlanId;
            running.WriteStarted = true;
            running.PreExecutionSnapshotPath = PreExecutionSnapshotPath;
            LastOperationResultFile.TryWrite(running);

            AutomationGuard.s_afterWriteStarted?.Invoke();
        }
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

        /// <summary>manifest に書かれているのに解決されていないパッケージの照合（RemoveEntriesForMissingAssets の Plan が使う）。</summary>
        internal static Func<UnresolvedPackageCheck> s_findUnresolvedPackages = UnresolvedPackageChecker.Find;

        // ファサードの操作の再入を止める。操作本体の中（ルールの Configure や Where など利用者のコード）から
        // 別の操作が呼ばれても、評価を入れ子で走らせない。Postprocessor と ApplyAll のガードとは別で、
        // ここはファサードの入口だけを守る。
        private static bool s_running;

        /// <summary>いま操作の本体を実行中か（テスト用）。</summary>
        internal static bool IsRunning => s_running;

        /// <summary>
        /// 書き込み着手の記録（結果ファイルの Running）を書いた直後、最初の書き込みの前に呼ぶ。書き込みの途中で例外が出たときの
        /// 振る舞いを、テストで再現するためのシーム（既定は何もしない。差し替えたら TearDown で必ず null に戻すこと）。
        /// </summary>
        internal static Action s_afterWriteStarted;

        // 書き込みを伴う実行呼び出し（planId あり）の本体を実行中か。Postprocessor の増分 Apply を止める判定に使う。
        // 読み取り系や RefreshAssetDatabase（取り込みで Auto-apply が動くことが前提の操作）では立てない。
        private static bool s_writing;

        /// <summary>いま書き込みを伴う実行呼び出しの本体を実行中か。<see cref="Run"/> が planId 付きで本体を実行している間だけ true。</summary>
        internal static bool IsWriting => s_writing;

        /// <summary>
        /// 前提を確かめて <paramref name="body"/> を実行する。前提を満たさなければ本体を呼ばずに Refused の結果を返し、
        /// 本体と前提の確認（注入された関数を含む）が例外を投げたら Failed の結果にする（例外は Console にも出す）。
        /// 開始時刻は呼び出しの入口の時刻にそろえる。本体が Refused と Failed 以外で終わったときは、
        /// <paramref name="requirements"/> に <see cref="AutomationRequirements.EvaluatesRules"/> があり、スクリプトの
        /// コンパイルが失敗したままなら、結果の Cautions に古いルールで評価した可能性を書き足す。
        /// </summary>
        /// <param name="requestedPlanId">
        /// 2 段階操作の実行呼び出しが渡した planId。空でなければ、本体に入った後の結果（本体の戻り値、または本体の例外による Failed）を
        /// <see cref="LastOperationResultFile"/> へ書く（同じ OperationId・RequestedPlanId を入れる）。前提の確認で止めた Refused は書かない:
        /// 操作に入っていない呼び出しが、回収したい前回の実行結果や、Editor が止まったときの Running の記録を上書きしないため
        /// （Play 中・コンパイル中・再入などの拒否は、呼び出し側が返り値で受け取る）。プレビュー・読み取り系は空のまま渡し、ファイルを書かない。
        /// </param>
        internal static AddressTellerOperationResult Run(
            string operation,
            AutomationRequirements requirements,
            Func<AutomationContext, AddressTellerOperationResult> body,
            string requestedPlanId = null)
        {
            string startedAt = null;
            AutomationContext context = null;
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

                // ルールを評価する操作は、書き込み可能なグループが 1 つも無いプロジェクトでは、プレビューでも実行でも断る。
                // 評価の途中で AddressableAssetSettings.DefaultGroup の getter が走ると、グループが 0 個のとき Default Local Group を
                // 作って保存してしまい、書かないはずのプレビューや読み取りが書くことになる。getter を避けるのではなく、
                // その状態に入らない。Run は 2 段階操作のプレビューと実行のどちらの呼び出しでも通るので、実行時にも再判定される。
                // 残る穴: m_DefaultGroup の参照先が無い、または ReadOnly のとき、getter は m_DefaultGroup を書き換えうる（ここでは防げない）。
                if (refusal == null && settings != null && (requirements & AutomationRequirements.EvaluatesRules) != 0
                    && DefaultGroupResolver.Resolve(settings) == null)
                {
                    refusal = AutomationResultConverter.Refused(operation, AddressTellerRefusalReasons.AddressablesNotConfigured,
                        "The Addressables settings have no writable group, and evaluating rules could make Addressables create one. "
                        + "Ask a human to create a writable group in the Addressables Groups window.");
                }

                if (refusal != null)
                {
                    refusal.StartedAtUtc = startedAt;
                    return refusal;
                }

                // 再入のガード。本体が終わったら（例外でも）必ず外す。
                s_running = true;
                s_writing = !string.IsNullOrEmpty(requestedPlanId);
                try
                {
                    context = new AutomationContext(settings, operation, Guid.NewGuid().ToString("N"), startedAt, requestedPlanId);
                    var result = body(context);
                    result.StartedAtUtc = startedAt;
                    // 結果・結果ファイルの Running・ログ行を、同じ呼び出しの OperationId で突き合わせられるようにそろえる。
                    result.OperationId = context.OperationId;
                    if ((requirements & AutomationRequirements.EvaluatesRules) != 0) AddStaleScriptsCaution(result);
                    if (context.RecordsResult)
                    {
                        result.RequestedPlanId = context.RequestedPlanId;
                        LastOperationResultFile.TryWrite(result);
                    }
                    return result;
                }
                finally
                {
                    s_running = false;
                    s_writing = false;
                }
            }
            catch (Exception e)
            {
                // 握りつぶさない: 結果にはメッセージを載せ、スタックトレースは Console に残す。
                // 前提の確認の段階（注入された関数など）で投げた場合もここで Failed にする。
                Debug.LogException(e);
                var failed = AutomationResultConverter.Fail(AutomationResultConverter.Begin(operation), $"{e.GetType().Name}: {e.Message}");
                if (startedAt != null) failed.StartedAtUtc = startedAt;

                // 本体に入っていた実行呼び出しなら、Running が残ったままにならないよう、Failed を結果ファイルへ書く。
                // 書き込みに着手済みなら、どこまで進んだか分からない（部分適用の可能性）ので、その旨を結果に載せる。
                if (context != null) failed.OperationId = context.OperationId;
                if (context != null && context.RecordsResult)
                {
                    failed.RequestedPlanId = context.RequestedPlanId;
                    failed.WriteStarted = context.WriteStarted;
                    failed.PreExecutionSnapshotPath = context.PreExecutionSnapshotPath;
                    if (context.MeasuredChanges != null)
                    {
                        // 2 段階操作の経路と同じ定義: 書き込みに着手していて、実測の差分が空でなければ PartiallyApplied。
                        failed.AppliedChanges = AutomationResultConverter.ToChangeSet(context.MeasuredChanges, AddressTellerOperationResult.DefaultDetailLimit, failed);
                        failed.PartiallyApplied = context.WriteStarted && !context.MeasuredChanges.IsEmpty;
                    }
                    else if (context.WriteStarted)
                    {
                        // 実測できていない: 部分適用かどうかは分からないので、PartiallyApplied を立てずに、確かめるよう注意を載せる。
                        failed.Cautions.Add("Writing had started when the operation failed and the changes made could not be measured, so AppliedChanges is empty and PartiallyApplied is not set. Check the state with Validate.");
                    }
                    LastOperationResultFile.TryWrite(failed);
                }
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
