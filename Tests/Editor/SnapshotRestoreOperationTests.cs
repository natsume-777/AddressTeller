using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine.TestTools;
using Reason = AddressTeller.Editor.AddressTellerSnapshotService.RestoreSkipReason;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// Restore の操作層（<see cref="SnapshotRestoreOperation"/>）の Plan（プレビュー）と Execute。
    /// Plan が実際の結果と一致すること、スキップ理由の区分、重複 GUID が Plan の段階で止まること、
    /// 指紋が解決したスナップショットのパス・内容・方式に依存することを確かめる。
    /// </summary>
    public class SnapshotRestoreOperationTests : AddressTellerOperationDialogFixture
    {
        private string _kept;
        private string _noGroup;
        private string _missing;
        private string _pending;

        /// <summary>復元できる 1 件に、アセットなし・グループなし・取り込み待ちの 3 件が混ざったスナップショットを書く。</summary>
        private SnapshotFileInfo WriteMixedSnapshot(string fileName)
        {
            _kept = GuidOf(CreatePrefab("Kept.prefab"));
            _noGroup = GuidOf(CreatePrefab("NoGroup.prefab"));
            _missing = FakeGuid(0xb);
            _pending = CreatePendingImportGuid("Pending.txt");
            AddEntry(_kept, StubGroup, "KeptOld", "extra");

            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(_kept, "Kept", StubGroupName, "l1"));
            snapshot.Entries.Add(SnapEntry(_missing, "Gone", StubGroupName));
            snapshot.Entries.Add(SnapEntry(_noGroup, "NoGroup", "NoSuchGroup"));
            snapshot.Entries.Add(SnapEntry(_pending, "Pending", StubGroupName));
            return WriteSnapshotFile(snapshot, fileName);
        }

        private static string[] SortedLabels(UnityEditor.AddressableAssets.Settings.AddressableAssetEntry entry)
            => entry.labels.OrderBy(l => l, StringComparer.Ordinal).ToArray();

        // --- Plan と実際の結果の一致 ---

        [TestCase(SnapshotRestoreMode.Additive, new[] { "extra", "l1" })]
        [TestCase(SnapshotRestoreMode.Exact, new[] { "l1" })]
        public void Plan_MatchesTheActualRestore_WithMissingPendingAndGrouplessEntriesMixedIn(SnapshotRestoreMode mode, string[] expectedLabels)
        {
            var item = WriteMixedSnapshot("Mixed.json");

            var plan = SnapshotRestoreOperation.Plan(Settings, item.Path, mode);

            CollectionAssert.AreEqual(new[] { _kept }, plan.Restorable.Select(e => e.Guid).ToArray());
            CollectionAssert.AreEqual(new[] { _missing, _noGroup, _pending }, plan.Skipped.Select(s => s.Guid).ToArray());
            CollectionAssert.AreEqual(new[] { Reason.Missing, Reason.GroupNotFound, Reason.PendingImport }, plan.Skipped.Select(s => s.Reason).ToArray());
            Assert.AreEqual(4, plan.EntryCount);

            // 予測される差分（復元後のアドレス・ラベル）。
            var predicted = plan.Diff.Changed.Single().After;
            CollectionAssert.AreEqual(expectedLabels, predicted.Labels);

            var result = SnapshotRestoreOperation.Execute(Settings, plan);

            Assert.AreEqual(SnapshotRestoreOutcome.Restored, result.Outcome);
            Assert.AreEqual(plan.Restorable.Count, result.RestoredCount, "Plan の復元件数と実際の復元件数が一致する。");
            Assert.AreEqual(plan.EntryCount, result.EntryCount);
            CollectionAssert.AreEqual(plan.PlannedIssues, result.Issues, "Plan が予告した issue と、実際に報告された issue が一致する。");

            var actual = Settings.FindAssetEntry(_kept);
            Assert.AreEqual(predicted.Address, actual.address);
            CollectionAssert.AreEqual(predicted.Labels, SortedLabels(actual), "予測したラベルと実際のラベルが一致する。");
            Assert.IsNull(Settings.FindAssetEntry(_missing));
            Assert.IsNull(Settings.FindAssetEntry(_noGroup));
            Assert.IsNull(Settings.FindAssetEntry(_pending));
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Plan_PendingImportIsReportedApartFromMissing_WithItsOwnMessage()
        {
            var item = WriteMixedSnapshot("Distinct.json");

            var plan = SnapshotRestoreOperation.Plan(Settings, item.Path, SnapshotRestoreMode.Additive);

            var missing = plan.Skipped.Single(s => s.Reason == Reason.Missing);
            var pending = plan.Skipped.Single(s => s.Reason == Reason.PendingImport);
            StringAssert.Contains("no longer exists", missing.Message);
            StringAssert.Contains("not imported yet", pending.Message);
            StringAssert.DoesNotContain("no longer exists", pending.Message);
        }

        [Test]
        public void Plan_WritesNothing()
        {
            var item = WriteMixedSnapshot("NoWrite.json");

            SnapshotRestoreOperation.Plan(Settings, item.Path, SnapshotRestoreMode.Exact);

            var kept = Settings.FindAssetEntry(_kept);
            Assert.AreEqual("KeptOld", kept.address);
            CollectionAssert.AreEqual(new[] { "extra" }, SortedLabels(kept), "Exact でも Plan ではラベルを外さない。");
            Assert.IsNull(Settings.FindAssetEntry(_missing));
            Assert.IsEmpty(FilesIn("Clear"));
            Assert.IsEmpty(FilesIn("Auto"));
            LogAssert.NoUnexpectedReceived();
        }

        // --- スキップ理由の区分（ClassifyRestoreEntry） ---

        [Test]
        public void ClassifyRestoreEntry_ReportsTheReasonForEachSkip()
        {
            var existing = GuidOf(CreatePrefab("Exists.prefab"));
            var pending = CreatePendingImportGuid("PendingReason.txt");
            var groups = AddressTellerSnapshotService.BuildGroupsByName(Settings, new HashSet<string>(), null);

            Reason ReasonOf(SnapshotEntry entry) => AddressTellerSnapshotService.ClassifyRestoreEntry(entry, groups).Reason;

            Assert.AreEqual(Reason.InvalidEntry, ReasonOf(null), "null のエントリ");
            Assert.AreEqual(Reason.InvalidEntry, ReasonOf(SnapEntry(existing, "A", "")), "GroupName が空");
            Assert.AreEqual(Reason.InvalidEntry, ReasonOf(new SnapshotEntry { Guid = existing, Address = "A", GroupName = StubGroupName, Labels = null }), "Labels が無い");
            Assert.AreEqual(Reason.GroupNotFound, ReasonOf(SnapEntry(existing, "A", "NoSuchGroup")));
            Assert.AreEqual(Reason.Missing, ReasonOf(SnapEntry(FakeGuid(0xc), "A", StubGroupName)));
            Assert.AreEqual(Reason.PendingImport, ReasonOf(SnapEntry(pending, "A", StubGroupName)));

            var restorable = AddressTellerSnapshotService.ClassifyRestoreEntry(SnapEntry(existing, "A", StubGroupName), groups);
            Assert.AreEqual(Reason.None, restorable.Reason);
            Assert.IsNull(restorable.SkipIssue);
        }

        // --- 重複 GUID は Plan の段階で止まる ---

        [Test]
        public void Plan_DuplicateGuid_StopsBeforeLoadingTheFile_AndExecuteRefuses()
        {
            Settings.CreateOrMoveEntry("guid-dup", StubGroup).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, "guid-dup", "AddressB");
            var neverWritten = Path.Combine(SnapshotRoot, "NotThere.json");

            var plan = SnapshotRestoreOperation.Plan(Settings, neverWritten, SnapshotRestoreMode.Exact);

            Assert.AreEqual(1, plan.DuplicateDetails.Count);
            Assert.AreEqual(ValidationStatus.DuplicateAssetEntry, plan.DuplicateDetails[0].Status);
            Assert.IsNull(plan.LoadError, "重複で止まるので、ファイルは読まない。");
            Assert.IsNull(plan.Snapshot);
            Assert.IsEmpty(plan.Fingerprint);

            var result = SnapshotRestoreOperation.Execute(Settings, plan);
            Assert.AreEqual(SnapshotRestoreOutcome.DuplicateAssetEntry, result.Outcome);
            LogAssert.NoUnexpectedReceived();
        }

        // --- 読み込み失敗 ---

        [Test]
        public void Plan_UnreadableSnapshot_CarriesTheErrorAndExecuteReportsIt()
        {
            var item = WriteSnapshotFile(new AddressTellerSnapshot { SchemaVersion = 99 }, "Future.json");

            var plan = SnapshotRestoreOperation.Plan(Settings, item.Path, SnapshotRestoreMode.Additive);

            Assert.AreEqual($"Snapshot schema version (99) is not supported: {item.Path}", plan.LoadError);
            Assert.IsNull(plan.Snapshot);
            Assert.IsEmpty(plan.Fingerprint, "止まった Plan の指紋は空文字（Undo と同じ）。");

            var result = SnapshotRestoreOperation.Execute(Settings, plan);
            Assert.AreEqual(SnapshotRestoreOutcome.LoadFailed, result.Outcome);
            Assert.AreEqual(plan.LoadError, result.Error);
        }

        [Test]
        public void Execute_WritesThePlansSnapshot_EvenIfTheFileWasRewrittenAfterThePlan()
        {
            var guid = GuidOf(CreatePrefab("Rewritten.prefab"));
            var planned = new AddressTellerSnapshot();
            planned.Entries.Add(SnapEntry(guid, "Planned", StubGroupName));
            var item = WriteSnapshotFile(planned, "Rewritten.json");
            var plan = SnapshotRestoreOperation.Plan(Settings, item.Path, SnapshotRestoreMode.Additive);

            var rewritten = new AddressTellerSnapshot();
            rewritten.Entries.Add(SnapEntry(guid, "Rewritten", StubGroupName));
            File.WriteAllText(item.Path, rewritten.ToJson());

            var result = SnapshotRestoreOperation.Execute(Settings, plan);

            Assert.AreEqual(SnapshotRestoreOutcome.Restored, result.Outcome);
            Assert.AreEqual("Planned", Settings.FindAssetEntry(guid).address, "ファイルは再読込せず、Plan が読み込んだ内容を書く。");
        }

        // --- 指紋 ---

        private string PlanFingerprintOf(string path, SnapshotRestoreMode mode) => SnapshotRestoreOperation.Plan(Settings, path, mode).Fingerprint;

        [Test]
        public void Fingerprint_DependsOnThePathTheContentAndTheMode()
        {
            var guid = GuidOf(CreatePrefab("Fp.prefab"));
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(guid, "A", StubGroupName, "l1"));
            var first = WriteSnapshotFile(snapshot, "Fp1.json");

            var baseline = PlanFingerprintOf(first.Path, SnapshotRestoreMode.Additive);

            Assert.AreEqual(64, baseline.Length);
            Assert.AreEqual(baseline, PlanFingerprintOf(first.Path, SnapshotRestoreMode.Additive), "同じ状態なら一致する。");
            Assert.AreNotEqual(baseline, PlanFingerprintOf(first.Path, SnapshotRestoreMode.Exact), "方式");

            var samePlaceDifferentContent = new AddressTellerSnapshot { Comment = "changed" };
            samePlaceDifferentContent.Entries.Add(SnapEntry(guid, "A", StubGroupName, "l1"));
            File.WriteAllText(first.Path, samePlaceDifferentContent.ToJson());
            Assert.AreNotEqual(baseline, PlanFingerprintOf(first.Path, SnapshotRestoreMode.Additive), "同じパスで、計画に影響しない内容（コメント）だけが違っても変わる");

            var sameContentOtherPath = WriteSnapshotFile(snapshot, "Fp2.json");
            Assert.AreNotEqual(baseline, PlanFingerprintOf(sameContentOtherPath.Path, SnapshotRestoreMode.Additive), "同じ内容でもパスが違えば変わる");
        }

        [Test]
        public void Fingerprint_ReflectsTheCurrentStateThePlanWouldChange()
        {
            var guid = GuidOf(CreatePrefab("State.prefab"));
            var entry = AddEntry(guid, StubGroup, "A");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(guid, "A", StubGroupName));
            var item = WriteSnapshotFile(snapshot, "State.json");

            var before = PlanFingerprintOf(item.Path, SnapshotRestoreMode.Exact);
            entry.SetLabel("extra", true);
            var after = PlanFingerprintOf(item.Path, SnapshotRestoreMode.Exact);

            Assert.AreNotEqual(before, after, "Exact は現在のラベルを外すので、現在の状態が変われば計画も変わる。");
        }
    }
}
