using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace AddressTeller.Editor.Tests
{
    /// <summary>結果 DTO への変換層のテスト。AssetDatabase に触れないよう GUID→パスの引き当てを差し替える。</summary>
    public class AutomationResultConverterTests
    {
        private Func<string, string> _savedGuidToPath;

        [SetUp]
        public void SetUp()
        {
            _savedGuidToPath = AutomationResultConverter.s_guidToPath;
            AutomationResultConverter.s_guidToPath = guid => "Assets/" + guid + ".asset";
        }

        [TearDown]
        public void TearDown() => AutomationResultConverter.s_guidToPath = _savedGuidToPath;

        private static SnapshotEntry Entry(string guid, string group = "g")
            => new SnapshotEntry { Guid = guid, Address = guid, GroupName = group, Labels = new List<string>() };

        private static ApplyAllPlan PlanWith(SnapshotDiff diff, string fingerprint, IEnumerable<ValidationResult> issues = null)
            => new ApplyAllPlan(
                new DryRunResult(diff, (issues ?? Array.Empty<ValidationResult>()).ToList()),
                new[] { "Assets" }, null, false, fingerprint);

        [Test]
        public void ApplyAllPlan_WithChanges_IsPreviewedWithPlanId()
        {
            var diff = new SnapshotDiff();
            diff.AddAdded(Entry("a"));

            var result = AutomationResultConverter.FromApplyAllPlan(PlanWith(diff, "fp"), 10, 0, false);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, result.Outcome);
            Assert.AreEqual("fp", result.PlanId);
            Assert.AreEqual(1, result.PlannedChanges.AddedCount);
            Assert.IsFalse(result.WriteStarted);
        }

        [Test]
        public void ApplyAllPlan_NoChanges_HasNoPlanId()
        {
            var result = AutomationResultConverter.FromApplyAllPlan(PlanWith(new SnapshotDiff(), "fp"), 10, 0, false);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void ApplyAllPlan_SettingsLoadFailed_IsRefused()
        {
            var plan = ApplyAllPlan.ForSettingsLoadFailed(new[] { "Assets" }, null, false);

            var result = AutomationResultConverter.FromApplyAllPlan(plan, 10, 0, false);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, result.RefusalReason);
        }

        [Test]
        public void ApplyAllPlan_Removals_AddCaution_AndOrderRemovedFirst()
        {
            var diff = new SnapshotDiff();
            diff.AddAdded(Entry("a"));
            diff.AddRemoved(Entry("z"));

            var result = AutomationResultConverter.FromApplyAllPlan(PlanWith(diff, "fp"), 10, 0, false);

            Assert.AreEqual("Removed", result.PlannedChanges.Entries[0].ChangeType);
            Assert.AreEqual("Added", result.PlannedChanges.Entries[1].ChangeType);
            Assert.IsNotEmpty(result.Cautions);
        }

        [Test]
        public void DetailLimit_TruncatesArraysButKeepsTotals()
        {
            var diff = new SnapshotDiff();
            foreach (var g in new[] { "c", "a", "b" }) diff.AddAdded(Entry(g));

            var result = AutomationResultConverter.FromApplyAllPlan(PlanWith(diff, "fp"), 2, 0, false);

            Assert.IsTrue(result.Truncated);
            Assert.AreEqual(3, result.PlannedChanges.AddedCount);
            CollectionAssert.AreEqual(new[] { "a", "b" }, result.PlannedChanges.Entries.Select(e => e.Guid));
        }

        [Test]
        public void DetailLimit_ZeroAndNegative_GiveNoDetailRows()
        {
            var diff = new SnapshotDiff();
            diff.AddAdded(Entry("a"));

            foreach (var limit in new[] { 0, -5 })
            {
                var result = AutomationResultConverter.FromApplyAllPlan(PlanWith(diff, "fp"), limit, 0, false);
                Assert.IsEmpty(result.PlannedChanges.Entries);
                Assert.AreEqual(1, result.PlannedChanges.AddedCount);
                Assert.IsTrue(result.Truncated);
            }
        }

        [Test]
        public void DetailLimit_NoLimit_IsNotTruncated()
        {
            var diff = new SnapshotDiff();
            diff.AddAdded(Entry("a"));

            var result = AutomationResultConverter.FromApplyAllPlan(PlanWith(diff, "fp"), AutomationResultConverter.NoLimit, 0, false);

            Assert.IsFalse(result.Truncated);
        }

        [Test]
        public void DetailLimit_DoesNotChangePlanId()
        {
            var diff = new SnapshotDiff();
            diff.AddAdded(Entry("a"));
            diff.AddAdded(Entry("b"));
            var plan = PlanWith(diff, "fp-fixed");

            var ids = new[] { 0, 1, 200, AutomationResultConverter.NoLimit }
                .Select(l => AutomationResultConverter.FromApplyAllPlan(plan, l, 0, false).PlanId)
                .Distinct()
                .ToArray();

            CollectionAssert.AreEqual(new[] { "fp-fixed" }, ids);
        }

        [Test]
        public void Validation_CarriesCheckExitCodeAsData()
        {
            var result = AutomationResultConverter.FromValidation("Validate", Array.Empty<ValidationResult>(), 2, 10);

            Assert.AreEqual(2, result.Details.CheckExitCode);
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
        }

        [Test]
        public void UnmatchedPaths_BecomeItems_AndTruncate()
        {
            var result = AutomationResultConverter.FromUnmatchedPaths("FindUnmatched", new[] { "Assets/b", "Assets/a", "Assets/c" }, 2);

            Assert.IsTrue(result.Truncated);
            Assert.AreEqual(3, result.Summary.ItemCount);
            Assert.AreEqual(2, result.Items.Count);
            Assert.AreEqual("Assets/a", result.Items[0].Id);
        }

        [TestCase("Assets/X/a.asset", "UnderAssets")]
        [TestCase("Packages/com.x/a.asset", "UnderPackages")]
        [TestCase("", "NoCachedPath")]
        public void MissingEntryHint_Classifies(string path, string expected)
        {
            Assert.AreEqual(expected, AutomationResultConverter.MissingEntryHint(path));
        }

        [Test]
        public void Refused_HasReasonAndNoWrite()
        {
            var result = AutomationResultConverter.Refused("ApplyAll", AddressTellerRefusalReasons.PlayMode, "msg");

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.PlayMode, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
            Assert.AreEqual("ApplyAll", result.Operation);
        }

        // --- 設定ゲートの失敗の内訳（設定ファイルか台帳か） ---

        [Test]
        public void ApplyAllPlan_LedgerGateFailure_IsRefusedAsLedgerLoadFailed_WithTheGateError()
        {
            var plan = ApplyAllPlan.ForSettingsLoadFailed(new[] { "Assets" }, null, false, new SettingsGateFailure(true, "ledger is broken"));

            var result = AutomationResultConverter.FromApplyAllPlan(plan, 10, 0, false);

            Assert.AreEqual(AddressTellerRefusalReasons.LedgerLoadFailed, result.RefusalReason);
            Assert.AreEqual("ledger is broken", result.Message);
        }

        [Test]
        public void ApplyAllPlan_SettingsGateFailure_IsRefusedAsSettingsLoadFailed_WithTheGateError()
        {
            var plan = ApplyAllPlan.ForSettingsLoadFailed(new[] { "Assets" }, null, false, new SettingsGateFailure(false, "settings are broken"));

            var result = AutomationResultConverter.FromApplyAllPlan(plan, 10, 0, false);

            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, result.RefusalReason);
            Assert.AreEqual("settings are broken", result.Message);
        }

        // --- ApplyAll の Details（上限と自動スナップショット） ---

        [Test]
        public void ApplyAllPlan_Details_FillStaleRemovalCountLimitAndUndoAvailable()
        {
            var diff = new SnapshotDiff();
            diff.AddRemoved(Entry("a"));
            diff.AddRemoved(Entry("b"));

            var over = AutomationResultConverter.FromApplyAllPlan(PlanWith(diff, "fp"), 10, 1, true);
            var within = AutomationResultConverter.FromApplyAllPlan(PlanWith(diff, "fp"), 10, 2, false);
            var unlimited = AutomationResultConverter.FromApplyAllPlan(PlanWith(diff, "fp"), 10, 0, false);

            Assert.AreEqual(2, over.Details.StaleRemovalCount);
            Assert.AreEqual(1, over.Details.MaxStaleRemovalsPerRun);
            Assert.IsTrue(over.Details.ExceedsConfiguredLimit);
            Assert.IsTrue(over.Details.UndoAvailable);
            Assert.IsFalse(within.Details.ExceedsConfiguredLimit, "件数が上限ちょうどなら超えていない。");
            Assert.IsFalse(within.Details.UndoAvailable);
            Assert.IsFalse(unlimited.Details.ExceedsConfiguredLimit, "上限 0 は無制限。");
            Assert.AreEqual(AddressTellerOutcomes.Previewed, over.Outcome, "上限を超えても Plan は止めない。");
        }

        // --- ApplyAll の実行結果 ---

        [Test]
        public void ApplyAllResult_Executed_CarriesRequestedPlanIdAndMeasuredChanges()
        {
            var planned = new SnapshotDiff();
            planned.AddAdded(Entry("a"));
            var applied = new SnapshotDiff();
            applied.AddAdded(Entry("a"));
            var plan = PlanWith(planned, "fp");

            var result = AutomationResultConverter.FromApplyAllResult(
                plan, new ApplyAllResult(ApplyAllOutcome.Executed, null, false, "auto.json"), applied, 10, "requested");

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual("fp", result.PlanId);
            Assert.AreEqual("requested", result.RequestedPlanId);
            Assert.IsTrue(result.WriteStarted);
            Assert.IsTrue(result.PlannedMatchesActual);
            Assert.AreEqual("auto.json", result.PreExecutionSnapshotPath);
        }

        [Test]
        public void ApplyAllResult_CancelledAfterApplyingSomething_IsFailedAndPartiallyApplied()
        {
            var planned = new SnapshotDiff();
            planned.AddAdded(Entry("a"));
            planned.AddAdded(Entry("b"));
            var applied = new SnapshotDiff();
            applied.AddAdded(Entry("a"));

            var result = AutomationResultConverter.FromApplyAllResult(
                PlanWith(planned, "fp"), new ApplyAllResult(ApplyAllOutcome.Executed, null, true, null), applied, 10, "fp");

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome);
            Assert.IsTrue(result.PartiallyApplied);
            Assert.IsFalse(result.PlannedMatchesActual);
            Assert.AreEqual(1, result.AppliedChanges.AddedCount);
        }

        [Test]
        public void ApplyAllResult_CancelledBeforeApplyingAnything_IsNotPartiallyApplied()
        {
            var planned = new SnapshotDiff();
            planned.AddAdded(Entry("a"));

            var result = AutomationResultConverter.FromApplyAllResult(
                PlanWith(planned, "fp"), new ApplyAllResult(ApplyAllOutcome.Executed, null, true, null), new SnapshotDiff(), 10, "fp");

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome);
            Assert.IsFalse(result.PartiallyApplied, "実測の差分が空なら部分適用ではない。");
            Assert.IsTrue(result.WriteStarted);
        }

        [Test]
        public void ApplyAllResult_AutoSnapshotFailed_IsRefusedAsSnapshotSaveFailed()
        {
            var result = AutomationResultConverter.FromApplyAllResult(
                PlanWith(new SnapshotDiff(), "fp"), ApplyAllResult.Stopped(ApplyAllOutcome.AutoSnapshotFailed), null, 10, "fp");

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.SnapshotSaveFailed, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
        }

        // --- プレビューの RequestedPlanId は空 ---

        [Test]
        public void Preview_HasEmptyRequestedPlanId()
        {
            var diff = new SnapshotDiff();
            diff.AddAdded(Entry("a"));

            Assert.IsEmpty(AutomationResultConverter.FromApplyAllPlan(PlanWith(diff, "fp"), 10, 0, false).RequestedPlanId);
        }

        // --- ラベル削除の実行結果 ---

        [Test]
        public void LabelsResult_Executed_ListsRemovedLabels_AndComparesWithThePlan()
        {
            var plan = new RemoveUnusedManagedLabelsPlan(new[] { "alpha", "beta" }, "fp");

            var matching = AutomationResultConverter.FromRemoveUnusedManagedLabelsResult(
                plan, new RemoveUnusedManagedLabelsResult(RemoveUnusedManagedLabelsOutcome.Removed, new[] { "beta", "alpha" }), 10, "fp");
            var fewer = AutomationResultConverter.FromRemoveUnusedManagedLabelsResult(
                plan, new RemoveUnusedManagedLabelsResult(RemoveUnusedManagedLabelsOutcome.Removed, new[] { "alpha" }), 10, "fp");

            Assert.AreEqual(AddressTellerOutcomes.Executed, matching.Outcome);
            Assert.IsTrue(matching.PlannedMatchesActual);
            Assert.IsTrue(matching.Items.All(i => i.Kind == "RemovedLabel"));
            Assert.AreEqual("fp", matching.RequestedPlanId);
            Assert.IsFalse(fewer.PlannedMatchesActual);
        }

        [Test]
        public void LabelsResult_SettingsLoadFailed_IsRefused()
        {
            var plan = new RemoveUnusedManagedLabelsPlan(new[] { "alpha" }, "fp");

            var result = AutomationResultConverter.FromRemoveUnusedManagedLabelsResult(
                plan, new RemoveUnusedManagedLabelsResult(RemoveUnusedManagedLabelsOutcome.SettingsLoadFailed, null), 10, "fp");

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, result.RefusalReason);
        }

        // --- 読み取り系 ---

        [Test]
        public void DryRun_CarriesDiffIssuesAndItems()
        {
            var diff = new SnapshotDiff();
            diff.AddAdded(Entry("a"));
            var dry = new DryRunResult(diff, new List<ValidationResult>(), new[] { "NewGroup" }, null, new[] { "Assets/Unmatched.asset" });

            var result = AutomationResultConverter.FromDryRun("PreviewAssets", dry, 10);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(1, result.PlannedChanges.AddedCount);
            CollectionAssert.AreEqual(new[] { "GroupToCreate", "UnmatchedAsset" }, result.Items.Select(i => i.Kind));
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void SnapshotDiff_CarriesDiffAndTheComparedSnapshots()
        {
            var diff = new SnapshotDiff();
            diff.AddRemoved(Entry("a"));
            var compared = new List<AddressTellerSnapshotInfo>
            {
                new AddressTellerSnapshotInfo { Path = "x.json", Kind = "Manual" },
                new AddressTellerSnapshotInfo { Path = "y.json", Kind = "Auto" },
            };

            var result = AutomationResultConverter.FromSnapshotDiff("CompareSnapshots", diff, compared, 10);

            Assert.AreEqual(1, result.PlannedChanges.RemovedCount);
            Assert.AreEqual(2, result.Snapshots.Count);
            Assert.AreEqual(2, result.Summary.ItemCount);
        }

        [Test]
        public void SnapshotList_IsNewestFirst_AndTruncatesWithTotalCount()
        {
            var files = new List<SnapshotFileInfo>
            {
                new SnapshotFileInfo { Path = "a.json", FileName = "a.json", CapturedAtIso = "2026-01-01T00:00:00.0000000Z" },
                new SnapshotFileInfo { Path = "c.json", FileName = "c.json", CapturedAtIso = "2026-03-01T00:00:00.0000000Z" },
                new SnapshotFileInfo { Path = "b.json", FileName = "b.json", CapturedAtIso = "2026-02-01T00:00:00.0000000Z" },
            };

            var result = AutomationResultConverter.FromSnapshotList("ListSnapshots", files, "SnapshotRootThatDoesNotExist", 2);

            CollectionAssert.AreEqual(new[] { "c.json", "b.json" }, result.Snapshots.Select(x => x.FileName));
            Assert.IsTrue(result.Truncated);
            Assert.AreEqual(3, result.Summary.ItemCount);
        }

        [Test]
        public void ExplainReport_TruncatesToTheLimit_KeepsTheTotal_AndToleratesNullAssets()
        {
            var report = new AddressTellerExplainReport
            {
                Assets = new List<AddressTellerExplainAsset>
                {
                    new AddressTellerExplainAsset { Path = "a" }, new AddressTellerExplainAsset { Path = "b" }, new AddressTellerExplainAsset { Path = "c" },
                },
            };

            var limited = AutomationResultConverter.FromExplainReport("Explain", report, 2);
            var nullAssets = AutomationResultConverter.FromExplainReport("Explain", new AddressTellerExplainReport { Assets = null }, 2);
            var nullReport = AutomationResultConverter.FromExplainReport("Explain", null, 2);

            Assert.AreEqual(2, limited.ExplainAssets.Count);
            Assert.AreEqual(3, limited.Summary.ItemCount);
            Assert.IsTrue(limited.Truncated);
            Assert.AreEqual(0, nullAssets.Summary.ItemCount);
            Assert.AreEqual(0, nullReport.Summary.ItemCount);
        }

        [Test]
        public void SnapshotKindOf_ClassifiesByFolder_AndTreatsAnUnusablePathAsManual()
        {
            var root = System.IO.Path.GetFullPath("SnapshotRootForKind");

            Assert.AreEqual("Auto", AutomationResultConverter.SnapshotKindOf(System.IO.Path.Combine(root, "Auto", "a.json"), root));
            Assert.AreEqual("Clear", AutomationResultConverter.SnapshotKindOf(System.IO.Path.Combine(root, "Clear", "a.json"), root));
            Assert.AreEqual("Manual", AutomationResultConverter.SnapshotKindOf(System.IO.Path.Combine(root, "a.json"), root));
            Assert.AreEqual("Manual", AutomationResultConverter.SnapshotKindOf("bad\0path", root));
        }

        private static void DestroySettings(UnityEditor.AddressableAssets.Settings.AddressableAssetSettings settings)
        {
            foreach (var group in settings.groups.Where(g => g != null).ToList())
                UnityEngine.Object.DestroyImmediate(group, true);
            UnityEngine.Object.DestroyImmediate(settings, true);
        }

        // --- Missing の実行結果 ---

        [Test]
        public void MissingResult_KeptEntries_AreListedByKind_AndNothingRemovedIsNoChanges()
        {
            var settings = AddressTellerTestSettingsFactory.CreateInMemory("Assets/_AddressTellerTestTempConverterMissingConfig", "AutomationConverterMissingSettings");
            try
            {
                var group = settings.CreateGroup("G", false, false, false, null);
                var existing = new MissingAssetEntry(settings.CreateOrMoveEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa1", group), "G");
                var pending = new MissingAssetEntry(settings.CreateOrMoveEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa2", group), "G");
                var plan = new MissingAssetRepairPlan(new[] { existing, pending }, 0, UnresolvedPackageCheck.Succeeded(new string[0]), null, "fp");
                var executed = new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.AllKeptBeforeRemoval,
                    skippedRestored: new[] { existing },
                    skippedPendingImport: new[] { pending },
                    packageCheck: UnresolvedPackageCheck.Succeeded(new string[0]));

                var result = AutomationResultConverter.FromMissingRepairResult(plan, executed, new SnapshotDiff(), 10, "fp");

                Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
                Assert.IsFalse(result.WriteStarted);
                CollectionAssert.AreEquivalent(new[] { "KeptBecauseExists", "KeptBecausePendingImport" }, result.Items.Select(i => i.Kind));
            }
            finally
            {
                DestroySettings(settings);
            }
        }

        [Test]
        public void MissingResult_Removed_IsExecutedWithWriteStarted()
        {
            var settings = AddressTellerTestSettingsFactory.CreateInMemory("Assets/_AddressTellerTestTempConverterMissingConfig", "AutomationConverterMissingSettings2");
            try
            {
                var group = settings.CreateGroup("G", false, false, false, null);
                var gone = new MissingAssetEntry(settings.CreateOrMoveEntry("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa3", group), "G");
                var plan = new MissingAssetRepairPlan(new[] { gone }, 0, UnresolvedPackageCheck.Succeeded(new string[0]), null, "fp");
                var executed = new MissingAssetRepairResult(
                    MissingAssetRepairOutcome.Removed,
                    removed: new[] { gone },
                    snapshotPath: "clear.json",
                    packageCheck: UnresolvedPackageCheck.Succeeded(new string[0]));

                var applied = new SnapshotDiff();
                applied.AddRemoved(new SnapshotEntry { Guid = gone.Guid, Address = gone.Address, GroupName = gone.GroupName, Labels = gone.Labels.ToList() });

                var result = AutomationResultConverter.FromMissingRepairResult(plan, executed, applied, 10, "requested");

                Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
                Assert.IsTrue(result.WriteStarted);
                Assert.IsTrue(result.PlannedMatchesActual);
                Assert.AreEqual(1, result.AppliedChanges.RemovedCount, "件数は実測の差分から数える。");
                Assert.AreEqual("clear.json", result.PreExecutionSnapshotPath);
                Assert.AreEqual("requested", result.RequestedPlanId);
            }
            finally
            {
                DestroySettings(settings);
            }
        }
    }
}
