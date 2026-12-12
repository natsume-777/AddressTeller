using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>Predict が返す、適用後のアセットの予測される変化の種類。</summary>
    internal enum PredictedAction
    {
        /// <summary>エントリが新規追加または更新される（現状と内容が一致している場合も含む）。</summary>
        AddOrUpdate,

        /// <summary>エントリが削除される（CleanupStaleEntries による）。</summary>
        Remove,

        /// <summary>Apply を実行しても Addressables の状態に変化はない（Validate が Ok 以外、または削除対象外の Skipped）。</summary>
        NoOp,
    }

    /// <summary>
    /// 書き込みを行わずに Apply 実行後の状態を予測した結果。
    /// </summary>
    internal readonly struct ApplyPrediction
    {
        public PredictedAction Action { get; }
        public ValidationResult Validation { get; }

        /// <summary>Action が AddOrUpdate のときのみ意味を持つ、適用後のエントリ状態。</summary>
        public SnapshotEntry PredictedEntry { get; }

        /// <summary>Action が Remove のときのみ意味を持つ、削除元のグループ名。</summary>
        public string RemovedFromGroup { get; }

        /// <summary>
        /// この資産について追加で報告する通知（<see cref="ValidationStatus.StaleManagedLabelKept"/>）。無ければ null。
        /// <see cref="Validation"/> は Apply の結果そのもの（Ok 等）のままにし、通知は別に持つ
        /// ——両方が同時に成り立つため、Validation の Status へは畳み込めない。
        /// </summary>
        public ValidationResult Notice { get; }

        public ApplyPrediction(PredictedAction action, ValidationResult validation, SnapshotEntry predictedEntry, string removedFromGroup, ValidationResult notice = null)
        {
            Action = action;
            Validation = validation;
            PredictedEntry = predictedEntry;
            RemovedFromGroup = removedFromGroup;
            Notice = notice;
        }
    }

    /// <summary>
    /// AddressResolution を受け取り、検証または Addressables への書き込みを行う。
    /// </summary>
    internal static class AddressTellerApplier
    {
        /// <summary>
        /// 書き込みは行わず、検証結果だけを返す。
        /// グループ存在チェックはテスト可能な existingGroupNames で行う。
        /// </summary>
        /// <param name="autoCreateMissingGroups">
        /// <see cref="AddressTellerSettings.AutoCreateMissingGroups"/> の値。true の場合、未存在グループは
        /// <see cref="ValidationStatus.GroupNotFound"/> ではなく <see cref="ValidationStatus.GroupWillBeCreated"/>
        /// として返す（Validate/Predict では実際の作成は行わない）。
        /// </param>
        public static ValidationResult Validate(
            AssetContext context,
            AddressResolution resolution,
            IEnumerable<string> existingGroupNames,
            bool autoCreateMissingGroups = false)
            => Validate(context, resolution, existingGroupNames, autoCreateMissingGroups, out _);

        /// <summary>
        /// <see cref="Validate"/> の内部オーバーロード。Status が Ok/GroupWillBeCreated のとき、
        /// 判定に使った勝者候補（Order 最小・単独）を <paramref name="winner"/> に返す。
        /// Apply/Predict はこれを使うことで、Validate 内で一度確定させた勝者を自分で選び直さずに済む
        /// （勝者選定ロジックの重複と、選び直しに伴う無駄な走査を避けるため）。
        /// それ以外の Status（Skipped/LabelsOnly/ConflictingAddress/InvalidAddress/DefaultGroupUnavailable/
        /// GroupNotFound/BlockedByRuleError）では <paramref name="winner"/> は既定値（<c>default(AddressCandidate)</c>）のまま。
        /// </summary>
        /// <param name="canCreateGroups">
        /// false のとき、<paramref name="autoCreateMissingGroups"/> が true でもグループを作れない（コピー元になる書き込み可能な
        /// グループが無い）。未存在グループは <see cref="ValidationStatus.GroupWillBeCreated"/> ではなく、Apply の
        /// <see cref="AddressTellerGroupFactory.EnsureGroup"/> が失敗したときと同じ <see cref="ValidationStatus.GroupCreationFailed"/> として返す
        /// （dry-run が「作成される」と予告して、実行が失敗する食い違いを避ける。<see cref="EvaluationSetup.CanCreateGroups"/>）。
        /// </param>
        internal static ValidationResult Validate(
            AssetContext context,
            AddressResolution resolution,
            IEnumerable<string> existingGroupNames,
            bool autoCreateMissingGroups,
            out AddressCandidate winner,
            bool canCreateGroups = true)
        {
            winner = default;

            if (resolution.AddressCandidates.Count == 0)
            {
                // アドレス候補は無いが、ラベルが1件以上あればラベルのみルール（AnyGroup() 等）がマッチしている。
                // これは「どのルールにもマッチしなかった」わけではないため、真の無マッチ(Skipped)とは区別する。
                if (resolution.LabelOnlyLabels.Count > 0)
                    return new ValidationResult(context, ValidationStatus.LabelsOnly,
                        "Only label rule(s) matched; no address assigned.");
                return new ValidationResult(context, ValidationStatus.Skipped, "No matching rule.");
            }

            // 勝者の決定（Order 最小の単独候補／同点の競合／勝者と同等以上のルールの例外によるブロック）は
            // Core の WinnerSelector が一括して行う。Predict/Explain も同じ判定を共有する。
            var selection = WinnerSelector.Select(resolution);
            switch (selection.Outcome)
            {
                case WinnerSelectionOutcome.Tied:
                    return BuildConflictResult(context, selection.TiedCandidates);
                case WinnerSelectionOutcome.Blocked:
                    return BuildBlockedByRuleErrorResult(context, selection.BlockingErrors);
                case WinnerSelectionOutcome.Won:
                    break;
                default:
                    // NoCandidates は上で処理済み。未知の Outcome を黙って Won 扱いにしない。
                    throw new InvalidOperationException($"Unexpected winner selection outcome: {selection.Outcome}");
            }

            winner = selection.Winner;
            return ValidateWinningCandidate(context, winner, existingGroupNames, autoCreateMissingGroups, canCreateGroups);
        }

        /// <summary>
        /// 勝者を止めている例外（<paramref name="blocking"/>）から <see cref="ValidationStatus.BlockedByRuleError"/>
        /// の結果を組み立てる。
        /// </summary>
        private static ValidationResult BuildBlockedByRuleErrorResult(AssetContext context, IReadOnlyList<RuleEvaluationError> blocking)
        {
            // 例外本文はこのメッセージでは繰り返さない（同じ例外がこの直前に RuleError として issues に
            // 積まれており、本文はそちらに載る。ここで再掲すると1つの例外の本文が Error として2回表示される）。
            // ここではどのルールが（どの Order で）ブロックの原因になったかだけを示す。
            var names = string.Join(", ", blocking.Select(e => $"{e.RuleSource} (Order={e.Order})"));
            return new ValidationResult(
                context,
                ValidationStatus.BlockedByRuleError,
                $"Not writing an address for '{context.Path}': blocked by: {names}; see RuleError for the exception detail.");
        }

        /// <summary>同点だった候補（Order が最小の候補のみ）だけを列挙した衝突結果を組み立てる。</summary>
        private static ValidationResult BuildConflictResult(AssetContext context, IReadOnlyList<AddressCandidate> tiedCandidates)
        {
            var sb = new StringBuilder();
            sb.Append($"Address conflict for '{context.Path}' (rules tied at Order={tiedCandidates[0].Order}):");
            foreach (var c in tiedCandidates)
                sb.Append($"\n  {c.DescribeSource()} [{AddressRuleBuilderImpl.DisplayGroupName(c.GroupName)}] → \"{c.Address}\"");

            return new ValidationResult(
                context,
                ValidationStatus.ConflictingAddress,
                sb.ToString(),
                tiedCandidates);
        }

        /// <summary>
        /// 単独勝者に確定した候補1件について、アドレス・グループの妥当性を検証する
        /// （Order による優先順位判定より後段の、Validate の従来ロジックそのもの）。
        /// </summary>
        private static ValidationResult ValidateWinningCandidate(
            AssetContext context,
            AddressCandidate candidate,
            IEnumerable<string> existingGroupNames,
            bool autoCreateMissingGroups,
            bool canCreateGroups)
        {
            if (string.IsNullOrEmpty(candidate.Address))
            {
                return new ValidationResult(
                    context,
                    ValidationStatus.InvalidAddress,
                    $"{candidate.DescribeSource()} returned a null/empty address for '{context.Path}'.");
            }

            // RuleEvaluationPipeline.BuildSetup が DefaultGroup を取得できなかった場合、
            // GroupDefault() を使うエントリのグループ名はセンチネルのまま残っている。
            // existingGroupNames には存在しないため、GroupNotFound より優先してここで報告する。
            if (candidate.GroupName == AddressRuleBuilderImpl.DefaultGroupSentinel)
            {
                return new ValidationResult(
                    context,
                    ValidationStatus.DefaultGroupUnavailable,
                    $"{candidate.DescribeSource()} uses GroupDefault(), but AddressableAssetSettings.DefaultGroup could not be resolved for '{context.Path}'.");
            }

            if (!existingGroupNames.Contains(candidate.GroupName))
            {
                if (autoCreateMissingGroups && !canCreateGroups)
                {
                    // Apply では EnsureGroup が同じ理由で失敗して GroupCreationFailed になる（文言も同じ）。
                    return new ValidationResult(
                        context,
                        ValidationStatus.GroupCreationFailed,
                        $"Failed to auto-create group '{candidate.GroupName}' for '{context.Path}': {AddressTellerGroupFactory.NoSourceGroupReason}");
                }

                if (autoCreateMissingGroups)
                {
                    return new ValidationResult(
                        context,
                        ValidationStatus.GroupWillBeCreated,
                        $"Group '{candidate.GroupName}' does not exist and will be created from DefaultGroup on Apply.");
                }

                return new ValidationResult(
                    context,
                    ValidationStatus.GroupNotFound,
                    $"Group '{candidate.GroupName}' not found in AddressableAssetSettings.");
            }

            return new ValidationResult(context, ValidationStatus.Ok, null);
        }

        /// <summary>
        /// 検証を行い、問題なければ Addressables へ書き込む。
        /// </summary>
        /// <param name="existingGroupNames">
        /// settings.groups から事前に構築したグループ名の集合（呼び出し側でループ外に1回だけ構築する想定）。
        /// AutoCreateMissingGroups により新規グループを作成した場合、このメソッドが呼び出し元のコレクションに
        /// 作成したグループ名を追加する（同じインスタンスをループの全アセットで使い回すことで、
        /// 2件目以降の同名グループ対象アセットで重複した GroupWillBeCreated 警告・重複 EnsureGroup 呼び出しを防ぐ）。
        /// </param>
        /// <param name="autoCreateMissingGroups">
        /// <see cref="AddressTellerSettings.AutoCreateMissingGroups"/> の値。true の場合、未存在グループを
        /// <see cref="AddressTellerGroupFactory.EnsureGroup"/> で DefaultGroup から複製して作成し、
        /// 成功すればそのまま書き込みを続行する。失敗した場合は <see cref="ValidationStatus.GroupCreationFailed"/>
        /// を返し書き込みは行わない。
        /// </param>
        /// <param name="suspendLabelRemoval">
        /// true の場合、<see cref="AddressTellerSettings.RemoveStaleManagedLabels"/> が ON でもラベルを外さない
        /// （<see cref="EvaluationSetup.SuspendsStaleCleanup"/> を渡す。Configure() の失敗や宣言フォルダの欠落があると、
        /// 本来出るはずのラベルが評価結果に現れず、必要なラベルまで「不要」に見えるため）。加算は従来どおり行う。
        /// 評価中にルール例外（<c>resolution.Errors</c>）があったアセットでも、同じ理由で外さない。
        /// </param>
        /// <remarks>
        /// どのルールにもマッチしなくなった（Skipped な）アセットのエントリはここでは削除しない。削除は
        /// 呼び出し側（<see cref="AddressTellerService"/>）が <see cref="FindStaleManagedEntry"/> で削除予定に積み、
        /// ラン末尾に <see cref="StaleRemovalPlan"/> としてまとめて実行する（件数上限で全件見送れるようにするため）。
        /// </remarks>
        public static ValidationResult Apply(
            AssetContext context,
            AddressResolution resolution,
            AddressableAssetSettings settings,
            ICollection<string> existingGroupNames,
            bool autoCreateMissingGroups = false,
            bool suspendLabelRemoval = false)
        {
            var result = Validate(context, resolution, existingGroupNames, autoCreateMissingGroups, out var winner);

            if (result.Status == ValidationStatus.Skipped)
                return result;

            if (result.Status == ValidationStatus.LabelsOnly)
            {
                // ラベルのみルールは新規エントリを作らない（アドレス/グループを持たないため）。
                // 既存エントリがある場合のみ、そのエントリにラベルを加算適用する。cleanup は呼ばない
                // (このアセットは現在マッチするルールが存在するため stale ではない)。
                // ラベル加算は削除と異なり非破壊（加算のみで既存の状態を壊さない）ため所有権では門番しない。
                // 既存エントリがどのグループに属していても（AddressTeller が Address() を宣言していない
                // グループ、ユーザーが手動登録したグループも含め）ラベルを加える。これは Addressables 標準
                // UI がどのグループのエントリにもラベルを付けられることと揃えるための挙動。
                var existingEntry = settings.FindAssetEntry(context.Guid);
                if (existingEntry?.parentGroup != null
                    && !existingEntry.ReadOnly && !existingEntry.parentGroup.ReadOnly)
                {
                    // ReadOnly なエントリ/グループには何もしない（報告もしない）。ReadOnly は
                    // AddressTeller 以外の何か（他のツール・Addressables 本体の内部処理など）が
                    // 管理しているものとみなし、ラベル専用ルールであっても書き込まないという
                    // AddressTeller 独自の方針。Addressables 本体の SetLabel 自体は ReadOnly を
                    // 検査しないため、このガードが無ければ書き込めてしまう。
                    // 勝者がいない経路なので、書くのはラベル専用エントリ由来のラベルだけ。
                    WriteLabels(settings, existingEntry, WinnerSelector.ComposeFinalLabels(resolution, null), CanRemoveLabels(resolution, suspendLabelRemoval));
                }
                return result;
            }

            // winner は Validate(..., out winner) が Ok/GroupWillBeCreated の場合にセット済み（同点なしの
            // 単独勝者）。それ以外の Status では下の分岐に入らず return 済みなので、winner の既定値
            // （default(AddressCandidate)）が使われることはない。

            AddressableAssetGroup group;
            if (result.Status == ValidationStatus.GroupWillBeCreated)
            {
                // Validate では作成しないが、Apply ではここで実際に DefaultGroup を複製して作成する。
                if (!AddressTellerGroupFactory.EnsureGroup(settings, winner.GroupName, out group, out var failureReason))
                {
                    return new ValidationResult(
                        context,
                        ValidationStatus.GroupCreationFailed,
                        $"Failed to auto-create group '{winner.GroupName}' for '{context.Path}': {failureReason}");
                }

                // 作成したグループ名を existingGroupNames にも反映する。反映しないと、同じグループを
                // 対象とする次のアセットでも「存在しない」と誤判定され、GroupWillBeCreated 警告と
                // EnsureGroup 呼び出しが重複してしまう。
                existingGroupNames.Add(winner.GroupName);
            }
            else if (!result.IsOk)
            {
                return result;
            }
            else
            {
                group = settings.FindGroup(winner.GroupName);
                if (group == null)
                {
                    // Validate は existingGroupNames（呼び出し側がループ外で1回だけ構築する、テスト可能な
                    // コレクション）だけを見て Ok と判定している。通常は settings.groups から構築されるため
                    // ここで見つからないことはないはずだが、呼び出し側が settings と食い違う
                    // existingGroupNames を渡した場合はここで初めて食い違いが顕在化する。これは Addressables
                    // が拒否したわけではなくグループが実際には存在しないという状態そのものなので、
                    // EntryRejectedByAddressables ではなく既存の GroupNotFound を再利用して原因を正しく伝える。
                    return new ValidationResult(
                        context,
                        ValidationStatus.GroupNotFound,
                        $"Group '{winner.GroupName}' not found in AddressableAssetSettings.");
                }
            }

            // ここに到達する時点で group は必ず非 null（GroupWillBeCreated 分岐は EnsureGroup 成功時のみ
            // ここに到達し、Ok 分岐は直前の null チェックを通過済みのため）。
            var entry = settings.CreateOrMoveEntry(context.Guid, group);
            if (entry == null || entry.ReadOnly)
            {
                // entry == null になるのは、新規エントリの作成時、CreateAndAddEntryToGroup が内部で
                // Addressables 本体の IsPathValidForEntry 相当の判定を行い、それが false かつメインアセットの
                // 型がエディタアセンブリ定義の場合。entry.ReadOnly が true になるのは、同じくパスが無効と
                // 判定されつつ、メインアセットの型がエディタアセンブリではない場合。この場合
                // CreateAndAddEntryToGroup は例外を投げず、address=guid の readOnly エントリを作成して
                // グループに追加してしまうため、AddressTeller としては拒否扱いにした上で、既に作られてしまった
                // そのエントリを取り除く必要がある。AssetFilter が Addressables 本体の判定を通した上で
                // Apply を呼んでいるため通常は起こらないはずだが、対象の settings とは別の
                // AddressableAssetSettings インスタンス（AddressableAssetSettingsDefaultObject.Settings）の
                // ConfigFolder を Addressables 本体が内部的に参照するため、既定以外の settings を明示的に
                // 対象にした呼び出しでは、両者の ConfigFolder が食い違いこの分岐に到達しうる
                // （詳細は ValidationStatus.EntryRejectedByAddressables の XML doc を参照）。
                // NullReferenceException で ApplyAll 全体を止めず、このアセットだけをエラーとして報告する。
                if (entry != null)
                    settings.RemoveAssetEntry(context.Guid);

                return new ValidationResult(
                    context,
                    ValidationStatus.EntryRejectedByAddressables,
                    $"Addressables refused to create/move a usable entry for '{context.Path}' into group '{group.Name}'.");
            }
            entry.SetAddress(winner.Address);

            // 最終ラベル = ラベル専用エントリのラベル ∪ 勝者候補のラベル。負けた候補のラベルは付けない。
            WriteLabels(settings, entry, WinnerSelector.ComposeFinalLabels(resolution, winner), CanRemoveLabels(resolution, suspendLabelRemoval));

            return result;
        }

        /// <summary>
        /// 書き込み対象エントリへ最終ラベル集合を書く。台帳（<see cref="AddressTellerLabelLedger"/>）へは
        /// エントリへ書く前に記録する（書いたのに台帳に無い、という状態を作らないため）。
        /// <see cref="AddressTellerSettings.RemoveStaleManagedLabels"/> が ON のときは、エントリ上のラベルのうち
        /// 台帳にあり最終ラベル集合に無いものを外し、1件ごとに Warning を出す。台帳に無いラベルには触れない。
        /// </summary>
        private static void WriteLabels(AddressableAssetSettings settings, AddressableAssetEntry entry, IReadOnlyCollection<string> finalLabels, bool allowRemoval)
        {
            AddressTellerLabelLedger.Record(finalLabels);

            foreach (var label in finalLabels)
            {
                settings.AddLabel(label);
                entry.SetLabel(label, true);
            }

            if (!allowRemoval || !AddressTellerSettings.RemoveStaleManagedLabels) return;

            // entry.labels は SetLabel で変更されるため、列挙しながら外せない。FindStaleManagedLabels が先に別リストへ集める。
            var stale = FindStaleManagedLabels(entry.labels, finalLabels);
            if (stale == null) return;

            foreach (var label in stale)
            {
                UnityEngine.Debug.LogWarning($"[AddressTeller] Removing stale managed label: guid={entry.guid}, group='{entry.parentGroup?.Name}', path='{entry.AssetPath}', label='{label}' (written by AddressTeller earlier, no longer produced by any rule for this asset).");
                entry.SetLabel(label, false);
            }
        }

        /// <summary>
        /// このアセットでラベルの除去を行ってよいか。評価にルール例外がある（本来出るラベルが現れていない可能性がある）、
        /// 呼び出し側が停止を指示した（Configure() 失敗・宣言フォルダ欠落）の
        /// いずれでもないこと。stale エントリ削除を止める条件と揃えてある。台帳に書けるかどうかは条件に含めない
        /// （除去はラン開始時の台帳だけに基づくので、記録の成否と独立。Predict とも食い違わない）。
        /// </summary>
        private static bool CanRemoveLabels(AddressResolution resolution, bool suspendLabelRemoval)
            => !suspendLabelRemoval && resolution.Errors.Count == 0;

        /// <summary>
        /// エントリ上のラベルのうち、台帳にあり（AddressTeller が書いたことがある）、かつ最終ラベル集合に無いものを
        /// Ordinal 順で返す（ログ・メッセージを決定的にするため）。該当が無ければ null（毎アセット呼ばれるため
        /// リストを作らない）。Apply と Predict が同じ判定を共有する。
        /// </summary>
        internal static List<string> FindStaleManagedLabels(HashSet<string> entryLabels, IReadOnlyCollection<string> finalLabels)
        {
            List<string> stale = null;
            foreach (var label in entryLabels)
            {
                if (!AddressTellerLabelLedger.IsManaged(label)) continue;
                if (finalLabels.Contains(label)) continue;
                stale ??= new List<string>();
                stale.Add(label);
            }

            // ラベル名は互いに異なるため、Ordinal 比較のソートで順序は一意に決まる。
            stale?.Sort(StringComparer.Ordinal);
            return stale;
        }

        /// <summary>
        /// 書き込みを行わず、<see cref="Apply"/> を実行した場合にこのアセットがどう変化するかを予測する。
        /// 判定分岐は Apply / Validate と1対1で対応させている。
        /// </summary>
        /// <param name="existingGroupNames">settings.groups から事前に構築したグループ名の集合。</param>
        /// <param name="ownedGroups">AddressTeller のいずれかのルールが Address() を宣言しているグループ名の集合。</param>
        /// <param name="autoCreateMissingGroups">
        /// <see cref="AddressTellerSettings.AutoCreateMissingGroups"/> の値。true の場合、未存在グループは
        /// <see cref="ValidationStatus.GroupNotFound"/> ではなく <see cref="ValidationStatus.GroupWillBeCreated"/>
        /// となり（IsOk=true）、AddOrUpdate として予測される（実際の作成は行わない）。
        /// </param>
        /// <param name="suspendStaleCleanup">
        /// このランで stale クリーンアップを止める場合に true（<see cref="EvaluationSetup.SuspendsStaleCleanup"/>。
        /// Configure() の失敗、または宣言フォルダの欠落があるとき）。true の場合、stale クリーンアップ（Remove の予測）を行わない。
        /// </param>
        /// <param name="canCreateGroups">
        /// <see cref="EvaluationSetup.CanCreateGroups"/>。false のとき、未存在グループは作成されず
        /// <see cref="ValidationStatus.GroupCreationFailed"/> として予測する（Apply の結果と合わせる）。
        /// </param>
        public static ApplyPrediction Predict(
            AssetContext context,
            AddressResolution resolution,
            AddressableAssetSettings settings,
            HashSet<string> existingGroupNames,
            HashSet<string> ownedGroups,
            bool autoCreateMissingGroups = false,
            bool suspendStaleCleanup = false,
            bool canCreateGroups = true)
        {
            var result = Validate(context, resolution, existingGroupNames, autoCreateMissingGroups, out var candidate, canCreateGroups);

            // Apply 側の CanRemoveLabels と同じ条件（ラベルの除去・除去通知を止める）。
            var allowLabelRemoval = !suspendStaleCleanup && resolution.Errors.Count == 0;

            if (result.Status == ValidationStatus.Skipped)
            {
                var entry = settings.FindAssetEntry(context.Guid);
                if (entry?.parentGroup != null
                    && ownedGroups.Contains(entry.parentGroup.Name)
                    && resolution.Errors.Count == 0
                    && !suspendStaleCleanup)
                {
                    if (AddressTellerSettings.CleanupStaleEntries)
                        return new ApplyPrediction(PredictedAction.Remove, result, null, entry.parentGroup.Name);

                    // CleanupStaleEntries が OFF なので削除しないが、ON なら削除される対象だったことを
                    // 通知する（UnmatchedEntryKept は IsOk=true の通知専用ステータス。書き込みも削除も行わない）。
                    var keptResult = new ValidationResult(
                        context,
                        ValidationStatus.UnmatchedEntryKept,
                        $"'{context.Path}' no longer matches any rule and would be removed from group '{entry.parentGroup.Name}' if Remove unmatched entries were on.");
                    return new ApplyPrediction(PredictedAction.NoOp, keptResult, null, null);
                }

                return new ApplyPrediction(PredictedAction.NoOp, result, null, null);
            }

            if (result.Status == ValidationStatus.LabelsOnly)
            {
                // ラベルのみルールは新規エントリを作らない。既存エントリが無ければ Apply しても何も変化しない。
                var existingEntryForLabels = settings.FindAssetEntry(context.Guid);
                if (existingEntryForLabels == null)
                    return new ApplyPrediction(PredictedAction.NoOp, result, null, null);

                // Apply 側と対称に、ラベル加算は所有権を問わない（既存エントリがあれば加算する）。
                // ただし ReadOnly なエントリ/グループには Apply 側と同様に書かないため、予測も NoOp にする。
                if (existingEntryForLabels.parentGroup == null
                    || existingEntryForLabels.ReadOnly || existingEntryForLabels.parentGroup.ReadOnly)
                    return new ApplyPrediction(PredictedAction.NoOp, result, null, null);

                // 既存エントリの address/group は維持しつつ、ラベルのみ既存分と最終ラベル集合（Apply 側と同じ合成）の和集合にする。
                // RemoveStaleManagedLabels が ON なら、Apply 側が外す台帳ラベルを既存分から除く。
                var labelsOnlyFinal = WinnerSelector.ComposeFinalLabels(resolution, null);
                var labelsOnlyLabels = PredictEntryLabels(existingEntryForLabels, labelsOnlyFinal, allowLabelRemoval, out var labelsOnlyStale);

                var labelsOnlyPredictedEntry = new SnapshotEntry
                {
                    Guid = context.Guid,
                    Address = existingEntryForLabels.address,
                    GroupName = existingEntryForLabels.parentGroup?.Name,
                    Labels = labelsOnlyLabels,
                };

                return new ApplyPrediction(PredictedAction.AddOrUpdate, result, labelsOnlyPredictedEntry, null,
                    BuildStaleLabelNotice(context, labelsOnlyStale));
            }

            if (!result.IsOk)
                return new ApplyPrediction(PredictedAction.NoOp, result, null, null);

            // candidate は Validate(..., out candidate) が Ok/GroupWillBeCreated の場合にセット済み
            // （同点なしの単独勝者）。
            var existingEntry = settings.FindAssetEntry(context.Guid);

            // 予測ラベルは、既存ラベルと最終ラベル集合（Apply 側と同じ合成。負けた候補のラベルは含まない）の和集合。
            // RemoveStaleManagedLabels が ON なら、Apply 側が外す台帳ラベルを既存分から除く。
            var labels = PredictEntryLabels(existingEntry, WinnerSelector.ComposeFinalLabels(resolution, candidate), allowLabelRemoval, out var staleLabels);

            var predictedEntry = new SnapshotEntry
            {
                Guid = context.Guid,
                Address = candidate.Address,
                GroupName = candidate.GroupName,
                Labels = labels,
            };

            return new ApplyPrediction(PredictedAction.AddOrUpdate, result, predictedEntry, null,
                BuildStaleLabelNotice(context, staleLabels));
        }

        /// <summary>
        /// Apply 後のエントリのラベル集合を予測する（Ordinal 順）。<see cref="WriteLabels"/> と同じ判定
        /// （<see cref="FindStaleManagedLabels"/>）を使う: 既存ラベルと最終ラベル集合の和集合から、
        /// <see cref="AddressTellerSettings.RemoveStaleManagedLabels"/> が ON のときだけ台帳ラベルの除去分を引く。
        /// <paramref name="staleLabels"/> は「台帳にあり最終集合に無い」既存ラベル（OFF のとき残る通知対象）。
        /// 該当が無ければ null。<paramref name="allowRemoval"/> が false なら除去も通知も行わない（常に null）。
        /// <paramref name="existingEntry"/> が null なら既存ラベルは無い。
        /// </summary>
        private static List<string> PredictEntryLabels(AddressableAssetEntry existingEntry, IReadOnlyCollection<string> finalLabels, bool allowRemoval, out List<string> staleLabels)
        {
            var labels = new HashSet<string>(finalLabels);
            staleLabels = null;

            if (existingEntry != null)
            {
                if (allowRemoval)
                    staleLabels = FindStaleManagedLabels(existingEntry.labels, finalLabels);
                foreach (var existingLabel in existingEntry.labels)
                    labels.Add(existingLabel);
                if (staleLabels != null && AddressTellerSettings.RemoveStaleManagedLabels)
                    foreach (var stale in staleLabels)
                        labels.Remove(stale);
            }

            return labels.OrderBy(l => l, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// 除去が OFF のとき、ON なら外されるラベルがあることを知らせる通知を作る。ON なら実際に外すので通知は不要
        /// （Diff の Changed に現れる）。該当が無ければ null。
        /// </summary>
        private static ValidationResult BuildStaleLabelNotice(AssetContext context, List<string> staleLabels)
        {
            if (staleLabels == null || AddressTellerSettings.RemoveStaleManagedLabels) return null;

            return new ValidationResult(
                context,
                ValidationStatus.StaleManagedLabelKept,
                $"'{context.Path}' carries label(s) [{string.Join(", ", staleLabels)}] that AddressTeller wrote earlier but no rule produces for it now; they would be removed if Remove stale managed labels were on.");
        }

        /// <summary>
        /// 削除されたアセットの GUID に対応するエントリが AddressTeller の所有するグループに
        /// 属している場合のみ削除する。所有していないグループ（ユーザーが手動で登録したエントリ等）には触れない。
        /// <see cref="AddressTellerSettings.CleanupStaleEntries"/> が true のときのみ削除する。
        /// ルール評価を伴わない（資産が既に存在しない）削除専用のエントリポイント。
        /// </summary>
        /// <param name="suspendStaleCleanup">
        /// このランで stale クリーンアップを止める場合に true（<see cref="EvaluationSetup.SuspendsStaleCleanup"/>）。
        /// Configure() の失敗（ownedGroups が信頼できない）か宣言フォルダの欠落（エントリが「無マッチ」に
        /// 見えているだけの可能性）のどちらかがあるとき true になり、その場合は削除を行わない。
        /// </param>
        /// <remarks>
        /// 資産自体の削除への追従であり、<see cref="AddressTellerSettings.MaxStaleRemovalsPerRun"/> の対象外。
        /// </remarks>
        /// <returns>削除を実行した場合はその内容。削除しなかった場合は null。</returns>
        public static ClearedEntry? RemoveEntryForDeletedAsset(
            string guid,
            AddressableAssetSettings settings,
            IReadOnlyCollection<string> ownedGroups,
            bool suspendStaleCleanup = false)
        {
            if (ownedGroups == null) return null;
            if (!AddressTellerSettings.CleanupStaleEntries) return null;
            if (suspendStaleCleanup) return null;

            var entry = FindStaleManagedEntry(guid, settings, ownedGroups);
            return entry == null ? null : StaleRemovalPlan.RemoveNoMatchingRuleEntry(settings, entry);
        }

        /// <summary>
        /// <paramref name="guid"/> のエントリが AddressTeller の所有するグループに属していれば返す（書き込みは行わない）。
        /// 所有していないグループ（ユーザーが手動で登録したエントリ等）のエントリや、エントリが無い場合は null。
        /// </summary>
        internal static AddressableAssetEntry FindStaleManagedEntry(
            string guid,
            AddressableAssetSettings settings,
            IReadOnlyCollection<string> ownedGroups)
        {
            var entry = settings.FindAssetEntry(guid);
            if (entry?.parentGroup == null) return null;
            if (!ownedGroups.Contains(entry.parentGroup.Name)) return null;
            return entry;
        }

        /// <summary>
        /// 所有するグループに属するエントリのうち、パスが Addressables のエントリとして構造的に無効になっている
        /// ものを列挙する（書き込みは行わない）。旧バージョンの AddressTeller が誤って作成したエントリ
        /// （ProjectSettings/*.asset 等プロジェクト外パスの readOnly エントリ、.preset/.asmdef、
        /// Editor フォルダ自体等）や、除外条件が後から拡張された場合の残骸を検出するためのもの。
        /// 「無効」の判定基準は <see cref="AssetFilter.IsPathValidForAddressablesEntry"/> が false になること。
        /// <see cref="AssetFilter.ShouldExcludeByPath"/> はこの否定そのもの（path が null の場合の早期リターンを
        /// 除き完全に同値）なので、そのまま流用している。
        /// ただし <see cref="AddressableAssetEntry.AssetPath"/> が空文字のエントリは対象外とする。GUID から
        /// パスが引けない（<c>AssetDatabase.GUIDToAssetPath</c> が空文字を返す）ケースには、
        /// ブランチ切替中・パッケージ未導入・まだ一度もインポートされていない（Refresh 前）など「一時的に
        /// 解決できないだけで資産自体は存在する（または後で存在するようになる）」ケースが含まれる
        /// （取得前の LFS ファイルはポインタのまま壊れたアセットとしてインポートされ、パスは引ける）。これらを構造的なパス無効（拡張子・Editor
        /// フォルダ等）と同列に扱って削除すると、正当なエントリを誤って消してしまう。
        /// なお削除済みの資産でも AssetPath が空になるとは限らない（GUIDToAssetPath が旧パスを返し続ける、
        /// エントリが旧パスをキャッシュし続ける、ことがある）。資産が本当に削除された場合の追従は
        /// <see cref="RemoveEntryForDeletedAsset"/>（GUID の削除通知を起点にする別経路）と、
        /// 利用者が確認して実行する Remove Entries for Missing Assets メニューに任せ、このメソッドは
        /// パスが引けているのに構造的に無効なケースだけを対象にする。
        /// Apply（<see cref="StaleRemovalPlan"/> への登録）と Predict（dry-run）の両方から共有する読み取り専用ステップ。
        /// </summary>
        internal static List<AddressableAssetEntry> FindInvalidPathManagedEntries(
            AddressableAssetSettings settings,
            IReadOnlyCollection<string> ownedGroups,
            string configFolder)
        {
            var result = new List<AddressableAssetEntry>();
            if (settings == null || ownedGroups == null || ownedGroups.Count == 0) return result;

            foreach (var group in settings.groups)
            {
                if (group == null || !ownedGroups.Contains(group.Name)) continue;

                foreach (var entry in group.entries)
                {
                    if (entry == null) continue;
                    if (string.IsNullOrEmpty(entry.AssetPath)) continue;
                    if (AssetFilter.ShouldExcludeByPath(entry.AssetPath, configFolder))
                        result.Add(entry);
                }
            }

            return result;
        }
    }
}
