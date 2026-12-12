using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// Clear All の操作層（<see cref="ClearAllOperation"/>）の Plan と Execute。Plan が何も書かないこと、Plan の対象と
    /// 実際に消えたエントリが一致すること、重複 GUID とルール構成エラーが Plan の段階で止まること、指紋の依存を確かめる。
    /// </summary>
    public class ClearAllOperationTests : AddressTellerOperationDialogFixture
    {
        private string _ownedOne;
        private string _ownedTwo;
        private string _unowned;

        private static AddressRuleBase[] Rules() => new AddressRuleBase[] { new OwnStubGroupRule() };

        private void AddEntries()
        {
            _ownedOne = GuidOf(CreatePrefab("One.prefab"));
            _ownedTwo = GuidOf(CreatePrefab("Two.prefab"));
            _unowned = GuidOf(CreatePrefab("Unowned.prefab"));
            AddEntry(_ownedOne, StubGroup, "One", "l1", "l2");
            AddEntry(_ownedTwo, StubGroup, "Two");
            AddEntry(_unowned, OtherGroup, "Unowned");
        }

        [Test]
        public void Plan_ListsTheEntriesOfOwnedGroups_AndWritesNothing()
        {
            AddEntries();

            var plan = ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules());

            Assert.AreEqual(ClearAllPlanState.Ready, plan.State);
            Assert.AreEqual(2, plan.EntryCount);
            CollectionAssert.AreEqual(
                new[] { _ownedOne, _ownedTwo }.OrderBy(g => g, StringComparer.Ordinal).ToArray(),
                plan.Targets.Select(e => e.Guid).ToArray(),
                "同じグループ内は GUID の Ordinal 順");
            CollectionAssert.AreEqual(new[] { "l1", "l2" }, plan.Targets.Single(e => e.Guid == _ownedOne).Labels);

            Assert.IsNotNull(Settings.FindAssetEntry(_ownedOne), "Plan は何も消さない。");
            Assert.IsNotNull(Settings.FindAssetEntry(_ownedTwo));
            Assert.IsNotNull(Settings.FindAssetEntry(_unowned));
            Assert.IsEmpty(FilesIn("Clear"), "Plan はスナップショットを保存しない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Execute_ClearsExactlyThePlannedEntries_AfterSavingASnapshot()
        {
            AddEntries();
            var plan = ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules());

            var result = ClearAllOperation.Execute(Settings, plan);

            Assert.AreEqual(ClearAllOutcome.Cleared, result.Outcome);
            CollectionAssert.AreEqual(plan.Targets.Select(e => e.Guid).ToArray(), result.Cleared.Select(e => e.Guid).ToArray(), "Plan の対象と実際に消えたエントリが一致する。");
            Assert.IsNull(Settings.FindAssetEntry(_ownedOne));
            Assert.IsNull(Settings.FindAssetEntry(_ownedTwo));
            Assert.IsNotNull(Settings.FindAssetEntry(_unowned), "所有外グループは消さない。");
            Assert.AreEqual(1, FilesIn("Clear").Length);
            Assert.AreEqual(Path.GetFileName(result.SnapshotPath), Path.GetFileName(FilesIn("Clear")[0]));
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Plan_ScopeAll_CoversEveryGroupWithoutResolvingOwnership()
        {
            AddEntries();

            var plan = ClearAllOperation.Plan(Settings, ClearScope.All);

            Assert.AreEqual(ClearAllPlanState.Ready, plan.State);
            Assert.AreEqual(3, plan.EntryCount);
            Assert.IsNull(plan.OwnedGroups);
        }

        [Test]
        public void Plan_DuplicateGuid_StopsAtThePlan_AndExecuteWritesNothing()
        {
            AddEntries();
            Settings.CreateOrMoveEntry("guid-dup", StubGroup).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, "guid-dup", "AddressB");

            var plan = ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules());

            Assert.AreEqual(ClearAllPlanState.DuplicateAssetEntry, plan.State);
            Assert.AreEqual(1, plan.DuplicateDetails.Count);
            Assert.IsEmpty(plan.Fingerprint);
            Assert.AreEqual(ClearAllOutcome.PlanNotReady, ClearAllOperation.Execute(Settings, plan).Outcome);
            Assert.IsNotNull(Settings.FindAssetEntry(_ownedOne));
            Assert.IsEmpty(FilesIn("Clear"), "重複 GUID 入りの読み込めないスナップショットを残さない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Plan_RuleConfigureFailure_StopsAsOwnershipUnreliable()
        {
            AddEntries();
            const string failureMessage = "ThrowingConfigureRule.Configure() threw and will be skipped: InvalidOperationException: boom";
            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape("[AddressTeller] " + failureMessage)));

            var plan = ClearAllOperation.Plan(Settings, ClearScope.Managed, new AddressRuleBase[] { new OwnStubGroupRule(), new ThrowingConfigureRule() });

            Assert.AreEqual(ClearAllPlanState.OwnershipUnreliable, plan.State);
            StringAssert.Contains("1 rule(s) failed to configure", plan.OwnershipError);
            Assert.IsEmpty(plan.Fingerprint);
            Assert.AreEqual(ClearAllOutcome.PlanNotReady, ClearAllOperation.Execute(Settings, plan).Outcome);
            Assert.IsNotNull(Settings.FindAssetEntry(_ownedOne));
        }

        [Test]
        public void Fingerprint_DependsOnTheScopeAndOnTheEntriesThatWouldBeCleared()
        {
            AddEntries();
            var managed = ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules()).Fingerprint;
            var all = ClearAllOperation.Plan(Settings, ClearScope.All).Fingerprint;

            Assert.AreEqual(64, managed.Length);
            Assert.AreEqual(managed, ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules()).Fingerprint, "同じ状態なら一致する。");
            Assert.AreNotEqual(managed, all, "スコープ");

            AddEntry(GuidOf(CreatePrefab("OtherUnowned.prefab")), OtherGroup, "OtherUnowned");
            Assert.AreEqual(managed, ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules()).Fingerprint, "Managed は所有外グループの変化を拾わない。");
            Assert.AreNotEqual(all, ClearAllOperation.Plan(Settings, ClearScope.All).Fingerprint, "All は所有外グループの変化も拾う。");

            Settings.FindAssetEntry(_ownedTwo).SetAddress("TwoChanged");
            Assert.AreNotEqual(managed, ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules()).Fingerprint, "消す対象の変化");
        }
    }

    /// <summary>
    /// Remove Unused Managed Labels の操作層（<see cref="RemoveUnusedManagedLabelsOperation"/>）の Plan と Execute。
    /// </summary>
    public class RemoveUnusedManagedLabelsOperationTests : AddressTellerOperationDialogFixture
    {
        private void DefineManagedUnusedLabels()
        {
            AddressTellerLabelLedger.Record(new[] { "alpha", "beta" });
            Settings.AddLabel("alpha");
            Settings.AddLabel("beta");
        }

        [Test]
        public void Plan_ListsTheUnusedManagedLabels_AndWritesNothing()
        {
            DefineManagedUnusedLabels();
            Settings.AddLabel("mine");

            var plan = RemoveUnusedManagedLabelsOperation.Plan(Settings);

            CollectionAssert.AreEqual(new[] { "alpha", "beta" }, plan.Labels);
            CollectionAssert.IsSubsetOf(new[] { "alpha", "beta", "mine" }, Settings.GetLabels(), "Plan は定義を消さない。");
            CollectionAssert.AreEqual(new[] { "alpha", "beta" }, AddressTellerLabelLedger.GetAll(), "Plan は台帳を変えない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Execute_RemovesExactlyThePlannedLabels()
        {
            DefineManagedUnusedLabels();
            var plan = RemoveUnusedManagedLabelsOperation.Plan(Settings);
            // settings.RemoveLabel は呼ばれるたびに Addressables 自身が Warning を出す（ラベルごと）。
            LogAssert.Expect(LogType.Warning, "[AddressTeller] Removing unused label definition 'alpha' (written by AddressTeller earlier, no entry uses it).");
            LogAssert.Expect(LogType.Warning, new Regex(@"^Label ""alpha"" removed\."));
            LogAssert.Expect(LogType.Warning, "[AddressTeller] Removing unused label definition 'beta' (written by AddressTeller earlier, no entry uses it).");
            LogAssert.Expect(LogType.Warning, new Regex(@"^Label ""beta"" removed\."));

            var result = RemoveUnusedManagedLabelsOperation.Execute(Settings, plan);

            Assert.AreEqual(RemoveUnusedManagedLabelsOutcome.Removed, result.Outcome);
            CollectionAssert.AreEqual(plan.Labels, result.Removed);
            CollectionAssert.DoesNotContain(Settings.GetLabels(), "alpha");
            CollectionAssert.DoesNotContain(Settings.GetLabels(), "beta");
            CollectionAssert.IsEmpty(AddressTellerLabelLedger.GetAll());
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Fingerprint_DependsOnTheLabelsThatWouldBeRemoved()
        {
            DefineManagedUnusedLabels();
            var baseline = RemoveUnusedManagedLabelsOperation.Plan(Settings).Fingerprint;

            Assert.AreEqual(64, baseline.Length);
            Assert.AreEqual(baseline, RemoveUnusedManagedLabelsOperation.Plan(Settings).Fingerprint, "同じ状態なら一致する。");

            AddressTellerLabelLedger.Record(new[] { "gamma" });
            Settings.AddLabel("gamma");
            Assert.AreNotEqual(baseline, RemoveUnusedManagedLabelsOperation.Plan(Settings).Fingerprint, "削除対象のラベルが増えると変わる。");
        }
    }

    /// <summary>
    /// Save Snapshot の操作層（<see cref="SnapshotSaveOperation"/>）の Plan と Execute。
    /// </summary>
    public class SnapshotSaveOperationTests : AddressTellerOperationDialogFixture
    {
        [Test]
        public void Plan_CapturesTheEntrySetWithoutWritingAFile()
        {
            AddEntry(GuidOf(CreatePrefab("One.prefab")), StubGroup, "One");
            AddEntry(GuidOf(CreatePrefab("Two.prefab")), StubGroup, "Two");

            var plan = SnapshotSaveOperation.Plan(Settings);

            Assert.AreEqual(2, plan.EntryCount);
            Assert.IsEmpty(Directory.GetFiles(SnapshotRoot, "*.json"), "Plan はファイルを書かない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Execute_WritesThePlannedSnapshot()
        {
            AddEntry(GuidOf(CreatePrefab("One.prefab")), StubGroup, "One");
            var plan = SnapshotSaveOperation.Plan(Settings);

            var result = SnapshotSaveOperation.Execute(Settings, plan);

            Assert.AreEqual(SnapshotSaveOutcome.Saved, result.Outcome);
            Assert.AreEqual(plan.EntryCount, result.EntryCount);
            Assert.AreEqual(1, Directory.GetFiles(SnapshotRoot, "*.json").Length);
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(result.Path, out var saved, out _));
            Assert.AreEqual(plan.EntryCount, saved.Entries.Count);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Fingerprint_IsTheSavedEntrySet_NotTheCaptureTime()
        {
            var guid = GuidOf(CreatePrefab("One.prefab"));
            var entry = AddEntry(guid, StubGroup, "One");

            var first = SnapshotSaveOperation.Plan(Settings).Fingerprint;
            var second = SnapshotSaveOperation.Plan(Settings).Fingerprint;
            Assert.AreEqual(64, first.Length);
            Assert.AreEqual(first, second, "取得時刻が違っても、保存されるエントリ集合が同じなら一致する。");

            entry.SetLabel("added", true);
            Assert.AreNotEqual(first, SnapshotSaveOperation.Plan(Settings).Fingerprint);
        }

        [Test]
        public void Plan_DuplicateGuid_StopsWithoutCapturing_AndExecuteWritesNothing()
        {
            Settings.CreateOrMoveEntry("guid-dup", StubGroup).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, "guid-dup", "AddressB");

            var plan = SnapshotSaveOperation.Plan(Settings);

            Assert.AreEqual(1, plan.DuplicateDetails.Count);
            Assert.IsNull(plan.Snapshot);
            Assert.IsEmpty(plan.Fingerprint);
            Assert.AreEqual(SnapshotSaveOutcome.DuplicateAssetEntry, SnapshotSaveOperation.Execute(Settings, plan).Outcome);
            Assert.IsEmpty(Directory.GetFiles(SnapshotRoot, "*.json"), "読み込めないファイルを作らない。");
            LogAssert.NoUnexpectedReceived();
        }
    }

    /// <summary>
    /// Missing 修復の <see cref="MissingAssetEntryRepairService.Plan"/>。何も書かないこと、Execute が内部で Plan を作り直して
    /// 確認関数に渡すこと、重複 GUID が Plan の段階で止まること、指紋が GUID・未解決パッケージ・照合の可否に依存することを確かめる。
    /// </summary>
    public class MissingAssetRepairPlanTests : AddressTellerOperationDialogFixture
    {
        private static UnresolvedPackageCheck NoUnresolved() => UnresolvedPackageCheck.Succeeded(Array.Empty<string>());

        [Test]
        public void Plan_ListsTheMissingEntries_AndWritesNothing()
        {
            var guid = FakeGuid(1);
            AddEntry(guid, StubGroup, "Gone");

            var plan = MissingAssetEntryRepairService.Plan(Settings, NoUnresolved());

            Assert.AreEqual(1, plan.Targets.Count);
            Assert.AreEqual(guid, plan.Targets[0].Guid);
            Assert.AreEqual(1, plan.Count, "Plan は対象の一覧としても読める。");
            Assert.AreEqual(0, plan.DuplicateDetails.Count);
            Assert.IsNotNull(Settings.FindAssetEntry(guid), "Plan は何も消さない。");
            Assert.IsEmpty(FilesIn("Clear"), "Plan はスナップショットを保存しない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Execute_RebuildsThePlanAndPassesItToConfirm()
        {
            AddEntry(FakeGuid(1), StubGroup, "Gone");
            var check = NoUnresolved();
            MissingAssetRepairPlan received = null;

            var result = MissingAssetEntryRepairService.Execute(Settings, plan => { received = plan; return false; }, check);

            Assert.AreEqual(MissingAssetRepairOutcome.Cancelled, result.Outcome);
            Assert.IsNotNull(received);
            Assert.AreEqual(1, received.Targets.Count);
            Assert.AreEqual(MissingAssetEntryRepairService.Plan(Settings, check).Fingerprint, received.Fingerprint, "確認関数に渡る Plan は、同じ状態の Plan と同じ指紋を持つ。");
            Assert.AreSame(check, received.PackageCheck);
        }

        [Test]
        public void Execute_RebuildsThePlan_SoAnEntryAddedAfterAnEarlierPlanIsInTheConfirmedPlan()
        {
            AddEntry(FakeGuid(1), StubGroup, "Gone");
            var check = NoUnresolved();
            var earlier = MissingAssetEntryRepairService.Plan(Settings, check);
            AddEntry(FakeGuid(2), StubGroup, "Gone2");
            MissingAssetRepairPlan received = null;

            MissingAssetEntryRepairService.Execute(Settings, plan => { received = plan; return false; }, check);

            Assert.AreEqual(1, earlier.Targets.Count);
            Assert.AreEqual(2, received.Targets.Count, "Execute は呼ばれた時点の状態で Plan を作り直す。");
            Assert.AreNotEqual(earlier.Fingerprint, received.Fingerprint);
        }

        [Test]
        public void Plan_DuplicateGuid_StopsAtThePlan_AndConfirmIsNotAsked()
        {
            Settings.CreateOrMoveEntry("guid-dup", StubGroup).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, "guid-dup", "AddressB");

            var plan = MissingAssetEntryRepairService.Plan(Settings, NoUnresolved());

            Assert.AreEqual(1, plan.DuplicateDetails.Count);
            Assert.AreEqual(0, plan.Targets.Count);
            Assert.IsEmpty(plan.Fingerprint);

            var asked = false;
            var result = MissingAssetEntryRepairService.Execute(Settings, _ => { asked = true; return true; }, NoUnresolved());
            Assert.AreEqual(MissingAssetRepairOutcome.AbortedDuplicateGuid, result.Outcome);
            Assert.IsFalse(asked);
            Assert.IsEmpty(FilesIn("Clear"));
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Fingerprint_DependsOnTheTargetsTheUnresolvedPackagesAndWhetherTheyWereChecked()
        {
            AddEntry(FakeGuid(1), StubGroup, "Gone");
            var baseline = MissingAssetEntryRepairService.Plan(Settings, NoUnresolved()).Fingerprint;

            Assert.AreEqual(64, baseline.Length);
            Assert.AreEqual(baseline, MissingAssetEntryRepairService.Plan(Settings, NoUnresolved()).Fingerprint, "同じ状態なら一致する。");
            Assert.AreNotEqual(
                baseline,
                MissingAssetEntryRepairService.Plan(Settings, UnresolvedPackageCheck.Succeeded(new[] { "com.example.pkg" })).Fingerprint,
                "未解決パッケージ");
            Assert.AreNotEqual(
                baseline,
                MissingAssetEntryRepairService.Plan(Settings, UnresolvedPackageCheck.Failed("boom")).Fingerprint,
                "照合できなかったこと");

            AddEntry(FakeGuid(2), StubGroup, "Gone2");
            Assert.AreNotEqual(baseline, MissingAssetEntryRepairService.Plan(Settings, NoUnresolved()).Fingerprint, "削除対象の GUID");
        }
    }

    /// <summary>
    /// 設定ゲートを Plan と Execute の両方に置いたときの、ログの回数。Plan のゲートはログを出さず、Execute のゲートが
    /// 1 回だけ出す（呼び出し側のゲートと合わせて二重にならない）。
    /// </summary>
    public class OperationSettingsGateTests : AddressTellerOperationDialogFixture
    {
        private static void BreakSettingsFile() => File.WriteAllText(AddressTellerSettingsAsset.FilePathOverride, "{}");

        [Test]
        public void Plans_WhenTheSettingsFileIsUnreadable_StopWithoutLogging()
        {
            var item = WriteSnapshotFile(new AddressTellerSnapshot(), "Gate.json");
            BreakSettingsFile();

            Assert.IsTrue(SnapshotSaveOperation.Plan(Settings).SettingsLoadFailed);
            Assert.IsTrue(SnapshotRestoreOperation.Plan(Settings, item.Path, SnapshotRestoreMode.Additive).SettingsLoadFailed);
            Assert.AreEqual(UndoLastApplyPlanState.SettingsLoadFailed, UndoLastApplyOperation.Plan(Settings, Array.Empty<AddressRuleBase>()).State);
            Assert.AreEqual(ClearAllPlanState.SettingsLoadFailed, ClearAllOperation.Plan(Settings, ClearScope.All).State);
            Assert.IsTrue(RemoveUnusedManagedLabelsOperation.Plan(Settings).SettingsLoadFailed);
            Assert.IsTrue(MissingAssetEntryRepairService.Plan(Settings, UnresolvedPackageCheck.Succeeded(Array.Empty<string>())).SettingsLoadFailed);

            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Execute_WhenTheSettingsFileBecomesUnreadable_LogsOnceAndWritesNothing()
        {
            var guid = GuidOf(CreatePrefab("Gate.prefab"));
            AddEntry(guid, StubGroup, "Gate");
            var plan = ClearAllOperation.Plan(Settings, ClearScope.All);
            Assert.AreEqual(ClearAllPlanState.Ready, plan.State);
            BreakSettingsFile();
            LogAssert.Expect(LogType.Error, new Regex("does not look like an AddressTeller settings file"));

            var result = ClearAllOperation.Execute(Settings, plan);

            Assert.AreEqual(ClearAllOutcome.SettingsLoadFailed, result.Outcome);
            Assert.IsNotNull(Settings.FindAssetEntry(guid));
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void MissingRepairExecute_WhenTheSettingsFileIsUnreadable_LogsOnceAndDoesNotAsk()
        {
            AddEntry(FakeGuid(1), StubGroup, "Gone");
            BreakSettingsFile();
            LogAssert.Expect(LogType.Error, new Regex("does not look like an AddressTeller settings file"));
            var asked = false;

            var result = MissingAssetEntryRepairService.Execute(Settings, _ => { asked = true; return true; }, UnresolvedPackageCheck.Succeeded(Array.Empty<string>()));

            Assert.AreEqual(MissingAssetRepairOutcome.SettingsLoadFailed, result.Outcome);
            Assert.IsFalse(asked);
            LogAssert.NoUnexpectedReceived();
        }
    }
}
