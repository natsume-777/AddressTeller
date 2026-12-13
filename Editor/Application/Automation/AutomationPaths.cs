using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;

namespace AddressTeller.Editor
{
    /// <summary>
    /// ファサードが引数として受け取るパスの範囲の検査。範囲外のパス（プロジェクト外、スナップショットの保存先の外、
    /// 命名規則に合わないファイル）は操作の本体へ渡さず、呼び出し側が <see cref="AddressTellerRefusalReasons.PathOutOfScope"/>
    /// で返す。エージェントが任意のファイルを読む入口にならないための境界でもある。
    /// </summary>
    internal static class AutomationPaths
    {
        /// <summary>アセットパスの存在判定。AssetDatabase への依存をここに閉じ、テストでは差し替える。</summary>
        internal static Func<string, bool> s_assetExists = path => AssetDatabase.IsValidFolder(path) || !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path));

        /// <summary>
        /// アセットパスの一覧を検査して正規化する（区切りを "/" にそろえ、末尾の "/" を除く）。
        /// 空の一覧・空のパス・Assets と Packages の外・"." や ".." を含むパス・AssetDatabase に無いパスは範囲外。
        /// 見つからなかったパスは Refresh していない可能性があるので、<paramref name="error"/> で案内する。
        /// </summary>
        internal static bool TryNormalizeAssetPaths(IReadOnlyList<string> paths, out List<string> normalized, out string error)
        {
            normalized = new List<string>();

            if (paths == null || paths.Count == 0)
            {
                error = "paths is empty. Pass one or more asset paths under Assets/ or Packages/.";
                return false;
            }

            var notFound = new List<string>();
            foreach (var raw in paths)
            {
                if (string.IsNullOrWhiteSpace(raw))
                {
                    error = "paths contains an empty path.";
                    return false;
                }

                var path = raw.Trim().Replace('\\', '/').TrimEnd('/');
                if (!IsUnderAssetRoot(path))
                {
                    error = $"'{raw}' is outside the project's asset folders. Use a path under Assets/ or Packages/ (for example 'Assets/Foo/Bar.prefab').";
                    return false;
                }

                if (path.Split('/').Any(segment => segment == "." || segment == ".." || segment.Length == 0))
                {
                    error = $"'{raw}' contains an empty, '.' or '..' segment.";
                    return false;
                }

                if (!s_assetExists(path))
                {
                    notFound.Add(raw);
                    continue;
                }

                normalized.Add(path);
            }

            if (notFound.Count > 0)
            {
                error = $"{notFound.Count} path(s) are not assets in the AssetDatabase: {string.Join(", ", notFound.Take(5))}"
                    + (notFound.Count > 5 ? ", ..." : string.Empty)
                    + ". If the files were just added or changed outside the Editor, call RefreshAssetDatabase and retry.";
                return false;
            }

            error = null;
            return true;
        }

        private static bool IsUnderAssetRoot(string path)
            => path == "Assets" || path == "Packages"
                || path.StartsWith("Assets/", StringComparison.Ordinal)
                || path.StartsWith("Packages/", StringComparison.Ordinal);

        /// <summary>
        /// スナップショットのファイル名の命名規則（<c>AddressTellerSnapshot_*.json</c>）。ListSnapshots が返す範囲と、
        /// <see cref="TryResolveSnapshotPath"/> が受け付ける範囲を同じにするため、両方がこの判定を使う。
        /// </summary>
        internal static bool IsSnapshotFileName(string fileName)
            => !string.IsNullOrEmpty(fileName)
                && fileName.StartsWith(SnapshotFileHelper.FilePrefix, StringComparison.Ordinal)
                && fileName.EndsWith(SnapshotFileHelper.FileExtension, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// スナップショットのパスを検査して絶対パスにする。<paramref name="snapshotFolderAbsolute"/>（Auto・Clear を含む配下）の
        /// 中にある、<c>AddressTellerSnapshot_*.json</c> の命名規則に合うファイルだけが範囲内。ファイルが実在するかはここでは見ない
        /// （読み込みの失敗として別に扱う）。
        /// </summary>
        internal static bool TryResolveSnapshotPath(string path, string snapshotFolderAbsolute, out string fullPath, out string error)
        {
            fullPath = null;

            if (string.IsNullOrWhiteSpace(path))
            {
                error = "The snapshot path is empty. Use a path returned by ListSnapshots.";
                return false;
            }

            // Windows は区間の末尾のドット・空白を無視する（"Auto." は "Auto" と同じフォルダを指す）。また ":" を含む区間は
            // NTFS の代替データストリーム名（"Auto::$INDEX_ALLOCATION" は Auto フォルダ自身を指す）になりうる。どちらも GetFullPath の後では
            // 畳まれて見分けがつかず、Auto の保護（フォルダ名での判定）をすり抜けうるので、元の入力で弾く。
            // "." と ".." は区間として別に扱う。先頭のドライブ指定（"C:"）の ":" だけは許す。
            var segments = path.Trim().Split('/', '\\');
            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                if (segment.Length == 0 || segment == "." || segment == "..") continue;
                if (segment[segment.Length - 1] == '.' || segment[segment.Length - 1] == ' ')
                {
                    error = $"'{path}' has a folder or file name that ends with a dot or a space. Use a path returned by ListSnapshots.";
                    return false;
                }

                var isDriveSpecifier = i == 0 && segment.Length == 2 && char.IsLetter(segment[0]) && segment[1] == ':';
                if (!isDriveSpecifier && segment.IndexOf(':') >= 0)
                {
                    error = $"'{path}' has a folder or file name that contains ':'. Use a path returned by ListSnapshots.";
                    return false;
                }
            }

            string full;
            string folder;
            try
            {
                full = Path.GetFullPath(path.Trim());
                folder = Path.GetFullPath(snapshotFolderAbsolute).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException || e is System.Security.SecurityException)
            {
                error = $"'{path}' is not a valid path: {e.Message}";
                return false;
            }

            if (!full.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                error = $"'{path}' is outside the snapshot folder. Use a path returned by ListSnapshots.";
                return false;
            }

            var fileName = Path.GetFileName(full);
            if (!IsSnapshotFileName(fileName))
            {
                error = $"'{fileName}' does not match the snapshot file naming rule ({SnapshotFileHelper.FilePrefix}*{SnapshotFileHelper.FileExtension}).";
                return false;
            }

            fullPath = full;
            error = null;
            return true;
        }
    }
}
