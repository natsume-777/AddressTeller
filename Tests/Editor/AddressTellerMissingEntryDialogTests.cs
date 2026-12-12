using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// Remove Entries for Missing Assets（<see cref="AddressTellerMissingEntryMenu.Run"/> に実際のダイアログ関数
    /// <see cref="AddressTellerMissingEntryMenu.ConfirmWithDialog"/> を渡した経路）の確認ダイアログの本文・ボタン、
    /// 確認の前後の Console ログの順序と回数、中止経路を現行実装のまま固定する特性テスト。
    /// 確認は <see cref="AddressTellerDialogs.s_confirm"/> を記録用に差し替える。パッケージ照合は注入するので、
    /// プロジェクトの manifest には依存しない。Refresh は <see cref="AddressTellerOperationDialogFixture.RefreshProbe"/> で、
    /// 実際の Refresh は走らない。
    /// 存在しないアセットのエントリは固定 GUID の placeholder で作る。Addressables が持つ旧パスのキャッシュ（cachedPath）は
    /// Addressables 側の挙動なので、期待値はエントリ自身の値から組み立てる（空なら本文は "(no cached path)"）。
    /// Refresh → パッケージ照合 → 確認の順序そのもの、取り込み待ちを残すログ、コンパイル中の中止は
    /// AddressTellerMissingEntryUnimportedTests が持つ。
    /// </summary>
    public class AddressTellerMissingEntryDialogTests : AddressTellerOperationDialogFixture
    {
        private const string DialogTitle = "AddressTeller - Remove Entries for Missing Assets";

        private const string DuplicateAbortSummary =
            "[AddressTeller] Remove Entries for Missing Assets aborted: the same asset has an entry in two or more Addressables groups at once. See the Console for details.";

        // 本文の末尾（件数によらず固定の注意書き）。
        private const string TailText =
            "\nThe AssetDatabase was refreshed before this list was built, so files added or changed outside Unity are already imported "
            + "(if auto-apply on import is ON, that refresh may already have written changes). "
            + "Cancel if you are in the middle of switching branches. If a package is not installed or failed to resolve, install it and run this command again. "
            + "Git LFS files that are not fetched yet remain as broken assets, so they do not appear here.\n\n"
            + "A snapshot will be saved to SnapshotFolder/Clear/ before removal. Once the assets are back, you can Restore it from the Snapshot Manager "
            + "(Restore skips entries whose assets still do not exist). Proceed?";

        private static string LargeRemovalBlock(int entryCount, int groupCount)
            => $"WARNING: {entryCount} entries in {groupCount} group(s) are about to be removed. "
               + "A large number of missing assets, or missing assets across several groups, often means the assets are only temporarily unavailable "
               + "(for example a branch switch in progress, or a package not installed or failed to resolve). "
               + "Check the full list in the Console before you proceed.\n\n";

        private static string UnresolvedPackagesBlock(string names)
            => $"WARNING: unresolved packages in Packages/manifest.json: {names}. "
               + "Entries for assets in those packages are listed below as missing. Install or fix the packages, then run this command again.\n\n";

        private IReadOnlyList<MissingAssetEntry> Run(UnresolvedPackageCheck packageCheck = null)
            => AddressTellerMissingEntryMenu.Run(
                Settings,
                AddressTellerMissingEntryMenu.ConfirmWithDialog,
                RefreshProbe,
                () => false,
                () => packageCheck ?? UnresolvedPackageCheck.Succeeded(Array.Empty<string>()));

        private AddressableAssetEntry AddMissing(int n, AddressableAssetGroup group, string address)
            => AddEntry(FakeGuid(n), group, address);

        /// <summary>Scan と同じ並び（GroupName、Guid の Ordinal 昇順）。</summary>
        private static List<AddressableAssetEntry> InScanOrder(params AddressableAssetEntry[] entries)
            => entries
                .OrderBy(e => e.parentGroup.Name, StringComparer.Ordinal)
                .ThenBy(e => e.guid, StringComparer.Ordinal)
                .ToList();

        private static string Labels(AddressableAssetEntry e) => string.Join(", ", e.labels.OrderBy(l => l, StringComparer.Ordinal));

        /// <summary>確認の前に全件を Console へ出すログ（1件分）。</summary>
        private static string ListedLog(AddressableAssetEntry e)
            => $"[AddressTeller] Entry for missing asset (not removed yet): guid={e.guid}, group='{e.parentGroup.Name}', address='{e.address}', cachedPath='{e.AssetPath}'";

        /// <summary>確認ダイアログの本文に載る1件分の行。</summary>
        private static string ListedLine(AddressableAssetEntry e)
        {
            var path = string.IsNullOrEmpty(e.AssetPath) ? "(no cached path)" : e.AssetPath;
            return $"[{e.parentGroup.Name}] {e.address} (guid={e.guid}, {path})\n";
        }

        private static string ListBody(IReadOnlyList<AddressableAssetEntry> entries, string prefixBlocks = "")
        {
            var sb = new StringBuilder(prefixBlocks);
            sb.Append($"This removes {entries.Count} Addressables entry/entries whose assets no longer exist:\n\n");
            foreach (var e in entries.Take(20))
                sb.Append(ListedLine(e));
            if (entries.Count > 20)
                sb.Append($"... and {entries.Count - 20} more (all entries are listed in the Console).\n");
            sb.Append(TailText);
            return sb.ToString();
        }

        private static void ExpectListedLogsThenDialogMarker(IEnumerable<AddressableAssetEntry> inOrder)
        {
            foreach (var e in inOrder)
                LogAssert.Expect(LogType.Log, ListedLog(e));
            LogAssert.Expect(LogType.Log, "[Test] confirm dialog shown");
        }

        // --- 対象なし ---

        [Test]
        public void Run_NothingMissing_LogsAndShowsNoDialog()
        {
            LogAssert.Expect(LogType.Log, "[AddressTeller] No entries for missing assets were found.");

            var removed = Run();

            CollectionAssert.IsEmpty(removed);
            CollectionAssert.AreEqual(new[] { "refresh" }, Events);
            AssertNoDialogs();
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_OnlyPendingImportEntry_LogsTheSkippedCountAndShowsNoDialog()
        {
            // 取り込み待ち（ディスクにはあるが未インポート）は Missing と分けて数え、確認の対象にしない。
            var pending = CreatePendingImportGuid("Pending.txt");
            AddEntry(pending, StubGroup, "Pending");

            LogAssert.Expect(LogType.Log, "[AddressTeller] No entries for missing assets were found (1 entry/entries skipped because their assets are on disk but not imported yet).");

            var removed = Run();

            CollectionAssert.IsEmpty(removed);
            AssertNoDialogs();
            LogAssert.NoUnexpectedReceived();
        }

        // --- 確認ダイアログの本文 ---

        [Test]
        public void Run_Cancel_LogsEveryEntryBeforeTheDialogAndRemovesNothing()
        {
            var entry = AddMissing(1, StubGroup, "Gone");
            LogDialogEvents = true;

            ExpectListedLogsThenDialogMarker(new[] { entry });

            var removed = Run();

            AssertSingleConfirm(DialogTitle, ListBody(new[] { entry }), "Remove", "Cancel");
            CollectionAssert.AreEqual(new[] { "refresh", "confirm" }, Events);
            CollectionAssert.IsEmpty(removed);
            Assert.IsNotNull(Settings.FindAssetEntry(entry.guid), "Cancel なら削除しない。");
            Assert.IsEmpty(FilesIn("Clear"), "Cancel ならスナップショットも保存しない。");
            Assert.AreEqual(0, NoticeCalls.Count);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_SeveralGroupsWithUnresolvedPackages_ShowsPackageWarningThenLargeRemovalWarning()
        {
            var inStub = AddMissing(1, StubGroup, "InStub");
            var inOther = AddMissing(2, OtherGroup, "InOther");
            var ordered = InScanOrder(inStub, inOther);
            LogDialogEvents = true;

            ExpectListedLogsThenDialogMarker(ordered);

            Run(UnresolvedPackageCheck.Succeeded(new[] { "com.example.a", "com.example.b" }));

            var body = ListBody(
                ordered,
                UnresolvedPackagesBlock("com.example.a, com.example.b") + LargeRemovalBlock(2, 2));
            AssertSingleConfirm(DialogTitle, body, "Remove", "Cancel");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_MoreThanTwentyEntries_ListsTwentyAndCountsTheRest_WithLargeRemovalWarning()
        {
            var all = Enumerable.Range(1, 22).Select(i => AddMissing(i, StubGroup, $"Gone{i}")).ToList();
            var ordered = InScanOrder(all.ToArray());
            LogDialogEvents = true;

            ExpectListedLogsThenDialogMarker(ordered);

            Run();

            AssertSingleConfirm(DialogTitle, ListBody(ordered, LargeRemovalBlock(22, 1)), "Remove", "Cancel");
            StringAssert.Contains("... and 2 more (all entries are listed in the Console).\n", ConfirmCalls[0].Message);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_PackageCheckFailed_WarnsOnceBeforeTheListAndOmitsThePackageBlock()
        {
            var entry = AddMissing(1, StubGroup, "Gone");
            LogDialogEvents = true;

            LogAssert.Expect(LogType.Warning, "[AddressTeller] Could not check for unresolved packages (boom); the unresolved-package warning cannot be shown. Continuing without it.");
            ExpectListedLogsThenDialogMarker(new[] { entry });

            Run(UnresolvedPackageCheck.Failed("boom"));

            AssertSingleConfirm(DialogTitle, ListBody(new[] { entry }), "Remove", "Cancel");
            LogAssert.NoUnexpectedReceived();
        }

        // --- 実行 ---

        [Test]
        public void Run_Confirmed_RemovesEntryLogsItAfterTheDialogAndSavesAClearSnapshot()
        {
            var entry = AddMissing(1, StubGroup, "Gone");
            var guid = entry.guid;
            // 削除後はエントリが parentGroup を失うため、本文の期待値は Run の前に組み立てる。
            var expectedBody = ListBody(new[] { entry });
            var removedLine = $"[AddressTeller] Removed entry for missing asset: guid={guid}, group='{StubGroupName}', address='{entry.address}', labels=[{Labels(entry)}], cachedPath='{entry.AssetPath}'";
            ConfirmAnswer = true;
            LogDialogEvents = true;

            ExpectListedLogsThenDialogMarker(new[] { entry });
            LogAssert.Expect(LogType.Warning, removedLine);
            LogAssert.Expect(LogType.Log, new Regex("^" + Regex.Escape("[AddressTeller] Removed 1 entry/entries for missing assets (0 kept because the asset exists again, 0 kept because the asset is not imported yet). Snapshot: ") + @".+\.json$"));

            var removed = Run();

            AssertSingleConfirm(DialogTitle, expectedBody, "Remove", "Cancel");
            Assert.AreEqual(1, removed.Count);
            Assert.AreEqual(guid, removed[0].Guid);
            Assert.IsNull(Settings.FindAssetEntry(guid));

            var files = FilesIn("Clear");
            Assert.AreEqual(1, files.Length, "削除の前に Clear フォルダへスナップショットを1件保存する。");
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(files[0], out var snapshot, out _));
            Assert.AreEqual(1, snapshot.Entries.Count);
            Assert.AreEqual(guid, snapshot.Entries[0].Guid, "スナップショットは削除前の状態。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_Confirmed_WithAPendingImportEntryAlongside_AppendsTheSkippedBeforeConfirmationCount()
        {
            var pending = CreatePendingImportGuid("Pending.txt");
            AddEntry(pending, StubGroup, "Pending");
            var entry = AddMissing(1, StubGroup, "Gone");
            var expectedBody = ListBody(new[] { entry }); // 削除後は parentGroup を失うため先に組み立てる。
            ConfirmAnswer = true;
            LogDialogEvents = true;

            ExpectListedLogsThenDialogMarker(new[] { entry });
            LogAssert.Expect(LogType.Warning, new Regex("^" + Regex.Escape("[AddressTeller] Removed entry for missing asset: guid=" + entry.guid)));
            LogAssert.Expect(LogType.Log, new Regex("^" + Regex.Escape("[AddressTeller] Removed 1 entry/entries for missing assets (0 kept because the asset exists again, 0 kept because the asset is not imported yet) (1 more skipped before confirmation because the asset is not imported yet). Snapshot: ") + @".+\.json$"));

            Run();

            AssertSingleConfirm(DialogTitle, expectedBody, "Remove", "Cancel");
            Assert.IsNotNull(Settings.FindAssetEntry(pending), "取り込み待ちのエントリは対象にも削除にも含めない。");
            LogAssert.NoUnexpectedReceived();
        }

        // --- 中止経路 ---

        [Test]
        public void Run_DuplicateGuid_LogsAbortAfterRefreshAndShowsNoDialog()
        {
            AddMissing(1, StubGroup, "Gone");
            Settings.CreateOrMoveEntry("guid-dup", StubGroup).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, "guid-dup", "AddressB");

            LogAssert.Expect(LogType.Error, new Regex("guid-dup"));
            LogAssert.Expect(LogType.Error, DuplicateAbortSummary);

            var removed = Run();

            CollectionAssert.IsEmpty(removed);
            CollectionAssert.AreEqual(new[] { "refresh" }, Events);
            AssertNoDialogs();
            Assert.IsNotNull(Settings.FindAssetEntry(FakeGuid(1)), "重複で中止するなら何も消さない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_ConfirmedButSnapshotCannotBeSaved_LogsErrorAndRemovesNothing()
        {
            var entry = AddMissing(1, StubGroup, "Gone");
            ConfirmAnswer = true;
            LogDialogEvents = true;

            // SnapshotFolder を「ファイルの下」にして、Clear フォルダを作れなくする。
            var blocker = Path.Combine(SnapshotRoot, "blocker");
            File.WriteAllText(blocker, "not a folder");
            AddressTellerSettings.SnapshotFolder = Path.Combine(blocker, "sub");

            ExpectListedLogsThenDialogMarker(new[] { entry });
            LogAssert.Expect(LogType.Error, new Regex("^" + Regex.Escape("[AddressTeller] Remove Entries for Missing Assets aborted: Failed to save the Clear snapshot: ")));

            var removed = Run();

            AssertSingleConfirm(DialogTitle, ListBody(new[] { entry }), "Remove", "Cancel");
            CollectionAssert.IsEmpty(removed);
            Assert.AreEqual(0, NoticeCalls.Count, "スナップショット失敗は Console のエラーだけで、追加のダイアログは出さない。");
            Assert.IsNotNull(Settings.FindAssetEntry(entry.guid), "戻せない削除はしない。");
            LogAssert.NoUnexpectedReceived();
        }
    }
}
