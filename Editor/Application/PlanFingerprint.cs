using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 操作の Plan（何を書くかの計画）の指紋を作る。プレビューした状態と実行する状態が同じであることの
    /// 照合に使う（承認ではない）。入力は、操作種・引数・タグ付きの行の列・入力の内容ハッシュ。
    /// 行の列は、計画差分の全件や対象の一覧など、操作ごとに「実行すると何が起きるか」を表す内容を入れる。
    /// 表示用の引数（件数上限など）と実行のたびに変わる識別子は入れない。
    /// 引数と行は並べ替えてから符号化するので、同じ内容なら列挙順に依存せず一致する（集合として扱う。
    /// 同じ行が複数あれば、その個数は区別される）。
    /// </summary>
    internal static class PlanFingerprint
    {
        /// <summary>
        /// 指紋（SHA-256 の小文字 16 進 64 文字）を返す。汎用の入口。
        /// </summary>
        /// <param name="operationKind">操作種（例: "ApplyAll"）。</param>
        /// <param name="arguments">結果を左右する引数（キーと値）。表示用の引数は渡さない。null は空。</param>
        /// <param name="lines">タグ付きの行（キーがタグ、値が内容）。<see cref="Line"/> で作る。null は空。</param>
        /// <param name="inputHash">入力（スナップショットファイルなど）の内容ハッシュ。入力を持たない操作は空。</param>
        public static string Compute(
            string operationKind,
            IReadOnlyCollection<KeyValuePair<string, string>> arguments,
            IReadOnlyCollection<KeyValuePair<string, string>> lines,
            string inputHash)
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

            if (lines != null)
            {
                foreach (var line in lines
                             .Select(l => Encode(l.Key) + Encode(l.Value))
                             .OrderBy(s => s, StringComparer.Ordinal))
                    Append(sb, "line", line);
            }

            Append(sb, "input", inputHash);

            return HashText(sb.ToString());
        }

        /// <summary>
        /// 計画差分（<see cref="SnapshotDiff"/>）と作成予定グループを行の列にして、汎用の入口で指紋を作る。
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
            => Compute(operationKind, arguments, DiffLines(diff, groupsToCreate), inputSnapshotHash);

        /// <summary>
        /// 計画差分（追加・削除・変更の全件）と作成予定グループを、タグ付きの行（A / R / C / G）にする。
        /// </summary>
        public static List<KeyValuePair<string, string>> DiffLines(SnapshotDiff diff, IReadOnlyCollection<string> groupsToCreate)
        {
            var lines = new List<KeyValuePair<string, string>>();
            if (diff != null)
            {
                lines.AddRange(diff.Added.Select(e => new KeyValuePair<string, string>("A", DescribeEntry(e))));
                lines.AddRange(diff.Removed.Select(e => new KeyValuePair<string, string>("R", DescribeEntry(e))));
                lines.AddRange(diff.Changed.Select(c => new KeyValuePair<string, string>("C", DescribeEntry(c.Before) + DescribeEntry(c.After))));
            }
            if (groupsToCreate != null)
                lines.AddRange(groupsToCreate.Select(g => new KeyValuePair<string, string>("G", Encode(g))));
            return lines;
        }

        /// <summary>
        /// タグと複数のフィールドから1行を作る。フィールドは長さ接頭辞つきで連結するので、区切り文字を含む値でも
        /// 別のフィールドの組と取り違えない。null と空文字は区別する。
        /// </summary>
        public static KeyValuePair<string, string> Line(string tag, params string[] fields)
            => new KeyValuePair<string, string>(tag, string.Concat((fields ?? Array.Empty<string>()).Select(Encode)));

        /// <summary>
        /// スナップショットのエントリ1件（GUID・アドレス・グループ・ラベル）を、指紋の行に使える文字列にする。
        /// ラベルは集合として扱うので Ordinal で並べてから符号化する。
        /// </summary>
        public static string DescribeEntry(SnapshotEntry entry)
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

        /// <summary>
        /// 文字列の内容ハッシュ（UTF-8 の SHA-256、小文字 16 進 64 文字）を返す。入力ファイルの内容を
        /// 指紋の入力ハッシュにするときに使う。null は空文字として扱う。
        /// </summary>
        public static string HashText(string text)
        {
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
            var hex = new StringBuilder(hash.Length * 2);
            foreach (var b in hash)
                hex.Append(b.ToString("x2"));
            return hex.ToString();
        }

        private static void Append(StringBuilder sb, string tag, string value)
            => sb.Append(tag).Append(':').Append(Encode(value)).Append('\n');

        // 長さ接頭辞つきで符号化し、区切り文字を含む値でも連結が曖昧にならないようにする。null と空文字は区別する。
        private static string Encode(string value)
            => value == null ? "~;" : value.Length + ":" + value + ";";
    }
}
