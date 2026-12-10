using System;
using System.Collections.Generic;

namespace AddressTeller.Editor
{
    /// <summary>
    /// <see cref="MissingAssetEntryFinder"/> が見つけたエントリを Addressables から取り除く。
    /// 確認・スナップショット取得は呼び出し側の責務（ダイアログや CLI から共通に使えるよう、ここは UI に依存しない）。
    /// ログは出さない。
    /// </summary>
    internal static class MissingAssetEntryRemover
    {
        /// <summary>
        /// <paramref name="targets"/> を1件ずつ、それが属するグループから直接取り除く。
        /// 各要素は削除の直前に <see cref="MissingAssetGuid.IsMissing"/> を評価し直し、アセットが戻っていたら
        /// 削除せず <c>SkippedRestored</c> に載せる（列挙から削除までの間にアセットが戻るケースへの備え）。
        /// settings.RemoveAssetEntry(guid) は FindAssetEntry 経由で意図しない側を消しうるため使わない
        /// （<see cref="AddressTellerClearService"/> と同じ理由）。
        /// </summary>
        /// <returns>
        /// <c>Removed</c>: 実際に取り除いたエントリ（入力順）。
        /// <c>SkippedRestored</c>: アセットが戻っていたため残したエントリ（入力順）。
        /// 既にグループから外れていたエントリはどちらにも含めない。
        /// </returns>
        public static (IReadOnlyList<MissingAssetEntry> Removed, IReadOnlyList<MissingAssetEntry> SkippedRestored) Remove(
            IReadOnlyList<MissingAssetEntry> targets)
        {
            if (targets == null) throw new ArgumentNullException(nameof(targets));

            var removed = new List<MissingAssetEntry>(targets.Count);
            var skipped = new List<MissingAssetEntry>();
            foreach (var target in targets)
            {
                var group = target.Entry?.parentGroup;
                if (group == null) continue;

                if (!MissingAssetGuid.IsMissing(target.Guid))
                {
                    skipped.Add(target);
                    continue;
                }

                group.RemoveAssetEntry(target.Entry);
                removed.Add(target);
            }

            return (removed, skipped);
        }
    }
}
