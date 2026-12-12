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
    /// Snapshot Manager の Restore（<see cref="AddressTellerSnapshotManagerWindow.RestoreSnapshot"/>）が出す確認ダイアログの本文・
    /// ボタン、結果通知、Console ログ、中止経路を現行実装のまま固定する特性テスト。
    /// ダイアログは <see cref="AddressTellerDialogs"/> のシームを記録用に差し替えて実モーダルを開かない。
    /// 本文・ログは完全一致を基本とする（ファイル名など実行ごとに決まる部分はテスト側で組み立てて埋める）。
    /// Refresh は <see cref="AddressTellerOperationDialogFixture.RefreshProbe"/> に差し替えるので、実際の Refresh は走らない。
    /// </summary>
    public class AddressTellerRestoreDialogTests : AddressTellerOperationDialogFixture
    {
        private const string RefreshNote =
            "\n\nThe AssetDatabase was refreshed first; if auto-apply on import is ON, that refresh may already have run the automatic apply for changed assets. "
            + "Entries whose assets do not exist or are not imported yet are skipped.";

        private static string AdditiveBody(string fileName)
            => $"Restore state from '{fileName}' (Additive).\n\n"
               + "The Address/Group/Label values recorded in the snapshot will be written. Labels added after the snapshot was taken are preserved."
               + RefreshNote;

        private static string ExactBody(string fileName)
            => $"Restore state from '{fileName}'.\n\n"
               + "Exact mode: labels added after the snapshot was taken will be removed. This operation cannot be undone.\n"
               + "Entries are not removed; only labels are reconciled."
               + RefreshNote;

        private void Restore(SnapshotFileInfo item, SnapshotRestoreMode mode, bool compiling = false)
            => AddressTellerSnapshotManagerWindow.RestoreSnapshot(Settings, item, mode, RefreshProbe, () => compiling);

        // --- 確認ダイアログの本文と、Cancel で何も書かないこと ---

        [Test]
        public void Restore_Additive_Cancel_ShowsAdditiveBodyAndWritesNothing()
        {
            var guid = GuidOf(CreatePrefab("Restored.prefab"));
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(guid, "Restored", StubGroupName, "l1"));
            var item = WriteSnapshotFile(snapshot, "AdditiveCancel.json");

            Restore(item, SnapshotRestoreMode.Additive);

            AssertSingleConfirm("Restore Snapshot (Additive)", AdditiveBody("AdditiveCancel.json"), "Restore", "Cancel");
            CollectionAssert.AreEqual(new[] { "refresh", "confirm" }, Events, "Refresh は確認ダイアログより前。");
            Assert.AreEqual(0, NoticeCalls.Count, "Cancel なら結果通知も出ない。");
            Assert.IsNull(Settings.FindAssetEntry(guid), "Cancel なら何も書かない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Restore_Exact_Cancel_ShowsExactBodyAndKeepsLabels()
        {
            var guid = GuidOf(CreatePrefab("Restored.prefab"));
            AddEntry(guid, StubGroup, "Restored", "l1", "extra");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(guid, "Restored", StubGroupName, "l1"));
            var item = WriteSnapshotFile(snapshot, "ExactCancel.json");

            Restore(item, SnapshotRestoreMode.Exact);

            AssertSingleConfirm("Restore Snapshot (Exact)", ExactBody("ExactCancel.json"), "Restore", "Cancel");
            CollectionAssert.AreEqual(new[] { "refresh", "confirm" }, Events);
            Assert.AreEqual(0, NoticeCalls.Count);
            CollectionAssert.AreEquivalent(new[] { "l1", "extra" }, Settings.FindAssetEntry(guid).labels, "Cancel なら Exact でもラベルは外れない。");
            LogAssert.NoUnexpectedReceived();
        }

        // --- 実行 ---

        [Test]
        public void Restore_Additive_Confirmed_WritesEntryLogsOnceAndShowsSummary()
        {
            var guid = GuidOf(CreatePrefab("Restored.prefab"));
            AddEntry(guid, StubGroup, "Old", "keep");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(guid, "Restored", StubGroupName, "l1"));
            var item = WriteSnapshotFile(snapshot, "AdditiveOk.json");
            ConfirmAnswer = true;

            LogAssert.Expect(LogType.Log, "[AddressTeller] Snapshot restored (Additive): AdditiveOk.json (1 of 1 entries, 0 issue(s))");

            Restore(item, SnapshotRestoreMode.Additive);

            AssertSingleConfirm("Restore Snapshot (Additive)", AdditiveBody("AdditiveOk.json"), "Restore", "Cancel");
            CollectionAssert.AreEqual(new[] { "refresh", "confirm", "notice" }, Events, "結果通知は確認の後。");
            Assert.AreEqual(1, NoticeCalls.Count);
            Assert.AreEqual("Restore Snapshot", NoticeCalls[0].Title);
            Assert.AreEqual("Restored 1 of 1 entry/entries from 'AdditiveOk.json'.", NoticeCalls[0].Message);

            var entry = Settings.FindAssetEntry(guid);
            Assert.AreEqual("Restored", entry.address);
            CollectionAssert.AreEquivalent(new[] { "keep", "l1" }, entry.labels, "Additive は既存ラベルを残す。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Restore_Exact_Confirmed_SkipsMissingAssetAndMissingGroup_AndListsIssuesInTheSummary()
        {
            var keptGuid = GuidOf(CreatePrefab("Kept.prefab"));
            var noGroupGuid = GuidOf(CreatePrefab("NoGroup.prefab"));
            var missingGuid = FakeGuid(0xb);
            AddEntry(keptGuid, StubGroup, "Kept", "l1", "extra");

            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(keptGuid, "Kept", StubGroupName, "l1"));
            snapshot.Entries.Add(SnapEntry(missingGuid, "Gone", StubGroupName));
            snapshot.Entries.Add(SnapEntry(noGroupGuid, "NoGroup", "NoSuchGroup"));
            var item = WriteSnapshotFile(snapshot, "ExactOk.json");
            ConfirmAnswer = true;

            var missingIssue = $"Asset no longer exists for GUID '{missingGuid}' (group '{StubGroupName}'). Skipped. Restore again once the asset is back.";
            var noGroupIssue = $"Group 'NoSuchGroup' not found. Skipped entry '{noGroupGuid}'.";
            LogAssert.Expect(LogType.Warning, $"[AddressTeller] {missingIssue}");
            LogAssert.Expect(LogType.Warning, $"[AddressTeller] {noGroupIssue}");
            LogAssert.Expect(LogType.Log, "[AddressTeller] Snapshot restored (Exact): ExactOk.json (1 of 3 entries, 2 issue(s))");

            Restore(item, SnapshotRestoreMode.Exact);

            AssertSingleConfirm("Restore Snapshot (Exact)", ExactBody("ExactOk.json"), "Restore", "Cancel");
            Assert.AreEqual(1, NoticeCalls.Count);
            Assert.AreEqual("Restore Snapshot", NoticeCalls[0].Title);
            Assert.AreEqual(
                "Restored 1 of 3 entry/entries from 'ExactOk.json'.\n\n2 issue(s) (see Console for details):\n" + missingIssue + "\n" + noGroupIssue,
                NoticeCalls[0].Message);
            CollectionAssert.AreEqual(new[] { "l1" }, Settings.FindAssetEntry(keptGuid).labels.ToArray(), "Exact は snapshot に無いラベルを外す。");
            Assert.IsNull(Settings.FindAssetEntry(missingGuid), "存在しないアセットのエントリは復活させない。");
            Assert.IsNull(Settings.FindAssetEntry(noGroupGuid), "グループが無ければ作らない（自動生成なし）。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Restore_PendingImportAsset_IsSkippedWithItsOwnIssueText()
        {
            // 取り込み待ち（ディスクにはあるが未インポート）は、削除済みとは別の文言でスキップされる。
            var pendingGuid = CreatePendingImportGuid("Pending.txt");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(pendingGuid, "Pending", StubGroupName));
            var item = WriteSnapshotFile(snapshot, "Pending.json");
            ConfirmAnswer = true;

            var issue = $"Asset for GUID '{pendingGuid}' (group '{StubGroupName}') is on disk but not imported yet, or its .meta could not be read. Skipped. Refresh the AssetDatabase and restore again.";
            LogAssert.Expect(LogType.Warning, $"[AddressTeller] {issue}");
            LogAssert.Expect(LogType.Log, "[AddressTeller] Snapshot restored (Additive): Pending.json (0 of 1 entries, 1 issue(s))");

            Restore(item, SnapshotRestoreMode.Additive);

            Assert.AreEqual(1, NoticeCalls.Count);
            Assert.AreEqual(
                "Restored 0 of 1 entry/entries from 'Pending.json'.\n\n1 issue(s) (see Console for details):\n" + issue,
                NoticeCalls[0].Message);
            Assert.IsNull(Settings.FindAssetEntry(pendingGuid));
            LogAssert.NoUnexpectedReceived();
        }

        // --- 中止経路 ---

        [Test]
        public void Restore_DuplicateGuid_AbortsAfterRefreshWithNoticeAndNoConfirm()
        {
            Settings.CreateOrMoveEntry("guid-dup", StubGroup).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, "guid-dup", "AddressB");
            var item = WriteSnapshotFile(new AddressTellerSnapshot(), "Dup.json");

            LogAssert.Expect(LogType.Error, new Regex("guid-dup"));
            LogAssert.Expect(LogType.Error, "[AddressTeller] Restore Snapshot aborted: the same asset has an entry in two or more Addressables groups at once. See the Console for details.");

            Restore(item, SnapshotRestoreMode.Additive);

            CollectionAssert.AreEqual(new[] { "refresh", "notice" }, Events, "重複の検出は Refresh の後、確認ダイアログは出さない。");
            Assert.AreEqual(0, ConfirmCalls.Count);
            Assert.AreEqual(1, NoticeCalls.Count);
            Assert.AreEqual("Restore Snapshot", NoticeCalls[0].Title);
            Assert.AreEqual("Aborted: the same asset has an entry in two or more Addressables groups at once. See the Console for details.", NoticeCalls[0].Message);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Restore_WhileCompiling_RefreshesThenStopsWithWarningAndNoDialog()
        {
            var item = WriteSnapshotFile(new AddressTellerSnapshot(), "Compiling.json");

            LogAssert.Expect(LogType.Warning, "[AddressTeller] Restore Snapshot was not run: scripts are compiling after the AssetDatabase refresh. Run it again after compilation finishes.");

            Restore(item, SnapshotRestoreMode.Additive, compiling: true);

            CollectionAssert.AreEqual(new[] { "refresh" }, Events);
            AssertNoDialogs();
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Restore_UnsupportedSchemaFile_ConfirmedThenNotifiesTheLoadError()
        {
            var snapshot = new AddressTellerSnapshot { SchemaVersion = 99 };
            var item = WriteSnapshotFile(snapshot, "Future.json");
            ConfirmAnswer = true;

            Restore(item, SnapshotRestoreMode.Additive);

            AssertSingleConfirm("Restore Snapshot (Additive)", AdditiveBody("Future.json"), "Restore", "Cancel");
            CollectionAssert.AreEqual(new[] { "refresh", "confirm", "notice" }, Events, "読み込み失敗は確認の後に通知する。");
            Assert.AreEqual(1, NoticeCalls.Count);
            Assert.AreEqual("Restore Snapshot", NoticeCalls[0].Title);
            Assert.AreEqual($"Snapshot schema version (99) is not supported: {item.Path}", NoticeCalls[0].Message);
            LogAssert.NoUnexpectedReceived();
        }
    }

    /// <summary>
    /// Undo Last Apply（<see cref="AddressTellerSnapshotMenu"/> の UndoLastApply の注入オーバーロード）の
    /// 確認ダイアログ本文・ボタン、Console ログ、Auto スナップショットが無い場合などの中止経路を現行実装のまま固定する特性テスト。
    /// 所有権判定のルールは注入するので、プロジェクトの実ルールには依存しない。重複 GUID で中止する経路と
    /// コンパイル中に中止する経路は、それぞれ DuplicateAssetEntryAbortPathsTests と AddressTellerMissingEntryUnimportedTests が持つ。
    /// </summary>
    public class AddressTellerUndoLastApplyDialogTests : AddressTellerOperationDialogFixture
    {
        private const string RefreshNote =
            "The AssetDatabase was refreshed first; if auto-apply on import is ON, that refresh may already have run the automatic apply for changed assets.\n\n";

        private const string ExactNote = "Restores in Exact mode; labels added after the snapshot was taken may be removed.";

        private void Undo(params AddressRuleBase[] rules)
            => AddressTellerSnapshotMenu.UndoLastApply(Settings, RefreshProbe, () => false, rules);

        /// <summary>Auto スナップショット取得後に「Apply 相当の変更」を加えた状態の GUID とファイル名。</summary>
        private sealed class Scenario
        {
            public string AutoFileName;
            public string Changed;   // 住所とラベルが変わったエントリ（スナップショットにある・戻す）
            public string Deleted;   // Apply が消したエントリ（スナップショットにある・戻す）
            public string AddedOwned;   // Apply が足したエントリ（所有グループ・削除対象）
            public string AddedUnowned; // Apply が足したエントリ（所有外グループ・残す）
        }

        private Scenario BuildScenario()
        {
            var changed = GuidOf(CreatePrefab("Changed.prefab"));
            var deleted = GuidOf(CreatePrefab("Deleted.prefab"));
            AddEntry(changed, StubGroup, "Changed", "keep");
            AddEntry(deleted, StubGroup, "Deleted");

            var autoPath = WriteAutoSnapshotFile(Capture());

            // Apply 相当の変更
            var entry = Settings.FindAssetEntry(changed);
            entry.SetAddress("Changed2");
            entry.SetLabel("added", true);
            Settings.RemoveAssetEntry(deleted);
            var addedOwned = GuidOf(CreatePrefab("AddedOwned.prefab"));
            var addedUnowned = GuidOf(CreatePrefab("AddedUnowned.prefab"));
            AddEntry(addedOwned, StubGroup, "AddedOwned");
            AddEntry(addedUnowned, OtherGroup, "AddedUnowned");

            return new Scenario
            {
                AutoFileName = Path.GetFileName(autoPath),
                Changed = changed,
                Deleted = deleted,
                AddedOwned = addedOwned,
                AddedUnowned = addedUnowned,
            };
        }

        private static string ScenarioBody(string autoFileName, string failureBlock = "")
            => $"Restore state before the last Apply ({autoFileName}).\n\n"
               + "Entries to add: 1\nEntries to remove: 1\nEntries to change: 1\n\n"
               + RefreshNote
               + "1 entry/entries in unowned groups will be kept.\n\n"
               + failureBlock
               + ExactNote;

        // --- 中止経路（確認ダイアログの前） ---

        [Test]
        public void Undo_NoAutoSnapshot_WarnsAndShowsNoDialog()
        {
            LogAssert.Expect(LogType.Warning, "[AddressTeller] No auto snapshot found. Run Apply All or Apply with Validate once to create one.");

            Undo(new OwnStubGroupRule());

            CollectionAssert.AreEqual(new[] { "refresh" }, Events);
            AssertNoDialogs();
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Undo_UnreadableAutoSnapshot_WarnsWithTheLoadErrorAndShowsNoDialog()
        {
            var path = WriteAutoSnapshotFile(new AddressTellerSnapshot { SchemaVersion = 99 });

            LogAssert.Expect(LogType.Warning, $"[AddressTeller] AutoSnapshot: Snapshot schema version (99) is not supported: {path}");

            Undo(new OwnStubGroupRule());

            CollectionAssert.AreEqual(new[] { "refresh" }, Events);
            AssertNoDialogs();
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Undo_NothingChangedSinceTheSnapshot_LogsAndShowsNoDialog()
        {
            AddEntry(GuidOf(CreatePrefab("Stable.prefab")), StubGroup, "Stable");
            WriteAutoSnapshotFile(Capture());

            LogAssert.Expect(LogType.Log, "[AddressTeller] No changes since the last Apply.");

            Undo(new OwnStubGroupRule());

            CollectionAssert.AreEqual(new[] { "refresh" }, Events);
            AssertNoDialogs();
            LogAssert.NoUnexpectedReceived();
        }

        // --- 確認ダイアログ ---

        [Test]
        public void Undo_Cancel_ShowsCountsAndKeptNoteAfterRefresh_AndChangesNothing()
        {
            var s = BuildScenario();

            Undo(new OwnStubGroupRule());

            AssertSingleConfirm("Undo Last Apply", ScenarioBody(s.AutoFileName), "Restore", "Cancel");
            CollectionAssert.AreEqual(new[] { "refresh", "confirm" }, Events, "Refresh は確認ダイアログより前。");
            Assert.AreEqual(0, NoticeCalls.Count, "Undo は結果通知のダイアログを出さない。");
            Assert.AreEqual("Changed2", Settings.FindAssetEntry(s.Changed).address, "Cancel なら何も戻さない。");
            Assert.IsNull(Settings.FindAssetEntry(s.Deleted));
            Assert.IsNotNull(Settings.FindAssetEntry(s.AddedOwned), "Cancel なら足されたエントリも消さない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Undo_Confirmed_RestoresRemovesOwnedAddsAndKeepsUnownedOnes()
        {
            var s = BuildScenario();
            ConfirmAnswer = true;

            LogAssert.Expect(LogType.Warning, $"[AddressTeller] Removing entry: guid={s.AddedOwned}, group='{StubGroupName}', address='AddedOwned' (undo of last apply).");
            LogAssert.Expect(LogType.Log, $"[AddressTeller] Last Apply undone ({s.AutoFileName}): 2 of 2 entries, 1 removed, 0 issue(s)");

            Undo(new OwnStubGroupRule());

            AssertSingleConfirm("Undo Last Apply", ScenarioBody(s.AutoFileName), "Restore", "Cancel");
            CollectionAssert.AreEqual(new[] { "refresh", "confirm" }, Events);

            var changed = Settings.FindAssetEntry(s.Changed);
            Assert.AreEqual("Changed", changed.address);
            CollectionAssert.AreEqual(new[] { "keep" }, changed.labels.ToArray(), "Exact で、スナップショット後に足されたラベルが外れる。");
            var deleted = Settings.FindAssetEntry(s.Deleted);
            Assert.IsNotNull(deleted, "Apply が消したエントリは戻る。");
            Assert.AreEqual("Deleted", deleted.address);
            Assert.IsNull(Settings.FindAssetEntry(s.AddedOwned), "所有グループで足されたエントリは消える。");
            Assert.IsNotNull(Settings.FindAssetEntry(s.AddedUnowned), "所有外グループのエントリは残る。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Undo_SnapshotEntryWhoseAssetIsGone_IsCountedAsSkippedAndReportedAsIssue()
        {
            var changed = GuidOf(CreatePrefab("Changed.prefab"));
            AddEntry(changed, StubGroup, "Changed");
            var goneGuid = FakeGuid(0xe);
            var snapshot = Capture();
            snapshot.Entries.Add(SnapEntry(goneGuid, "Gone", StubGroupName));
            var autoFileName = Path.GetFileName(WriteAutoSnapshotFile(snapshot));
            Settings.FindAssetEntry(changed).SetAddress("Changed2");
            ConfirmAnswer = true;

            var expectedBody = $"Restore state before the last Apply ({autoFileName}).\n\n"
                + "Entries to add: 0\nEntries to remove: 0\nEntries to change: 1\n\n"
                + "1 entry/entries will be skipped (asset no longer exists or is not imported yet, or the group is missing).\n\n"
                + RefreshNote
                + ExactNote;
            var issue = $"Asset no longer exists for GUID '{goneGuid}' (group '{StubGroupName}'). Skipped. Restore again once the asset is back.";
            LogAssert.Expect(LogType.Warning, $"[AddressTeller] {issue}");
            LogAssert.Expect(LogType.Log, $"[AddressTeller] Last Apply undone ({autoFileName}): 1 of 2 entries, 0 removed, 1 issue(s)");

            Undo(new OwnStubGroupRule());

            AssertSingleConfirm("Undo Last Apply", expectedBody, "Restore", "Cancel");
            Assert.AreEqual("Changed", Settings.FindAssetEntry(changed).address);
            Assert.IsNull(Settings.FindAssetEntry(goneGuid));
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Undo_RuleConfigureFailure_AddsWarningBlockToTheDialogAndStillAsks()
        {
            var s = BuildScenario();

            const string failureMessage = "ThrowingConfigureRule.Configure() threw and will be skipped: InvalidOperationException: boom";
            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape("[AddressTeller] " + failureMessage)));

            Undo(new OwnStubGroupRule(), new ThrowingConfigureRule());

            var failureBlock = "Warning: 1 rule(s) failed to configure; some groups may not be recognized as managed.\n"
                + failureMessage + "\n"
                + "Disabling the rule in Project Settings will not resolve this; fix the rule's Configure() instead.\n\n";
            AssertSingleConfirm("Undo Last Apply", ScenarioBody(s.AutoFileName, failureBlock), "Restore", "Cancel");
            Assert.IsNotNull(Settings.FindAssetEntry(s.AddedOwned), "Cancel なら何も消さない。");
            LogAssert.NoUnexpectedReceived();
        }
    }
}
