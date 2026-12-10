using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 「登録済みアセットを削除し、同名で作り直すと、旧 GUID のエントリ（Missing エントリ）が同じアドレスのまま残り、
    /// 新しいアセットとアドレスが衝突する」不具合の、修正後の仕様を守るテスト。
    /// 対象は Missing 判定（<see cref="MissingAssetGuid"/>）、列挙（<see cref="MissingAssetEntryFinder"/>）、
    /// 修復メニュー（<see cref="AddressTellerMissingEntryMenu.Run"/>。安全手順そのものは AddressTellerMissingEntryRepairTests）、Restore のスキップ、重複アドレス報告の案内文。
    ///
    /// 「同じパスに別の GUID」の状態は、同一 Editor セッション内で DeleteAsset → 再作成すると Unity が旧 GUID を
    /// 再利用してしまい作れない。そのため旧アセットは本体と .meta をファイルシステムから消し、新アセットは
    /// 本体より先に .meta を書いて GUID を固定してから ImportAsset する（<see cref="RecreateWithNewGuid"/>）。
    ///
    /// テスト名の接頭辞: Fact_* は実測した Unity/Addressables の挙動を Assert で固定したもの（前提が崩れたら
    /// このテストが先に fail する）。配布するテストには assert の無い観測用テストは残さない。
    ///
    /// settings は非永続（メモリ上のみ）なので、Missing エントリが本番設定や他のテストへ漏れることはない。
    /// アセットは一時フォルダ配下に、スナップショットは一時ディレクトリに作り、TearDown で必ず消す。
    /// </summary>
    public class AddressTellerMissingEntryTests : LabelLedgerIsolatedFixture
    {
        private const string TestRootFolder = "Assets/_AddressTellerTestTemp";
        private const string StubFolder = TestRootFolder + "/MissingEntry";
        private const string AssetPath = StubFolder + "/Hero.prefab";
        private const string TemplatePath = StubFolder + "/_Template.prefab";
        private const string FakeConfigFolder = "Assets/_AddressTellerTestTempMissingEntryConfig";

        // 新しいアセットと Missing エントリが衝突するアドレス。
        private const string SharedAddress = "Hero";

        // 実在しない GUID（32 桁 16 進。Ordinal 順で A < B < C）。
        private const string MissingGuidA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string MissingGuidB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private const string MissingGuidC = "cccccccccccccccccccccccccccccccc";

        /// <summary>AssetPath のアセットに固定アドレス SharedAddress を割り当てる。
        /// 管理対象グループ（所有グループ）の宣言を兼ねる。</summary>
        private sealed class HeroRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("MissingEntryGroup")
                    .Where(ctx => ctx.Path == AssetPath)
                    .Address(SharedAddress);
            }
        }

        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _group;
        private AddressableAssetGroup _otherGroup;
        private bool _originalCleanupSetting;
        private string _originalSnapshotFolder;
        private string _snapshotRoot;

        private string ClearFolder => Path.Combine(_snapshotRoot, "Clear");

        [SetUp]
        public void SetUp()
        {
            _originalCleanupSetting = AddressTellerSettings.CleanupStaleEntries;
            AddressTellerSettings.CleanupStaleEntries = false;

            // 修復メニューは削除前に SnapshotFolder/Clear へスナップショットを書くため、一時ディレクトリへ差し替える。
            _originalSnapshotFolder = AddressTellerSettings.SnapshotFolder;
            _snapshotRoot = Path.Combine(Path.GetTempPath(), "AddressTellerMissingEntryTests_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_snapshotRoot);
            AddressTellerSettings.SnapshotFolder = _snapshotRoot;

            _settings = AddressTellerTestSettingsFactory.CreateInMemory(FakeConfigFolder, "AddressTellerMissingEntryTestSettings");
            _group = _settings.CreateGroup("MissingEntryGroup", false, false, false, null);
            // どのルールも宣言しない（AddressTeller の所有外の）グループ。
            _otherGroup = _settings.CreateGroup("OtherGroup", false, false, false, null);

            if (!AssetDatabase.IsValidFolder(TestRootFolder))
                AssetDatabase.CreateFolder("Assets", "_AddressTellerTestTemp");
            if (!AssetDatabase.IsValidFolder(StubFolder))
                AssetDatabase.CreateFolder(TestRootFolder, "MissingEntry");
        }

        [TearDown]
        public void TearDown()
        {
            AddressTellerSettings.CleanupStaleEntries = _originalCleanupSetting;
            AddressTellerSettings.SnapshotFolder = _originalSnapshotFolder;

            // 途中で落ちても、フォルダごと確実に消す。
            if (AssetDatabase.IsValidFolder(StubFolder))
                AssetDatabase.DeleteAsset(StubFolder);

            if (Directory.Exists(_snapshotRoot))
                Directory.Delete(_snapshotRoot, true);

            UnityEngine.Object.DestroyImmediate(_group, true);
            UnityEngine.Object.DestroyImmediate(_otherGroup, true);
            UnityEngine.Object.DestroyImmediate(_settings, true);
        }

        private static void CreatePrefab(string path)
        {
            var go = new GameObject(Path.GetFileNameWithoutExtension(path));
            try
            {
                PrefabUtility.SaveAsPrefabAsset(go, path);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static string Guid(string path) => AssetDatabase.AssetPathToGUID(path);

        /// <summary>Editor 外での削除（エクスプローラー / git checkout 等）を模す。本体と .meta を消して Refresh する。</summary>
        private static void DeleteViaFileSystem(string path)
        {
            var full = Path.GetFullPath(path);
            File.Delete(full);
            File.Delete(full + ".meta");
            AssetDatabase.Refresh();
        }

        /// <summary>
        /// path に、新しい GUID を持つプレハブを作る。本体より先に .meta を書いて GUID を固定し、
        /// それから ImportAsset する。Import 後の GUID が書いたものと違えば（前提が崩れているので）fail にする。
        /// </summary>
        private static string RecreateWithNewGuid(string path, string avoidGuid)
        {
            // 本体の YAML はテンプレートのプレハブから借りる。
            CreatePrefab(TemplatePath);
            var body = File.ReadAllText(Path.GetFullPath(TemplatePath));
            AssetDatabase.DeleteAsset(TemplatePath);

            var newGuid = System.Guid.NewGuid().ToString("N");
            Assert.AreNotEqual(avoidGuid, newGuid);

            var full = Path.GetFullPath(path);
            File.WriteAllText(full + ".meta",
                "fileFormatVersion: 2\n" +
                $"guid: {newGuid}\n" +
                "PrefabImporter:\n" +
                "  externalObjects: {}\n" +
                "  userData: \n" +
                "  assetBundleName: \n" +
                "  assetBundleVariant: \n");
            File.WriteAllText(full, body);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);

            var actual = Guid(path);
            if (actual != newGuid)
                Assert.Fail($"テスト前提が崩れた: 書いた新 GUID={newGuid} だが Import 後の GUID='{actual}' " +
                            $"(旧 GUID={avoidGuid}, GUIDToAssetPath(書いた GUID)='{AssetDatabase.GUIDToAssetPath(newGuid)}')。");
            return newGuid;
        }

        /// <summary>AssetPath にアセットを作り、ファイルシステムから消して、別 GUID で作り直す（settings には触れない）。</summary>
        private static (string OldGuid, string NewGuid) CreateDeleteRecreateWithDifferentGuid()
        {
            CreatePrefab(AssetPath);
            var oldGuid = Guid(AssetPath);
            DeleteViaFileSystem(AssetPath);
            var newGuid = RecreateWithNewGuid(AssetPath, oldGuid);
            return (oldGuid, newGuid);
        }

        /// <summary>
        /// 登録 → スナップショット → 削除 → 別 GUID で作り直し まで進める。削除の追従（エントリ除去）は
        /// 非永続 settings では走らないため、実運用の「削除通知でエントリが消えた状態」を RemoveAssetEntry で模す。
        /// </summary>
        private (string OldGuid, string NewGuid, AddressTellerSnapshot Snapshot) RegisterSnapshotDeleteRecreate()
        {
            CreatePrefab(AssetPath);
            var oldGuid = Guid(AssetPath);
            _settings.CreateOrMoveEntry(oldGuid, _group).SetAddress(SharedAddress);
            var snapshot = AddressTellerSnapshotService.Capture(_settings);

            DeleteViaFileSystem(AssetPath);
            _settings.RemoveAssetEntry(oldGuid);
            var newGuid = RecreateWithNewGuid(AssetPath, oldGuid);

            return (oldGuid, newGuid, snapshot);
        }

        /// <summary>
        /// 旧 GUID のエントリ（SharedAddress）が残ったまま、別 GUID の新アセットが同パスに存在する状態を作る。
        /// 旧エントリが（削除追従なしで）残っていなければ CreateOrMoveEntry で作る。
        /// </summary>
        private (string OldGuid, string NewGuid) ArrangeLeftoverOldEntryAndNewAsset()
        {
            CreatePrefab(AssetPath);
            var oldGuid = Guid(AssetPath);
            _settings.CreateOrMoveEntry(oldGuid, _group).SetAddress(SharedAddress);

            DeleteViaFileSystem(AssetPath);
            var newGuid = RecreateWithNewGuid(AssetPath, oldGuid);

            if (_settings.FindAssetEntry(oldGuid) == null)
                _settings.CreateOrMoveEntry(oldGuid, _group);
            _settings.FindAssetEntry(oldGuid).SetAddress(SharedAddress);
            return (oldGuid, newGuid);
        }

        /// <summary>Run に渡す確認関数。受け取った一覧を記録し、answer を返す。</summary>
        private static Func<IReadOnlyList<MissingAssetEntry>, UnresolvedPackageCheck, bool> MenuConfirm(Func<IReadOnlyList<MissingAssetEntry>, bool> confirm)
            => (entries, _) => confirm(entries);

        private static Func<IReadOnlyList<MissingAssetEntry>, bool> Confirm(bool answer, List<IReadOnlyList<MissingAssetEntry>> received = null)
            => entries =>
            {
                received?.Add(entries);
                return answer;
            };

        private string[] ClearSnapshotFiles()
            => Directory.Exists(ClearFolder) ? Directory.GetFiles(ClearFolder, "*.json") : Array.Empty<string>();

        // ---------------------------------------------------------------------------------
        // 実測（Unity / Addressables の挙動。前提が崩れたら先にここが fail する）
        // ---------------------------------------------------------------------------------

        [Test]
        public void Fact_CreateOrMoveEntry_UnknownGuid_ReturnsReadOnlyPlaceholderWithGuidAsAddress()
        {
            var entry = _settings.CreateOrMoveEntry(MissingGuidA, _group);

            Assert.IsNotNull(entry, "完全に未知の GUID でも null ではなく placeholder が返る。");
            Assert.IsTrue(entry.ReadOnly);
            Assert.AreEqual(MissingGuidA, entry.address);
            Assert.IsTrue(string.IsNullOrEmpty(entry.AssetPath));
        }

        [Test]
        public void Fact_GUIDToAssetPath_RightAfterDeleteAsset_StillReturnsOldPath()
        {
            CreatePrefab(AssetPath);
            var oldGuid = Guid(AssetPath);

            AssetDatabase.DeleteAsset(AssetPath);

            Assert.AreEqual(AssetPath, AssetDatabase.GUIDToAssetPath(oldGuid),
                "削除直後でも GUIDToAssetPath は旧パスを返す（パスの有無だけでは存在判定できない根拠）。");
            Assert.AreEqual("", AssetDatabase.AssetPathToGUID(AssetPath, AssetPathToGUIDOptions.OnlyExistingAssets),
                "OnlyExistingAssets で逆引きすると、存在しないパスは空になる（IsMissing の判定の根拠）。");
        }

        [Test]
        public void Fact_CreateOrMoveEntry_DeletedAssetGuid_ReturnsEditableEntryWithOldPath()
        {
            CreatePrefab(AssetPath);
            var oldGuid = Guid(AssetPath);
            AssetDatabase.DeleteAsset(AssetPath);

            var entry = _settings.CreateOrMoveEntry(oldGuid, _group);

            Assert.IsNotNull(entry);
            Assert.IsFalse(entry.ReadOnly, "削除済み GUID でも、パスが引けるため ReadOnly の placeholder ではなく通常のエントリが作られる。");
            Assert.AreEqual(AssetPath, entry.AssetPath);
        }

        [Test]
        public void Fact_RecreatedWithDifferentGuid_OldGuidResolvesToNothingAndPathResolvesToNewGuid()
        {
            var (oldGuid, newGuid) = CreateDeleteRecreateWithDifferentGuid();

            Assert.AreEqual("", AssetDatabase.GUIDToAssetPath(oldGuid), "別 GUID で作り直した後、旧 GUID は何のパスも指さない。");
            Assert.AreEqual(newGuid, AssetDatabase.AssetPathToGUID(AssetPath, AssetPathToGUIDOptions.OnlyExistingAssets));
        }

        // ---------------------------------------------------------------------------------
        // MissingAssetGuid
        // ---------------------------------------------------------------------------------

        [Test]
        public void IsMissing_ExistingAsset_ReturnsFalse()
        {
            CreatePrefab(AssetPath);

            Assert.IsFalse(MissingAssetGuid.IsMissing(Guid(AssetPath)));
        }

        [Test]
        public void IsMissing_DeletedAndNotRecreated_ReturnsTrue()
        {
            // GUIDToAssetPath は旧パスを返し続けるが、パスから逆引きできないので Missing になる。
            CreatePrefab(AssetPath);
            var oldGuid = Guid(AssetPath);

            AssetDatabase.DeleteAsset(AssetPath);

            Assert.IsTrue(MissingAssetGuid.IsMissing(oldGuid));
        }

        [Test]
        public void IsMissing_DeletedViaFileSystemAndNotRecreated_ReturnsTrue()
        {
            CreatePrefab(AssetPath);
            var oldGuid = Guid(AssetPath);

            DeleteViaFileSystem(AssetPath);

            Assert.IsTrue(MissingAssetGuid.IsMissing(oldGuid));
        }

        [Test]
        public void IsMissing_RecreatedWithDifferentGuid_OldGuidIsMissingAndNewGuidIsNot()
        {
            var (oldGuid, newGuid) = CreateDeleteRecreateWithDifferentGuid();

            Assert.IsTrue(MissingAssetGuid.IsMissing(oldGuid));
            Assert.IsFalse(MissingAssetGuid.IsMissing(newGuid));
        }

        [Test]
        public void IsMissing_RandomUnknownGuid_ReturnsTrue()
        {
            Assert.IsTrue(MissingAssetGuid.IsMissing(MissingGuidA));
        }

        [Test]
        public void IsMissing_EmptyGuid_ReturnsTrue()
        {
            Assert.IsTrue(MissingAssetGuid.IsMissing(""));
        }

        [Test]
        public void IsMissing_NullGuid_ReturnsTrueWithoutThrowing()
        {
            Assert.IsTrue(MissingAssetGuid.IsMissing(null));
        }

        // ---------------------------------------------------------------------------------
        // MissingAssetEntryFinder
        // ---------------------------------------------------------------------------------

        [Test]
        public void Finder_NullSettings_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => MissingAssetEntryFinder.Find(null));
        }

        [Test]
        public void Finder_NoEntries_ReturnsEmpty()
        {
            Assert.IsEmpty(MissingAssetEntryFinder.Find(_settings));
        }

        [Test]
        public void Finder_ReturnsOnlyMissingEntries_ExistingAssetEntryIsExcluded()
        {
            CreatePrefab(AssetPath);
            var existingGuid = Guid(AssetPath);
            _settings.CreateOrMoveEntry(existingGuid, _group).SetAddress("Existing");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("Gone");

            var found = MissingAssetEntryFinder.Find(_settings);

            Assert.AreEqual(1, found.Count);
            Assert.AreEqual(MissingGuidA, found[0].Guid);
            Assert.AreEqual("Gone", found[0].Address);
            Assert.AreEqual("MissingEntryGroup", found[0].GroupName);
        }

        [Test]
        public void Finder_RecreatedWithDifferentGuid_ReturnsOldEntryOnly()
        {
            var (oldGuid, newGuid) = ArrangeLeftoverOldEntryAndNewAsset();
            _settings.CreateOrMoveEntry(newGuid, _group).SetAddress("NewAsset");

            var found = MissingAssetEntryFinder.Find(_settings);

            Assert.AreEqual(new[] { oldGuid }, found.Select(e => e.Guid).ToArray());
        }

        [Test]
        public void Finder_ResultIsOrderedByGroupNameThenGuidOrdinal_RegardlessOfInsertionOrder()
        {
            _settings.CreateOrMoveEntry(MissingGuidB, _otherGroup).SetAddress("B");
            _settings.CreateOrMoveEntry(MissingGuidC, _group).SetAddress("C");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("A");

            var found = MissingAssetEntryFinder.Find(_settings);

            CollectionAssert.AreEqual(
                new[] { ("MissingEntryGroup", MissingGuidA), ("MissingEntryGroup", MissingGuidC), ("OtherGroup", MissingGuidB) },
                found.Select(e => (e.GroupName, e.Guid)).ToArray());
        }

        [Test]
        public void Finder_MissingEntryInGroupNoRuleOwns_IsAlsoReturned()
        {
            // 標準 UI で消せない ReadOnly の placeholder は所有外グループにも存在しうるため、所有グループには限定しない。
            _settings.CreateOrMoveEntry(MissingGuidA, _otherGroup);

            var found = MissingAssetEntryFinder.Find(_settings);

            Assert.AreEqual(1, found.Count);
            Assert.AreEqual("OtherGroup", found[0].GroupName);
        }

        [Test]
        public void Finder_IsReadOnly_DoesNotChangeSettings()
        {
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("Gone");

            MissingAssetEntryFinder.Find(_settings);

            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidA));
        }

        // ---------------------------------------------------------------------------------
        // 修復メニュー AddressTellerMissingEntryMenu.Run
        // ---------------------------------------------------------------------------------

        [Test]
        public void MenuRun_NullArguments_Throw()
        {
            Assert.Throws<ArgumentNullException>(() => AddressTellerMissingEntryMenu.Run(null, MenuConfirm(Confirm(true))));
            Assert.Throws<ArgumentNullException>(() => AddressTellerMissingEntryMenu.Run(_settings, (Func<IReadOnlyList<MissingAssetEntry>, UnresolvedPackageCheck, bool>)null));
        }

        [Test]
        public void MenuRun_Confirmed_RemovesMissingEntries_AndReturnsThemInOrder()
        {
            _settings.CreateOrMoveEntry(MissingGuidB, _otherGroup).SetAddress("B");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("A");

            var removed = AddressTellerMissingEntryMenu.Run(_settings, MenuConfirm(Confirm(true)));

            Assert.AreEqual(new[] { MissingGuidA, MissingGuidB }, removed.Select(e => e.Guid).ToArray());
            Assert.IsNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsNull(_settings.FindAssetEntry(MissingGuidB));
        }

        [Test]
        public void MenuRun_SnapshotSaveFails_AbortsWithoutRemoving()
        {
            // SnapshotFolder をファイルの配下にして、Clear フォルダの作成を失敗させる。
            var blocker = Path.Combine(_snapshotRoot, "blocker");
            File.WriteAllText(blocker, "x");
            AddressTellerSettings.SnapshotFolder = Path.Combine(blocker, "sub");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("Gone");

            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape("[AddressTeller] Remove Entries for Missing Assets aborted:")));
            var removed = AddressTellerMissingEntryMenu.Run(_settings, MenuConfirm(Confirm(true)));

            Assert.IsEmpty(removed);
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidA), "戻せない削除をしないよう、スナップショットに失敗したら削除しない。");
        }

        [Test]
        public void MenuRun_RecreatedAssetWithDifferentGuid_RemovesOldEntryAndResolvesDuplicateAddress()
        {
            // ゴール: 再現状態（旧 GUID のエントリ + 別 GUID の新アセットが同じアドレス）から、修復メニューで
            // 旧エントリが消え、DuplicateAddress が出なくなる。
            var (oldGuid, _) = ArrangeLeftoverOldEntryAndNewAsset();
            var rules = new AddressRuleBase[] { new HeroRule() };
            Assert.IsTrue(
                AddressTellerService.ValidateAll(_settings, NullProgressReporter.Instance, rules).Any(i => i.Status == ValidationStatus.DuplicateAddress),
                "前提: 修復前は DuplicateAddress が出ている。");

            var removed = AddressTellerMissingEntryMenu.Run(_settings, MenuConfirm(Confirm(true)));

            Assert.AreEqual(new[] { oldGuid }, removed.Select(e => e.Guid).ToArray());
            Assert.IsNull(_settings.FindAssetEntry(oldGuid));
            Assert.IsFalse(
                AddressTellerService.ValidateAll(_settings, NullProgressReporter.Instance, rules).Any(i => i.Status == ValidationStatus.DuplicateAddress),
                "修復後は DuplicateAddress が解消される。");
        }

        // ---------------------------------------------------------------------------------
        // Restore / Undo Last Apply: Missing の GUID はスキップして issues に報告する
        // ---------------------------------------------------------------------------------

        [Test]
        public void Restore_DeletedAndRecreatedAsset_DoesNotCreateEntryForOldGuid()
        {
            var (oldGuid, _, snapshot) = RegisterSnapshotDeleteRecreate();

            AddressTellerSnapshotService.Restore(snapshot, _settings, SnapshotRestoreMode.Additive);

            Assert.IsNull(_settings.FindAssetEntry(oldGuid),
                "別 GUID で作り直された旧 GUID に対して、Restore がエントリ（Missing）を作ってはならない。");
        }

        [Test]
        public void Restore_DeletedAndRecreatedAsset_ReportsSkippedEntryInIssues()
        {
            var (oldGuid, _, snapshot) = RegisterSnapshotDeleteRecreate();

            var issues = AddressTellerSnapshotService.Restore(snapshot, _settings, SnapshotRestoreMode.Additive);

            var issue = issues.SingleOrDefault(i => i.Contains(oldGuid));
            Assert.IsNotNull(issue, "復元できなかった旧 GUID は、黙って捨てず issues で報告されるべき。");
            StringAssert.Contains("Asset no longer exists", issue);
        }

        [Test]
        public void Restore_DeletedAssetNotRecreated_DoesNotRecreateEntryEvenThoughPathStillResolves()
        {
            // 削除直後は GUIDToAssetPath が旧パスを返すため、存在確認なしだと通常のエントリが復活してしまう。
            CreatePrefab(AssetPath);
            var guid = Guid(AssetPath);
            _settings.CreateOrMoveEntry(guid, _group).SetAddress(SharedAddress);
            var snapshot = AddressTellerSnapshotService.Capture(_settings);
            AssetDatabase.DeleteAsset(AssetPath);
            _settings.RemoveAssetEntry(guid);

            var issues = AddressTellerSnapshotService.Restore(snapshot, _settings);

            Assert.IsNull(_settings.FindAssetEntry(guid));
            Assert.AreEqual(1, issues.Count);
        }

        [Test]
        public void RestoreExactWithRemoval_DeletedAndRecreatedAsset_DoesNotCreateEntryForOldGuid()
        {
            // Undo Last Apply の経路。
            var (oldGuid, _, snapshot) = RegisterSnapshotDeleteRecreate();

            var issues = AddressTellerSnapshotService.RestoreExactWithRemoval(snapshot, _settings, Array.Empty<string>());

            Assert.IsNull(_settings.FindAssetEntry(oldGuid),
                "Undo Last Apply の復元でも、旧 GUID のエントリ（Missing）を作ってはならない。");
            Assert.IsTrue(issues.Any(i => i.Contains(oldGuid)));
        }

        [Test]
        public void Restore_MixOfMissingAndExistingAssets_RestoresOnlyTheExistingOne()
        {
            // 「全部スキップ」に倒れていないことの対照。
            var (oldGuid, _, snapshot) = RegisterSnapshotDeleteRecreate();

            const string otherPath = StubFolder + "/Villager.prefab";
            CreatePrefab(otherPath);
            var otherGuid = Guid(otherPath);
            snapshot.Entries.Add(new SnapshotEntry
            {
                Guid = otherGuid,
                Address = "Villager",
                GroupName = "MissingEntryGroup",
                Labels = new List<string>(),
            });

            AddressTellerSnapshotService.Restore(snapshot, _settings, SnapshotRestoreMode.Additive);

            var restored = _settings.FindAssetEntry(otherGuid);
            Assert.IsNotNull(restored);
            Assert.AreEqual("Villager", restored.address);
            Assert.IsNull(_settings.FindAssetEntry(oldGuid));
        }

        [Test]
        public void Restore_NullGuid_ReportsIssueWithoutThrowing()
        {
            // 手組みのスナップショットでは guid が null のこともある（以前は CreateOrMoveEntry が null を返して
            // issues に載せていた）。存在確認が先に走っても例外にならず、1件のスキップとして扱う。
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(new SnapshotEntry { Guid = null, Address = "Foo", GroupName = "MissingEntryGroup", Labels = new List<string>() });

            IReadOnlyList<string> issues = null;
            Assert.DoesNotThrow(() => issues = AddressTellerSnapshotService.Restore(snapshot, _settings));

            Assert.AreEqual(1, issues.Count);
        }

        // ---------------------------------------------------------------------------------
        // 重複アドレスの報告（ValidateAll / DuplicateAddressDetector）
        // ---------------------------------------------------------------------------------

        [Test]
        public void ValidateAll_MissingEntrySameAddressAsNewAsset_ReportsDuplicateAddressErrorWithRemovalGuidance()
        {
            // 旧 GUID のエントリ（SharedAddress）と、別 GUID で作り直した新アセット（ルールが SharedAddress を割り当てる）が
            // 衝突する。重複は Error のまま報告され、Missing 側には修復メニューへの案内が付く。
            var (oldGuid, _) = ArrangeLeftoverOldEntryAndNewAsset();

            var issues = AddressTellerService.ValidateAll(
                _settings, NullProgressReporter.Instance, new AddressRuleBase[] { new HeroRule() });

            var dup = issues.SingleOrDefault(i => i.Status == ValidationStatus.DuplicateAddress);
            Assert.IsNotNull(dup);
            Assert.IsFalse(dup.IsOk);
            Assert.IsTrue(dup.HasWritableDuplicate);
            StringAssert.Contains(oldGuid, dup.Message);
            StringAssert.Contains(AssetPath, dup.Message);
            StringAssert.Contains("asset no longer exists", dup.Message);
            StringAssert.Contains("Remove Entries for Missing Assets", dup.Message);
        }

        [Test]
        public void ApplyAll_CleanupOn_DoesNotRemoveMissingEntry_DuplicatePersists()
        {
            // 方針: Missing エントリを消すのは修復メニューだけ。CleanupStaleEntries ON の ApplyAll でも消えず、
            // 衝突は解消しない（一時的に解決できないだけのアセットを誤って消さないため）。
            var (oldGuid, _) = ArrangeLeftoverOldEntryAndNewAsset();
            AddressTellerSettings.CleanupStaleEntries = true;
            var rules = new AddressRuleBase[] { new HeroRule() };

            AddressTellerService.ApplyAll(new[] { AssetPath }, _settings, NullProgressReporter.Instance, rules);

            Assert.IsNotNull(_settings.FindAssetEntry(oldGuid), "ApplyAll（Cleanup ON）は Missing エントリを消さない。");
            var issues = AddressTellerService.ValidateAll(_settings, NullProgressReporter.Instance, rules);
            Assert.IsTrue(issues.Any(i => i.Status == ValidationStatus.DuplicateAddress));
        }

        [Test]
        public void DuplicateAddressDetector_MissingPartner_MessageGuidesToRemovalMenu_AndExistingPartnerShowsItsPath()
        {
            CreatePrefab(AssetPath);
            var existingGuid = Guid(AssetPath);
            var pairs = new[]
            {
                new KeyValuePair<string, string>(existingGuid, "Same"),
                new KeyValuePair<string, string>(MissingGuidA, "Same"),
            };

            var results = DuplicateAddressDetector.Detect(pairs, new HashSet<string> { existingGuid });

            var message = results.Single().Message;
            StringAssert.Contains(AssetPath, message);
            StringAssert.Contains($"(asset no longer exists — remove with Tools/AddressTeller/Remove Entries for Missing Assets...) (guid={MissingGuidA})", message);
        }

        [Test]
        public void DuplicateAddressDetector_DeletedAssetWhosePathStillResolves_IsReportedAsNoLongerExisting()
        {
            // GUIDToAssetPath が旧パスを返す削除直後でも、旧パスを実在のように表示せず Missing として案内する。
            CreatePrefab(AssetPath);
            var deletedGuid = Guid(AssetPath);
            AssetDatabase.DeleteAsset(AssetPath);
            CreatePrefab(TemplatePath);
            var liveGuid = Guid(TemplatePath);
            var pairs = new[]
            {
                new KeyValuePair<string, string>(deletedGuid, "Same"),
                new KeyValuePair<string, string>(liveGuid, "Same"),
            };

            var message = DuplicateAddressDetector.Detect(pairs, new HashSet<string> { liveGuid }).Single().Message;

            StringAssert.Contains($"asset no longer exists — remove with Tools/AddressTeller/Remove Entries for Missing Assets...) (guid={deletedGuid})", message);
        }

        [Test]
        public void DuplicateAddressDetector_TwoExistingAssets_MessageHasNoMissingGuidance()
        {
            CreatePrefab(AssetPath);
            CreatePrefab(TemplatePath);
            var pairs = new[]
            {
                new KeyValuePair<string, string>(Guid(AssetPath), "Same"),
                new KeyValuePair<string, string>(Guid(TemplatePath), "Same"),
            };

            var message = DuplicateAddressDetector.Detect(pairs, new HashSet<string> { Guid(AssetPath) }).Single().Message;

            StringAssert.Contains(AssetPath, message);
            StringAssert.Contains(TemplatePath, message);
            StringAssert.DoesNotContain("no longer exists", message);
        }

    }
}
