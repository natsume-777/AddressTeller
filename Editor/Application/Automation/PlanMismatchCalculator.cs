using System;
using System.Collections.Generic;
using System.Linq;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 前回プレビューした Plan と、いま計算し直した Plan の差分要約（<see cref="AddressTellerPlanMismatch"/>）を作る。
    /// 比較するのは結果 DTO の PlannedChanges のエントリと Items で、要素ごとに「新しく現れた・無くなった・内容が変わった」を数える。
    /// 件数を正しく数えるため、入力には切り詰めていない結果（<see cref="AutomationResultConverter.NoLimit"/> で変換したもの）を渡す
    /// （切り詰められていれば <see cref="AddressTellerPlanMismatch.Complete"/> が false になる）。
    /// PlanId は内容のハッシュで、前回の内容は取り出せない。前回の結果を覚えておくのは呼び出し側（ファサード）の責務で、
    /// 覚えていないとき（ドメインリロード後など）は <paramref name="previous"/> に null を渡す。
    /// </summary>
    internal static class PlanMismatchCalculator
    {
        // 要素のキーと内容の区切りに使う制御文字（アドレス・パス・ラベルに現れない）。
        private const char KeySeparator = '\u001e';
        private const char FieldSeparator = '\u001f';

        private readonly struct Row
        {
            public Row(string kind, string id, string path, string content, string label)
            {
                Kind = kind;
                Id = id;
                Path = path;
                Content = content;
                Label = label;
            }

            public string Kind { get; }
            public string Id { get; }
            public string Path { get; }
            public string Content { get; }
            public string Label { get; }
            public string Key => Kind + KeySeparator + Id;
        }

        /// <summary>差分要約を計算する。</summary>
        /// <param name="previousPlanId">呼び出し側が渡した PlanId。</param>
        /// <param name="previous">前回のプレビューの結果（切り詰めなし）。覚えていなければ null。</param>
        /// <param name="current">いま計算し直したプレビューの結果（切り詰めなし）。</param>
        /// <param name="detailLimit">例の件数の上限（例は種類ごとに <see cref="AddressTellerPlanMismatchExample.MaxPerChange"/> 件まで、合計でもこの件数まで）。</param>
        internal static AddressTellerPlanMismatch Compute(string previousPlanId, AddressTellerOperationResult previous, AddressTellerOperationResult current, int detailLimit)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));

            var mismatch = new AddressTellerPlanMismatch
            {
                PreviousPlanId = previousPlanId ?? string.Empty,
                CurrentPlanId = current.PlanId ?? string.Empty,
                PreviousPlanAvailable = previous != null,
            };
            if (previous == null) return mismatch;

            mismatch.Complete = !previous.Truncated && !current.Truncated;

            var before = Rows(previous);
            var after = Rows(current);

            var appeared = after.Keys.Where(k => !before.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var disappeared = before.Keys.Where(k => !after.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var modified = after.Keys
                .Where(k => before.TryGetValue(k, out var old) && !string.Equals(old.Content, after[k].Content, StringComparison.Ordinal))
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();

            mismatch.AppearedCount = appeared.Count;
            mismatch.DisappearedCount = disappeared.Count;
            mismatch.ModifiedCount = modified.Count;

            var examples = new List<AddressTellerPlanMismatchExample>();
            examples.AddRange(appeared.Take(AddressTellerPlanMismatchExample.MaxPerChange)
                .Select(k => Example("Appeared", after[k], "is part of the new plan but was not in the previous one")));
            examples.AddRange(disappeared.Take(AddressTellerPlanMismatchExample.MaxPerChange)
                .Select(k => Example("Disappeared", before[k], "was in the previous plan but is no longer in the new one")));
            examples.AddRange(modified.Take(AddressTellerPlanMismatchExample.MaxPerChange)
                .Select(k => Example("Modified", after[k], "is in both plans but its content differs")));

            // 比較できる行が全部同じなのに PlanId が違うときは、指紋に入るが行にならない要素（設定・引数・所有グループなど）が変わっている。
            // 件数 0 と例なしだけを返すと何が違うのか分からないので、その旨を例として 1 件入れる。
            if (appeared.Count == 0 && disappeared.Count == 0 && modified.Count == 0)
            {
                examples.Add(new AddressTellerPlanMismatchExample
                {
                    Change = "Modified",
                    Kind = "PlanInputs",
                    Description = "No listed entry or item differs, so something outside them changed (for example settings, arguments or owned groups).",
                });
            }

            mismatch.Examples = examples.Take(AutomationResultConverter.NormalizeLimit(detailLimit)).ToList();
            return mismatch;
        }

        /// <summary>
        /// いま計算し直したプレビューの結果を、PlanMismatch の拒否にする。新しい Plan（PlannedChanges・Items・PlanId）はそのまま残し、
        /// Outcome を <see cref="AddressTellerOutcomes.Refused"/>、RefusalReason を <see cref="AddressTellerRefusalReasons.PlanMismatch"/> にする。
        /// </summary>
        internal static AddressTellerOperationResult ToRefusal(AddressTellerOperationResult current, AddressTellerPlanMismatch mismatch)
        {
            if (current == null) throw new ArgumentNullException(nameof(current));
            if (mismatch == null) throw new ArgumentNullException(nameof(mismatch));

            current.PlanMismatch = mismatch;
            current.RequestedPlanId = mismatch.PreviousPlanId;

            // Summary.Text は新しいプレビューの文言を残す（Refuse が拒否の文言で上書きするので退避して戻す）。拒否の理由は Message に入る。
            var previewText = current.Summary.Text;
            var refused = AutomationResultConverter.Refuse(
                current,
                AddressTellerRefusalReasons.PlanMismatch,
                "The state changed after the preview, so nothing was written. The new preview is attached; present it to a human instead of retrying automatically with the new PlanId.");
            refused.Summary.Text = previewText;
            return refused;
        }

        private static Dictionary<string, Row> Rows(AddressTellerOperationResult result)
        {
            var rows = new Dictionary<string, Row>(StringComparer.Ordinal);

            foreach (var entry in result.PlannedChanges.Entries)
            {
                var content = string.Join(FieldSeparator.ToString(), new[]
                {
                    entry.ChangeType, State(entry.Before), State(entry.After), entry.Note,
                });
                var row = new Row("Entry", entry.Guid, entry.Path, content, $"{entry.ChangeType} {(string.IsNullOrEmpty(entry.Path) ? entry.Guid : entry.Path)}");
                rows.TryAdd(row.Key, row);
            }

            foreach (var item in result.Items)
            {
                var content = string.Join(FieldSeparator.ToString(), new[]
                {
                    item.Name, item.GroupName, item.Path, item.Reason, item.Detail, string.Join(",", item.Labels),
                });
                var row = new Row(item.Kind, item.Id, item.Path, content, $"{item.Kind} {item.Id}");
                rows.TryAdd(row.Key, row);
            }

            return rows;
        }

        private static string State(AddressTellerEntryState state)
            => string.Join("|", new[] { state.Address, state.GroupName, string.Join(",", state.Labels) });

        private static AddressTellerPlanMismatchExample Example(string change, Row row, string what)
            => new AddressTellerPlanMismatchExample
            {
                Change = change,
                Kind = row.Kind,
                Id = row.Id,
                Path = row.Path ?? string.Empty,
                Description = $"{row.Label} {what}.",
            };
    }
}
