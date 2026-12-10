using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>アセットが存在しなくなったエントリ1件の情報（削除対象の特定と一覧表示用）。</summary>
    internal readonly struct MissingAssetEntry
    {
        public AddressableAssetEntry Entry { get; }
        public string GroupName { get; }
        public string Guid { get; }
        public string Address { get; }

        /// <summary>Addressables がキャッシュしている旧パス（アセットが消えた後も残る。空のこともある）。</summary>
        public string CachedPath { get; }

        /// <summary>削除前のラベル（Ordinal 順）。手で1件だけ戻せるよう、削除ログに出す。</summary>
        public IReadOnlyList<string> Labels { get; }

        public MissingAssetEntry(AddressableAssetEntry entry, string groupName)
        {
            Entry = entry;
            GroupName = groupName;
            Guid = entry.guid;
            Address = entry.address;
            CachedPath = entry.AssetPath;
            Labels = entry.labels.OrderBy(l => l, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary><see cref="MissingAssetEntryFinder.Scan"/> の結果。</summary>
    internal readonly struct MissingAssetScan
    {
        /// <summary>アセットが存在しないエントリ（GroupName、Guid の Ordinal 昇順）。</summary>
        public IReadOnlyList<MissingAssetEntry> Missing { get; }

        /// <summary>取り込み待ち（<see cref="AssetExistence.PendingImport"/>）のため対象から外したエントリの件数。</summary>
        public int PendingImportCount { get; }

        public MissingAssetScan(IReadOnlyList<MissingAssetEntry> missing, int pendingImportCount)
        {
            Missing = missing;
            PendingImportCount = pendingImportCount;
        }
    }

    /// <summary>
    /// アセットが存在しなくなったエントリ（<see cref="MissingAssetGuid.IsMissing"/>）を全グループから列挙する。
    /// 読み取り専用。所有グループに限定しないのは、標準 UI で消せない ReadOnly の placeholder エントリが
    /// AddressTeller の所有外のグループにも存在しうるため。
    /// </summary>
    internal static class MissingAssetEntryFinder
    {
        /// <summary>GroupName、Guid の Ordinal 昇順で返す。</summary>
        /// <remarks>判定は AssetDatabase の現在の状態に基づく。呼び出し側が事前に <c>AssetDatabase.Refresh()</c> すること（<see cref="MissingAssetGuid"/> 参照）。</remarks>
        public static IReadOnlyList<MissingAssetEntry> Find(AddressableAssetSettings settings)
            => Scan(settings).Missing;

        /// <summary><see cref="Find"/> に加え、取り込み待ちとして除外したエントリの件数も返す。</summary>
        public static MissingAssetScan Scan(AddressableAssetSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var pendingImportCount = 0;
            var found = new List<MissingAssetEntry>();
            foreach (var group in settings.groups)
            {
                if (group == null) continue;

                foreach (var entry in group.entries)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.guid)) continue;

                    var existence = MissingAssetGuid.Classify(entry.guid);
                    if (existence == AssetExistence.PendingImport) pendingImportCount++;
                    if (existence != AssetExistence.Missing) continue;

                    found.Add(new MissingAssetEntry(entry, group.Name));
                }
            }

            var ordered = found
                .OrderBy(e => e.GroupName, StringComparer.Ordinal)
                .ThenBy(e => e.Guid, StringComparer.Ordinal)
                .ToList();
            return new MissingAssetScan(ordered, pendingImportCount);
        }
    }
}
