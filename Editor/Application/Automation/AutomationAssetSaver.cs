using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// ファサードの書き込み操作が変えた Addressables のアセットだけをディスクへ保存する。
    /// <c>AssetDatabase.SaveAssets()</c> は呼ばない（無関係な未保存のアセットまで保存してしまうため）。
    /// 保存するのは、Addressables の設定と、実測の差分に現れたグループ、実行で作ったグループとそのスキーマのうち、
    /// いずれも <c>AssetDatabase.SaveAssetIfDirty</c> でダーティなものだけ。ラベル台帳はアセットではなく通常のファイルで、ラン末尾に自分で書き込む（保存済み）ので、ここでは扱わない。
    /// メニュー経路は保存しない（既存の挙動を変えない）。
    /// </summary>
    internal static class AutomationAssetSaver
    {
        /// <summary>
        /// 1 つのアセットを、ダーティなら保存する。アセットとして永続化されていないオブジェクト（テストのメモリ上の設定など）は何もしない。
        /// テストで、何を保存しようとしたかを記録するために差し替える（差し替えたら TearDown で必ず既定値へ戻すこと）。
        /// </summary>
        internal static Action<UnityEngine.Object> s_saveAssetIfDirty = DefaultSaveAssetIfDirty;

        private static void DefaultSaveAssetIfDirty(UnityEngine.Object asset)
        {
            if (asset != null && AssetDatabase.Contains(asset))
                AssetDatabase.SaveAssetIfDirty(asset);
        }

        /// <summary>
        /// Addressables の設定と、<paramref name="applied"/>（実測の差分）が触れたグループ、実行で新しく作られたグループ
        /// （<paramref name="createdGroupNames"/>。そのスキーマは別の .asset なので、グループと一緒に保存する）を、ダーティなら保存する。
        /// 保存に失敗しても操作の結果は変えず、失敗の理由を返す（呼び出し側が結果の Cautions に載せる）。成功なら null。
        /// </summary>
        internal static string SaveIfDirty(AddressableAssetSettings settings, SnapshotDiff applied, IReadOnlyList<string> createdGroupNames = null)
        {
            if (settings == null) return null;

            try
            {
                s_saveAssetIfDirty(settings);
                var names = new SortedSet<string>(TouchedGroupNames(applied), StringComparer.Ordinal);
                if (createdGroupNames != null) foreach (var created in createdGroupNames) names.Add(created);
                foreach (var name in names)
                {
                    var group = settings.FindGroup(name);
                    if (group == null) continue;

                    s_saveAssetIfDirty(group);
                    // グループのスキーマは、グループとは別の .asset として保存される。実行で作ったグループのスキーマは新規でダーティなので、
                    // グループと一緒に保存する（既存のグループのスキーマは、この操作では変えない）。
                    if (createdGroupNames != null && createdGroupNames.Contains(name))
                        foreach (var schema in group.Schemas)
                            if (schema != null) s_saveAssetIfDirty(schema);
                }
                return null;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[AddressTeller] The changes were applied, but saving the Addressables assets failed: {e.Message}");
                return e.Message;
            }
        }

        /// <summary>差分の追加・削除・変更が属するグループ名（前後どちらも）を、Ordinal 順・重複なしで返す。</summary>
        internal static IReadOnlyList<string> TouchedGroupNames(SnapshotDiff diff)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (diff != null)
            {
                foreach (var entry in diff.Added) names.Add(entry.GroupName);
                foreach (var entry in diff.Removed) names.Add(entry.GroupName);
                foreach (var (before, after) in diff.Changed)
                {
                    names.Add(before.GroupName);
                    names.Add(after.GroupName);
                }
            }

            return names.Where(n => !string.IsNullOrEmpty(n)).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }
    }
}
