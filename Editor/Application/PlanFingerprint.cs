using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 操作の Plan（何を書くかの計画）の指紋を作る。プレビューした状態と実行する状態が同じであることの
    /// 照合に使う（承認ではない）。入力は、操作種・引数・計画差分の全件・入力スナップショットの内容ハッシュ。
    /// 表示用の引数（件数上限など）と実行のたびに変わる識別子は入れない。
    /// 引数・差分・グループ作成予定は並べ替えてから符号化するので、同じ内容なら列挙順に依存せず一致する。
    /// </summary>
    internal static class PlanFingerprint
    {
        /// <summary>
        /// 指紋（SHA-256 の小文字 16 進 64 文字）を返す。
        /// </summary>
        /// <param name="operationKind">操作種（例: "ApplyAll"）。</param>
        /// <param name="arguments">結果を左右する引数（キーと値）。表示用の引数は渡さない。null は空。</param>
        /// <param name="diff">計画差分。null は差分なし。</param>
        /// <param name="groupsToCreate">作成予定のグループ名。null は無し。</param>
        /// <param name="inputSnapshotHash">入力スナップショットの内容ハッシュ。入力を持たない操作は空。</param>
        public static string Compute(
            string operationKind,
            IReadOnlyCollection<KeyValuePair<string, string>> arguments,
            SnapshotDiff diff,
            IReadOnlyCollection<string> groupsToCreate,
            string inputSnapshotHash)
        {
            var sb = new StringBuilder();
            Append(sb, "kind", operationKind);

            if (arguments != null)
            {
                foreach (var line in arguments
                             .Select(a => Encode(a.Key) + Encode(a.Value))
                             .OrderBy(s => s, StringComparer.Ordinal))
                    Append(sb, "arg", line);
            }

            var diffLines = new List<string>();
            if (diff != null)
            {
                diffLines.AddRange(diff.Added.Select(e => "A" + EncodeEntry(e)));
                diffLines.AddRange(diff.Removed.Select(e => "R" + EncodeEntry(e)));
                diffLines.AddRange(diff.Changed.Select(c => "C" + EncodeEntry(c.Before) + EncodeEntry(c.After)));
            }
            if (groupsToCreate != null)
                diffLines.AddRange(groupsToCreate.Select(g => "G" + Encode(g)));
            foreach (var line in diffLines.OrderBy(s => s, StringComparer.Ordinal))
                Append(sb, "diff", line);

            Append(sb, "input", inputSnapshotHash);

            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
            var hex = new StringBuilder(hash.Length * 2);
            foreach (var b in hash)
                hex.Append(b.ToString("x2"));
            return hex.ToString();
        }

        private static void Append(StringBuilder sb, string tag, string value)
            => sb.Append(tag).Append(':').Append(Encode(value)).Append('\n');

        // エントリのラベルは集合として扱うので Ordinal で並べてから符号化する。
        private static string EncodeEntry(SnapshotEntry entry)
        {
            if (entry == null) return Encode(null);
            var labels = (entry.Labels ?? new List<string>()).OrderBy(l => l, StringComparer.Ordinal).ToList();
            var sb = new StringBuilder();
            sb.Append(Encode(entry.Guid)).Append(Encode(entry.Address)).Append(Encode(entry.GroupName));
            sb.Append(labels.Count).Append('[');
            foreach (var label in labels)
                sb.Append(Encode(label));
            sb.Append(']');
            return sb.ToString();
        }

        // 長さ接頭辞つきで符号化し、区切り文字を含む値でも連結が曖昧にならないようにする。null と空文字は区別する。
        private static string Encode(string value)
            => value == null ? "~;" : value.Length + ":" + value + ";";
    }
}
