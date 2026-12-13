using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using System.Text.RegularExpressions;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 「ディスクにはあるが、まだインポートされていない」アセット（取り込み待ち）と、「Git LFS 未取得（中身が
    /// ポインタテキスト）」のアセットを、<see cref="MissingAssetGuid.Classify"/> が Missing と誤判定しない
    /// ことの仕様テスト。LFS のテストは、文書の「取得前の LFS ファイルは壊れたアセットとして残り、修復メニューに
    /// 出ない」という記述の根拠になる。
    ///
    /// 未インポートのファイルが残ると他のテストや次回起動でインポートされるため、TearDown で
    /// ディスクから確実に消してから Refresh する。
    /// </summary>
    public class AddressTellerMissingEntryUnimportedTests
    {
        private const string TestRootFolder = "Assets/_AddressTellerTestTemp";
        private const string StubFolder = TestRootFolder + "/MissingEntryUnimported";
        private const string FakeConfigFolder = "Assets/_AddressTellerTestTempMissingEntryUnimportedConfig";

        private const string TextImporterBlock =
            "TextScriptImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n";
        private const string PrefabImporterBlock =
            "PrefabImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n";
        private const string NativeImporterBlock =
            "NativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 11400000\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n";
        private const string TextureImporterBlock =
            "TextureImporter:\n  serializedVersion: 12\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n";

        // LFS のポインタファイル（3 行）。
        private const string LfsPointer =
            "version https://git-lfs.github.com/spec/v1\n" +
            "oid sha256:4d7a214614ab2935c943f9e0ff69d22eadbb8f32b1258daaa5e2ca24d17e2393\n" +
            "size 12345\n";

        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _group;
        private readonly List<string> _writtenPaths = new List<string>();
        private string _originalSnapshotFolder;
        private string _snapshotRoot;

        [SetUp]
        public void SetUp()
        {
            // 修復メニューは削除前に SnapshotFolder/Clear へスナップショットを書くため、本番のフォルダを汚さないよう一時フォルダへ差し替える。
            _originalSnapshotFolder = AddressTellerSettings.SnapshotFolder;
            _snapshotRoot = Path.Combine(Path.GetTempPath(), "AddressTellerMissingEntryUnimportedTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_snapshotRoot);
            AddressTellerSettings.SnapshotFolder = _snapshotRoot;

            _settings = AddressTellerTestSettingsFactory.CreateInMemory(FakeConfigFolder, "AddressTellerMissingEntryUnimportedTestSettings");
            _group = _settings.CreateGroup("UnimportedGroup", false, false, false, null);

            if (!AssetDatabase.IsValidFolder(TestRootFolder))
                AssetDatabase.CreateFolder("Assets", "_AddressTellerTestTemp");
            if (!AssetDatabase.IsValidFolder(StubFolder))
                AssetDatabase.CreateFolder(TestRootFolder, "MissingEntryUnimported");
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = false;

            AddressTellerSettings.SnapshotFolder = _originalSnapshotFolder;
            if (Directory.Exists(_snapshotRoot)) Directory.Delete(_snapshotRoot, true);

            // 未インポートのファイルを残さない。先にディスクから消し、その後にフォルダごと消して Refresh する。
            foreach (var path in _writtenPaths)
            {
                var full = Path.GetFullPath(path);
                if (File.Exists(full)) File.Delete(full);
                if (File.Exists(full + ".meta")) File.Delete(full + ".meta");
            }
            _writtenPaths.Clear();

            if (AssetDatabase.IsValidFolder(StubFolder))
                AssetDatabase.DeleteAsset(StubFolder);
            var folderOnDisk = Path.GetFullPath(StubFolder);
            if (Directory.Exists(folderOnDisk))
                Directory.Delete(folderOnDisk, true);
            if (File.Exists(folderOnDisk + ".meta"))
                File.Delete(folderOnDisk + ".meta");
            AssetDatabase.Refresh();

            UnityEngine.Object.DestroyImmediate(_group, true);
            UnityEngine.Object.DestroyImmediate(_settings, true);
        }

        // ---------------------------------------------------------------------------------
        // ヘルパー
        // ---------------------------------------------------------------------------------

        private static string NewGuid() => System.Guid.NewGuid().ToString("N");

        private static string MetaText(string guid, string importerBlock)
            => $"fileFormatVersion: 2\nguid: {guid}\n{importerBlock}";

        /// <summary>本体と、GUID を固定した .meta をディスクに置く。Refresh / Import は呼ばない。</summary>
        private void WriteToDisk(string path, string body, string guid, string importerBlock)
        {
            var full = Path.GetFullPath(path);
            File.WriteAllText(full + ".meta", MetaText(guid, importerBlock));
            File.WriteAllText(full, body);
            if (!_writtenPaths.Contains(path)) _writtenPaths.Add(path);
        }

        private static void DeleteFromDisk(string path)
        {
            var full = Path.GetFullPath(path);
            File.Delete(full);
            File.Delete(full + ".meta");
        }

        /// <summary>Unity が Prefab として読める本体 YAML を、テンプレートのプレハブから借りる。</summary>
        private string PrefabBody()
        {
            var templatePath = StubFolder + "/_Template.prefab";
            var go = new GameObject("Template");
            try
            {
                PrefabUtility.SaveAsPrefabAsset(go, templatePath);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
            var body = File.ReadAllText(Path.GetFullPath(templatePath));
            AssetDatabase.DeleteAsset(templatePath);
            return body;
        }

        // ---------------------------------------------------------------------------------
        // Git LFS 未取得（中身がポインタテキスト）
        // ---------------------------------------------------------------------------------

        private void AssertLfsPointerIsNotMissing(string fileName, string importerBlock)
        {
            var path = StubFolder + "/" + fileName;
            var guid = NewGuid();
            WriteToDisk(path, LfsPointer, guid, importerBlock);
            _settings.CreateOrMoveEntry(guid, _group).SetAddress(fileName);

            // インポートでエラーログが出うるため、このテストの間だけ失敗扱いにしない。
            LogAssert.ignoreFailingMessages = true;
            try
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

                Assert.AreNotEqual(AssetExistence.Missing, MissingAssetGuid.Classify(guid),
                    "取得前の LFS ファイルは壊れたアセットとしてインポートされ、GUID とパスを保つ。");
                Assert.IsEmpty(MissingAssetEntryFinder.Find(_settings));
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
            }
        }

        [Test]
        public void Fact_LfsPointer_Png_IsNotMissing() => AssertLfsPointerIsNotMissing("Pointer.png", TextureImporterBlock);

        [Test]
        public void Fact_LfsPointer_Prefab_IsNotMissing() => AssertLfsPointerIsNotMissing("Pointer.prefab", PrefabImporterBlock);

        [Test]
        public void Fact_LfsPointer_Asset_IsNotMissing() => AssertLfsPointerIsNotMissing("Pointer.asset", NativeImporterBlock);

        [Test]
        public void Fact_LfsPointerReplacedByRealPrefab_IsNeverMissing()
        {
            var path = StubFolder + "/PointerThenReal.prefab";
            var guid = NewGuid();
            var realBody = PrefabBody();
            WriteToDisk(path, LfsPointer, guid, PrefabImporterBlock);

            LogAssert.ignoreFailingMessages = true;
            try
            {
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                Assert.AreNotEqual(AssetExistence.Missing, MissingAssetGuid.Classify(guid), "ポインタの状態。");

                WriteToDisk(path, realBody, guid, PrefabImporterBlock);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                Assert.AreEqual(AssetExistence.Exists, MissingAssetGuid.Classify(guid), "実体が来た後。");
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
            }
        }

        // ---------------------------------------------------------------------------------
        // 仕様: 未インポート / 取り込み待ち（実測を踏まえた契約）
        // ---------------------------------------------------------------------------------

        private string ImportedThenDeletedAndRefreshed(string fileName, out string path)
        {
            path = StubFolder + "/" + fileName;
            var guid = NewGuid();
            WriteToDisk(path, "hello", guid, TextImporterBlock);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            DeleteFromDisk(path);
            AssetDatabase.Refresh();
            return guid;
        }

        [Test]
        public void Contract_NeverImportedAssetOnDisk_IsMissingUntilRefreshIsCalledByTheCaller()
        {
            // 一度もインポートされていない GUID はパスが引けず、ディスクにファイルがあっても Missing になる。
            // 検出は Refresh を経由しないとできない契約なので、呼び出し側（メニュー）が先に Refresh する。
            var path = StubFolder + "/Unimported.txt";
            var guid = NewGuid();
            WriteToDisk(path, "hello", guid, TextImporterBlock);
            _settings.CreateOrMoveEntry(guid, _group);

            Assert.AreEqual(AssetExistence.Missing, MissingAssetGuid.Classify(guid), "Refresh 前は存在しないものと区別できない。");

            AssetDatabase.Refresh();

            Assert.AreEqual(AssetExistence.Exists, MissingAssetGuid.Classify(guid), "Refresh の後は実在になる。");
            Assert.IsEmpty(MissingAssetEntryFinder.Find(_settings));
        }

        [Test]
        public void Classify_RewrittenWithSameGuidWithoutRefresh_IsPendingImport()
        {
            var guid = ImportedThenDeletedAndRefreshed("Pending.txt", out var path);
            Assert.AreEqual(AssetExistence.Missing, MissingAssetGuid.Classify(guid), "前提: 削除して Refresh した後は Missing。");

            WriteToDisk(path, "hello", guid, TextImporterBlock);

            Assert.AreEqual(AssetExistence.PendingImport, MissingAssetGuid.Classify(guid));
            Assert.IsFalse(MissingAssetGuid.IsMissing(guid));

            AssetDatabase.Refresh();
            Assert.AreEqual(AssetExistence.Exists, MissingAssetGuid.Classify(guid));
        }

        [Test]
        public void Classify_FileOnDiskButMetaHasDifferentGuid_IsMissing()
        {
            var guid = ImportedThenDeletedAndRefreshed("OtherMeta.txt", out var path);

            WriteToDisk(path, "hello", NewGuid(), TextImporterBlock);

            Assert.AreEqual(AssetExistence.Missing, MissingAssetGuid.Classify(guid), "別 GUID で作り直された。取り込み待ちではない。");
        }

        [Test]
        public void Classify_FileOnDiskWithoutMeta_IsMissing()
        {
            var guid = ImportedThenDeletedAndRefreshed("NoMeta.txt", out var path);

            WriteToDisk(path, "hello", guid, TextImporterBlock);
            File.Delete(Path.GetFullPath(path) + ".meta");

            Assert.AreEqual(AssetExistence.Missing, MissingAssetGuid.Classify(guid));
        }

        [Test]
        public void Finder_PendingImportEntry_IsNotReturnedAndIsCounted()
        {
            var guid = ImportedThenDeletedAndRefreshed("FinderPending.txt", out var path);
            _settings.CreateOrMoveEntry(guid, _group).SetAddress("Pending");
            WriteToDisk(path, "hello", guid, TextImporterBlock);

            var scan = MissingAssetEntryFinder.Scan(_settings);

            Assert.IsEmpty(scan.Missing);
            Assert.AreEqual(1, scan.PendingImportCount);
            Assert.IsEmpty(MissingAssetEntryFinder.Find(_settings));
        }

        [Test]
        public void Execute_OnlyPendingImportEntries_ReturnsNothingToRemove_WithPendingImportCount()
        {
            var guid = ImportedThenDeletedAndRefreshed("ServicePending.txt", out var path);
            _settings.CreateOrMoveEntry(guid, _group).SetAddress("Pending");
            WriteToDisk(path, "hello", guid, TextImporterBlock);

            var plan = MissingAssetEntryRepairService.Plan(_settings, UnresolvedPackageCheck.Succeeded(new string[0]));
            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.AreEqual(MissingAssetRepairOutcome.NothingToRemove, result.Outcome);
            Assert.AreEqual(1, result.PendingImportCount);
            Assert.IsNotNull(_settings.FindAssetEntry(guid));
        }

        [Test]
        public void Execute_AssetBecomesPendingImportAfterPlan_IsKeptAsSkipped()
        {
            var guid = ImportedThenDeletedAndRefreshed("ConfirmPending.txt", out var path);
            _settings.CreateOrMoveEntry(guid, _group).SetAddress("Pending");
            var plan = MissingAssetEntryRepairService.Plan(_settings, UnresolvedPackageCheck.Succeeded(new string[0]));

            WriteToDisk(path, "hello", guid, TextImporterBlock);
            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.IsEmpty(result.Removed);
            Assert.IsEmpty(result.SkippedRestored);
            Assert.AreEqual(new[] { guid }, result.SkippedPendingImport.Select(e => e.Guid).ToArray());
            Assert.AreEqual(MissingAssetRepairOutcome.AllKeptBeforeRemoval, result.Outcome);
            Assert.IsNotNull(_settings.FindAssetEntry(guid), "取り込み待ちのエントリは削除しない。");
        }

        [Test]
        public void Execute_CarriesUnresolvedPackagesIntoTheResult()
        {
            var plan = MissingAssetEntryRepairService.Plan(_settings, UnresolvedPackageCheck.Succeeded(new[] { "com.example.not-installed" }));
            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.IsTrue(result.PackageCheck.Checked);
            Assert.AreEqual(new[] { "com.example.not-installed" }, result.PackageCheck.Names.ToArray());
        }

        [Test]
        public void Restore_PendingImportEntry_IsSkippedWithADifferentMessage_WithoutCreatingTheEntry()
        {
            var guid = ImportedThenDeletedAndRefreshed("RestorePending.txt", out var path);
            WriteToDisk(path, "hello", guid, TextImporterBlock);
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(new SnapshotEntry { Guid = guid, Address = "Pending", GroupName = _group.Name, Labels = new List<string>() });

            var issues = AddressTellerSnapshotService.Restore(snapshot, _settings);

            Assert.AreEqual(1, issues.Count);
            StringAssert.Contains("not imported yet", issues[0]);
            StringAssert.Contains(guid, issues[0]);
            StringAssert.DoesNotContain("no longer exists", issues[0]);
            Assert.IsNull(_settings.FindAssetEntry(guid), "取り込み待ちの GUID に対して CreateOrMoveEntry しない。");
        }

        [Test]
        public void DuplicateAddress_PendingImportCounterpart_DoesNotSayNoLongerExists()
        {
            var guid = ImportedThenDeletedAndRefreshed("DupPending.txt", out var path);
            WriteToDisk(path, "hello", guid, TextImporterBlock);
            var other = NewGuid();
            var otherPath = StubFolder + "/DupOther.txt";
            WriteToDisk(otherPath, "x", other, TextImporterBlock);
            AssetDatabase.ImportAsset(otherPath, ImportAssetOptions.ForceSynchronousImport);
            var pairs = new[]
            {
                new KeyValuePair<string, string>(guid, "Same"),
                new KeyValuePair<string, string>(other, "Same"),
            };

            var message = DuplicateAddressDetector.Detect(pairs, new HashSet<string> { other }).Single().Message;

            StringAssert.Contains("not imported yet", message);
            StringAssert.DoesNotContain("no longer exists", message);
        }

        // ---------------------------------------------------------------------------------
        // メニュー側の Refresh（注入点。実際の Refresh は走らせない）
        // ---------------------------------------------------------------------------------

        [Test]
        public void MenuRun_CallsRefreshBeforeAnything_AndStopsWhenCompiling()
        {
            _settings.CreateOrMoveEntry(NewGuid(), _group).SetAddress("Gone");
            var refreshCount = 0;
            var confirmCount = 0;

            LogAssert.Expect(LogType.Warning, new Regex("scripts are compiling"));
            var removed = AddressTellerMissingEntryMenu.Run(
                _settings,
                (_, __) => { confirmCount++; return true; },
                () => refreshCount++,
                () => true,
                () => UnresolvedPackageCheck.Succeeded(new string[0]));

            Assert.AreEqual(1, refreshCount);
            Assert.AreEqual(0, confirmCount, "コンパイル中なら確認も出さない。");
            Assert.IsEmpty(removed);
        }

        [Test]
        public void MenuRun_CallsRefreshOnce_ThenRunsNormallyWhenNotCompiling()
        {
            var refreshCount = 0;

            var removed = AddressTellerMissingEntryMenu.Run(_settings, (_, __) => true, () => refreshCount++, () => false, () => UnresolvedPackageCheck.Succeeded(new string[0]));

            Assert.AreEqual(1, refreshCount);
            Assert.IsEmpty(removed);
        }

        [Test]
        public void UndoLastApply_CallsRefreshAndStopsWhenCompiling()
        {
            var refreshCount = 0;

            LogAssert.Expect(LogType.Warning, new Regex("scripts are compiling"));
            AddressTellerSnapshotMenu.UndoLastApply(_settings, () => refreshCount++, () => true);

            Assert.AreEqual(1, refreshCount);
        }

        // ---------------------------------------------------------------------------------
        // パッケージ未導入の警告
        // ---------------------------------------------------------------------------------

        [Test]
        public void UnresolvedPackageChecker_ReadsDependencyKeysOnly_AndReportsTheOnesNotResolved()
        {
            const string manifest = "{\n  \"dependencies\": {\n    \"com.a.one\": \"1.0.0\",\n    \"com.b.two\": \"file:../two\",\n" +
                                    "    \"com.c.three\": \"https://example.com/three.git#v1\"\n  },\n  \"scopedRegistries\": [ { \"name\": \"x\", \"scopes\": [\"com.d\"] } ]\n}";

            var check = UnresolvedPackageChecker.Check(manifest, new[] { "com.a.one", "com.unrelated" });

            Assert.IsTrue(check.Checked);
            Assert.IsNull(check.Error);
            Assert.AreEqual(new[] { "com.b.two", "com.c.three" }, check.Names.ToArray());
        }

        [Test]
        public void UnresolvedPackageChecker_UnreadableManifest_IsNotCheckedRatherThanEmpty()
        {
            // 読めなかったことを「未解決は無い」と取り違えないよう、Checked=false で区別する。
            foreach (var manifest in new[] { null, "", "{}", "{ \"dependencies\": { \"a\" 1 } }", "{ \"dependencies\": { \"a\": \"1\"" })
            {
                var check = UnresolvedPackageChecker.Check(manifest, new string[0]);

                Assert.IsFalse(check.Checked, manifest ?? "(null)");
                Assert.IsNotEmpty(check.Error);
                Assert.IsEmpty(check.Names);
            }
        }

        [Test]
        public void UnresolvedPackageChecker_EmptyDependencies_IsCheckedWithNoNames()
        {
            var check = UnresolvedPackageChecker.Check("{ \"dependencies\": { } }", new string[0]);

            Assert.IsTrue(check.Checked);
            Assert.IsEmpty(check.Names);
        }

        [Test]
        public void UnresolvedPackageChecker_Find_OnThisProject_IsChecked()
        {
            // 実環境では manifest も Package Manager も読めるので、照合できた結果になる。
            Assert.IsTrue(UnresolvedPackageChecker.Find().Checked);
        }

        [Test]
        public void Execute_CarriesAFailedPackageCheckIntoTheResult()
        {
            var plan = MissingAssetEntryRepairService.Plan(_settings, UnresolvedPackageCheck.Failed("boom"));
            var result = MissingAssetEntryRepairService.Execute(_settings, plan);

            Assert.IsFalse(result.PackageCheck.Checked);
            Assert.AreEqual("boom", result.PackageCheck.Error);
        }

        [Test]
        public void MenuRun_WhenThePackageCheckFails_LogsOnceAndStillRuns()
        {
            var guid = NewGuid();
            _settings.CreateOrMoveEntry(guid, _group).SetAddress("Gone");
            UnresolvedPackageCheck received = null;

            LogAssert.Expect(LogType.Warning, new Regex("Could not check for unresolved packages \\(boom\\)"));
            var removed = AddressTellerMissingEntryMenu.Run(
                _settings,
                (entries, check) => { received = check; return false; },
                null, null,
                () => UnresolvedPackageCheck.Failed("boom"));

            Assert.IsFalse(received.Checked, "確認関数には照合できなかった事実も渡る。");
            Assert.IsEmpty(removed);
        }


        // ---------------------------------------------------------------------------------
        // 読めない .meta / フォルダ / Packages の解決
        // ---------------------------------------------------------------------------------

        [Test]
        public void Classify_UnreadableMeta_FallsToPendingImportNotMissing()
        {
            // 実際のファイル権限は変えず、.meta の読み取りに失敗する状況を差し替えで再現する。
            var guid = ImportedThenDeletedAndRefreshed("Unreadable.txt", out var path);
            WriteToDisk(path, "hello", guid, TextImporterBlock);

            var original = MissingAssetGuid.ReadMetaLines;
            try
            {
                MissingAssetGuid.ReadMetaLines = _ => throw new UnauthorizedAccessException("injected");
                Assert.AreEqual(AssetExistence.PendingImport, MissingAssetGuid.Classify(guid), "読めないときは削除候補にしない。");

                MissingAssetGuid.ReadMetaLines = _ => throw new IOException("injected");
                Assert.AreEqual(AssetExistence.PendingImport, MissingAssetGuid.Classify(guid));
            }
            finally
            {
                MissingAssetGuid.ReadMetaLines = original;
            }
        }

        [Test]
        public void Restore_UnreadableMeta_DoesNotAbortTheLoop_AndSkipsAsNotImportedYet()
        {
            var guid = ImportedThenDeletedAndRefreshed("UnreadableRestore.txt", out var path);
            WriteToDisk(path, "hello", guid, TextImporterBlock);
            var okPath = StubFolder + "/Ok.txt";
            var okGuid = NewGuid();
            WriteToDisk(okPath, "ok", okGuid, TextImporterBlock);
            AssetDatabase.ImportAsset(okPath, ImportAssetOptions.ForceSynchronousImport);
            var snapshot = new AddressTellerSnapshot();
            snapshot.Entries.Add(new SnapshotEntry { Guid = guid, Address = "Unreadable", GroupName = _group.Name, Labels = new List<string>() });
            snapshot.Entries.Add(new SnapshotEntry { Guid = okGuid, Address = "Ok", GroupName = _group.Name, Labels = new List<string>() });

            var original = MissingAssetGuid.ReadMetaLines;
            IReadOnlyList<string> issues = null;
            try
            {
                MissingAssetGuid.ReadMetaLines = _ => throw new UnauthorizedAccessException("injected");
                Assert.DoesNotThrow(() => issues = AddressTellerSnapshotService.Restore(snapshot, _settings));
            }
            finally
            {
                MissingAssetGuid.ReadMetaLines = original;
            }

            Assert.AreEqual(1, issues.Count);
            StringAssert.Contains("not imported yet", issues[0]);
            Assert.IsNull(_settings.FindAssetEntry(guid));
            Assert.IsNotNull(_settings.FindAssetEntry(okGuid), "後続のエントリは復元される。");
        }

        [Test]
        public void Classify_FolderRecreatedWithSameGuidWithoutRefresh_IsPendingImport()
        {
            var folderPath = StubFolder + "/PendingFolder";
            var guid = NewGuid();
            var full = Path.GetFullPath(folderPath);
            const string folderMeta = "fileFormatVersion: 2\nguid: {0}\nfolderAsset: yes\nDefaultImporter:\n  externalObjects: {{}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n";
            Directory.CreateDirectory(full);
            File.WriteAllText(full + ".meta", string.Format(folderMeta, guid));
            AssetDatabase.Refresh();
            Assert.AreEqual(AssetExistence.Exists, MissingAssetGuid.Classify(guid), "前提: フォルダがインポートされている。");

            Directory.Delete(full, true);
            File.Delete(full + ".meta");
            AssetDatabase.Refresh();
            Assert.AreEqual(AssetExistence.Missing, MissingAssetGuid.Classify(guid), "前提: 削除して Refresh した後は Missing。");

            Directory.CreateDirectory(full);
            File.WriteAllText(full + ".meta", string.Format(folderMeta, guid));

            Assert.AreEqual(AssetExistence.PendingImport, MissingAssetGuid.Classify(guid), "File.Exists だけだとフォルダを見落とす。");
        }

        [Test]
        public void ResolveFullPath_PackagesVirtualPath_ResolvesToAnExistingFile()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressTellerSnapshot).Assembly);
            Assert.IsNotNull(info, "前提: このパッケージの PackageInfo を取得できる。");

            var full = MissingAssetGuid.ResolveFullPath(info.assetPath + "/package.json");

            Assert.IsTrue(File.Exists(full), full);
        }

        // ---------------------------------------------------------------------------------
        // メニュー: 順序とログ
        // ---------------------------------------------------------------------------------

        [Test]
        public void MenuRun_FindsUnresolvedPackagesAfterRefresh_AndPassesThemToConfirm()
        {
            _settings.CreateOrMoveEntry(NewGuid(), _group).SetAddress("Gone");
            var order = new List<string>();
            UnresolvedPackageCheck received = null;

            AddressTellerMissingEntryMenu.Run(
                _settings,
                (entries, packages) => { order.Add("confirm"); received = packages; return false; },
                () => order.Add("refresh"),
                () => false,
                () => { order.Add("find"); return UnresolvedPackageCheck.Succeeded(new[] { "com.example.pkg" }); });

            Assert.AreEqual(new[] { "refresh", "find", "confirm" }, order.ToArray(), "パッケージの照合は Refresh の後。");
            Assert.AreEqual(new[] { "com.example.pkg" }, received.Names.ToArray());
        }

        [Test]
        public void MenuRun_LogsPendingImportKeptEntryWithItsOwnWording()
        {
            var guid = ImportedThenDeletedAndRefreshed("MenuPending.txt", out var path);
            _settings.CreateOrMoveEntry(guid, _group).SetAddress("Pending");

            LogAssert.Expect(LogType.Warning, new Regex("Kept entry because its asset is on disk but not imported yet: guid=" + guid));
            LogAssert.Expect(LogType.Log, new Regex("0 kept because the asset exists again, 1 kept because the asset is not imported yet"));
            AddressTellerMissingEntryMenu.Run(
                _settings,
                (_, __) =>
                {
                    WriteToDisk(path, "hello", guid, TextImporterBlock);
                    return true;
                },
                null, null, () => UnresolvedPackageCheck.Succeeded(new string[0]));
        }
    }
}
