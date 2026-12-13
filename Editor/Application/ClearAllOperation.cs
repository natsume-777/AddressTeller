using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Clear All Addresses &amp; Labels の操作層。<see cref="Plan"/> は何も書かずに消す対象を数え上げ、<see cref="Execute"/> は
    /// Clear スナップショットを保存してから消す。どちらも <c>EditorUtility.Display*</c>・ウィンドウ・進捗バーを呼ばず、
    /// 事前の Refresh はしない（Execute の Clear スナップショット保存だけ、SnapshotFolder が Assets 配下なら、
    /// <c>refreshAssetDatabase</c> が true（既定）のとき Refresh が走る）。
    /// ログと通知は呼び出し側の責務（ただし所有権判定のルール構成エラーは、
    /// ルール評価基盤が Error をログする）。CLI（ClearCLI）はこの層に載せ替えていない。
    /// </summary>
    internal static class ClearAllOperation
    {
        /// <summary>指紋に入れる操作種。</summary>
        internal const string OperationKind = "ClearAll";

        /// <summary>
        /// 消す対象を数え上げ、Plan を作る。何も書かない。設定ゲート → 重複エントリ検出 → 所有グループの解決
        /// （<see cref="ClearScope.Managed"/> のとき）の順に進み、途中で止まった場合は <see cref="ClearAllPlan.State"/> に理由を載せて返す。
        /// </summary>
        /// <param name="scope"><see cref="ClearScope.Managed"/> は所有グループのエントリだけ、<see cref="ClearScope.All"/> は全エントリ。</param>
        /// <param name="rules">
        /// 所有権判定に使うルール（<see cref="ClearScope.Managed"/> のときだけ使う）。null なら <see cref="RuleCollector.CollectRules"/>
        /// （有効・無効を問わず全ルール）。
        /// </param>
        public static ClearAllPlan Plan(AddressableAssetSettings settings, ClearScope scope, IReadOnlyList<AddressRuleBase> rules = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            if (!gate.Success)
                return ClearAllPlan.Stopped(scope, ClearAllPlanState.SettingsLoadFailed, gateFailure: SettingsGateFailure.From(gate));

            // 同一 guid が2つ以上のグループにまたがって存在する状態では、どちらのエントリを消すのが正しいかを
            // AddressTeller は判断できない。スナップショット保存より前（Plan の段階）で止める
            // （逆順だと、重複 guid を含む読み込み不能なスナップショットが残ってしまう）。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
                return ClearAllPlan.Stopped(scope, ClearAllPlanState.DuplicateAssetEntry, duplicateDetails: duplicates);

            HashSet<string> ownedGroups = null;
            if (scope == ClearScope.Managed)
            {
                // ルールの Configure() が1件でも失敗していると ownedGroups（所有権判定）が信頼できない。
                // 破壊的操作である Clear はこの状態のまま進めない。
                if (!TryResolveOwnedGroups(settings, rules ?? RuleCollector.CollectRules(), out ownedGroups, out var abortDetail))
                    return ClearAllPlan.Stopped(scope, ClearAllPlanState.OwnershipUnreliable, ownershipError: abortDetail);
            }

            // Clear が消す対象と同じ範囲（Clear は GroupName、Guid の Ordinal 昇順で消す）。
            var targets = new List<SnapshotEntry>();
            foreach (var group in settings.groups)
            {
                if (group == null) continue;
                if (scope == ClearScope.Managed && !ownedGroups.Contains(group.Name)) continue;

                foreach (var entry in group.entries)
                {
                    if (entry == null) continue;
                    targets.Add(new SnapshotEntry
                    {
                        Guid = entry.guid,
                        Address = entry.address,
                        GroupName = group.Name,
                        Labels = entry.labels.OrderBy(l => l, StringComparer.Ordinal).ToList(),
                    });
                }
            }

            var ordered = targets
                .OrderBy(t => t.GroupName, StringComparer.Ordinal)
                .ThenBy(t => t.Guid, StringComparer.Ordinal)
                .ToList();

            var lines = ordered.Select(e => new KeyValuePair<string, string>("Clear", PlanFingerprint.DescribeEntry(e))).ToList();
            var fingerprint = PlanFingerprint.Compute(
                OperationKind,
                new[] { new KeyValuePair<string, string>("scope", scope.ToString()) },
                lines,
                inputHash: string.Empty);

            return new ClearAllPlan(scope, ClearAllPlanState.Ready, ordered, ownedGroups, fingerprint);
        }

        /// <summary>
        /// Plan を実行する。設定ゲート → 重複エントリ検出 → Clear スナップショットの保存 → 削除の順に進み、
        /// 途中で止めた場合は書き込まずに理由を結果で返す。確認ダイアログは呼び出し側の責務。
        /// スナップショットを保存できなければ、戻せない削除をしないよう中止する。
        /// Plan をそのまま書く。指紋の照合は呼び出し側の責務で、Execute は Plan を再計算しない
        /// （再検査するのは設定ゲートと重複 GUID だけ）。Clear スナップショットの保存で、SnapshotFolder が Assets 配下で、
        /// <c>refreshAssetDatabase</c> が true（既定）なら <see cref="SnapshotFileHelper.RefreshIfInsideAssets"/> が AssetDatabase.Refresh を呼ぶ。
        /// 前の呼び出しで得た Plan を実行するときは、呼び出し側が Plan を作り直して Fingerprint を照合し、作り直した Plan を渡す。
        /// </summary>
        /// <param name="beforeWrite">
        /// Clear スナップショットの保存後、最初の Addressables への書き込み（エントリの削除）に進む直前に 1 回呼ぶ（引数は保存したスナップショットのパス）。
        /// 途中で止めた場合は呼ばない。ファサードが、書き込みに着手したことを結果ファイルへ残すために使う。メニューは渡さない。
        /// </param>
        /// <param name="refreshAssetDatabase">false なら、Clear スナップショットの保存先が Assets 配下でも AssetDatabase.Refresh を呼ばない。メニューは既定の true。</param>
        public static ClearAllResult Execute(AddressableAssetSettings settings, ClearAllPlan plan, Action<string> beforeWrite = null, bool refreshAssetDatabase = true)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            if (!AddressTellerSettings.EnsureLoaded().Success)
                return ClearAllResult.Stopped(ClearAllOutcome.SettingsLoadFailed);

            if (plan.State != ClearAllPlanState.Ready)
                return ClearAllResult.Stopped(ClearAllOutcome.PlanNotReady);

            // Plan の後に重複が混ざっていないかを、書く直前にもう一度確かめる。
            var duplicates = DuplicateAssetEntryDetector.Detect(settings);
            if (duplicates.Count > 0)
                return ClearAllResult.Stopped(ClearAllOutcome.DuplicateAssetEntry, duplicates: duplicates);

            var snapshotPath = AddressTellerClearSnapshotService.CaptureAndSave(settings, out var snapshotError, refreshAssetDatabase);
            if (snapshotPath == null)
                return ClearAllResult.Stopped(ClearAllOutcome.SnapshotFailed, snapshotError: snapshotError);

            beforeWrite?.Invoke(snapshotPath);

            var cleared = AddressTellerClearService.Clear(settings, plan.Scope, plan.OwnedGroups);
            return new ClearAllResult(ClearAllOutcome.Cleared, cleared, snapshotPath, null, null);
        }

        /// <summary>
        /// scope=Managed でのクリア系操作（この操作層と <see cref="AddressTellerMenu.ClearCLI"/>）が共有する、ownedGroups
        /// （所有権判定）の解決処理。ルールの Configure() が1件でも失敗している場合、ownedGroups は信頼できないため false を返し、
        /// <paramref name="abortDetail"/> に失敗したルールごとの詳細メッセージを返す
        /// （RuleCollector.CollectRules() は無効化中のルールも含むため、Project Settings でルールを無効化しても
        /// この中止は解除されない旨も含める）。
        /// </summary>
        internal static bool TryResolveOwnedGroups(AddressableAssetSettings settings, IReadOnlyList<AddressRuleBase> rules, out HashSet<string> ownedGroups, out string abortDetail)
        {
            var setup = RuleEvaluationPipeline.BuildSetup(settings, rules);
            if (setup.ConfigureFailures.Count > 0)
            {
                var detail = string.Join("; ", setup.ConfigureFailures.Select(f => f.Message));
                abortDetail = $"{setup.ConfigureFailures.Count} rule(s) failed to configure; group ownership cannot be trusted for scope=Managed. {detail} "
                    + "Disabling the rule in Project Settings will not resolve this (RuleCollector still collects disabled rules for ownership tracking); fix the rule's Configure() instead.";
                ownedGroups = null;
                return false;
            }

            ownedGroups = setup.OwnedGroups;
            abortDetail = null;
            return true;
        }
    }

    /// <summary><see cref="ClearAllPlan"/> の状態。<see cref="Ready"/> 以外は、実行できない理由。</summary>
    internal enum ClearAllPlanState
    {
        /// <summary>消す対象が確定し、実行できる（対象が 0 件のこともある）。</summary>
        Ready,

        /// <summary>設定ファイルを読み込めず、何も評価しなかった。</summary>
        SettingsLoadFailed,

        /// <summary>同一アセットのエントリが複数グループにあり、評価を止めた。</summary>
        DuplicateAssetEntry,

        /// <summary>ルールの Configure() が失敗しており、所有権判定を信頼できないため止めた（<see cref="ClearScope.Managed"/> のみ）。</summary>
        OwnershipUnreliable,
    }

    /// <summary>Clear All の Plan。消す対象のエントリ（削除前の状態）と指紋を持つ。</summary>
    internal sealed class ClearAllPlan
    {
        internal static ClearAllPlan Stopped(
            ClearScope scope,
            ClearAllPlanState state,
            IReadOnlyList<ValidationResult> duplicateDetails = null,
            string ownershipError = null,
            SettingsGateFailure gateFailure = null)
            => new ClearAllPlan(scope, state, null, null, string.Empty, duplicateDetails, ownershipError, gateFailure);

        internal ClearAllPlan(
            ClearScope scope,
            ClearAllPlanState state,
            IReadOnlyList<SnapshotEntry> targets,
            IReadOnlyCollection<string> ownedGroups,
            string fingerprint,
            IReadOnlyList<ValidationResult> duplicateDetails = null,
            string ownershipError = null,
            SettingsGateFailure gateFailure = null)
        {
            GateFailure = gateFailure;
            Scope = scope;
            State = state;
            Targets = targets ?? Array.Empty<SnapshotEntry>();
            OwnedGroups = ownedGroups;
            Fingerprint = fingerprint ?? string.Empty;
            DuplicateDetails = duplicateDetails ?? Array.Empty<ValidationResult>();
            OwnershipError = ownershipError;
        }

        public ClearScope Scope { get; }

        /// <summary>設定ゲートの失敗の内訳（設定ファイルか台帳か）。<see cref="ClearAllPlanState.SettingsLoadFailed"/> でなければ null。</summary>
        public SettingsGateFailure GateFailure { get; }

        public ClearAllPlanState State { get; }

        /// <summary>消すエントリ（削除前の状態。GroupName、Guid の Ordinal 昇順）。<see cref="ClearAllPlanState.Ready"/> 以外は空。</summary>
        public IReadOnlyList<SnapshotEntry> Targets { get; }

        /// <summary>消すエントリの数。</summary>
        public int EntryCount => Targets.Count;

        /// <summary>所有グループ名（<see cref="ClearScope.Managed"/> のときだけ。<see cref="ClearScope.All"/> は null）。</summary>
        public IReadOnlyCollection<string> OwnedGroups { get; }

        /// <summary><see cref="ClearAllPlanState.DuplicateAssetEntry"/> のときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }

        /// <summary><see cref="ClearAllPlanState.OwnershipUnreliable"/> のときの理由（ルールごとの失敗メッセージを含む）。それ以外は null。</summary>
        public string OwnershipError { get; }

        /// <summary>操作種・スコープ・消すエントリの全件から作った指紋（<see cref="PlanFingerprint"/>）。<see cref="ClearAllPlanState.Ready"/> 以外は空文字。</summary>
        public string Fingerprint { get; }
    }

    /// <summary><see cref="ClearAllOperation.Execute"/> の結末。</summary>
    internal enum ClearAllOutcome
    {
        /// <summary>Clear スナップショットを保存し、エントリを消した。</summary>
        Cleared,

        /// <summary>設定ファイルを読み込めず、何も書かなかった。</summary>
        SettingsLoadFailed,

        /// <summary>Plan が実行できる状態ではなく（<see cref="ClearAllPlanState.Ready"/> ではない）、何も書かなかった。</summary>
        PlanNotReady,

        /// <summary>同一アセットのエントリが複数グループにあり、何も書かなかった。</summary>
        DuplicateAssetEntry,

        /// <summary>Clear スナップショットを保存できず、何も消さなかった。</summary>
        SnapshotFailed,
    }

    /// <summary><see cref="ClearAllOperation.Execute"/> の結果。</summary>
    internal sealed class ClearAllResult
    {
        internal ClearAllResult(
            ClearAllOutcome outcome,
            IReadOnlyList<ClearedEntry> cleared,
            string snapshotPath,
            string snapshotError,
            IReadOnlyList<ValidationResult> duplicates)
        {
            Outcome = outcome;
            Cleared = cleared ?? Array.Empty<ClearedEntry>();
            SnapshotPath = snapshotPath;
            SnapshotError = snapshotError;
            DuplicateDetails = duplicates ?? Array.Empty<ValidationResult>();
        }

        internal static ClearAllResult Stopped(
            ClearAllOutcome outcome,
            string snapshotError = null,
            IReadOnlyList<ValidationResult> duplicates = null)
            => new ClearAllResult(outcome, null, null, snapshotError, duplicates);

        public ClearAllOutcome Outcome { get; }

        /// <summary>消したエントリ（GroupName、Guid の Ordinal 昇順）。</summary>
        public IReadOnlyList<ClearedEntry> Cleared { get; }

        /// <summary>削除前に保存した Clear スナップショットの絶対パス。保存していなければ null。</summary>
        public string SnapshotPath { get; }

        /// <summary><see cref="ClearAllOutcome.SnapshotFailed"/> のときの理由。それ以外は null。</summary>
        public string SnapshotError { get; }

        /// <summary><see cref="ClearAllOutcome.DuplicateAssetEntry"/> のときの重複の詳細。それ以外は空。</summary>
        public IReadOnlyList<ValidationResult> DuplicateDetails { get; }
    }
}
