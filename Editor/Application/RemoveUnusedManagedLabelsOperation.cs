using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Remove Unused Managed Labels の操作層。<see cref="Plan"/> は何も書かずに、AddressTeller が書いたことがあり
    /// いまどのエントリにも使われていないラベルの定義を数え上げ、<see cref="Execute"/> はその定義を削除する。
    /// どちらも <c>EditorUtility.Display*</c>・ウィンドウ・進捗バーを呼ばず、AssetDatabase を Refresh しない。
    /// 削除ごとの Warning は <see cref="UnusedManagedLabelCleaner.Remove"/> が出す（破壊的操作を個別にログする）。
    /// </summary>
    internal static class RemoveUnusedManagedLabelsOperation
    {
        /// <summary>指紋に入れる操作種。</summary>
        internal const string OperationKind = "RemoveUnusedManagedLabels";

        /// <summary>
        /// 削除するラベル定義を数え上げ、Plan を作る。何も書かない。設定ファイルを読み込めなければ（ログを出さずに）
        /// <see cref="RemoveUnusedManagedLabelsPlan.SettingsLoadFailed"/> が true の Plan を返す。
        /// </summary>
        public static RemoveUnusedManagedLabelsPlan Plan(AddressableAssetSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            if (!gate.Success)
                return new RemoveUnusedManagedLabelsPlan(null, string.Empty, settingsLoadFailed: true, gateFailure: SettingsGateFailure.From(gate));

            var unused = UnusedManagedLabelCleaner.FindUnused(settings);

            // 削除するラベル名の全件（ラベル台帳にあり、定義があり、どのエントリにも付いていないもの）から作る。
            var lines = unused.Select(l => PlanFingerprint.Line("Label", l)).ToList();
            var fingerprint = PlanFingerprint.Compute(OperationKind, null, lines, inputHash: string.Empty);

            return new RemoveUnusedManagedLabelsPlan(unused, fingerprint);
        }

        /// <summary>
        /// Plan のラベル定義を削除し、ラベル台帳からも外す。設定ゲートに失敗したときは何も書かずに理由を結果で返す。
        /// 確認ダイアログは呼び出し側の責務。
        /// Plan をそのまま書く。指紋の照合は呼び出し側の責務で、Execute は Plan を再計算しない
        /// （再検査するのは設定ゲートだけ）。
        /// 前の呼び出しで得た Plan を実行するときは、呼び出し側が Plan を作り直して Fingerprint を照合し、作り直した Plan を渡す。
        /// </summary>
        /// <param name="beforeWrite">
        /// 設定ゲートを通り、最初の書き込み（ラベル定義の削除）に進む直前に 1 回呼ぶ。設定ゲートで止めた場合は呼ばない。
        /// ファサードが、書き込みに着手したことを結果ファイルへ残すために使う。メニューは渡さない。
        /// </param>
        public static RemoveUnusedManagedLabelsResult Execute(AddressableAssetSettings settings, RemoveUnusedManagedLabelsPlan plan, Action beforeWrite = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (plan == null) throw new ArgumentNullException(nameof(plan));

            // plan.SettingsLoadFailed 側はログを出さずに返す。メニューからは到達しない（Plan が失敗ならメニューは
            // Plan の段階で 1 回ログして止まる）。設定が読めなかった古い Plan を再利用する呼び出し側への安全網。
            if (!AddressTellerSettings.EnsureLoaded().Success || plan.SettingsLoadFailed)
                return new RemoveUnusedManagedLabelsResult(RemoveUnusedManagedLabelsOutcome.SettingsLoadFailed, null);

            beforeWrite?.Invoke();

            UnusedManagedLabelCleaner.Remove(settings, plan.Labels);
            return new RemoveUnusedManagedLabelsResult(RemoveUnusedManagedLabelsOutcome.Removed, plan.Labels);
        }
    }

    /// <summary>Remove Unused Managed Labels の Plan。削除するラベル定義（Ordinal 順）と指紋を持つ。</summary>
    internal sealed class RemoveUnusedManagedLabelsPlan
    {
        internal RemoveUnusedManagedLabelsPlan(IReadOnlyList<string> labels, string fingerprint, bool settingsLoadFailed = false, SettingsGateFailure gateFailure = null)
        {
            GateFailure = gateFailure;
            Labels = labels ?? Array.Empty<string>();
            Fingerprint = fingerprint ?? string.Empty;
            SettingsLoadFailed = settingsLoadFailed;
        }

        /// <summary>Plan の時点で設定ファイルを読み込めなかった（何も評価していない）。</summary>
        public bool SettingsLoadFailed { get; }

        /// <summary>設定ゲートの失敗の内訳（設定ファイルか台帳か）。<see cref="SettingsLoadFailed"/> でなければ null。</summary>
        public SettingsGateFailure GateFailure { get; }

        /// <summary>削除するラベル定義（Ordinal 順）。</summary>
        public IReadOnlyList<string> Labels { get; }

        /// <summary>操作種と、削除するラベル名の全件から作った指紋（<see cref="PlanFingerprint"/>）。設定読み込み失敗の Plan は空文字。</summary>
        public string Fingerprint { get; }
    }

    /// <summary><see cref="RemoveUnusedManagedLabelsOperation.Execute"/> の結末。</summary>
    internal enum RemoveUnusedManagedLabelsOutcome
    {
        /// <summary>ラベル定義を削除した（Plan が空なら何も削除していない）。</summary>
        Removed,

        /// <summary>設定ファイルを読み込めず、何も書かなかった。</summary>
        SettingsLoadFailed,
    }

    /// <summary><see cref="RemoveUnusedManagedLabelsOperation.Execute"/> の結果。</summary>
    internal sealed class RemoveUnusedManagedLabelsResult
    {
        internal RemoveUnusedManagedLabelsResult(RemoveUnusedManagedLabelsOutcome outcome, IReadOnlyList<string> removed)
        {
            Outcome = outcome;
            Removed = removed ?? Array.Empty<string>();
        }

        public RemoveUnusedManagedLabelsOutcome Outcome { get; }

        /// <summary>削除したラベル定義（Ordinal 順）。</summary>
        public IReadOnlyList<string> Removed { get; }
    }
}
