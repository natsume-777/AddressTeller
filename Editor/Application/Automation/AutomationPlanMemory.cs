using System;
using System.Collections.Generic;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 直近にプレビューした Plan の結果（切り詰めなし）を、操作名と PlanId をキーに少数だけ覚えておく。
    /// 実行呼び出しで状態が変わっていたとき（PlanMismatch）、前回の Plan と新しい Plan の差分要約を作るために使う
    /// （<see cref="PlanMismatchCalculator"/>）。PlanId は内容のハッシュで前回の内容を取り出せないので、覚えるのは呼び出し側（ファサード）の責務。
    /// ドメインリロードで消える。消えていれば差分要約は「前回の内容が分からない」と返す。
    /// 覚えるのは直近 <see cref="Capacity"/> 件まで（古いものから捨てる）。結果は大きくなりうるので、無制限に持たない。
    /// </summary>
    internal static class AutomationPlanMemory
    {
        /// <summary>覚えておく件数の上限。</summary>
        internal const int Capacity = 4;

        // 古い順。同じキーを覚え直したら末尾へ移す。
        private static readonly List<(string Operation, string PlanId, AddressTellerOperationResult Preview)> s_entries = new();

        /// <summary>覚えている件数（テスト用）。</summary>
        internal static int Count => s_entries.Count;

        /// <summary>プレビューの結果を覚える。PlanId が空（NoChanges・Refused）なら何もしない。</summary>
        internal static void Remember(string operation, string planId, AddressTellerOperationResult preview)
        {
            if (string.IsNullOrEmpty(planId) || preview == null) return;

            Forget(operation, planId);
            s_entries.Add((operation, planId, preview));
            while (s_entries.Count > Capacity) s_entries.RemoveAt(0);
        }

        /// <summary>覚えているプレビューの結果。無ければ null。</summary>
        internal static AddressTellerOperationResult Find(string operation, string planId)
        {
            foreach (var entry in s_entries)
            {
                if (string.Equals(entry.Operation, operation, StringComparison.Ordinal)
                    && string.Equals(entry.PlanId, planId, StringComparison.Ordinal))
                    return entry.Preview;
            }
            return null;
        }

        /// <summary>覚えているものを忘れる（実行を終えた Plan は古くなるため）。</summary>
        internal static void Forget(string operation, string planId)
            => s_entries.RemoveAll(e => string.Equals(e.Operation, operation, StringComparison.Ordinal)
                && string.Equals(e.PlanId, planId, StringComparison.Ordinal));

        /// <summary>すべて忘れる（テスト用）。</summary>
        internal static void Clear() => s_entries.Clear();
    }
}
