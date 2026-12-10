using UnityEditor;

namespace AddressTeller.Editor
{
    /// <summary>
    /// GUID が指すアセットがもう存在しないかを判定する。
    /// 削除されたアセットは GUIDToAssetPath が旧パスを返し続けることがあり（.meta ごと消えて別 GUID で
    /// 同じパスに作り直された場合は空になる）、<c>AddressableAssetEntry.AssetPath</c> は旧パスのキャッシュを
    /// 持ち続けるため、どちらも単独では当てにならない。パスから GUID を逆引き（OnlyExistingAssets）して
    /// 元の GUID と一致するかで判定する。
    /// </summary>
    internal static class MissingAssetGuid
    {
        /// <summary><paramref name="guid"/> のアセットが存在しなければ true。</summary>
        public static bool IsMissing(string guid)
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(path)) return true;

            return AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets) != guid;
        }
    }
}
