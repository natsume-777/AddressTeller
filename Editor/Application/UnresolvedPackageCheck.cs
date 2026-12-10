using System;
using System.Collections.Generic;

namespace AddressTeller.Editor
{
    /// <summary>
    /// <see cref="UnresolvedPackageChecker"/> の結果。「未解決のパッケージは無い」と「照合できなかった」を区別する。
    /// </summary>
    internal sealed class UnresolvedPackageCheck
    {
        /// <summary>照合できたら true。false のときは <see cref="Names"/> は空で、「未解決は無い」とは言えない。</summary>
        public bool Checked { get; }

        /// <summary>manifest.json に書かれているのに解決されていないパッケージ名（Ordinal 昇順）。</summary>
        public IReadOnlyList<string> Names { get; }

        /// <summary>照合できなかった理由。照合できたときは null。</summary>
        public string Error { get; }

        private UnresolvedPackageCheck(bool isChecked, IReadOnlyList<string> names, string error)
        {
            Checked = isChecked;
            Names = names ?? Array.Empty<string>();
            Error = error;
        }

        public static UnresolvedPackageCheck Succeeded(IReadOnlyList<string> names) => new UnresolvedPackageCheck(true, names, null);

        public static UnresolvedPackageCheck Failed(string error) => new UnresolvedPackageCheck(false, null, error);
    }
}
