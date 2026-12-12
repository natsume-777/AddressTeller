using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Apply All / Apply with Validate の対話フロー（dry-run → 確認ダイアログ → 実行）を担う調停クラス。
    /// CLI（ApplyAllCLI/ApplyWithValidateCLI）はダイアログを出せないため対象外。
    /// </summary>
    internal static class AddressTellerApplyFlow
    {
        /// <summary>ExecuteApply() の title 省略オーバーロード（テスト用）が使う既定タイトル。</summary>
        private const string DefaultApplyAllTitle = "AddressTeller - Apply All";

        /// <summary>
        /// 自動スナップショットの保存に失敗し Apply を中止したことをダイアログでユーザーへ通知する処理。
        /// 第1引数はダイアログタイトル（Run() から渡された title。Apply All / Apply with Validate で異なる）、
        /// 第2引数がメッセージ本文。既定では EditorUtility.DisplayDialog を呼ぶが、EditMode テストが
        /// 実モーダルダイアログを開かずにこの分岐（ExecuteApply の中止経路）を検証できるよう差し替え可能にしている
        /// （既存の ExecuteApply の rules 注入・AddressTellerPostprocessor.ResolveDeletedGuids の
        /// pathToGuid 注入と同じ「テスト用シーム」の考え方。テストは差し替え後、TearDown で必ず既定値へ戻すこと）。
        /// </summary>
        internal static Action<string, string> s_notifyApplyAborted = (title, message) =>
            EditorUtility.DisplayDialog(title, message, "OK");

        /// <summary>
        /// Apply の確認ダイアログ（Apply / Cancel / Details の3択）を表示する処理。引数は順に
        /// タイトル・メッセージ・ok・cancel・alt のボタン名、戻り値は <see cref="EditorUtility.DisplayDialogComplex"/> と同じ
        /// （0 = ok、1 = cancel、2 = alt）。既定では EditorUtility.DisplayDialogComplex を呼ぶが、EditMode テストが
        /// 実モーダルダイアログを開かずに本文・ボタンを検証し、選択を決め打ちできるよう差し替え可能にしている
        /// （<see cref="s_notifyApplyAborted"/> と同じ「テスト用シーム」の考え方。テストは差し替え後、TearDown で必ず既定値へ戻すこと）。
        /// </summary>
        internal static Func<string, string, string, string, string, int> s_confirmApply =
            (title, message, ok, cancel, alt) => EditorUtility.DisplayDialogComplex(title, message, ok, cancel, alt);

        /// <summary>
        /// Apply with Validate が問題を検出して中止したとき、その issues を結果ウィンドウへ表示する処理（引数は issues とタイトル）。
        /// 既定では <see cref="AddressTellerResultWindow"/> を開く。<see cref="s_confirmApply"/> と同じ理由で差し替え可能。
        /// </summary>
        internal static Action<IReadOnlyList<ValidationResult>, string> s_showIssuesWindow =
            (issues, title) => AddressTellerResultWindow.Show(issues, title);

        /// <summary>
        /// 確認ダイアログの「Details」から、dry-run の差分を結果ウィンドウへ表示する処理（引数は dry-run 結果・タイトル・
        /// ウィンドウの「Apply with this content」ボタンで呼ばれるコールバック・settings）。
        /// 既定では <see cref="AddressTellerResultWindow"/> を開く。<see cref="s_confirmApply"/> と同じ理由で差し替え可能。
        /// </summary>
        internal static Action<DryRunResult, string, Action, AddressableAssetSettings> s_showPreviewWindow =
            (dryRun, title, onApply, settings) => AddressTellerResultWindow.Show(dryRun, title, onApply, settings);

        /// <summary>
        /// Apply が進捗バーのキャンセルで途中終了した（部分適用になった）ことをダイアログで通知する処理。
        /// 引数はタイトルとメッセージ。既定では EditorUtility.DisplayDialog を呼ぶ。<see cref="s_confirmApply"/> と同じ理由で差し替え可能。
        /// </summary>
        internal static Action<string, string> s_notifyApplyCancelled = (title, message) =>
            EditorUtility.DisplayDialog(title, message, "OK");

        /// <summary>
        /// dry-run の結果が「変化なし」（＝ダイアログを出さずに早期リターンしてよい）かどうかを判定する。
        /// 差分が空で、かつ書き込みを見送るべき問題（IsOk=false）が1件も無ければ true。DuplicateAddress の
        /// うち管理外同士のもの（HasWritableDuplicate=false、IsOk=true）のような通知専用の issue だけが
        /// 残っている状態は「変化なし」として扱う——AddressTeller には直しようがない既存の重複だけを理由に、
        /// 差分ゼロなのに毎回ダイアログを出してユーザーの手を止めるのは重大度分けの意図に反するため。
        /// <see cref="ValidationStatus.UndeclaredRuleOverlap"/> は数えない——Apply All は検証しないので、この issue で
        /// 適用は止まらず、押しても何も書き込まない Apply を確認させるだけになる（内容は <see cref="ReportDryRunNotices"/> がログする）。
        /// </summary>
        internal static bool HasNoChanges(DryRunResult dryRun) => ApplyAllOperation.HasNoChanges(dryRun);

        /// <summary>
        /// Apply All の dry-run が計算し、確認ダイアログからは内容が見えない通知をログする。
        /// 一致 0 件のルール・宣言フォルダ内の未登録アセットに加え、未宣言のルール重なり
        /// （<see cref="ValidationStatus.UndeclaredRuleOverlap"/>）を個別にログし、Apply All は検証しないので強制しない旨を
        /// Warning で 1 行添える。<paramref name="allIssuesLogged"/> が true のとき（差分なしの経路で issues 全体を
        /// ログ済み）は、二重にならないよう個別ログを省き、重なりの Warning だけを出す。
        /// </summary>
        internal static void ReportDryRunNotices(DryRunResult dryRun, bool allIssuesLogged)
        {
            if (!allIssuesLogged)
                AddressTellerIssueLogger.LogRuleMatchedNothing(dryRun.Issues);

            var overlaps = dryRun.Issues.Where(i => i.Status == ValidationStatus.UndeclaredRuleOverlap).ToList();
            if (overlaps.Count > 0)
            {
                if (!allIssuesLogged)
                    AddressTellerIssueLogger.LogAll(overlaps);
                Debug.LogWarning("[AddressTeller] Apply All does not validate, so it does not enforce Strict rule overlaps; the Apply proceeds either way. Use Apply with Validate to stop on an undeclared overlap.");
            }

            AddressTellerIssueLogger.LogUnmatched(dryRun.UnmatchedInDeclaredFolders, failing: false);
        }

        /// <summary>
        /// dry-run の Changed のうち、適用前にあったラベルが適用後に無くなるエントリの数
        /// （<see cref="AddressTellerSettings.RemoveStaleManagedLabels"/> による除去）。Predict はこの設定以外で
        /// ラベルを減らさない（エントリごとの削除は Removed 側）。
        /// </summary>
        internal static int CountEntriesLosingLabels(DryRunResult dryRun) => ApplyAllOperation.CountEntriesLosingLabels(dryRun);

        /// <summary>
        /// dry-run で差分・問題点を計算し、確認ダイアログを経て Apply を実行する。
        /// validateFirst が true の場合は先に ValidateAll を行い、問題があれば中止する。
        /// </summary>
        public static void Run(AddressableAssetSettings settings, bool validateFirst, string title = "AddressTeller - Apply Preview")
            => Run(settings, validateFirst, title, null, null);

        /// <summary>
        /// <see cref="Run(AddressableAssetSettings, bool, string)"/> の本体。評価対象のパスとルールを注入可能にした
        /// オーバーロード（internal）。paths が null の場合は <c>AssetDatabase.GetAllAssetPaths()</c>、rules が null の場合は
        /// リフレクションによるルール収集（本来の Run() 経由の挙動）を使う。テストからプロジェクトの実アセット・実ルールに
        /// 依存せず対話フローを決定的に検証するための入口（<see cref="ExecuteApply(AddressableAssetSettings, IReadOnlyList{string}, IReadOnlyList{AddressRuleBase})"/>
        /// の rules 注入オーバーロードと同じ意図）。
        /// paths は dry-run と Apply にだけ効く。validateFirst の ValidateAll は paths を受け取らず、プロジェクト全体を見る。
        /// </summary>
        internal static void Run(AddressableAssetSettings settings, bool validateFirst, string title, IReadOnlyList<string> paths, IReadOnlyList<AddressRuleBase> rules)
        {
            if (!AddressTellerSettings.EnsureLoaded()) return;

            if (validateFirst)
            {
                var validateIssues = rules == null
                    ? AddressTellerService.ValidateAll(settings)
                    : AddressTellerService.ValidateAll(settings, NullProgressReporter.Instance, rules);

                // validateIssues には GroupWillBeCreated（IsOk=true、AutoCreateMissingGroups による作成予定の提示）や
                // DuplicateAddress（報告専用。ValidationResult.IsBlocking=false のため中止判定の対象外）が
                // 含まれる場合がある。
                if (validateIssues.Any(i => i.IsBlocking))
                {
                    AddressTellerIssueLogger.LogAll(validateIssues);

                    Debug.LogError($"[AddressTeller] Apply aborted: Validate found {validateIssues.Count(i => i.IsBlocking)} issue(s).");
                    s_showIssuesWindow(validateIssues, title);
                    return;
                }

                // 中止しない場合でも、DuplicateAddress は他の issue と一緒でなければここでしかログされない
                // （この後の dry-run 経由の詳細ウィンドウ・ExecuteApply 完了ログは実際に踏まれるとは限らないため、
                // 「報告のみ」を確実にするためにここで一度ログしておく）。
                var duplicateNotices = validateIssues.Where(i => i.Status == ValidationStatus.DuplicateAddress).ToList();
                if (duplicateNotices.Count > 0)
                    AddressTellerIssueLogger.LogAll(duplicateNotices);
            }

            // 母集合の確定と dry-run は Plan が行う。「詳細を見る」でウィンドウを開いている間に
            // アセット構成が変化しても、Plan の paths は更新されない（古いスナップショットに対して Apply される）。
            // 意図的な割り切り。ただしウィンドウのボタンは、押下時に Plan を作り直して指紋を照合する。
            var plan = ApplyAllOperation.Plan(settings, paths, rules, validateFirst);
            if (AbortIfSettingsUnavailable(plan, title)) return;
            var dryRun = plan.DryRun;

            if (plan.HasNoChanges)
            {
                // 差分は無くても通知（Warning 相当）が残っていれば、ここで報告だけはしておく。
                if (dryRun.Issues.Count > 0)
                    AddressTellerIssueLogger.LogAll(dryRun.Issues);
                ReportDryRunNotices(dryRun, allIssuesLogged: true);
                Debug.Log("[AddressTeller] No changes detected.");
                return;
            }

            // 確認ダイアログへ進む場合、dry-run の issues 全体はログしないが、ダイアログからは見えない通知
            // （一致 0 件のルール・未宣言のルール重なり・宣言フォルダ内の未登録アセット）だけはここで報告しておく。
            ReportDryRunNotices(dryRun, allIssuesLogged: false);

            var message = $"Added: {plan.AddedCount} / Changed: {plan.ChangedCount}";
            if (plan.RemovedCount > 0)
                message += $" / ⚠ Removed: {plan.RemovedCount}";
            // ラベルの除去は Changed に含まれるが、エントリごと消える Removed と同様に取り消しにくい操作なので別に示す。
            var labelRemovalCount = plan.EntriesLosingLabelsCount;
            if (labelRemovalCount > 0)
                message += $" / ⚠ Entries losing labels: {labelRemovalCount}";
            if (plan.IssueCount > 0)
                message += $" / Issues: {plan.IssueCount}";
            if (plan.NoticeCount > 0)
                message += $" / Notices: {plan.NoticeCount}";

            var result = s_confirmApply(title, message, "Apply", "Cancel", "Details");

            switch (result)
            {
                case 0: // 実行
                    ExecutePlan(settings, plan, title);
                    break;
                case 1: // キャンセル
                    break;
                case 2: // 詳細を見る
                    s_showPreviewWindow(dryRun, title, () => ApplyFromResultWindow(settings, plan, title), settings);
                    break;
            }
        }

        /// <summary>
        /// 結果ウィンドウの「Apply with this content」から呼ばれる。ボタン押下時に、ウィンドウを開いた時の Plan と
        /// 同じ引数（パス・ルール）で Plan を作り直し、指紋が一致したときだけ実行する。一致しなければ何も書かず、
        /// 作り直した Plan で結果ウィンドウを開き直す（開き直したウィンドウのボタンも同じ照合を通る）。
        /// 作り直した Plan に変更が無いときは、開き直さずに「変更なし」を通知する。
        /// 設定ゲートは照合より前に置く（Run() のゲートを通らない経路で、壊れた設定のまま Plan を作らないため）。
        /// Apply with Validate の検証はここでは再実行しない。dry-run 時に validateFirst で検証済みの状態を前提とするが、
        /// ウィンドウを開いている間にルールやアセットが変化していた場合の「問題があれば中止」の契約は、
        /// 指紋が一致した（差分が変わっていない）範囲でしか保証されない。意図的な割り切り。
        /// </summary>
        private static void ApplyFromResultWindow(AddressableAssetSettings settings, ApplyAllPlan shown, string title)
        {
            if (!EnsureSettingsLoadedOrNotify(title)) return;

            var current = ApplyAllOperation.Plan(settings, shown.Paths, shown.Rules, shown.ValidateFirst);
            if (AbortIfSettingsUnavailable(current, title)) return;

            if (current.Fingerprint != shown.Fingerprint)
            {
                // 状態が変わった結果、いまは適用する変更が無いときは、空のプレビューを開き直さない。
                if (current.HasNoChanges)
                {
                    Debug.LogWarning("[AddressTeller] Apply was not run: the project's assets, Addressables entries, rules or settings changed after the preview was opened, and there is nothing left to apply. Nothing was written.");
                    Debug.Log("[AddressTeller] No changes detected.");
                    s_notifyApplyAborted(
                        title,
                        "Apply was not run because the project's assets, Addressables entries, rules or settings changed after this preview was opened, and there is nothing left to apply.\n\n" +
                        "Nothing was written.");
                    return;
                }

                Debug.LogWarning("[AddressTeller] Apply was not run: the project's assets, Addressables entries, rules or settings changed after the preview was opened. Nothing was written. The preview was reopened with the current content; review it before applying.");
                s_notifyApplyAborted(
                    title,
                    "Apply was not run because the project's assets, Addressables entries, rules or settings changed after this preview was opened.\n\n" +
                    "Nothing was written.\n\n" +
                    "The preview was reopened with the current content. Review it, then press \"Apply with this content\" if it looks right.");
                s_showPreviewWindow(current.DryRun, title, () => ApplyFromResultWindow(settings, current, title), settings);
                return;
            }

            // 実行するのは、照合を通した作り直し後の Plan。
            ExecutePlan(settings, current, title);
        }

        /// <summary>
        /// Plan が設定ファイルを読み込めずに作れなかったとき、ログ（EnsureLoaded）と中止通知を出して true を返す。
        /// 呼び出し側が先にゲートを通している経路では、通常は到達しない（ゲート後に壊れた場合の安全網）。
        /// </summary>
        private static bool AbortIfSettingsUnavailable(ApplyAllPlan plan, string title)
        {
            if (!plan.SettingsLoadFailed) return false;

            EnsureSettingsLoadedOrNotify(title);
            return true;
        }

        /// <summary>設定ファイルを読み込めなければ、ログ（EnsureLoaded）と中止通知を出して false を返す。</summary>
        private static bool EnsureSettingsLoadedOrNotify(string title)
        {
            if (AddressTellerSettings.EnsureLoaded().Success) return true;

            NotifySettingsLoadFailed(title);
            return false;
        }

        private static void NotifySettingsLoadFailed(string title)
        {
            // EnsureLoaded 自体が Console に Error を出しているが、結果ウィンドウのボタンから直接来る経路
            // （ボタンはクリック直後にウィンドウを閉じてからコールバックを呼ぶ）では Console の Error だけでは
            // 「ウィンドウが閉じた＝適用された」と見分けが付かないため、s_notifyApplyAborted でも明示する。
            s_notifyApplyAborted(
                title,
                "Apply was aborted because AddressTeller's settings file could not be loaded.\n\n" +
                "See the previous error in the Console for details.\n\n" +
                "Fix or delete the settings file, then try again.");
        }

        /// <summary>
        /// 確認ダイアログを経ずに Apply を実行する。paths が null ならプロジェクト全体
        /// （<c>AssetDatabase.GetAllAssetPaths()</c>）が対象。rules は既定のリフレクション収集を使う。
        /// internal（private ではない）: テストから直接呼び出して、rules=null（リフレクション収集）経路が
        /// ダミーパスに対して例外なく完了することを確認できるようにする。
        /// </summary>
        internal static void ExecuteApply(AddressableAssetSettings settings, IReadOnlyList<string> paths) =>
            ExecuteApply(settings, paths, DefaultApplyAllTitle, null);

        /// <summary>
        /// <see cref="ExecuteApply(AddressableAssetSettings, IReadOnlyList{string})"/> に評価対象ルールの注入を
        /// 追加したオーバーロード。rules が null の場合はリフレクションによるルール収集（本来の Run() 経由の挙動）を使う。
        /// テストからスナップショット・ログ・分岐のみを検証するために、リフレクション収集を経由せず
        /// 呼び出し側が用意したルール一覧を評価に使えるようにする（<see cref="AddressTellerService"/> の他のオーバーロードと同じ意図）。
        /// </summary>
        internal static void ExecuteApply(AddressableAssetSettings settings, IReadOnlyList<string> paths, IReadOnlyList<AddressRuleBase> rules) =>
            ExecuteApply(settings, paths, DefaultApplyAllTitle, rules);

        /// <summary>
        /// ExecuteApply の実処理。paths が null ならプロジェクト全体（<c>AssetDatabase.GetAllAssetPaths()</c>）が対象。
        /// title は中止ダイアログ（<see cref="s_notifyApplyAborted"/>）に渡すタイトル、
        /// rules が null の場合はリフレクションによるルール収集（本来の Run() 経由の挙動）を使う。
        /// Plan を作る前に設定ファイルの読み込みをゲートする（壊れた設定のまま Plan を作らないため）。
        /// </summary>
        internal static void ExecuteApply(AddressableAssetSettings settings, IReadOnlyList<string> paths, string title, IReadOnlyList<AddressRuleBase> rules)
        {
            if (!EnsureSettingsLoadedOrNotify(title)) return;

            var plan = ApplyAllOperation.Plan(settings, paths, rules, validateFirst: false);
            if (AbortIfSettingsUnavailable(plan, title)) return;

            ExecutePlan(settings, plan, title);
        }

        /// <summary>
        /// Plan を <see cref="ApplyAllOperation.Execute"/> で実行し、結果に応じてログ・ダイアログを出す。
        /// 進捗バー（キャンセル可能）はここで注入する。CLI（ApplyAllCLI/ApplyWithValidateCLI）は
        /// コンソール表示のみで進捗バーは不要なため対象外（クラス冒頭のコメントの通り）。
        /// </summary>
        private static void ExecutePlan(AddressableAssetSettings settings, ApplyAllPlan plan, string title)
        {
            ApplyAllResult result;
            using (var progress = new EditorProgressReporter("AddressTeller - Apply All"))
                result = ApplyAllOperation.Execute(settings, plan, progress);

            switch (result.Outcome)
            {
                case ApplyAllOutcome.SettingsLoadFailed:
                    NotifySettingsLoadFailed(title);
                    return;

                case ApplyAllOutcome.DuplicateAssetEntry:
                    // 重複の各件と中止のログは DuplicateAssetEntryDetector が出している。
                    s_notifyApplyAborted(
                        title,
                        "Apply was aborted because the same asset has an entry in two or more Addressables groups at once.\n\n" +
                        "See the previous error(s) in the Console for details.\n\n" +
                        "Fix the duplicate entries, then try again.");
                    return;

                case ApplyAllOutcome.AutoSnapshotFailed:
                    // CaptureAndSave は失敗理由を既にログ出力済みのため、ここでは中止した事実のみを追加でログする。
                    Debug.LogError("[AddressTeller] ApplyAll aborted: failed to save the auto snapshot before Apply. See the previous error for details.");
                    // ClearAll のスナップショット保存失敗時中止（ダイアログあり）と対称にする。
                    s_notifyApplyAborted(
                        title,
                        "Apply All was aborted because the auto snapshot could not be saved before Apply.\n\n" +
                        "See the previous error in the Console for details.\n\n" +
                        "Fix the SnapshotFolder setting in Project Settings, or temporarily disable " +
                        "\"Auto-snapshot before Apply\" and try again.");
                    return;
            }

            var issues = result.Issues;

            if (result.WasCancelled)
            {
                // ApplyAll はキャンセル時点までの処理済みアセットへの書き込みを既に完了している（部分適用）。
                // 巻き戻しは行わないため、その旨を明示してユーザーに伝える。
                Debug.LogWarning("[AddressTeller] ApplyAll was cancelled by the user. Assets processed before cancellation have already been written (partial apply).");
                s_notifyApplyCancelled(
                    "AddressTeller - Apply All",
                    "Apply All was cancelled.\n\nAssets processed before cancellation have already been written (partial apply).");
            }

            if (issues.Count == 0)
            {
                if (!result.WasCancelled)
                    Debug.Log("[AddressTeller] ApplyAll completed.");
                return;
            }

            AddressTellerIssueLogger.LogAll(issues);

            // issues には GroupWillBeCreated（IsOk=true、グループ自動作成の通知）が含まれる場合があるため、
            // 「完了」を error として扱うべきかどうかは IsOk=false の件数で判定する。
            var errorCount = issues.Count(i => !i.IsOk);
            if (errorCount > 0)
                Debug.LogError($"[AddressTeller] ApplyAll completed with {errorCount} issue(s).");
            else
                Debug.Log($"[AddressTeller] ApplyAll completed with {issues.Count} notice(s) (no issues).");
        }
    }
}
