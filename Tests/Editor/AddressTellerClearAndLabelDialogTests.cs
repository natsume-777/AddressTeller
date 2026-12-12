using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// Clear All Addresses &amp; Labels（<see cref="AddressTellerMenu"/> の ClearAll の rules 注入オーバーロード）の確認ダイアログの本文・ボタン、
    /// 中止通知、Console ログ、Cancel で何も消さないことを現行実装のまま固定する特性テスト。
    /// 確認は <see cref="AddressTellerDialogs.s_confirm"/>、中止通知は <see cref="AddressTellerMenu.s_notifyClearAborted"/> を記録用に差し替える。
    /// エントリは実在するプレハブの GUID で作る。Clear が出すログの並びは GUID の Ordinal 順で決まるので、期待値はテスト側で並べ替えて組み立てる。
    /// 所有権判定のルールは注入するので、プロジェクトの実ルールには依存しない。
    /// </summary>
    public class AddressTellerClearAllDialogTests : AddressTellerOperationDialogFixture
    {
        private const string DuplicateAbortMessage =
            "Aborted: the same asset has an entry in two or more Addressables groups at once. See the Console for details.";

        private static string ConfirmBody(int ownedEntryCount)
            => $"This will remove {ownedEntryCount} Addressable entry/entries (address, group assignment, and labels) from managed groups.\n"
               + "Scope: Managed\n\n"
               + "A snapshot will be saved to SnapshotFolder/Clear/ before the operation.\n"
               + "You can restore the previous state by using Restore on that snapshot. Proceed?";

        private string _ownedOne;
        private string _ownedTwo;
        private string _unowned;

        /// <summary>所有グループ（StubGroup）に2件、所有外グループ（OtherGroup）に1件のエントリを置く。</summary>
        private void AddEntries()
        {
            _ownedOne = GuidOf(CreatePrefab("One.prefab"));
            _ownedTwo = GuidOf(CreatePrefab("Two.prefab"));
            _unowned = GuidOf(CreatePrefab("Unowned.prefab"));
            AddEntry(_ownedOne, StubGroup, "One", "l1", "l2");
            AddEntry(_ownedTwo, StubGroup, "Two");
            AddEntry(_unowned, OtherGroup, "Unowned");
        }

        private void AssertAllEntriesKept()
        {
            Assert.IsNotNull(Settings.FindAssetEntry(_ownedOne));
            Assert.IsNotNull(Settings.FindAssetEntry(_ownedTwo));
            Assert.IsNotNull(Settings.FindAssetEntry(_unowned));
        }

        private void ClearAll(params AddressRuleBase[] rules) => AddressTellerMenu.ClearAll(Settings, rules);

        [Test]
        public void ClearAll_Cancel_ShowsOwnedEntryCountAndRemovesNothing()
        {
            AddEntries();

            ClearAll(new OwnStubGroupRule());

            AssertSingleConfirm(ClearTitle, ConfirmBody(2), "Clear", "Cancel");
            CollectionAssert.AreEqual(new[] { "confirm" }, Events);
            Assert.AreEqual(0, ClearAbortNotices.Count);
            Assert.AreEqual(0, NoticeCalls.Count);
            AssertAllEntriesKept();
            Assert.IsEmpty(FilesIn("Clear"), "Cancel ならスナップショットも保存しない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ClearAll_Confirmed_LogsEachClearedEntryInOrderThenCompletion_AndKeepsUnownedGroups()
        {
            AddEntries();
            ConfirmAnswer = true;

            // 同じグループ内は GUID の Ordinal 順で出る。
            var clearedLines = new Dictionary<string, string>
            {
                [_ownedOne] = $"[AddressTeller] Cleared entry: guid={_ownedOne}, group='{StubGroupName}', address='One', labels=[l1, l2]",
                [_ownedTwo] = $"[AddressTeller] Cleared entry: guid={_ownedTwo}, group='{StubGroupName}', address='Two', labels=[]",
            };
            foreach (var guid in clearedLines.Keys.OrderBy(g => g, StringComparer.Ordinal))
                LogAssert.Expect(LogType.Warning, clearedLines[guid]);
            LogAssert.Expect(LogType.Log, new Regex("^" + Regex.Escape("[AddressTeller] Clear All completed: 2 entry/entries removed (scope=Managed). Snapshot: ") + @".+\.json$"));

            ClearAll(new OwnStubGroupRule());

            AssertSingleConfirm(ClearTitle, ConfirmBody(2), "Clear", "Cancel");
            Assert.AreEqual(0, ClearAbortNotices.Count);
            Assert.IsNull(Settings.FindAssetEntry(_ownedOne));
            Assert.IsNull(Settings.FindAssetEntry(_ownedTwo));
            Assert.IsNotNull(Settings.FindAssetEntry(_unowned), "所有外グループのエントリは消さない。");

            var files = FilesIn("Clear");
            Assert.AreEqual(1, files.Length, "削除の前に Clear フォルダへスナップショットを1件保存する。");
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(files[0], out var snapshot, out _));
            Assert.AreEqual(3, snapshot.Entries.Count, "スナップショットは削除前の全エントリ。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ClearAll_ConfirmedButSnapshotCannotBeSaved_NotifiesAbortAndRemovesNothing()
        {
            AddEntries();
            ConfirmAnswer = true;

            // SnapshotFolder を「ファイルの下」にして、Clear フォルダを作れなくする。
            var blocker = Path.Combine(SnapshotRoot, "blocker");
            File.WriteAllText(blocker, "not a folder");
            AddressTellerSettings.SnapshotFolder = Path.Combine(blocker, "sub");

            LogAssert.Expect(LogType.Error, new Regex("^" + Regex.Escape("[AddressTeller] Clear All: Failed to save the Clear snapshot: ")));

            ClearAll(new OwnStubGroupRule());

            AssertSingleConfirm(ClearTitle, ConfirmBody(2), "Clear", "Cancel");
            CollectionAssert.AreEqual(new[] { "confirm", "clearNotice" }, Events, "スナップショット失敗の通知は確認の後。");
            Assert.AreEqual(1, ClearAbortNotices.Count);
            StringAssert.StartsWith("Aborted: failed to save snapshot before clear.\n\nFailed to save the Clear snapshot: ", ClearAbortNotices[0]);
            AssertAllEntriesKept();
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ClearAll_DuplicateGuid_AbortsWithNoticeBeforeAnyConfirm()
        {
            AddEntries();
            Settings.CreateOrMoveEntry("guid-dup", StubGroup).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, "guid-dup", "AddressB");

            LogAssert.Expect(LogType.Error, new Regex("guid-dup"));
            LogAssert.Expect(LogType.Error, "[AddressTeller] Clear All aborted: the same asset has an entry in two or more Addressables groups at once. See the Console for details.");

            ClearAll(new OwnStubGroupRule());

            CollectionAssert.AreEqual(new[] { "clearNotice" }, Events);
            CollectionAssert.AreEqual(new[] { DuplicateAbortMessage }, ClearAbortNotices);
            Assert.AreEqual(0, ConfirmCalls.Count);
            AssertAllEntriesKept();
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ClearAll_RuleConfigureFailure_AbortsWithNoticeAndLogBeforeAnyConfirm()
        {
            AddEntries();

            const string failureMessage = "ThrowingConfigureRule.Configure() threw and will be skipped: InvalidOperationException: boom";
            var detail = "1 rule(s) failed to configure; group ownership cannot be trusted for scope=Managed. "
                + failureMessage + " "
                + "Disabling the rule in Project Settings will not resolve this (RuleCollector still collects disabled rules for ownership tracking); fix the rule's Configure() instead.";
            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape("[AddressTeller] " + failureMessage)));
            LogAssert.Expect(LogType.Error, $"[AddressTeller] Clear All aborted: {detail}");

            ClearAll(new OwnStubGroupRule(), new ThrowingConfigureRule());

            CollectionAssert.AreEqual(new[] { "clearNotice" }, Events);
            CollectionAssert.AreEqual(new[] { "Aborted: " + detail }, ClearAbortNotices);
            Assert.AreEqual(0, ConfirmCalls.Count);
            AssertAllEntriesKept();
            LogAssert.NoUnexpectedReceived();
        }
    }

    /// <summary>
    /// Remove Unused Managed Labels（<see cref="AddressTellerLabelMenu"/>）の確認ダイアログの本文・ボタンと、
    /// 削除ログの順序・回数を現行実装のまま固定する特性テスト。確認は <see cref="AddressTellerDialogs.s_confirm"/> を記録用に差し替え、
    /// 実際のダイアログ関数（<see cref="AddressTellerLabelMenu.ConfirmWithDialog"/>）を通す。
    /// </summary>
    public class AddressTellerRemoveUnusedLabelsDialogTests : AddressTellerOperationDialogFixture
    {
        private IReadOnlyList<string> Run() => AddressTellerLabelMenu.Run(Settings, AddressTellerLabelMenu.ConfirmWithDialog);

        private void DefineManagedUnusedLabels()
        {
            AddressTellerLabelLedger.Record(new[] { "alpha", "beta" });
            Settings.AddLabel("alpha");
            Settings.AddLabel("beta");
        }

        [Test]
        public void Run_NothingUnused_LogsAndShowsNoDialog()
        {
            Settings.AddLabel("mine");

            LogAssert.Expect(LogType.Log, "[AddressTeller] No unused labels written by AddressTeller were found.");

            var removed = Run();

            CollectionAssert.IsEmpty(removed);
            AssertNoDialogs();
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_Cancel_ShowsLabelListAndRemovesNothing()
        {
            DefineManagedUnusedLabels();

            var removed = Run();

            AssertSingleConfirm(
                "AddressTeller - Remove Unused Managed Labels",
                "This removes 2 label definition(s) from Addressables. AddressTeller wrote them earlier and no entry uses them now:\n\n"
                + "alpha\nbeta"
                + "\n\nLabel definitions you created yourself are not touched. Proceed?",
                "Remove",
                "Cancel");
            CollectionAssert.IsEmpty(removed);
            Assert.AreEqual(0, NoticeCalls.Count);
            CollectionAssert.IsSubsetOf(new[] { "alpha", "beta" }, Settings.GetLabels());
            CollectionAssert.AreEqual(new[] { "alpha", "beta" }, AddressTellerLabelLedger.GetAll(), "Cancel なら台帳も変えない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_Confirmed_LogsEachRemovalInOrderThenSummary_AndKeepsUsedAndUserLabels()
        {
            DefineManagedUnusedLabels();
            Settings.AddLabel("mine");
            AddressTellerLabelLedger.Record(new[] { "inuse" });
            // SetLabel はラベル定義を作らないので、使用中ラベルの定義は明示的に作る。
            Settings.AddLabel("inuse");
            var inUseEntry = AddEntry(GuidOf(CreatePrefab("InUse.prefab")), StubGroup, "E", "inuse");
            // 前提の確認（失敗したときに、削除で消えたのか最初から付いていなかったのかを区別するため）。
            CollectionAssert.Contains(inUseEntry.labels, "inuse", "前提: エントリに inuse が付いている。");
            CollectionAssert.Contains(Settings.GetLabels(), "inuse", "前提: inuse が定義されている。");
            ConfirmAnswer = true;

            // settings.RemoveLabel は呼ばれるたびに Addressables 自身が Warning を出す（ラベルごと・無条件）ので、
            // AddressTeller の Warning の直後に1件ずつ挟まる。文言は Addressables の版に依存するため前方一致で照合する。
            LogAssert.Expect(LogType.Warning, "[AddressTeller] Removing unused label definition 'alpha' (written by AddressTeller earlier, no entry uses it).");
            LogAssert.Expect(LogType.Warning, new Regex(@"^Label ""alpha"" removed\."));
            LogAssert.Expect(LogType.Warning, "[AddressTeller] Removing unused label definition 'beta' (written by AddressTeller earlier, no entry uses it).");
            LogAssert.Expect(LogType.Warning, new Regex(@"^Label ""beta"" removed\."));
            LogAssert.Expect(LogType.Log, "[AddressTeller] Removed 2 unused label definition(s) written by AddressTeller.");

            var removed = Run();

            AssertSingleConfirm(
                "AddressTeller - Remove Unused Managed Labels",
                "This removes 2 label definition(s) from Addressables. AddressTeller wrote them earlier and no entry uses them now:\n\n"
                + "alpha\nbeta"
                + "\n\nLabel definitions you created yourself are not touched. Proceed?",
                "Remove",
                "Cancel");
            CollectionAssert.AreEqual(new[] { "alpha", "beta" }, removed);
            var labels = Settings.GetLabels();
            CollectionAssert.DoesNotContain(labels, "alpha");
            CollectionAssert.DoesNotContain(labels, "beta");
            CollectionAssert.Contains(labels, "inuse", "使用中のラベル定義は消さない。");
            CollectionAssert.Contains(labels, "mine", "台帳に無い（利用者が作った）ラベル定義は消さない。");
            CollectionAssert.AreEqual(new[] { "inuse" }, AddressTellerLabelLedger.GetAll(), "消したラベルは台帳からも外す。");
            LogAssert.NoUnexpectedReceived();
        }
    }
}

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// Save Snapshot（<see cref="AddressTellerSnapshotMenu"/> の SaveSnapshot の settings 注入オーバーロード）の成功ログと、
    /// 保存失敗時のダイアログ本文・ログを現行実装のまま固定する特性テスト。重複 GUID で中止する経路は
    /// DuplicateAssetEntryAbortPathsTests が持つ。管理ウィンドウに Save の入口は無い。
    /// </summary>
    public class AddressTellerSaveSnapshotDialogTests : AddressTellerOperationDialogFixture
    {
        [Test]
        public void SaveSnapshot_Success_WritesOneFileAndLogsPathAndEntryCount()
        {
            AddEntry(GuidOf(CreatePrefab("One.prefab")), StubGroup, "One");
            AddEntry(GuidOf(CreatePrefab("Two.prefab")), StubGroup, "Two");

            LogAssert.Expect(LogType.Log, new Regex("^" + Regex.Escape("[AddressTeller] Snapshot saved: ") + @".+\.json" + Regex.Escape(" (2 entries)") + "$"));

            AddressTellerSnapshotMenu.SaveSnapshot(Settings);

            var files = Directory.GetFiles(SnapshotRoot, "*.json");
            Assert.AreEqual(1, files.Length);
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(files[0], out var snapshot, out _));
            Assert.AreEqual(2, snapshot.Entries.Count);
            AssertNoDialogs();
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void SaveSnapshot_FolderCannotBeCreated_ShowsNoticeThenLogsError()
        {
            AddEntry(GuidOf(CreatePrefab("One.prefab")), StubGroup, "One");

            // SnapshotFolder を「ファイルの下」にして、フォルダを作れなくする。
            var blocker = Path.Combine(SnapshotRoot, "blocker");
            File.WriteAllText(blocker, "not a folder");
            var badFolder = Path.Combine(blocker, "sub");
            AddressTellerSettings.SnapshotFolder = badFolder;

            LogAssert.Expect(LogType.Error, new Regex("^" + Regex.Escape("[AddressTeller] Save Snapshot: Failed to write snapshot: ")));

            AddressTellerSnapshotMenu.SaveSnapshot(Settings);

            CollectionAssert.AreEqual(new[] { "notice" }, Events);
            Assert.AreEqual(1, NoticeCalls.Count);
            Assert.AreEqual("AddressTeller - Save Snapshot", NoticeCalls[0].Title);
            StringAssert.StartsWith($"Failed to save snapshot.\n\nFailed to save snapshot to '{badFolder}': ", NoticeCalls[0].Message);
            Assert.AreEqual(0, ConfirmCalls.Count);
            LogAssert.NoUnexpectedReceived();
        }
    }
}
