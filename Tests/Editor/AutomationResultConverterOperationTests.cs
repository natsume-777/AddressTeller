using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Reason = AddressTeller.Editor.AddressTellerSnapshotService.RestoreSkipReason;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 実際の操作層（Plan / Execute）の結果を変換層に通したときの結果 DTO を確かめるテスト。
    /// 手組みの Plan では作れない状態（取り込み待ちのアセット、実在の所有グループなど）を、既存の操作テストと同じ土台で作る。
    /// </summary>
    public class AutomationResultConverterOperationTests : AddressTellerOperationDialogFixture
    {
        private const int Limit = 100;

        private static AddressRuleBase[] Rules() => new AddressRuleBase[] { new OwnStubGroupRule() };

        // --- Restore ---

        [Test]
        public void Restore_PendingImport_AddsRefreshCaution_AndCountsSeparatelyFromMissing()
        {
            var kept = GuidOf(CreatePrefab("Kept.prefab"));
            var missing = FakeGuid(0xb);
            var pending = CreatePendingImportGuid("Pending.txt");
            AddEntry(kept, StubGroup, "KeptOld");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(kept, "Kept", StubGroupName));
            snapshot.Entries.Add(SnapEntry(missing, "Gone", StubGroupName));
            snapshot.Entries.Add(SnapEntry(pending, "Pending", StubGroupName));
            var file = WriteSnapshotFile(snapshot, "Pending.json");
            var plan = SnapshotRestoreOperation.Plan(Settings, file.Path, SnapshotRestoreMode.Additive);

            var result = AutomationResultConverter.FromRestorePlan(plan, Limit);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, result.Outcome);
            Assert.AreEqual(plan.Fingerprint, result.PlanId);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("RefreshAssetDatabase")), "取り込み待ちの案内");
            var skipped = result.Items.Where(i => i.Kind == "RestoreSkipped").ToList();
            Assert.AreEqual(1, skipped.Count(i => i.Reason == nameof(Reason.PendingImport)));
            Assert.AreEqual(1, skipped.Count(i => i.Reason == nameof(Reason.Missing)));
            Assert.AreEqual(pending, skipped.Single(i => i.Reason == nameof(Reason.PendingImport)).Id);
        }

        [Test]
        public void Restore_WithoutPendingImport_HasNoRefreshCaution()
        {
            var kept = GuidOf(CreatePrefab("Kept.prefab"));
            AddEntry(kept, StubGroup, "KeptOld");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(kept, "Kept", StubGroupName));
            snapshot.Entries.Add(SnapEntry(FakeGuid(0xb), "Gone", StubGroupName));
            var file = WriteSnapshotFile(snapshot, "NoPending.json");

            var result = AutomationResultConverter.FromRestorePlan(
                SnapshotRestoreOperation.Plan(Settings, file.Path, SnapshotRestoreMode.Additive), Limit);

            Assert.IsFalse(result.Cautions.Any(c => c.Contains("RefreshAssetDatabase")));
        }

        [Test]
        public void Restore_NoDifference_IsNoChangesWithoutPlanId()
        {
            var kept = GuidOf(CreatePrefab("Kept.prefab"));
            AddEntry(kept, StubGroup, "Kept");
            var file = WriteSnapshotFile(Capture(), "Same.json");

            var result = AutomationResultConverter.FromRestorePlan(
                SnapshotRestoreOperation.Plan(Settings, file.Path, SnapshotRestoreMode.Additive), Limit);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void Restore_UnreadableSnapshot_IsRefusedAsSnapshotLoadFailed()
        {
            var file = WriteSnapshotFile(new AddressTellerSnapshot { SchemaVersion = 99 }, "Bad.json");

            var result = AutomationResultConverter.FromRestorePlan(
                SnapshotRestoreOperation.Plan(Settings, file.Path, SnapshotRestoreMode.Additive), Limit);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.SnapshotLoadFailed, result.RefusalReason);
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void Restore_DetailLimit_DoesNotChangePlanId_OnARealPlan()
        {
            var kept = GuidOf(CreatePrefab("Kept.prefab"));
            AddEntry(kept, StubGroup, "KeptOld");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(kept, "Kept", StubGroupName));
            var file = WriteSnapshotFile(snapshot, "Limit.json");
            var plan = SnapshotRestoreOperation.Plan(Settings, file.Path, SnapshotRestoreMode.Additive);

            var ids = new[] { 0, 1, AutomationResultConverter.NoLimit }
                .Select(l => AutomationResultConverter.FromRestorePlan(plan, l).PlanId)
                .Concat(new[] { SnapshotRestoreOperation.Plan(Settings, file.Path, SnapshotRestoreMode.Additive).Fingerprint })
                .Distinct()
                .ToArray();

            Assert.AreEqual(1, ids.Length, "detailLimit は指紋に入らない。変換の前後で Plan を作り直しても同じ。");
        }

        [Test]
        public void Restore_Executed_ReportsWriteStarted_AndMatchesPlan()
        {
            var kept = GuidOf(CreatePrefab("Kept.prefab"));
            AddEntry(kept, StubGroup, "KeptOld");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(kept, "Kept", StubGroupName));
            var file = WriteSnapshotFile(snapshot, "Exec.json");
            var plan = SnapshotRestoreOperation.Plan(Settings, file.Path, SnapshotRestoreMode.Additive);
            var before = Capture();
            var executed = SnapshotRestoreOperation.Execute(Settings, plan);
            var applied = AddressTellerSnapshotService.Diff(before, Capture());

            var result = AutomationResultConverter.FromRestoreResult(plan, executed, applied, Limit, plan.Fingerprint);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsTrue(result.WriteStarted);
            Assert.IsTrue(result.PlannedMatchesActual);
            Assert.AreEqual(1, result.AppliedChanges.ChangedCount);
        }

        // --- Undo ---

        [Test]
        public void Undo_NoAutoSnapshot_IsRefusedAsNoUndoTarget()
        {
            var result = AutomationResultConverter.FromUndoPlan(UndoLastApplyOperation.Plan(Settings, Rules()), Limit);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.NoUndoTarget, result.RefusalReason);
        }

        [Test]
        public void Undo_WithChanges_IsPreviewed_AndCarriesTheTargetSnapshot()
        {
            var changed = GuidOf(CreatePrefab("Changed.prefab"));
            AddEntry(changed, StubGroup, "Changed");
            var autoPath = WriteAutoSnapshotFile(Capture());
            Settings.FindAssetEntry(changed).SetAddress("Changed2");
            var plan = UndoLastApplyOperation.Plan(Settings, Rules());

            var result = AutomationResultConverter.FromUndoPlan(plan, Limit);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, result.Outcome);
            Assert.AreEqual(plan.Fingerprint, result.PlanId);
            Assert.AreEqual(1, result.PlannedChanges.ChangedCount);
            Assert.AreEqual(1, result.Snapshots.Count);
            Assert.AreEqual(autoPath, result.Snapshots[0].Path);
            Assert.AreEqual("Auto", result.Snapshots[0].Kind);
        }

        [Test]
        public void Undo_AlreadyAtTheSnapshot_IsNoChanges()
        {
            AddEntry(GuidOf(CreatePrefab("Same.prefab")), StubGroup, "Same");
            WriteAutoSnapshotFile(Capture());

            var result = AutomationResultConverter.FromUndoPlan(UndoLastApplyOperation.Plan(Settings, Rules()), Limit);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void Undo_RuleConfigureFailure_IsRefused()
        {
            var changed = GuidOf(CreatePrefab("Changed.prefab"));
            AddEntry(changed, StubGroup, "Changed");
            WriteAutoSnapshotFile(Capture());
            Settings.FindAssetEntry(changed).SetAddress("Changed2");
            LogAssert.Expect(LogType.Error, new Regex("boom"));

            var result = AutomationResultConverter.FromUndoPlan(
                UndoLastApplyOperation.Plan(Settings, new AddressRuleBase[] { new OwnStubGroupRule(), new ThrowingConfigureRule() }), Limit);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.RuleConfigureFailed, result.RefusalReason);
        }

        // --- Clear ---

        [Test]
        public void Clear_WithTargets_IsPreviewedWithCaution()
        {
            AddEntry(GuidOf(CreatePrefab("One.prefab")), StubGroup, "One");
            var plan = ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules());

            var result = AutomationResultConverter.FromClearPlan(plan, Limit);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, result.Outcome);
            Assert.AreEqual(plan.Fingerprint, result.PlanId);
            Assert.AreEqual(1, result.PlannedChanges.RemovedCount);
            Assert.IsNotEmpty(result.Cautions);
        }

        [Test]
        public void Clear_NothingToClear_IsNoChanges()
        {
            var result = AutomationResultConverter.FromClearPlan(ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules()), Limit);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void Clear_OwnershipUnreliable_IsRefusedAsOwnershipUnknown()
        {
            AddEntry(GuidOf(CreatePrefab("One.prefab")), StubGroup, "One");
            LogAssert.Expect(LogType.Error, new Regex("boom"));

            var result = AutomationResultConverter.FromClearPlan(
                ClearAllOperation.Plan(Settings, ClearScope.Managed, new AddressRuleBase[] { new OwnStubGroupRule(), new ThrowingConfigureRule() }), Limit);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.OwnershipUnknown, result.RefusalReason);
        }

        [Test]
        public void Clear_Executed_CarriesSnapshotPath_AndWriteStarted()
        {
            AddEntry(GuidOf(CreatePrefab("One.prefab")), StubGroup, "One");
            var plan = ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules());
            var before = Capture();
            var executed = ClearAllOperation.Execute(Settings, plan);
            var applied = AddressTellerSnapshotService.Diff(before, Capture());

            var result = AutomationResultConverter.FromClearResult(plan, executed, applied, Limit, plan.Fingerprint);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsTrue(result.WriteStarted);
            Assert.AreEqual(executed.SnapshotPath, result.PreExecutionSnapshotPath);
            Assert.IsNotEmpty(result.PreExecutionSnapshotPath);
            Assert.AreEqual(1, result.AppliedChanges.RemovedCount);
        }

        [Test]
        public void Clear_Executed_AppliedChangesAreTheMeasuredDiff_NotWhatTheOperationReported()
        {
            AddEntry(GuidOf(CreatePrefab("One.prefab")), StubGroup, "One");
            AddEntry(GuidOf(CreatePrefab("Two.prefab")), StubGroup, "Two");
            var plan = ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules());
            var before = Capture();
            var executed = ClearAllOperation.Execute(Settings, plan);
            // 実測では 1 件しか消えていなかったことにする（操作層は 2 件消したと申告している）。
            var measured = new SnapshotDiff();
            measured.AddRemoved(before.Entries[0]);

            var result = AutomationResultConverter.FromClearResult(plan, executed, measured, Limit, plan.Fingerprint);

            Assert.AreEqual(2, executed.Cleared.Count, "前提: 操作層は 2 件と申告する。");
            Assert.AreEqual(1, result.AppliedChanges.RemovedCount);
            Assert.IsFalse(result.PlannedMatchesActual);
            StringAssert.Contains("1 entry removed", result.Summary.Text);
        }

        [Test]
        public void Restore_Executed_WithAnEmptyMeasuredDiff_IsNoChanges_WithWriteStarted()
        {
            var kept = GuidOf(CreatePrefab("Kept.prefab"));
            AddEntry(kept, StubGroup, "KeptOld");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(kept, "Kept", StubGroupName));
            var file = WriteSnapshotFile(snapshot, "NothingChanged.json");
            var plan = SnapshotRestoreOperation.Plan(Settings, file.Path, SnapshotRestoreMode.Additive);
            var executed = SnapshotRestoreOperation.Execute(Settings, plan);

            var result = AutomationResultConverter.FromRestoreResult(plan, executed, new SnapshotDiff(), Limit, plan.Fingerprint);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome, "実測で何も変わっていなければ Executed と言わない。");
            Assert.IsTrue(result.WriteStarted, "書き込みには着手している。");
            Assert.AreEqual(0, result.AppliedChanges.ChangedCount);
        }

        [TestCase(SnapshotRestoreMode.Additive, false)]
        [TestCase(SnapshotRestoreMode.Exact, true)]
        public void Restore_Preview_CautionsInBothModes_AndOnlyExactMentionsLabels(SnapshotRestoreMode mode, bool mentionsLabels)
        {
            var kept = GuidOf(CreatePrefab("Kept.prefab"));
            AddEntry(kept, StubGroup, "KeptOld");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(kept, "Kept", StubGroupName));
            var file = WriteSnapshotFile(snapshot, "Cautions.json");

            var result = AutomationResultConverter.FromRestorePlan(SnapshotRestoreOperation.Plan(Settings, file.Path, mode), Limit);

            var caution = result.Cautions.Single(c => c.Contains("cannot be undone"));
            StringAssert.Contains("Call SaveSnapshot first", caution);
            StringAssert.Contains("Confirm with a human before executing", caution);
            Assert.AreEqual(mentionsLabels, caution.Contains("removes the labels"));
        }

        // --- Remove Unused Managed Labels ---

        [Test]
        public void Labels_Previewed_ThenNoChangesWhenNoneUnused()
        {
            Assert.AreEqual(AddressTellerOutcomes.NoChanges,
                AutomationResultConverter.FromRemoveUnusedManagedLabelsPlan(RemoveUnusedManagedLabelsOperation.Plan(Settings), Limit).Outcome);

            AddressTellerLabelLedger.Record(new[] { "alpha", "beta" });
            Settings.AddLabel("alpha");
            Settings.AddLabel("beta");
            var plan = RemoveUnusedManagedLabelsOperation.Plan(Settings);

            var result = AutomationResultConverter.FromRemoveUnusedManagedLabelsPlan(plan, Limit);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, result.Outcome);
            Assert.AreEqual(plan.Fingerprint, result.PlanId);
            CollectionAssert.AreEqual(new[] { "alpha", "beta" }, result.Items.Select(i => i.Id));
            Assert.IsTrue(result.Items.All(i => i.Kind == "UnusedLabel"));
        }

        // --- Save Snapshot ---

        [Test]
        public void Save_Previewed_ThenExecutedWithManualSnapshot()
        {
            AddEntry(GuidOf(CreatePrefab("One.prefab")), StubGroup, "One");
            var plan = SnapshotSaveOperation.Plan(Settings);

            var preview = AutomationResultConverter.FromSnapshotSavePlan(plan, Limit);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome);
            Assert.AreEqual(plan.Fingerprint, preview.PlanId);
            Assert.AreEqual(1, preview.Details.SnapshotEntryCount);
            Assert.IsEmpty(FilesIn(string.Empty).Where(f => f.EndsWith(".json")).ToArray(), "Plan は書かない。");

            var executed = AutomationResultConverter.FromSnapshotSaveResult(plan, SnapshotSaveOperation.Execute(Settings, plan), Limit);

            Assert.AreEqual(AddressTellerOutcomes.Executed, executed.Outcome);
            Assert.IsFalse(executed.WriteStarted, "Addressables には書かない。");
            Assert.IsEmpty(executed.PlanId, "確認するプランが無いので PlanId は空。");
            Assert.IsEmpty(executed.RequestedPlanId, "SaveSnapshot は planId を受け取らない。");
            Assert.AreEqual("Manual", executed.Snapshots.Single().Kind);
        }

        // --- Remove Entries for Missing Assets ---

        [Test]
        public void Missing_Previewed_WithHintAndCaution()
        {
            Settings.CreateOrMoveEntry(FakeGuid(0xa), StubGroup).SetAddress("Gone");
            var plan = MissingAssetEntryRepairService.Plan(Settings, UnresolvedPackageCheck.Succeeded(new string[0]));

            var result = AutomationResultConverter.FromMissingRepairPlan(plan, Limit);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, result.Outcome);
            Assert.AreEqual(plan.Fingerprint, result.PlanId);
            Assert.AreEqual(1, result.PlannedChanges.RemovedCount);
            Assert.AreEqual("NoCachedPath", result.PlannedChanges.Entries[0].Note);
            Assert.IsTrue(result.Details.PackageCheck.Checked);
        }

        [Test]
        public void Missing_Nothing_IsNoChanges()
        {
            var plan = MissingAssetEntryRepairService.Plan(Settings, UnresolvedPackageCheck.Succeeded(new string[0]));

            var result = AutomationResultConverter.FromMissingRepairPlan(plan, Limit);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void Missing_UnresolvedPackages_IsRefused()
        {
            Settings.CreateOrMoveEntry(FakeGuid(0xa), StubGroup).SetAddress("Gone");
            var plan = MissingAssetEntryRepairService.Plan(Settings, UnresolvedPackageCheck.Succeeded(new[] { "com.example.pkg" }));

            var result = AutomationResultConverter.FromMissingRepairPlan(plan, Limit);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.UnresolvedPackages, result.RefusalReason);
            CollectionAssert.AreEqual(new[] { "com.example.pkg" }, result.Details.PackageCheck.Names);
        }

        [Test]
        public void Missing_PackageCheckFailed_StaysPreviewedWithCautionNamingTheError()
        {
            Settings.CreateOrMoveEntry(FakeGuid(0xa), StubGroup).SetAddress("Gone");
            var plan = MissingAssetEntryRepairService.Plan(Settings, UnresolvedPackageCheck.Failed("manifest unreadable"));

            var result = AutomationResultConverter.FromMissingRepairPlan(plan, Limit);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, result.Outcome);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("manifest unreadable")));
        }

        [Test]
        public void Missing_PendingImportEntry_IsExcludedAndGetsRefreshCaution()
        {
            var pending = CreatePendingImportGuid("PendingMissing.txt");
            AddEntry(pending, StubGroup, "Pending");
            Settings.CreateOrMoveEntry(FakeGuid(0xa), StubGroup).SetAddress("Gone");
            var plan = MissingAssetEntryRepairService.Plan(Settings, UnresolvedPackageCheck.Succeeded(new string[0]));

            var result = AutomationResultConverter.FromMissingRepairPlan(plan, Limit);

            Assert.AreEqual(1, result.PlannedChanges.RemovedCount, "取り込み待ちは対象外。");
            Assert.AreEqual(1, result.Details.PendingImportCount);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("RefreshAssetDatabase")));
        }

        // --- 設定ゲートの失敗（設定ファイルか台帳か）を実際の Plan で ---

        [Test]
        public void Gate_BrokenLedger_IsRefusedAsLedgerLoadFailed_WithTheGateError()
        {
            System.IO.File.WriteAllText(AddressTellerLabelLedger.AbsoluteFilePath, "not a ledger");
            AddressTellerLabelLedger.ResetInMemoryState();

            var result = AutomationResultConverter.FromSnapshotSavePlan(SnapshotSaveOperation.Plan(Settings), Limit);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.LedgerLoadFailed, result.RefusalReason);
            StringAssert.Contains("label ledger", result.Message);
        }

        [Test]
        public void Gate_BrokenSettingsFile_IsRefusedAsSettingsLoadFailed_WithTheGateError()
        {
            System.IO.File.WriteAllText(AddressTellerSettingsAsset.AbsoluteFilePath, "not a settings file");
            AddressTellerSettingsAsset.ResetInMemoryState();

            var result = AutomationResultConverter.FromSnapshotSavePlan(SnapshotSaveOperation.Plan(Settings), Limit);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, result.RefusalReason);
            Assert.IsNotEmpty(result.Message);
        }

        // --- Undo: 作用が空なら NoChanges ---

        [Test]
        public void Undo_EverythingAddedIsOutsideOwnedGroups_IsNoChangesWithCaution()
        {
            WriteAutoSnapshotFile(Capture());
            AddEntry(GuidOf(CreatePrefab("Foreign.prefab")), OtherGroup, "Foreign");
            var plan = UndoLastApplyOperation.Plan(Settings, Rules());

            var result = AutomationResultConverter.FromUndoPlan(plan, Limit);

            Assert.AreEqual(1, plan.KeptCount, "所有外グループの追加は残る。");
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsEmpty(result.PlanId);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("will be kept")));
        }

        [Test]
        public void Undo_EverythingIsSkipped_IsNoChanges_AndKeepsTheSkippedItems()
        {
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(FakeGuid(0xb), "Gone", StubGroupName));
            WriteAutoSnapshotFile(snapshot);
            var plan = UndoLastApplyOperation.Plan(Settings, Rules());

            var result = AutomationResultConverter.FromUndoPlan(plan, Limit);

            Assert.AreEqual(1, plan.Skipped.Count);
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsEmpty(result.PlanId);
            Assert.AreEqual(1, result.Items.Count(i => i.Kind == "RestoreSkipped" && i.Reason == nameof(Reason.Missing)));
        }

        [Test]
        public void Undo_WithASkippedEntry_PlansOnlyWhatActuallyChanges_AndMatchesTheExecution()
        {
            var changed = GuidOf(CreatePrefab("Changed.prefab"));
            AddEntry(changed, StubGroup, "Changed");
            var snapshot = Capture();
            snapshot.Entries.Add(SnapEntry(FakeGuid(0xb), "Gone", StubGroupName));
            WriteAutoSnapshotFile(snapshot);
            Settings.FindAssetEntry(changed).SetAddress("Changed2");
            var plan = UndoLastApplyOperation.Plan(Settings, Rules());

            var preview = AutomationResultConverter.FromUndoPlan(plan, Limit);
            var before = Capture();
            var executed = UndoLastApplyOperation.Execute(Settings, plan);
            var applied = AddressTellerSnapshotService.Diff(before, Capture());
            var result = AutomationResultConverter.FromUndoResult(plan, executed, applied, Limit, plan.Fingerprint);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome);
            Assert.AreEqual(1, preview.PlannedChanges.ChangedCount);
            Assert.AreEqual(0, preview.PlannedChanges.AddedCount, "Restore がスキップする追加は予測に入れない。");
            Assert.AreEqual(1, preview.Items.Count(i => i.Kind == "RestoreSkipped"));
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsTrue(result.WriteStarted);
            Assert.IsTrue(result.PlannedMatchesActual);
            Assert.AreEqual(plan.Fingerprint, result.RequestedPlanId);
            Assert.AreEqual("Auto", result.Snapshots.Single().Kind);
        }
    }
}
