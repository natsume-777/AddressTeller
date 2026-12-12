using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace AddressTeller.Editor.Tests
{
    public class PlanMismatchTests
    {
        private static AddressTellerOperationResult Plan(string planId, params string[] guidsAndGroups)
        {
            var result = new AddressTellerOperationResult { PlanId = planId, Outcome = AddressTellerOutcomes.Previewed };
            // guidsAndGroups は "guid=group" 形式。
            foreach (var pair in guidsAndGroups)
            {
                var parts = pair.Split('=');
                result.PlannedChanges.Entries.Add(new AddressTellerEntryChange
                {
                    Guid = parts[0],
                    Path = "Assets/" + parts[0],
                    ChangeType = "Added",
                    After = new AddressTellerEntryState { Address = parts[0], GroupName = parts[1] },
                });
            }
            return result;
        }

        [Test]
        public void Identical_GivesZeroCounts()
        {
            var m = PlanMismatchCalculator.Compute("old", Plan("old", "a=g"), Plan("new", "a=g"), 10);

            Assert.IsTrue(m.PreviousPlanAvailable);
            Assert.IsTrue(m.Complete);
            Assert.AreEqual(0, m.AppearedCount + m.DisappearedCount + m.ModifiedCount);
            Assert.AreEqual("old", m.PreviousPlanId);
            Assert.AreEqual("new", m.CurrentPlanId);
            Assert.AreEqual(1, m.Examples.Count, "件数が全部 0 でも PlanId が違うなら、行にならない要素の変化を例で示す。");
            Assert.AreEqual("PlanInputs", m.Examples[0].Kind);
        }

        [Test]
        public void CountsAppearedDisappearedModified()
        {
            var m = PlanMismatchCalculator.Compute("old", Plan("old", "a=g", "b=g", "c=g"), Plan("new", "a=g", "b=h", "d=g"), 10);

            Assert.AreEqual(1, m.AppearedCount);
            Assert.AreEqual(1, m.DisappearedCount);
            Assert.AreEqual(1, m.ModifiedCount);
            CollectionAssert.AreEqual(new[] { "Appeared", "Disappeared", "Modified" }, m.Examples.Select(e => e.Change));
        }

        [Test]
        public void Examples_CappedPerChangeAndDeterministic()
        {
            var current = Plan("new", "e=g", "d=g", "c=g", "b=g", "a=g");

            var m = PlanMismatchCalculator.Compute("old", Plan("old"), current, 100);

            Assert.AreEqual(5, m.AppearedCount);
            Assert.AreEqual(AddressTellerPlanMismatchExample.MaxPerChange, m.Examples.Count);
            CollectionAssert.AreEqual(new[] { "Assets/a", "Assets/b", "Assets/c" }, m.Examples.Select(e => e.Path));
        }

        [Test]
        public void Examples_RespectDetailLimit()
        {
            var m = PlanMismatchCalculator.Compute("old", Plan("old"), Plan("new", "a=g", "b=g", "c=g"), 1);

            Assert.AreEqual(3, m.AppearedCount);
            Assert.AreEqual(1, m.Examples.Count);
        }

        [Test]
        public void PreviousUnknown_IsMarkedUnavailable()
        {
            var m = PlanMismatchCalculator.Compute("old", null, Plan("new", "a=g"), 10);

            Assert.IsFalse(m.PreviousPlanAvailable);
            Assert.AreEqual(0, m.AppearedCount);
            Assert.IsEmpty(m.Examples);
        }

        [Test]
        public void TruncatedInput_IsNotComplete()
        {
            var previous = Plan("old", "a=g");
            previous.Truncated = true;

            var m = PlanMismatchCalculator.Compute("old", previous, Plan("new", "a=g"), 10);

            Assert.IsFalse(m.Complete);
        }

        [Test]
        public void ToRefusal_KeepsNewPlanAndAttachesMismatch()
        {
            var current = Plan("new", "a=g");
            current.Summary.Text = "preview text";
            var m = PlanMismatchCalculator.Compute("old", Plan("old"), current, 10);

            var refused = PlanMismatchCalculator.ToRefusal(current, m);

            Assert.AreEqual(AddressTellerOutcomes.Refused, refused.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, refused.RefusalReason);
            Assert.AreEqual("new", refused.PlanId);
            Assert.AreSame(m, refused.PlanMismatch);
            Assert.AreEqual(1, refused.PlannedChanges.Entries.Count);
            Assert.AreEqual("old", refused.RequestedPlanId, "呼び出し元が渡した PlanId");
            Assert.AreEqual("preview text", refused.Summary.Text, "Summary.Text は新しいプレビューの文言のまま。");
            StringAssert.Contains("state changed", refused.Message, "拒否の理由は Message に入る。");
        }
    }
}
