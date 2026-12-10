using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Packages/manifest.json の dependencies に書かれているのに、Package Manager で解決されていない
    /// （登録されていない、またはエラーを持つ）パッケージを見つける。未導入のパッケージ内のアセットは
    /// パスから GUID を引けないため、本当に存在しないアセットと区別できない。その警告の材料にする。
    /// 照合は manifest のキー（パッケージ名）と <see cref="PackageInfo.name"/> の一致で行う
    /// （local / git 参照でも manifest のキーはパッケージ名）。
    /// </summary>
    internal static class UnresolvedPackageChecker
    {
        /// <summary>現在のプロジェクトの manifest と、登録済みパッケージを照合する。読めなければ空を返す。</summary>
        public static IReadOnlyList<string> Find()
        {
            try
            {
                var manifestPath = Path.GetFullPath(Path.Combine("Packages", "manifest.json"));
                if (!File.Exists(manifestPath)) return Array.Empty<string>();

                var resolved = PackageInfo.GetAllRegisteredPackages()
                    .Where(p => p.errors == null || p.errors.Length == 0)
                    .Select(p => p.name);
                return FindUnresolved(File.ReadAllText(manifestPath), resolved);
            }
            catch (Exception)
            {
                // 警告の材料に過ぎないので、読めなくても修復自体は止めない。
                return Array.Empty<string>();
            }
        }

        /// <summary>
        /// manifest.json のテキストの dependencies のキーのうち、<paramref name="resolvedPackageNames"/> に
        /// 含まれないものを Ordinal 昇順で返す。dependencies が読み取れなければ空を返す。
        /// </summary>
        public static IReadOnlyList<string> FindUnresolved(string manifestJson, IEnumerable<string> resolvedPackageNames)
        {
            var resolved = new HashSet<string>(resolvedPackageNames ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            return ReadDependencyNames(manifestJson)
                .Where(name => !resolved.Contains(name))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>manifest の dependencies オブジェクトのキーを読む。値は文字列のみを想定する。</summary>
        internal static IReadOnlyList<string> ReadDependencyNames(string json)
        {
            var names = new List<string>();
            if (string.IsNullOrEmpty(json)) return names;

            var i = json.IndexOf("\"dependencies\"", StringComparison.Ordinal);
            if (i < 0) return names;

            i = json.IndexOf('{', i);
            if (i < 0) return names;
            i++;

            while (true)
            {
                SkipWhitespace(json, ref i);
                if (i >= json.Length || json[i] == '}') break;

                if (!TryReadString(json, ref i, out var key)) return new List<string>();
                SkipWhitespace(json, ref i);
                if (i >= json.Length || json[i] != ':') return new List<string>();
                i++;
                SkipWhitespace(json, ref i);
                if (!TryReadString(json, ref i, out _)) return new List<string>();
                names.Add(key);

                SkipWhitespace(json, ref i);
                if (i < json.Length && json[i] == ',') i++;
            }

            return names;
        }

        private static void SkipWhitespace(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        private static bool TryReadString(string s, ref int i, out string value)
        {
            value = null;
            if (i >= s.Length || s[i] != '"') return false;
            i++;

            var sb = new StringBuilder();
            while (i < s.Length)
            {
                var c = s[i++];
                if (c == '"')
                {
                    value = sb.ToString();
                    return true;
                }

                if (c == '\\' && i < s.Length) c = s[i++];
                sb.Append(c);
            }

            return false;
        }
    }
}
