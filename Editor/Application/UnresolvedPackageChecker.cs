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
        /// <summary>
        /// 現在のプロジェクトの manifest と、登録済みパッケージを照合する。読めない・照合できないときは
        /// <see cref="UnresolvedPackageCheck.Checked"/> が false の結果を返す（例外は投げない）。
        /// </summary>
        public static UnresolvedPackageCheck Find()
        {
            try
            {
                var manifestPath = Path.GetFullPath(Path.Combine("Packages", "manifest.json"));
                if (!File.Exists(manifestPath))
                    return UnresolvedPackageCheck.Failed("Packages/manifest.json was not found.");

                var resolved = PackageInfo.GetAllRegisteredPackages()
                    .Where(p => p.errors == null || p.errors.Length == 0)
                    .Select(p => p.name);
                return Check(File.ReadAllText(manifestPath), resolved);
            }
            catch (Exception e)
            {
                // 警告の材料に過ぎないので、照合できなくても修復自体は止めない。呼び出し側が結果で判断する。
                return UnresolvedPackageCheck.Failed(e.Message);
            }
        }

        /// <summary>
        /// manifest.json のテキストの dependencies のキーのうち、<paramref name="resolvedPackageNames"/> に
        /// 含まれないものを Ordinal 昇順で返す。dependencies が読み取れなければ、照合できなかった結果を返す。
        /// </summary>
        public static UnresolvedPackageCheck Check(string manifestJson, IEnumerable<string> resolvedPackageNames)
        {
            if (!TryReadDependencyNames(manifestJson, out var names))
                return UnresolvedPackageCheck.Failed("The dependencies of Packages/manifest.json could not be read.");

            var resolved = new HashSet<string>(resolvedPackageNames ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            return UnresolvedPackageCheck.Succeeded(names
                .Where(name => !resolved.Contains(name))
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToList());
        }

        /// <summary>manifest の dependencies オブジェクトのキーを読む。値は文字列のみを想定する。読めなければ false。</summary>
        internal static bool TryReadDependencyNames(string json, out List<string> names)
        {
            names = new List<string>();
            if (string.IsNullOrEmpty(json)) return false;

            var i = json.IndexOf("\"dependencies\"", StringComparison.Ordinal);
            if (i < 0) return false;

            i = json.IndexOf('{', i);
            if (i < 0) return false;
            i++;

            while (true)
            {
                SkipWhitespace(json, ref i);
                if (i >= json.Length) return false;
                if (json[i] == '}') break;

                if (!TryReadString(json, ref i, out var key)) return false;
                SkipWhitespace(json, ref i);
                if (i >= json.Length || json[i] != ':') return false;
                i++;
                SkipWhitespace(json, ref i);
                if (!TryReadString(json, ref i, out _)) return false;
                names.Add(key);

                SkipWhitespace(json, ref i);
                if (i < json.Length && json[i] == ',') i++;
            }

            return true;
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
