using NUnit.Framework;
using System.Collections.Generic;
using System.Linq;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// <see cref="PlanFingerprint"/> の汎用の入口（操作種・引数・タグ付きの行の列・入力ハッシュ）の単体テスト。
    /// SnapshotDiff を受ける入口は、この入口の上に組み直してある。
    /// </summary>
    public class PlanFingerprintTests
    {
        private static readonly KeyValuePair<string, string>[] NoArgs = new KeyValuePair<string, string>[0];

        private static KeyValuePair<string, string> Arg(string key, string value) => new KeyValuePair<string, string>(key, value);

        private static string Compute(IReadOnlyCollection<KeyValuePair<string, string>> lines, string kind = "Op", string hash = "")
            => PlanFingerprint.Compute(kind, NoArgs, lines, hash);

        [Test]
        public void Compute_SameInputs_ProduceTheSameLowercaseHex64()
        {
            var lines = new[] { PlanFingerprint.Line("Entry", "g1", "A") };

            var first = Compute(lines);
            var second = Compute(lines);

            Assert.AreEqual(first, second);
            Assert.AreEqual(64, first.Length);
            StringAssert.IsMatch("^[0-9a-f]{64}$", first);
        }

        [Test]
        public void Compute_LineAndArgumentOrderDoesNotMatter()
        {
            var forward = new[] { PlanFingerprint.Line("Entry", "g1"), PlanFingerprint.Line("Entry", "g2"), PlanFingerprint.Line("Skip", "g3") };
            var backward = Enumerable.Reverse(forward).ToArray();

            Assert.AreEqual(Compute(forward), Compute(backward));

            var args = new[] { Arg("a", "1"), Arg("b", "2") };
            Assert.AreEqual(
                PlanFingerprint.Compute("Op", args, forward, ""),
                PlanFingerprint.Compute("Op", Enumerable.Reverse(args).ToArray(), backward, ""));
        }

        [Test]
        public void Compute_TheTagDistinguishesLinesWithTheSameContent()
        {
            Assert.AreNotEqual(
                Compute(new[] { PlanFingerprint.Line("Restore", "g1") }),
                Compute(new[] { PlanFingerprint.Line("Skip", "g1") }));
        }

        [Test]
        public void Compute_AChangedValueOrAnExtraOrMissingLineChangesTheFingerprint()
        {
            var baseline = Compute(new[] { PlanFingerprint.Line("Entry", "g1", "A") });

            Assert.AreNotEqual(baseline, Compute(new[] { PlanFingerprint.Line("Entry", "g1", "B") }), "値");
            Assert.AreNotEqual(baseline, Compute(new[] { PlanFingerprint.Line("Entry", "g1", "A"), PlanFingerprint.Line("Entry", "g2", "A") }), "行の追加");
            Assert.AreNotEqual(baseline, Compute(new KeyValuePair<string, string>[0]), "行の削除");
        }

        [Test]
        public void Compute_TheNumberOfIdenticalLinesMatters()
        {
            var one = Compute(new[] { PlanFingerprint.Line("Entry", "g1") });
            var two = Compute(new[] { PlanFingerprint.Line("Entry", "g1"), PlanFingerprint.Line("Entry", "g1") });

            Assert.AreNotEqual(one, two);
        }

        [Test]
        public void Compute_OperationKindArgumentsAndInputHashEachChangeTheFingerprint()
        {
            var lines = new[] { PlanFingerprint.Line("Entry", "g1") };
            var baseline = PlanFingerprint.Compute("Op", new[] { Arg("mode", "Additive") }, lines, "h1");

            Assert.AreNotEqual(baseline, PlanFingerprint.Compute("Other", new[] { Arg("mode", "Additive") }, lines, "h1"), "操作種");
            Assert.AreNotEqual(baseline, PlanFingerprint.Compute("Op", new[] { Arg("mode", "Exact") }, lines, "h1"), "引数の値");
            Assert.AreNotEqual(baseline, PlanFingerprint.Compute("Op", NoArgs, lines, "h1"), "引数の有無");
            Assert.AreNotEqual(baseline, PlanFingerprint.Compute("Op", new[] { Arg("mode", "Additive") }, lines, "h2"), "入力ハッシュ");
        }

        [Test]
        public void Line_FieldBoundariesAreNotAmbiguous_AndNullDiffersFromEmpty()
        {
            var splitEarly = PlanFingerprint.Line("Entry", "ab", "c");
            var splitLate = PlanFingerprint.Line("Entry", "a", "bc");

            Assert.AreNotEqual(splitEarly.Value, splitLate.Value);
            Assert.AreNotEqual(Compute(new[] { splitEarly }), Compute(new[] { splitLate }));
            Assert.AreNotEqual(
                Compute(new[] { PlanFingerprint.Line("Entry", (string)null) }),
                Compute(new[] { PlanFingerprint.Line("Entry", "") }));
        }

        [Test]
        public void Compute_NullArgumentsAndLines_AreTreatedAsEmpty()
        {
            Assert.AreEqual(
                PlanFingerprint.Compute("Op", null, (IReadOnlyCollection<KeyValuePair<string, string>>)null, ""),
                PlanFingerprint.Compute("Op", NoArgs, new KeyValuePair<string, string>[0], ""));
        }

        [Test]
        public void Compute_TheSnapshotDiffEntryIsTheGenericEntryOverTheDiffLines()
        {
            var before = new AddressTellerSnapshot();
            before.Entries.Add(new SnapshotEntry { Guid = "g1", Address = "A", GroupName = "G", Labels = new List<string> { "l1" } });
            before.Entries.Add(new SnapshotEntry { Guid = "g2", Address = "B", GroupName = "G", Labels = new List<string>() });
            var after = new AddressTellerSnapshot();
            after.Entries.Add(new SnapshotEntry { Guid = "g1", Address = "A2", GroupName = "G", Labels = new List<string> { "l1" } });
            after.Entries.Add(new SnapshotEntry { Guid = "g3", Address = "C", GroupName = "G", Labels = new List<string>() });
            var diff = AddressTellerSnapshotService.Diff(before, after);
            var args = new[] { Arg("validateFirst", "true") };
            var groups = new[] { "NewGroup" };

            Assert.AreEqual(
                PlanFingerprint.Compute("ApplyAll", args, diff, groups, "h"),
                PlanFingerprint.Compute("ApplyAll", args, PlanFingerprint.DiffLines(diff, groups), "h"));
        }

        [Test]
        public void HashText_IsStable_DistinguishesContent_AndTreatsNullAsEmpty()
        {
            Assert.AreEqual(PlanFingerprint.HashText("abc"), PlanFingerprint.HashText("abc"));
            Assert.AreNotEqual(PlanFingerprint.HashText("abc"), PlanFingerprint.HashText("abd"));
            Assert.AreEqual(PlanFingerprint.HashText(""), PlanFingerprint.HashText(null));
            Assert.AreEqual(64, PlanFingerprint.HashText("abc").Length);
        }
    }
}
