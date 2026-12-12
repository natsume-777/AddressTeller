using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 欠落アセットのエントリ修復（<see cref="MissingAssetEntryRepairService"/>、<see cref="MissingAssetEntryRemover"/>、
    /// <see cref="MissingAssetGuid"/> のフォルダ・Packages 対応）と、Restore の事前判定
    /// （<see cref="AddressTellerSnapshotService.ClassifyRestoreEntry"/> / <see cref="AddressTellerSnapshotService.CountSkippedOnRestore"/>）のテスト。
    /// 不具合の再現と基本の Missing 判定は <see cref="AddressTellerMissingEntryTests"/> を参照。
    ///
    /// settings は非永続（メモリ上のみ）、アセットは一時フォルダ、スナップショットは一時ディレクトリに作り、
    /// TearDown で必ず消す。
    /// </summary>
    public class AddressTellerMissingEntryRepairTests : LabelLedgerIsolatedFixture
    {
        private const string TestRootFolder = "Assets/_AddressTellerTestTemp";
        private const string StubFolder = TestRootFolder + "/MissingEntryRepair";
        private const string FakeConfigFolder = "Assets/_AddressTellerTestTempMissingEntryRepairConfig";

        private const string MissingGuidA = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        private const string MissingGuidB = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        private const string MissingGuidC = "cccccccccccccccccccccccccccccccc";

        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _group;
        private AddressableAssetGroup _otherGroup;
        private string _originalSnapshotFolder;
        private string _snapshotRoot;

        private string ClearFolder => Path.Combine(_snapshotRoot, "Clear");

        [SetUp]
        public void SetUp()
        {
            _originalSnapshotFolder = AddressTellerSettings.SnapshotFolder;
            _snapshotRoot = Path.Combine(Path.GetTempPath(), "AddressTellerMissingEntryRepairTests_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_snapshotRoot);
            AddressTellerSettings.SnapshotFolder = _snapshotRoot;

            _settings = AddressTellerTestSettingsFactory.CreateInMemory(FakeConfigFolder, "AddressTellerMissingEntryRepairTestSettings");
            _group = _settings.CreateGroup("RepairGroup", false, false, false, null);
            _otherGroup = _settings.CreateGroup("RepairOtherGroup", false, false, false, null);

            if (!AssetDatabase.IsValidFolder(TestRootFolder))
                AssetDatabase.CreateFolder("Assets", "_AddressTellerTestTemp");
            if (!AssetDatabase.IsValidFolder(StubFolder))
                AssetDatabase.CreateFolder(TestRootFolder, "MissingEntryRepair");
        }

        [TearDown]
        public void TearDown()
        {
            AddressTellerSettings.SnapshotFolder = _originalSnapshotFolder;

            if (AssetDatabase.IsValidFolder(StubFolder))
                AssetDatabase.DeleteAsset(StubFolder);

            if (Directory.Exists(_snapshotRoot))
                Directory.Delete(_snapshotRoot, true);

            UnityEngine.Object.DestroyImmediate(_group, true);
            UnityEngine.Object.DestroyImmediate(_otherGroup, true);
            UnityEngine.Object.DestroyImmediate(_settings, true);
        }

        // ---------------------------------------------------------------------------------
        // ヘルパー
        // ---------------------------------------------------------------------------------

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

        /// <summary>登録済みでファイルシステムから消したアセット。Restore() で同じ GUID のまま戻せる（git checkout を模す）。</summary>
        private sealed class DeletedAsset
        {
            public string Guid;
            public Action Restore;
        }

        /// <summary>
        /// プレハブを作って <paramref name="group"/> に <paramref name="address"/> で登録し、本体と .meta を退避した上で
        /// ファイルシステムから消す（エントリは settings に残る = Missing エントリになる）。
        /// 返す Restore() は退避した内容を書き戻して ImportAsset し、同じ GUID で戻ったことを確認する。
        /// </summary>
        private DeletedAsset RegisterAndDeleteViaFileSystem(string name, AddressableAssetGroup group, string address)
        {
            var path = $"{StubFolder}/{name}.prefab";
            CreatePrefab(path);
            var guid = Guid(path);
            _settings.CreateOrMoveEntry(guid, group).SetAddress(address);

            var full = Path.GetFullPath(path);
            var body = File.ReadAllText(full);
            var meta = File.ReadAllText(full + ".meta");
            File.Delete(full);
            File.Delete(full + ".meta");
            AssetDatabase.Refresh();

            return new DeletedAsset
            {
                Guid = guid,
                Restore = () =>
                {
                    File.WriteAllText(full + ".meta", meta);
                    File.WriteAllText(full, body);
                    AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                    if (MissingAssetGuid.IsMissing(guid))
                        Assert.Fail($"テスト前提が崩れた: 退避した .meta と本体を書き戻したが、GUID {guid} がまだ Missing 扱い " +
                                    $"(GUIDToAssetPath='{AssetDatabase.GUIDToAssetPath(guid)}')。");
                },
            };
        }

        private static Func<IReadOnlyList<MissingAssetEntry>, bool> Confirm(bool answer, List<IReadOnlyList<MissingAssetEntry>> received = null, Action onConfirm = null)
            => entries =>
            {
                received?.Add(entries);
                onConfirm?.Invoke();
                return answer;
            };

        private static Func<IReadOnlyList<MissingAssetEntry>, UnresolvedPackageCheck, bool> MenuConfirm(Func<IReadOnlyList<MissingAssetEntry>, bool> confirm)
            => (entries, _) => confirm(entries);

        private string[] ClearSnapshotFiles()
            => Directory.Exists(ClearFolder) ? Directory.GetFiles(ClearFolder, "*.json") : Array.Empty<string>();

        private static SnapshotEntry SnapEntry(string guid, string address, string groupName)
            => new SnapshotEntry { Guid = guid, Address = address, GroupName = groupName, Labels = new List<string>() };

        private static string PackageAssetPath()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressTellerSnapshot).Assembly);
            if (info == null)
                Assert.Fail("テスト前提が崩れた: このパッケージの PackageInfo を取得できない。");
            return info.assetPath;
        }

        // ---------------------------------------------------------------------------------
        // フォルダ・Packages 配下の実在アセットは Missing 扱いしない
        // ---------------------------------------------------------------------------------

        [Test]
        public void IsMissing_ExistingFolder_ReturnsFalse()
        {
            var folder = StubFolder + "/SubFolder";
            AssetDatabase.CreateFolder(StubFolder, "SubFolder");
            var guid = Guid(folder);
            Assert.IsNotEmpty(guid, "テスト前提: フォルダの GUID が引ける。");

            Assert.IsFalse(MissingAssetGuid.IsMissing(guid),
                $"実在フォルダを Missing と判定してはならない（AssetPathToGUID('{folder}', OnlyExistingAssets)='{AssetDatabase.AssetPathToGUID(folder, AssetPathToGUIDOptions.OnlyExistingAssets)}'）。");
        }

        [Test]
        public void IsMissing_PackageFile_ReturnsFalse()
        {
            var path = PackageAssetPath() + "/package.json";
            var guid = Guid(path);
            Assert.IsNotEmpty(guid, $"テスト前提: '{path}' の GUID が引ける。");

            Assert.IsFalse(MissingAssetGuid.IsMissing(guid),
                $"Packages 配下の実在ファイルを Missing と判定してはならない（'{path}'）。");
        }

        [Test]
        public void IsMissing_PackageRootFolder_ReturnsFalse()
        {
            var path = PackageAssetPath();
            var guid = Guid(path);
            Assert.IsNotEmpty(guid, $"テスト前提: '{path}' の GUID が引ける。");

            Assert.IsFalse(MissingAssetGuid.IsMissing(guid),
                $"Packages 配下の実在フォルダを Missing と判定してはならない（'{path}'）。");
        }

        [Test]
        public void Finder_FolderAndPackageEntries_AreNotReturned_OnlyTheMissingOneIs()
        {
            AssetDatabase.CreateFolder(StubFolder, "SubFolder");
            var folderGuid = Guid(StubFolder + "/SubFolder");
            var packageFileGuid = Guid(PackageAssetPath() + "/package.json");
            _settings.CreateOrMoveEntry(folderGuid, _group).SetAddress("FolderEntry");
            _settings.CreateOrMoveEntry(packageFileGuid, _group).SetAddress("PackageEntry");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("Gone");

            var found = MissingAssetEntryFinder.Find(_settings);

            Assert.AreEqual(new[] { MissingGuidA }, found.Select(e => e.Guid).ToArray());
        }

        // ---------------------------------------------------------------------------------
        // CreateOrMoveEntry が null を返す分岐（Restore の "Failed to create/move entry"）
        // ---------------------------------------------------------------------------------

        [Test]
        public void Restore_CreateOrMoveEntryReturnsNull_ReportsIssueAndContinuesRestoringOtherEntries()
        {
            // Editor/ 配下に保存した、Editor アセンブリの型の ScriptableObject は、パスがエントリとして無効で
            // メインの型が Editor アセンブリに属するため、CreateOrMoveEntry が null を返すはず（実測で再現を確認済み。再現できなくなったら前提崩れとして Fail にする）。
            var editorFolder = StubFolder + "/Editor";
            AssetDatabase.CreateFolder(StubFolder, "Editor");
            var editorAssetPath = editorFolder + "/OnlyEditor.asset";
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<MissingEntryEditorOnlyAsset>(), editorAssetPath);
            var editorGuid = Guid(editorAssetPath);

            var probe = _settings.CreateOrMoveEntry(editorGuid, _group);
            if (probe != null)
            {
                probe.parentGroup.RemoveAssetEntry(probe);
                Assert.Fail("テスト前提が崩れた: CreateOrMoveEntry が null を返す入力を再現できなかった " +
                            $"(ReadOnly={probe.ReadOnly}, AssetPath='{probe.AssetPath}')。Addressables の挙動が変わった可能性がある。");
            }

            var okPath = StubFolder + "/Ok.prefab";
            CreatePrefab(okPath);
            var okGuid = Guid(okPath);
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(editorGuid, "EditorOnly", "RepairGroup"));
            snapshot.Entries.Add(SnapEntry(okGuid, "Ok", "RepairGroup"));

            var issues = AddressTellerSnapshotService.Restore(snapshot, _settings);

            Assert.AreEqual(1, issues.Count);
            StringAssert.Contains("Failed to create/move entry", issues[0]);
            StringAssert.Contains(editorGuid, issues[0]);
            Assert.IsNull(_settings.FindAssetEntry(editorGuid));
            Assert.AreEqual("Ok", _settings.FindAssetEntry(okGuid)?.address, "NRE で中断せず、後続のエントリは復元される。");
        }

        // ---------------------------------------------------------------------------------
        // ClassifyRestoreEntry / CountSkippedOnRestore
        // ---------------------------------------------------------------------------------

        private Dictionary<string, AddressableAssetGroup> Groups()
            => new Dictionary<string, AddressableAssetGroup> { ["RepairGroup"] = _group, ["RepairOtherGroup"] = _otherGroup };

        [Test]
        public void ClassifyRestoreEntry_NullEntry_IsSkippedAsInvalid()
        {
            var c = AddressTellerSnapshotService.ClassifyRestoreEntry(null, Groups());

            Assert.IsNull(c.Group);
            StringAssert.Contains("null entry", c.SkipIssue);
        }

        [Test]
        public void ClassifyRestoreEntry_MissingGroupName_IsSkippedAsInvalid([Values(null, "")] string groupName)
        {
            var entry = new SnapshotEntry { Guid = MissingGuidA, Address = "A", GroupName = groupName, Labels = new List<string>() };

            var c = AddressTellerSnapshotService.ClassifyRestoreEntry(entry, Groups());

            Assert.IsNull(c.Group);
            StringAssert.Contains("missing GroupName/Labels", c.SkipIssue);
        }

        [Test]
        public void ClassifyRestoreEntry_NullLabels_IsSkippedAsInvalid()
        {
            var entry = new SnapshotEntry { Guid = MissingGuidA, Address = "A", GroupName = "RepairGroup", Labels = null };

            var c = AddressTellerSnapshotService.ClassifyRestoreEntry(entry, Groups());

            Assert.IsNull(c.Group);
            StringAssert.Contains("missing GroupName/Labels", c.SkipIssue);
        }

        [Test]
        public void ClassifyRestoreEntry_UnknownGroup_IsSkippedWithGroupNotFound()
        {
            CreatePrefab(StubFolder + "/Existing.prefab");
            var entry = SnapEntry(Guid(StubFolder + "/Existing.prefab"), "A", "NoSuchGroup");

            var c = AddressTellerSnapshotService.ClassifyRestoreEntry(entry, Groups());

            Assert.IsNull(c.Group);
            StringAssert.Contains("Group 'NoSuchGroup' not found", c.SkipIssue);
        }

        [Test]
        public void ClassifyRestoreEntry_MissingAsset_IsSkippedWithAssetNoLongerExists()
        {
            var c = AddressTellerSnapshotService.ClassifyRestoreEntry(SnapEntry(MissingGuidA, "A", "RepairGroup"), Groups());

            Assert.IsNull(c.Group);
            StringAssert.Contains("Asset no longer exists", c.SkipIssue);
            StringAssert.Contains(MissingGuidA, c.SkipIssue);
        }

        [Test]
        public void ClassifyRestoreEntry_InvalidEntryWithMissingAsset_ReportsTheStructuralProblemFirst()
        {
            // 判定の優先順位: 構造の不備（GroupName 欠落）が、アセットの存在確認より先に報告される。
            var entry = new SnapshotEntry { Guid = MissingGuidA, Address = "A", GroupName = null, Labels = new List<string>() };

            var c = AddressTellerSnapshotService.ClassifyRestoreEntry(entry, Groups());

            StringAssert.Contains("missing GroupName/Labels", c.SkipIssue);
        }

        [Test]
        public void ClassifyRestoreEntry_ValidEntryOfExistingAsset_ReturnsTheGroupAndNoIssue()
        {
            CreatePrefab(StubFolder + "/Existing.prefab");
            var entry = SnapEntry(Guid(StubFolder + "/Existing.prefab"), "A", "RepairOtherGroup");

            var c = AddressTellerSnapshotService.ClassifyRestoreEntry(entry, Groups());

            Assert.IsNull(c.SkipIssue);
            Assert.AreSame(_otherGroup, c.Group);
        }

        [Test]
        public void CountSkippedOnRestore_CountsEachSkipReasonOnce_AndNotTheHealthyEntry()
        {
            CreatePrefab(StubFolder + "/Existing.prefab");
            var entries = new List<SnapshotEntry>
            {
                null,
                new SnapshotEntry { Guid = MissingGuidA, GroupName = null, Labels = new List<string>() },
                new SnapshotEntry { Guid = MissingGuidB, GroupName = "RepairGroup", Labels = null },
                SnapEntry(Guid(StubFolder + "/Existing.prefab"), "A", "NoSuchGroup"),
                SnapEntry(MissingGuidC, "C", "RepairGroup"),
                SnapEntry(Guid(StubFolder + "/Existing.prefab"), "Healthy", "RepairGroup"),
            };

            Assert.AreEqual(5, AddressTellerSnapshotService.CountSkippedOnRestore(entries, _settings));
        }

        [Test]
        public void CountSkippedOnRestore_EmptyEntries_ReturnsZero()
        {
            Assert.AreEqual(0, AddressTellerSnapshotService.CountSkippedOnRestore(new List<SnapshotEntry>(), _settings));
        }

        [Test]
        public void CountSkippedOnRestore_NullArguments_Throw()
        {
            Assert.Throws<ArgumentNullException>(() => AddressTellerSnapshotService.CountSkippedOnRestore(null, _settings));
            Assert.Throws<ArgumentNullException>(() => AddressTellerSnapshotService.CountSkippedOnRestore(new List<SnapshotEntry>(), null));
        }

        [Test]
        public void CountSkippedOnRestore_AgreesWithRestoreIssues_ForTheSameEntries()
        {
            // 事前の件数（確認ダイアログ・完了表示）と、実際の Restore がスキップした件数が食い違わないこと。
            CreatePrefab(StubFolder + "/Existing.prefab");
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(SnapEntry(MissingGuidA, "A", "RepairGroup"));
            snapshot.Entries.Add(SnapEntry(Guid(StubFolder + "/Existing.prefab"), "Healthy", "RepairGroup"));
            snapshot.Entries.Add(SnapEntry(MissingGuidC, "C", "NoSuchGroup"));

            var expected = AddressTellerSnapshotService.CountSkippedOnRestore(snapshot.Entries, _settings);
            var issues = AddressTellerSnapshotService.Restore(snapshot, _settings);

            Assert.AreEqual(2, expected);
            Assert.AreEqual(expected, issues.Count);
        }

        [Test]
        public void CountSkippedOnRestore_OnUndoDiff_CountsMissingEntriesInAddedAndChangedSeparately()
        {
            // Undo Last Apply の確認ダイアログは、Diff の Added と Changed（After 側）に対してそれぞれ件数を数え、
            // 追加件数・変更件数から引く。その入力の作り方（Diff(current, snapshot)）を再現して件数を確かめる。
            // ダイアログの文言そのものは EditorUtility.DisplayDialog の中で組み立てられておりテストできない。
            CreatePrefab(StubFolder + "/Existing.prefab");
            var existingGuid = Guid(StubFolder + "/Existing.prefab");
            _settings.CreateOrMoveEntry(existingGuid, _group).SetAddress("ApplyChanged");
            _settings.CreateOrMoveEntry(MissingGuidB, _group).SetAddress("ApplyChangedMissing");
            var current = AddressTellerSnapshotService.Capture(_settings);

            var before = new AddressTellerSnapshot();
            before.Entries.Add(SnapEntry(existingGuid, "Before", "RepairGroup"));           // Changed（実在）
            before.Entries.Add(SnapEntry(MissingGuidB, "BeforeMissing", "RepairGroup"));    // Changed（Missing）
            before.Entries.Add(SnapEntry(MissingGuidA, "AddedMissing", "RepairGroup"));     // Added（Missing）

            var diff = AddressTellerSnapshotService.Diff(current, before);

            Assert.AreEqual(1, diff.Added.Count);
            Assert.AreEqual(2, diff.Changed.Count);
            Assert.AreEqual(1, AddressTellerSnapshotService.CountSkippedOnRestore(diff.Added, _settings));
            Assert.AreEqual(1, AddressTellerSnapshotService.CountSkippedOnRestore(diff.Changed.Select(c => c.After), _settings));
        }

        // ---------------------------------------------------------------------------------
        // MissingAssetEntryRemover
        // ---------------------------------------------------------------------------------

        [Test]
        public void Remover_NullTargets_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => MissingAssetEntryRemover.Remove(null));
        }

        [Test]
        public void Remover_EmptyTargets_ReturnsEmptyLists()
        {
            var (removed, skipped, _) = MissingAssetEntryRemover.Remove(new List<MissingAssetEntry>());

            Assert.IsEmpty(removed);
            Assert.IsEmpty(skipped);
        }

        [Test]
        public void Remover_AllStillMissing_RemovesAllInInputOrder()
        {
            _settings.CreateOrMoveEntry(MissingGuidB, _group).SetAddress("B");
            _settings.CreateOrMoveEntry(MissingGuidA, _otherGroup).SetAddress("A");
            var targets = MissingAssetEntryFinder.Find(_settings);

            var (removed, skipped, _) = MissingAssetEntryRemover.Remove(targets);

            Assert.AreEqual(targets.Select(t => t.Guid).ToArray(), removed.Select(t => t.Guid).ToArray());
            Assert.IsEmpty(skipped);
            Assert.IsNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsNull(_settings.FindAssetEntry(MissingGuidB));
        }

        [Test]
        public void Remover_OneAssetCameBackAfterListing_KeepsItAndRemovesTheOthers()
        {
            // 列挙（Finder）から削除までの間に、一部のアセットだけが戻った（LFS の取得、ブランチ切替の完了など）。
            var back = RegisterAndDeleteViaFileSystem("CameBack", _group, "CameBack");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("StillGone");
            var targets = MissingAssetEntryFinder.Find(_settings);
            Assert.AreEqual(2, targets.Count, "前提: 列挙の時点では両方 Missing。");

            back.Restore();
            var (removed, skipped, _) = MissingAssetEntryRemover.Remove(targets);

            Assert.AreEqual(new[] { MissingGuidA }, removed.Select(t => t.Guid).ToArray());
            Assert.AreEqual(new[] { back.Guid }, skipped.Select(t => t.Guid).ToArray());
            Assert.IsNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsNotNull(_settings.FindAssetEntry(back.Guid), "戻ったアセットのエントリは削除しない。");
        }

        // ---------------------------------------------------------------------------------
        // MissingAssetEntryRepairService.Execute: Outcome ごと
        // ---------------------------------------------------------------------------------

        private MissingAssetRepairPlan MakePlan() => MissingAssetEntryRepairService.Plan(_settings);

        [Test]
        public void Execute_NullArguments_Throw()
        {
            Assert.Throws<ArgumentNullException>(() => MissingAssetEntryRepairService.Execute(null, MakePlan()));
            Assert.Throws<ArgumentNullException>(() => MissingAssetEntryRepairService.Execute(_settings, null));
        }

        [Test]
        public void Execute_WithMissingEntries_ReturnsRemoved_WithSnapshotSavedBeforeRemoval()
        {
            _settings.CreateOrMoveEntry(MissingGuidB, _otherGroup).SetAddress("B");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("Gone");
            _settings.FindAssetEntry(MissingGuidA).SetLabel("tag", true);

            var result = MissingAssetEntryRepairService.Execute(_settings, MakePlan());

            Assert.AreEqual(MissingAssetRepairOutcome.Removed, result.Outcome);
            Assert.AreEqual(new[] { MissingGuidA, MissingGuidB }, result.Removed.Select(e => e.Guid).ToArray(), "GroupName、Guid の順。");
            Assert.IsEmpty(result.SkippedRestored);
            Assert.IsNull(result.ErrorMessage);

            Assert.IsNotNull(result.SnapshotPath);
            Assert.IsTrue(File.Exists(result.SnapshotPath));
            Assert.AreEqual(Path.GetFullPath(ClearFolder), Path.GetFullPath(Path.GetDirectoryName(result.SnapshotPath)), "SnapshotFolder/Clear に保存される。");
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(result.SnapshotPath, out var snapshot, out var error), error);
            Assert.AreEqual(MissingAssetEntryRepairService.SnapshotDescription, snapshot.Comment);
            var saved = snapshot.Entries.Single(e => e.Guid == MissingGuidA);
            Assert.AreEqual("Gone", saved.Address, "削除前の状態が保存されている。");
            Assert.AreEqual("RepairGroup", saved.GroupName);
            CollectionAssert.Contains(saved.Labels, "tag");

            Assert.IsNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsNull(_settings.FindAssetEntry(MissingGuidB));
        }

        [Test]
        public void Execute_NothingMissing_ReturnsNothingToRemove_WithoutSnapshot()
        {
            CreatePrefab(StubFolder + "/Existing.prefab");
            _settings.CreateOrMoveEntry(Guid(StubFolder + "/Existing.prefab"), _group).SetAddress("Existing");

            var result = MissingAssetEntryRepairService.Execute(_settings, MakePlan());

            Assert.AreEqual(MissingAssetRepairOutcome.NothingToRemove, result.Outcome);
            Assert.IsNull(result.SnapshotPath);
            Assert.IsNull(result.ErrorMessage);
            Assert.IsEmpty(ClearSnapshotFiles());
        }

        [Test]
        public void Execute_EmptySettings_ReturnsNothingToRemove()
        {
            Assert.AreEqual(MissingAssetRepairOutcome.NothingToRemove,
                MissingAssetEntryRepairService.Execute(_settings, MakePlan()).Outcome);
        }

        [Test]
        public void Execute_DuplicateGuidInTwoGroups_ReturnsAbortedDuplicateGuid_WithoutRemovingAnything()
        {
            // 同じ GUID が複数グループにあると、どのエントリが対象か決められないので何もせず中止する。
            _settings.CreateOrMoveEntry(MissingGuidC, _group).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(_otherGroup, MissingGuidC, "AddressB");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("A");

            // サービス自体はログを出さない（LogAssert を置かないので、出力があればテストが落ちる）。
            var result = MissingAssetEntryRepairService.Execute(_settings, MakePlan());

            Assert.AreEqual(MissingAssetRepairOutcome.AbortedDuplicateGuid, result.Outcome);
            Assert.IsNotEmpty(result.ErrorMessage);
            Assert.AreEqual(1, result.DuplicateDetails.Count);
            StringAssert.Contains(MissingGuidC, result.DuplicateDetails[0].Message);
            Assert.IsNull(result.SnapshotPath);
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidA), "重複とは無関係な Missing エントリも含め、何も削除しない。");
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidC));
            Assert.IsEmpty(ClearSnapshotFiles());
        }

        [Test]
        public void Execute_DuplicateGuidCreatedAfterPlan_ReturnsAbortedDuplicateGuid_WithoutRemovingOrSnapshot()
        {
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("A");
            _settings.CreateOrMoveEntry(MissingGuidC, _group).SetAddress("AddressA");
            var plan = MakePlan();
            Assert.AreEqual(0, plan.DuplicateDetails.Count, "前提: Plan の時点では重複が無い。");
            Assert.AreEqual(2, plan.Targets.Count, "前提: Plan の対象は 2 件。");

            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(_otherGroup, MissingGuidC, "AddressB");

            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.AreEqual(MissingAssetRepairOutcome.AbortedDuplicateGuid, result.Outcome);
            Assert.AreEqual(1, result.DuplicateDetails.Count);
            StringAssert.Contains(MissingGuidC, result.DuplicateDetails[0].Message);
            Assert.IsNull(result.SnapshotPath);
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidA), "何も削除しない。");
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidC));
            Assert.IsEmpty(ClearSnapshotFiles(), "Clear スナップショットも作らない。");
        }

        [Test]
        public void Execute_PlanStoppedByDuplicates_WritesNothing()
        {
            // 重複で止まった Plan を渡しても、Execute は何も書かない（Plan の停止状態を尊重する）。
            _settings.CreateOrMoveEntry(MissingGuidC, _group).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(_otherGroup, MissingGuidC, "AddressB");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("A");
            var plan = MakePlan();
            Assert.Greater(plan.DuplicateDetails.Count, 0, "前提: Plan が重複で止まっている。");

            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.AreEqual(MissingAssetRepairOutcome.AbortedDuplicateGuid, result.Outcome);
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsEmpty(ClearSnapshotFiles());
        }

        [Test]
        public void Execute_PlanStoppedBySettingsLoadFailure_WritesNothing()
        {
            // 設定ファイルを読み込めず止まった Plan は、Execute に渡しても何も書かない。
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("A");
            var plan = MissingAssetRepairPlan.ForSettingsLoadFailed(null);

            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.AreEqual(MissingAssetRepairOutcome.SettingsLoadFailed, result.Outcome);
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsEmpty(ClearSnapshotFiles());
        }

        [Test]
        public void Execute_EntryBecameMissingAfterPlan_RemovesOnlyPlanTargets()
        {
            // Execute は Plan を作り直さない。Plan の後に Missing になった分は消さない。
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("A");
            var plan = MakePlan();
            _settings.CreateOrMoveEntry(MissingGuidB, _group).SetAddress("B");

            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.AreEqual(MissingAssetRepairOutcome.Removed, result.Outcome);
            Assert.AreEqual(new[] { MissingGuidA }, result.Removed.Select(e => e.Guid).ToArray());
            Assert.IsNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidB), "Plan に無かったエントリは消さない。");
        }

        [Test]
        public void Execute_AssetCameBackAfterPlan_ReturnsAllKeptBeforeRemoval_AsSkippedRestored()
        {
            var back = RegisterAndDeleteViaFileSystem("CameBack", _group, "CameBack");
            var plan = MakePlan();
            Assert.AreEqual(1, plan.Targets.Count, "前提: Plan の時点では Missing。");

            back.Restore();
            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.AreEqual(MissingAssetRepairOutcome.AllKeptBeforeRemoval, result.Outcome);
            Assert.AreEqual(new[] { back.Guid }, result.SkippedRestored.Select(e => e.Guid).ToArray());
            Assert.IsNotNull(_settings.FindAssetEntry(back.Guid), "戻ったアセットのエントリは消さない。");
        }

        [Test]
        public void Execute_SnapshotSaveFails_ReturnsAbortedSnapshotFailed_WithoutRemoving()
        {
            // SnapshotFolder をファイルの配下にして、Clear フォルダの作成を失敗させる。
            var blocker = Path.Combine(_snapshotRoot, "blocker");
            File.WriteAllText(blocker, "x");
            AddressTellerSettings.SnapshotFolder = Path.Combine(blocker, "sub");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("Gone");

            var result = MissingAssetEntryRepairService.Execute(_settings, MakePlan());

            Assert.AreEqual(MissingAssetRepairOutcome.AbortedSnapshotFailed, result.Outcome);
            StringAssert.Contains("Failed to save the Clear snapshot", result.ErrorMessage);
            Assert.IsNull(result.SnapshotPath);
            Assert.IsEmpty(result.Removed);
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidA), "戻せない削除をしないよう、スナップショットに失敗したら削除しない。");
        }

        [Test]
        public void Execute_AllAssetsCameBackBetweenPlanAndExecute_ReturnsAllKeptBeforeRemoval_KeepsEntries_AndKeepsSnapshot()
        {
            var back = RegisterAndDeleteViaFileSystem("CameBack", _group, "CameBack");
            var plan = MakePlan();

            back.Restore();
            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.AreEqual(MissingAssetRepairOutcome.AllKeptBeforeRemoval, result.Outcome);
            Assert.IsEmpty(result.Removed);
            Assert.AreEqual(new[] { back.Guid }, result.SkippedRestored.Select(e => e.Guid).ToArray());
            Assert.IsNotNull(result.SnapshotPath, "確認の後にスナップショットは取っている。");
            Assert.IsTrue(File.Exists(result.SnapshotPath));
            Assert.IsNull(result.ErrorMessage);
            Assert.IsNotNull(_settings.FindAssetEntry(back.Guid), "戻ったアセットのエントリは削除しない。");
        }

        [Test]
        public void Execute_AllEntriesAlreadyDetachedAfterPlan_ReturnsNothingToRemove_WithSnapshotPath()
        {
            // Plan の後に別経路で全対象がグループから外れた場合は、削除も復活も無いので NothingToRemove。
            var entry = _settings.CreateOrMoveEntry(MissingGuidA, _group);
            entry.SetAddress("Gone");
            var plan = MakePlan();

            _group.RemoveAssetEntry(entry);
            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.AreEqual(MissingAssetRepairOutcome.NothingToRemove, result.Outcome);
            Assert.IsEmpty(result.Removed);
            Assert.IsEmpty(result.SkippedRestored);
            Assert.IsNotNull(result.SnapshotPath, "確認の後にスナップショットは取っている。");
        }

        [Test]
        public void Execute_SomeAssetsCameBackAfterPlan_ReturnsRemoved_WithTheRestoredOnesInSkippedRestored()
        {
            var back = RegisterAndDeleteViaFileSystem("CameBack", _group, "CameBack");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("StillGone");
            var plan = MakePlan();

            back.Restore();
            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.AreEqual(MissingAssetRepairOutcome.Removed, result.Outcome);
            Assert.AreEqual(new[] { MissingGuidA }, result.Removed.Select(e => e.Guid).ToArray());
            Assert.AreEqual(new[] { back.Guid }, result.SkippedRestored.Select(e => e.Guid).ToArray());
            Assert.IsNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsNotNull(_settings.FindAssetEntry(back.Guid));
        }

        [Test]
        public void Execute_ExistingAssetEntryWithSameAddressAsMissingEntry_IsKept()
        {
            CreatePrefab(StubFolder + "/Existing.prefab");
            var existingGuid = Guid(StubFolder + "/Existing.prefab");
            _settings.CreateOrMoveEntry(existingGuid, _group).SetAddress("Same");
            _settings.CreateOrMoveEntry(MissingGuidA, _otherGroup).SetAddress("Same");

            var result = MissingAssetEntryRepairService.Execute(_settings, MakePlan());

            Assert.AreEqual(new[] { MissingGuidA }, result.Removed.Select(e => e.Guid).ToArray());
            Assert.AreEqual("Same", _settings.FindAssetEntry(existingGuid)?.address, "同じアドレスでも、実在アセットのエントリは消さない。");
        }

        // ---------------------------------------------------------------------------------
        // メニュー: 結果のログ（注入点とログだけを確認する。安全手順は上の Execute_* が担う）
        // ---------------------------------------------------------------------------------

        [Test]
        public void MenuRun_NothingToRemove_LogsInfoAndReturnsEmpty()
        {
            LogAssert.Expect(LogType.Log, new Regex("No entries for missing assets were found"));

            var removed = AddressTellerMissingEntryMenu.Run(_settings, MenuConfirm(Confirm(true)));

            Assert.IsEmpty(removed);
        }

        [Test]
        public void MenuRun_ConfirmReturnsFalse_ChangesNothingAndWritesNoSnapshot()
        {
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("A");
            var received = new List<IReadOnlyList<MissingAssetEntry>>();

            var removed = AddressTellerMissingEntryMenu.Run(_settings, MenuConfirm(Confirm(false, received)));

            Assert.IsEmpty(removed);
            Assert.AreEqual(1, received.Count, "確認は1回だけ。");
            Assert.AreEqual(new[] { MissingGuidA }, received[0].Select(e => e.Guid).ToArray(), "確認には Plan の対象が渡る。");
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsEmpty(ClearSnapshotFiles(), "キャンセル時はスナップショットも作らない。");
        }

        [Test]
        public void MenuRun_NothingMissing_DoesNotAskForConfirmation()
        {
            LogAssert.Expect(LogType.Log, new Regex("No entries for missing assets were found"));
            var received = new List<IReadOnlyList<MissingAssetEntry>>();

            AddressTellerMissingEntryMenu.Run(_settings, MenuConfirm(Confirm(true, received)));

            Assert.IsEmpty(received, "対象が 0 件なら確認を出さない。");
            Assert.IsEmpty(ClearSnapshotFiles());
        }

        [Test]
        public void MenuRun_DuplicateGuid_DoesNotAskForConfirmationAndRemovesNothing()
        {
            _settings.CreateOrMoveEntry(MissingGuidC, _group).SetAddress("AddressA");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(_otherGroup, MissingGuidC, "AddressB");
            _settings.CreateOrMoveEntry(MissingGuidA, _group).SetAddress("A");
            var received = new List<IReadOnlyList<MissingAssetEntry>>();

            // 重複ごとのエラーと、中止のエラーの 2 件が出る。
            LogAssert.Expect(LogType.Error, new Regex(MissingGuidC));
            LogAssert.Expect(LogType.Error, new Regex("Remove Entries for Missing Assets aborted"));
            var removed = AddressTellerMissingEntryMenu.Run(_settings, MenuConfirm(Confirm(true, received)));

            Assert.IsEmpty(removed);
            Assert.IsEmpty(received, "中止時は確認も出さない。");
            Assert.IsNotNull(_settings.FindAssetEntry(MissingGuidA));
            Assert.IsEmpty(ClearSnapshotFiles());
        }

        [Test]
        public void MenuRun_AllAssetsCameBack_LogsKeptEntryAndReturnsEmpty()
        {
            var back = RegisterAndDeleteViaFileSystem("CameBack", _group, "CameBack");

            LogAssert.Expect(LogType.Warning, new Regex("Kept entry because its asset exists again: guid=" + back.Guid));
            LogAssert.Expect(LogType.Log, new Regex(@"Removed 0 entry/entries for missing assets \(1 kept because the asset exists again, 0 kept"));
            var removed = AddressTellerMissingEntryMenu.Run(_settings, MenuConfirm(Confirm(true, onConfirm: back.Restore)));

            Assert.IsEmpty(removed);
            Assert.IsNotNull(_settings.FindAssetEntry(back.Guid));
        }
    }
}
