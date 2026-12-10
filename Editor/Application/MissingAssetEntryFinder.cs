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

        public MissingAssetEntry(AddressableAssetEntry entry, string groupName)
        {
            Entry = entry;
            GroupName = groupName;
            Guid = entry.guid;
            Address = entry.address;
            CachedPath = entry.AssetPath;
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
        public static IReadOnlyList<MissingAssetEntry> Find(AddressableAssetSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var found = new List<MissingAssetEntry>();
            foreach (var group in settings.groups)
            {
                if (group == null) continue;

                foreach (var entry in group.entries)
                {
                    if (entry == null || string.IsNullOrEmpty(entry.guid)) continue;
                    if (!MissingAssetGuid.IsMissing(entry.guid)) continue;

                    found.Add(new MissingAssetEntry(entry, group.Name));
                }
            }

            return found
                .OrderBy(e => e.GroupName, StringComparer.Ordinal)
                .ThenBy(e => e.Guid, StringComparer.Ordinal)
                .ToList();
        }
    }
}
