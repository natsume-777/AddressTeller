using NUnit.Framework;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.AddressableAssets.Build;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// AddressTeller がフォルダのエントリを消しても、コンテンツ更新（<c>ContentUpdateScript.CreateContentUpdateGroup</c>）
    /// で別グループへ移したアセットのエントリは残ることを検証する。<c>settings.RemoveAssetEntry(guid)</c> でフォルダを
    /// 消すと、Addressables 4.2.0 以降は移した側のエントリも連鎖して消えるため、グループから直接消す経路
    /// （Apply の掃除、削除追従、Undo の削除）それぞれで確認する。期待値は Addressables の版によらず同じ。
    /// </summary>
    public class AddressTellerFolderMemberRemovalTests : LabelLedgerIsolatedFixture
    {
        private const string TestRootFolder = "Assets/_AddressTellerTestTemp";
        private const string StubFolder = TestRootFolder + "/FolderMemberRemoval";
        private const string FakeConfigFolder = "Assets/_AddressTellerTestTempFolderMemberRemovalConfig";
        private const string MovedLabel = "moved";

        /// <summary>ManagedGroup を所有グループとして宣言するが、何にもマッチしないルール（フォルダのエントリは stale になる）。</summary>
        private sealed class MatchNothingRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("ManagedGroup")
                    .Where(ctx => false)
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        private static readonly AddressRuleBase[] s_rules = { new MatchNothingRule() };

        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _managedGroup;
        private bool _originalCleanup;
        private int _originalLimit;
        private string _movedGroupName;
        private readonly Dictionary<string, (string Group, string Address, string[] Labels)> _expected = new();

        private static string[] MovedPaths => new[] { StubFolder + "/P0.prefab", StubFolder + "/P1.prefab" };
        private static string[] AllPaths => new[] { StubFolder }.Concat(MovedPaths).Append(StubFolder + "/P2.prefab").ToArray();

        [SetUp]
        public void SetUp()
        {
            _originalCleanup = AddressTellerSettings.CleanupStaleEntries;
            _originalLimit = AddressTellerSettings.MaxStaleRemovalsPerRun;

            _settings = AddressTellerTestSettingsFactory.CreateInMemory(FakeConfigFolder, "AddressTellerFolderMemberRemovalTestSettings");
            _managedGroup = _settings.CreateGroup("ManagedGroup", false, false, false, null);

            if (AssetDatabase.IsValidFolder(StubFolder))
                AssetDatabase.DeleteAsset(StubFolder);
            if (!AssetDatabase.IsValidFolder(TestRootFolder))
                AssetDatabase.CreateFolder("Assets", "_AddressTellerTestTemp");
            AssetDatabase.CreateFolder(TestRootFolder, "FolderMemberRemoval");
            for (var i = 0; i < 3; i++)
                CreatePrefab($"{StubFolder}/P{i}.prefab");
        }

        [TearDown]
        public void TearDown()
        {
            AddressTellerSettings.CleanupStaleEntries = _originalCleanup;
            AddressTellerSettings.MaxStaleRemovalsPerRun = _originalLimit;

            // SetUp が（無ければ）作る親の TestRootFolder ごと消す（他のテストクラスの TearDown と同じ）。
            if (AssetDatabase.IsValidFolder(TestRootFolder))
                AssetDatabase.DeleteAsset(TestRootFolder);

            // コンテンツ更新が作ったグループも含め、設定が持つグループを全て破棄する。
            foreach (var group in _settings.groups.Where(g => g != null).ToList())
                Object.DestroyImmediate(group, true);
            Object.DestroyImmediate(_settings, true);
        }

        private static string GuidOf(string path) => AssetDatabase.AssetPathToGUID(path);

        private static void CreatePrefab(string path)
        {
            var go = new GameObject(System.IO.Path.GetFileNameWithoutExtension(path));
            try
            {
                PrefabUtility.SaveAsPrefabAsset(go, path);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        /// <summary>
        /// ManagedGroup にフォルダのエントリを作り、P0/P1 だけをコンテンツ更新で別グループへ移す（P2 はフォルダに残る）。
        /// 移した 2 件の期待値（グループ、アドレス、ラベル）は、移した直後に読み取った値とする。
        /// </summary>
        /// <remarks>
        /// 移した 2 件に SetAddress/SetLabel を呼んではいけない。Addressables 4.2.0 以降は、アドレスが変わるとフォルダとの
        /// 紐付け（連鎖して消える原因になる m_FolderGuid）が切れ、テストが検出したい不具合を再現できなくなる。
        /// アドレスとラベルはフォルダ側に付け、移した側はコンテンツ更新が与えた値をそのまま期待値にする。
        /// </remarks>
        private void BuildFolderWithMovedMembers()
        {
            var folderEntry = _settings.CreateOrMoveEntry(GuidOf(StubFolder), _managedGroup);
            folderEntry.SetAddress("FolderAddress");
            _settings.AddLabel(MovedLabel);
            folderEntry.SetLabel(MovedLabel, true);

            var members = new List<AddressableAssetEntry>();
            folderEntry.GatherAllAssets(members, false, true, false);
            var moved = members.Where(e => MovedPaths.Contains(e.AssetPath)).ToList();
            Assert.AreEqual(2, moved.Count, "前提: フォルダの子として P0/P1 が集まる。");

            ContentUpdateScript.CreateContentUpdateGroup(_settings, moved, "Content Update");

            _expected.Clear();
            foreach (var path in MovedPaths)
            {
                var entry = _settings.FindAssetEntry(GuidOf(path));
                Assert.IsNotNull(entry, $"前提: {path} が独立したエントリになっている。");
                _expected[path] = (entry.parentGroup.Name, entry.address, entry.labels.OrderBy(l => l, System.StringComparer.Ordinal).ToArray());
            }

            _movedGroupName = _expected[MovedPaths[0]].Group;
            Assert.AreNotEqual("ManagedGroup", _movedGroupName, "前提: P0 は ManagedGroup とは別のグループにある。");
            Assert.AreEqual(_movedGroupName, _expected[MovedPaths[1]].Group, "前提: P1 も同じ別グループにある。");
            Assert.AreEqual("ManagedGroup", _settings.FindAssetEntry(GuidOf(StubFolder)).parentGroup.Name, "前提: フォルダは ManagedGroup に残っている。");
            AssertMembersLinkedToFolder();
        }

        /// <summary>
        /// 移した 2 件がフォルダに紐付いたままであること（連鎖して消える条件）を前提としてアサートする。
        /// 紐付けを読む公開 API は無い。フォルダのアドレス変更が移した側へ伝わるかで確かめる案は 4.2.0 以降にしか
        /// 当てはまらず、どちらにせよ版の判定が要るため、private フィールド m_FolderGuid を読む。
        /// 4.2.0 以降ではフィールドの欠落を Fail にして、名前が変わったときに黙って省かれないようにする。
        /// </summary>
        private void AssertMembersLinkedToFolder()
        {
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressableAssetSettings).Assembly);
            Assert.IsNotNull(package, "Addressables のパッケージ情報が取れない。版の判定ができないため、判定方法を見直す。");
            var versionText = package.version.Split('-')[0];
            Assert.IsTrue(System.Version.TryParse(versionText, out var version), $"Addressables の版 '{package.version}' を解釈できない。");

            var field = typeof(AddressableAssetEntry).GetField("m_FolderGuid", BindingFlags.NonPublic | BindingFlags.Instance);
            if (version < new System.Version(4, 2, 0))
            {
                Assert.IsNull(field, "4.2.0 より前にはフォルダとの紐付けのフィールドは無い想定。この前提が崩れたので、このテストの判定を見直す。");
                return;
            }

            Assert.IsNotNull(field, "Addressables 4.2.0 以降の AddressableAssetEntry に m_FolderGuid が見つからない。名前が変わった可能性があるので、紐付けの確認方法を直す。");
            foreach (var path in MovedPaths)
                Assert.AreEqual(GuidOf(StubFolder), (string)field.GetValue(_settings.FindAssetEntry(GuidOf(path))), $"前提: {path} はフォルダに紐付いている。");
        }

        /// <summary>移した 2 件が、別グループ・移した直後のアドレス・ラベルのまま残っていることをアサートする。</summary>
        private void AssertMovedEntriesIntact(string when)
        {
            foreach (var path in MovedPaths)
            {
                var entry = _settings.FindAssetEntry(GuidOf(path));
                Assert.IsNotNull(entry, $"{when}: {path} のエントリが残っている。");
                var expected = _expected[path];
                Assert.AreEqual(expected.Group, entry.parentGroup.Name, $"{when}: {path} のグループ");
                Assert.AreEqual(expected.Address, entry.address, $"{when}: {path} のアドレス");
                CollectionAssert.AreEqual(expected.Labels, entry.labels.OrderBy(l => l, System.StringComparer.Ordinal).ToArray(), $"{when}: {path} のラベル");
            }
        }

        private void AssertFolderEntryRemoved()
        {
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubFolder)), "フォルダのエントリは消えている。");
            Assert.AreEqual(0, _managedGroup.entries.Count, "ManagedGroup は空になっている。");
        }

        // --- Apply All の掃除 ---

        [TestCase(0)]
        [TestCase(1)]
        public void ApplyAll_CleanupRemovesStaleFolderEntry_KeepsMembersMovedToOtherGroup(int maxStaleRemovalsPerRun)
        {
            AddressTellerSettings.CleanupStaleEntries = true;
            AddressTellerSettings.MaxStaleRemovalsPerRun = maxStaleRemovalsPerRun;
            BuildFolderWithMovedMembers();
            var before = AddressTellerSnapshotService.Capture(_settings);

            var predicted = AddressTellerSnapshotService.BuildPredictedSnapshot(_settings, AllPaths, s_rules).Diff;
            var issues = AddressTellerService.ApplyAll(AllPaths, _settings, NullProgressReporter.Instance, s_rules);
            var actual = AddressTellerSnapshotService.Diff(before, AddressTellerSnapshotService.Capture(_settings));

            Assert.IsFalse(issues.Any(i => i.Status == ValidationStatus.StaleRemovalLimitExceeded), "削除はフォルダ 1 件だけなので上限に当たらない。");
            AssertFolderEntryRemoved();
            AssertMovedEntriesIntact("Apply 後");

            // 予測も実際も「フォルダだけが消える」。移した 2 件は追加・変更・削除のどれにも現れない。
            var folderGuid = GuidOf(StubFolder);
            CollectionAssert.AreEqual(new[] { folderGuid }, actual.Removed.Select(e => e.Guid).ToArray());
            Assert.AreEqual(0, actual.Added.Count);
            Assert.AreEqual(0, actual.Changed.Count);
            CollectionAssert.AreEqual(actual.Removed.Select(e => e.Guid).ToArray(), predicted.Removed.Select(e => e.Guid).ToArray(), "予測と実際で削除されるエントリが一致する。");
            Assert.AreEqual(actual.Added.Count, predicted.Added.Count);
            Assert.AreEqual(actual.Changed.Count, predicted.Changed.Count);
        }

        // --- 削除追従 ---

        [Test]
        public void RemoveEntriesForDeletedAssets_FolderGuid_RemovesFolderEntryAndKeepsMembersMovedToOtherGroup()
        {
            // 渡すのはフォルダの GUID だけにする。移した側の GUID を含めると、所有外のグループだから残ったのか、
            // フォルダ削除の連鎖が起きなかったから残ったのかを区別できない。
            AddressTellerSettings.CleanupStaleEntries = true;
            BuildFolderWithMovedMembers();
            var deleted = new[] { GuidOf(StubFolder) };

            var cleared = AddressTellerService.RemoveEntriesForDeletedAssets(deleted, _settings, s_rules);

            Assert.AreEqual(1, cleared.Count);
            Assert.AreEqual(GuidOf(StubFolder), cleared[0].Guid);
            AssertFolderEntryRemoved();
            AssertMovedEntriesIntact("削除追従後");
        }

        // --- Undo の削除 ---

        [Test]
        public void RestoreExactWithRemoval_FolderGuid_RemovesFolderEntryAndKeepsMembersAbsentFromSnapshot()
        {
            // スナップショット（フォルダ登録前）には、フォルダも移した 2 件も入っていない。
            var snapshot = AddressTellerSnapshotService.Capture(_settings);
            BuildFolderWithMovedMembers();

            AddressTellerSnapshotService.RestoreExactWithRemoval(snapshot, _settings, new[] { GuidOf(StubFolder) });

            AssertFolderEntryRemoved();
            AssertMovedEntriesIntact("Undo 後");
        }
    }
}
