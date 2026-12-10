using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace AddressTeller.Editor
{
    /// <summary><see cref="MissingAssetGuid.Classify"/> の結果。</summary>
    internal enum AssetExistence
    {
        /// <summary>アセットはインポート済みで存在する。</summary>
        Exists = 0,

        /// <summary>アセットが存在しない（削除済み、別 GUID で作り直された、一度もインポートされていない等）。</summary>
        Missing = 1,

        /// <summary>
        /// ファイルと .meta はディスクにあり GUID も一致するが、AssetDatabase にまだ反映されていない
        /// （Unity の外で書き戻された直後など。Refresh すれば Exists になる）。
        /// .meta を読めず判定できなかった場合もここに含める（消さない側に倒すため。理由は区別しない）。
        /// </summary>
        PendingImport = 2,
    }

    /// <summary>
    /// GUID が指すアセットがもう存在しないかを判定する。
    /// 削除されたアセットは GUIDToAssetPath が旧パスを返し続けることがあり（.meta ごと消えて別 GUID で
    /// 同じパスに作り直された場合は空になる）、<c>AddressableAssetEntry.AssetPath</c> は旧パスのキャッシュを
    /// 持ち続けるため、どちらも単独では当てにならない。パスから GUID を逆引き（OnlyExistingAssets）して
    /// 元の GUID と一致するかで判定する。
    /// 判定は AssetDatabase の現在の状態に基づく。Unity の外で追加・変更されたファイルは、呼び出し側が
    /// 事前に <c>AssetDatabase.Refresh()</c> しないと反映されない（一度もインポートされていない GUID は
    /// パスが引けず、Refresh するまで Missing になる）。
    /// </summary>
    internal static class MissingAssetGuid
    {
        /// <summary><paramref name="guid"/> のアセットの状態を3値で返す。</summary>
        public static AssetExistence Classify(string guid)
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path)) return AssetExistence.Missing;

            if (AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets) == guid)
                return AssetExistence.Exists;

            // パスは引けるが、アセットとしては存在しない。ディスク上にファイルと、同じ GUID の .meta が
            // 揃っているなら、削除されたのではなく取り込み待ちとみなす。
            return IsOnDiskWithMatchingMeta(path, guid) ? AssetExistence.PendingImport : AssetExistence.Missing;
        }

        /// <summary><see cref="Classify"/> が <see cref="AssetExistence.Missing"/> を返すなら true。</summary>
        public static bool IsMissing(string guid) => Classify(guid) == AssetExistence.Missing;

        /// <summary>.meta の行の読み取り。テストで読めない .meta を再現するための差し替え点。</summary>
        internal static Func<string, IEnumerable<string>> ReadMetaLines = File.ReadLines;

        /// <summary>
        /// アセットのパス（プロジェクト相対、または Packages/ 配下の仮想パス）を、ディスク上の実パスに解決する。
        /// Packages/ 配下は、Package Manager が持つ解決済みの場所（埋め込み・local 参照を含む）を使う。
        /// </summary>
        internal static string ResolveFullPath(string path)
        {
            if (path.StartsWith("Packages/", StringComparison.Ordinal))
            {
                var info = PackageInfo.FindForAssetPath(path);
                if (info != null && !string.IsNullOrEmpty(info.resolvedPath))
                {
                    var relative = path.Substring(info.assetPath.Length).TrimStart('/');
                    return Path.GetFullPath(Path.Combine(info.resolvedPath, relative));
                }
            }

            return Path.GetFullPath(path);
        }

        private static bool IsOnDiskWithMatchingMeta(string path, string guid)
        {
            try
            {
                var full = ResolveFullPath(path);
                // フォルダのエントリは File.Exists が false になるため、Directory.Exists も見る。
                if (!File.Exists(full) && !Directory.Exists(full)) return false;

                var metaPath = full + ".meta";
                if (!File.Exists(metaPath)) return false;

                foreach (var line in ReadMetaLines(metaPath))
                {
                    if (line.StartsWith("guid:"))
                        return line.Substring("guid:".Length).Trim() == guid;
                }

                return false;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // 読めなかったときは、削除候補（Missing）ではなく取り込み待ちとして扱う。
                // 判定を誤ったときに失うのが「エントリの削除」である側に倒さないため。
                return true;
            }
        }
    }
}
