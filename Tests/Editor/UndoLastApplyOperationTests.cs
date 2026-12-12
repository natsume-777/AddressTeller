using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// Undo Last Apply の操作層（<see cref="UndoLastApplyOperation"/>）の Plan と Execute。
    /// Plan が戻す先のスナップショット（パスと取得時刻）を持つこと、何も書かないこと、重複 GUID が Plan の段階で止まること、
    /// 指紋が解決した Auto スナップショットのパスと内容に依存することを確かめる。
    /// </summary>
    public class UndoLastApplyOperationTests : AddressTellerOperationDialogFixture
    {
        private string _changed;
        private string _addedOwned;
        private string _autoPath;

        private static AddressRuleBase[] Rules() => new AddressRuleBase[] { new OwnStubGroupRule() };

        /// <summary>Auto スナップショットを取ったあとに、Apply 相当の変更（アドレスとラベルの変更、所有グループへの追加）を加える。</summary>
        private void BuildScenario()
        {
            _changed = GuidOf(CreatePrefab("Changed.prefab"));
            AddEntry(_changed, StubGroup, "Changed", "keep");
            _autoPath = WriteAutoSnapshotFile(Capture());

            var entry = Settings.FindAssetEntry(_changed);
            entry.SetAddress("Changed2");
            entry.SetLabel("added", true);
            _addedOwned = GuidOf(CreatePrefab("AddedOwned.prefab"));
            AddEntry(_addedOwned, StubGroup, "AddedOwned");
        }

        private UndoLastApplyPlan Plan() => UndoLastApplyOperation.Plan(Settings, Rules());

        // --- 戻す先のスナップショットの解決 ---

        [Test]
        public void Plan_ResolvesTheLatestAutoSnapshot_WithItsPathAndCapturedTime()
        {
            BuildScenario();

            var plan = Plan();

            Assert.AreEqual(UndoLastApplyPlanState.Ready, plan.State);
            Assert.AreEqual(_autoPath, plan.SnapshotPath);
            Assert.AreEqual(Path.GetFileName(_autoPath), plan.SnapshotFileName);
            Assert.IsNotEmpty(plan.SnapshotCapturedAtIso, "戻す先の取得時刻");
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(_autoPath, out var onDisk, out _));
            Assert.AreEqual(onDisk.CapturedAtIso, plan.SnapshotCapturedAtIso);
            Assert.AreEqual(0, plan.Diff.Added.Count);
            Assert.AreEqual(1, plan.Diff.Changed.Count, "アドレスとラベルが変わったエントリ");
            Assert.AreEqual(1, plan.Diff.Removed.Count, "Apply が足したエントリは、戻すと消える側の差分");
            CollectionAssert.AreEqual(new[] { _addedOwned }, plan.Removable.Select(e => e.Guid).ToArray());
            Assert.AreEqual(0, plan.KeptCount);
        }

        [Test]
        public void Plan_StatesWhenThereIsNothingToResolveOrRead()
        {
            // Auto スナップショットが無い。
            Assert.AreEqual(UndoLastApplyPlanState.NoAutoSnapshot, Plan().State);

            // 読み込めない Auto スナップショット。
            var path = WriteAutoSnapshotFile(new AddressTellerSnapshot { SchemaVersion = 99 });
            var unreadable = Plan();
            Assert.AreEqual(UndoLastApplyPlanState.LoadFailed, unreadable.State);
            Assert.AreEqual(path, unreadable.SnapshotPath);
            StringAssert.Contains("not supported", unreadable.LoadError);
            Assert.IsEmpty(unreadable.Fingerprint);
        }

        [Test]
        public void Plan_NothingChangedSinceTheSnapshot_IsNoChangesAndHasNoFingerprint()
        {
            AddEntry(GuidOf(CreatePrefab("Stable.prefab")), StubGroup, "Stable");
            var path = WriteAutoSnapshotFile(Capture());

            var plan = Plan();

            Assert.AreEqual(UndoLastApplyPlanState.NoChanges, plan.State);
            Assert.AreEqual(path, plan.SnapshotPath);
            Assert.IsEmpty(plan.Fingerprint);
        }

        [Test]
        public void Plan_WritesNothing()
        {
            BuildScenario();
            var autoFiles = FilesIn("Auto");

            Plan();

            Assert.AreEqual("Changed2", Settings.FindAssetEntry(_changed).address, "Plan は何も戻さない。");
            Assert.IsNotNull(Settings.FindAssetEntry(_addedOwned), "Plan は足されたエントリを消さない。");
            CollectionAssert.AreEquivalent(autoFiles, FilesIn("Auto"), "Plan はスナップショットを増やさない。");
            Assert.IsEmpty(FilesIn("Clear"));
            LogAssert.NoUnexpectedReceived();
        }

        // --- 重複 GUID は Plan の段階で止まる（RestoreExactWithRemoval の経路） ---

        [Test]
        public void Plan_DuplicateGuid_StopsAtThePlan_AndExecuteRefuses()
        {
            Settings.CreateOrMoveEntry("guid-dup", StubGroup).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, "guid-dup", "AddressB");

            var plan = Plan();

            Assert.AreEqual(UndoLastApplyPlanState.DuplicateAssetEntry, plan.State);
            Assert.AreEqual(1, plan.DuplicateDetails.Count);
            Assert.IsEmpty(plan.Fingerprint);

            var result = UndoLastApplyOperation.Execute(Settings, plan);
            Assert.AreEqual(UndoLastApplyOutcome.PlanNotReady, result.Outcome, "Plan が止まっていれば、Execute は書かない。");
            LogAssert.NoUnexpectedReceived();
        }

        // --- Execute が Plan と一致する ---

        [Test]
        public void Execute_MatchesThePlan()
        {
            BuildScenario();
            var plan = Plan();
            LogAssert.Expect(LogType.Warning, $"[AddressTeller] Removing entry: guid={_addedOwned}, group='{StubGroupName}', address='AddedOwned' (undo of last apply).");

            var result = UndoLastApplyOperation.Execute(Settings, plan);

            Assert.AreEqual(UndoLastApplyOutcome.Executed, result.Outcome);
            Assert.AreEqual(plan.Removable.Count, result.RemovedCount);
            Assert.AreEqual(0, plan.SkippedAddedCount + plan.SkippedChangedCount, "前提: スナップショットのエントリは実在する。");
            Assert.AreEqual(plan.Snapshot.Entries.Count, result.RestoredCount, "スキップが無ければ、全エントリを復元する。");
            Assert.AreEqual(plan.Snapshot.Entries.Count, result.EntryCount);
            Assert.AreEqual("Changed", Settings.FindAssetEntry(_changed).address);
            Assert.IsNull(Settings.FindAssetEntry(_addedOwned));
            LogAssert.NoUnexpectedReceived();
        }

        // --- 指紋 ---

        [Test]
        public void Fingerprint_SameStateGivesTheSameValue()
        {
            BuildScenario();

            var first = Plan().Fingerprint;

            Assert.AreEqual(64, first.Length);
            Assert.AreEqual(first, Plan().Fingerprint);
        }

        [Test]
        public void Fingerprint_DependsOnTheResolvedAutoSnapshotsPathAndContent()
        {
            BuildScenario();
            var original = Plan();

            // 同じ内容で、より新しい Auto スナップショットを置く。解決される先（パス）だけが変わる。
            File.SetLastWriteTimeUtc(_autoPath, DateTime.UtcNow.AddHours(-1));
            var newerPath = WriteAutoSnapshotFile(AddressTellerSnapshot.FromJson(File.ReadAllText(_autoPath)));
            var newer = Plan();

            Assert.AreEqual(newerPath, newer.SnapshotPath, "前提: 新しい方が解決される。");
            Assert.AreNotEqual(_autoPath, newerPath);
            Assert.AreNotEqual(original.Fingerprint, newer.Fingerprint, "同じ内容でも、解決したパスが違えば変わる。");

            // 同じパスのまま、計画に影響しない内容（コメント）だけを書き換える。差分は変わらない。
            var edited = AddressTellerSnapshot.FromJson(File.ReadAllText(newerPath));
            edited.Comment = "edited after the plan";
            File.WriteAllText(newerPath, edited.ToJson());
            var rewritten = Plan();

            Assert.AreEqual(newerPath, rewritten.SnapshotPath);
            Assert.AreEqual(newer.Diff.Changed.Count, rewritten.Diff.Changed.Count, "前提: 差分は同じ。");
            Assert.AreNotEqual(newer.Fingerprint, rewritten.Fingerprint, "同じパスでも、内容が違えば変わる。");
        }

        [Test]
        public void Fingerprint_ChangesWhenTheSkipClassificationOfASnapshotEntryChanges()
        {
            // スナップショットにだけあるエントリ（差分の Added）が、グループが無いためスキップされる状態にする。
            var guid = GuidOf(CreatePrefab("LaterGroup.prefab"));
            var snapshot = Capture();
            snapshot.Entries.Add(SnapEntry(guid, "Later", "LaterGroup"));
            WriteAutoSnapshotFile(snapshot);

            var skipped = Plan();
            Assert.AreEqual(UndoLastApplyPlanState.Ready, skipped.State);
            Assert.AreEqual(1, skipped.SkippedAddedCount, "前提: グループが無いのでスキップされる。");

            // 差分はそのままで、スキップの分類だけを変える（グループを作る）。
            Settings.CreateGroup("LaterGroup", false, false, false, null);
            var restorable = Plan();

            Assert.AreEqual(0, restorable.SkippedAddedCount);
            Assert.AreEqual(skipped.Diff.Added.Count, restorable.Diff.Added.Count, "前提: 差分は同じ。");
            Assert.AreNotEqual(skipped.Fingerprint, restorable.Fingerprint);
        }

        [Test]
        public void Fingerprint_ChangesWhenTheCurrentStateChanges()
        {
            BuildScenario();
            var before = Plan().Fingerprint;

            Settings.FindAssetEntry(_changed).SetLabel("another", true);

            Assert.AreNotEqual(before, Plan().Fingerprint);
        }
    }
}
