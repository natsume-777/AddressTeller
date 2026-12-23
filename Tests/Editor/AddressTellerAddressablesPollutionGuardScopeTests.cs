using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 汚染ガード（<see cref="AddressTellerAddressablesPollutionGuard"/>）が、テスト後にスナップショットフォルダを掃除してよい範囲の判定。
    /// </summary>
    public class AddressTellerAddressablesPollutionGuardScopeTests
    {
        [Test]
        public void SnapshotFolderCleanupScope_AllowsOnlyAFolderBelowTheProjectRootOutsideTheReservedOnes()
        {
            var root = Path.Combine(Path.GetTempPath(), "SomeProject");
            string Under(params string[] parts) => Path.Combine(new[] { root }.Concat(parts).ToArray());

            // 既定の保存先は掃除の対象。
            Assert.IsTrue(AddressTellerAddressablesPollutionGuard.IsSafeToCleanSnapshotFolder(root, Under(AddressTellerSettings.DefaultSnapshotFolder)));
            Assert.IsTrue(AddressTellerAddressablesPollutionGuard.IsSafeToCleanSnapshotFolder(root, Under("Backups", "Snaps")));

            Assert.IsFalse(AddressTellerAddressablesPollutionGuard.IsSafeToCleanSnapshotFolder(root, root), "ルート自身");
            Assert.IsFalse(AddressTellerAddressablesPollutionGuard.IsSafeToCleanSnapshotFolder(root, Under(".")), "SnapshotFolder=\".\"");
            foreach (var reserved in new[] { "Assets", "Library", "Temp", "Logs", "ProjectSettings", "Packages", "UserSettings" })
            {
                Assert.IsFalse(AddressTellerAddressablesPollutionGuard.IsSafeToCleanSnapshotFolder(root, Under(reserved)), reserved);
                Assert.IsFalse(AddressTellerAddressablesPollutionGuard.IsSafeToCleanSnapshotFolder(root, Under(reserved, "Snaps")), reserved + "/Snaps");
            }
            Assert.IsFalse(AddressTellerAddressablesPollutionGuard.IsSafeToCleanSnapshotFolder(root, Path.Combine(Path.GetTempPath(), "Other")), "ルートの外");
            Assert.IsFalse(AddressTellerAddressablesPollutionGuard.IsSafeToCleanSnapshotFolder(root, root + "Sibling"), "名前が前方一致するだけの外");
        }

        // --- 比較用の正規化（m_currentHash のキャッシュだけを比較から除く） ---

        private const string FakeConfigFolder = "Assets/_AddressTellerTestTempPollutionGuardConfig";

        // Addressables 4.1.0 より前で実測した形（4.1.0 以降は m_currentHash 自体が出ない）。
        private const string ZeroHashJson =
            "{\"m_Name\":\"S\",\"m_currentHash\":{\"serializedVersion\":\"2\",\"Hash\":\"00000000000000000000000000000000\"},\"m_X\":1}";
        private const string ComputedHashJson =
            "{\"m_Name\":\"S\",\"m_currentHash\":{\"serializedVersion\":\"2\",\"Hash\":\"e954fa8adbc84988d9bffeeafba7174e\"},\"m_X\":1}";

        private AddressableAssetSettings _settings;

        [TearDown]
        public void TearDown()
        {
            if (_settings == null) return;
            foreach (var group in _settings.groups.Where(g => g != null).ToList())
                UnityEngine.Object.DestroyImmediate(group, true);
            UnityEngine.Object.DestroyImmediate(_settings, true);
            _settings = null;
        }

        private AddressableAssetSettings NewSettings()
        {
            _settings = AddressTellerTestSettingsFactory.CreateInMemory(FakeConfigFolder, "AddressTellerPollutionGuardScopeTestSettings");
            return _settings;
        }

        private static string Normalized(UnityEngine.Object target)
            => AddressTellerAddressablesPollutionGuard.NormalizeForComparison(EditorJsonUtility.ToJson(target));

        [Test]
        public void NormalizeForComparison_ZeroAndComputedHash_BecomeEqual()
        {
            Assert.AreNotEqual(ZeroHashJson, ComputedHashJson);
            Assert.AreEqual(
                AddressTellerAddressablesPollutionGuard.NormalizeForComparison(ZeroHashJson),
                AddressTellerAddressablesPollutionGuard.NormalizeForComparison(ComputedHashJson));
        }

        [Test]
        public void NormalizeForComparison_HashDiffersWithOtherRealChange_StaysDifferent()
        {
            var changed = ComputedHashJson.Replace("\"m_X\":1", "\"m_X\":2");

            Assert.AreNotEqual(
                AddressTellerAddressablesPollutionGuard.NormalizeForComparison(ZeroHashJson),
                AddressTellerAddressablesPollutionGuard.NormalizeForComparison(changed));
        }

        [Test]
        public void NormalizeForComparison_NoHashField_ReturnsInputAsIs()
        {
            const string json = "{\"m_Name\":\"S\",\"m_X\":1}";

            Assert.AreEqual(json, AddressTellerAddressablesPollutionGuard.NormalizeForComparison(json));
        }

        [Test]
        public void NormalizeForComparison_UnexpectedHashShape_ReturnsInputAsIs()
        {
            // 値が 32 桁の 16 進でない、serializedVersion が違う、入れ子の形が違う、のいずれも書き換えない。
            var shapes = new[]
            {
                "{\"m_currentHash\":{\"serializedVersion\":\"2\",\"Hash\":\"not-a-hash\"}}",
                "{\"m_currentHash\":{\"serializedVersion\":\"3\",\"Hash\":\"e954fa8adbc84988d9bffeeafba7174e\"}}",
                "{\"m_currentHash\":\"e954fa8adbc84988d9bffeeafba7174e\"}",
                "{\"m_currentHash\":{\"Hash\":\"e954fa8adbc84988d9bffeeafba7174e\"}}",
            };
            foreach (var json in shapes)
                Assert.AreEqual(json, AddressTellerAddressablesPollutionGuard.NormalizeForComparison(json), json);
        }

        [Test]
        public void NormalizeForComparison_NullOrEmpty_ReturnsInputAsIs()
        {
            Assert.IsNull(AddressTellerAddressablesPollutionGuard.NormalizeForComparison(null));
            Assert.AreEqual(string.Empty, AddressTellerAddressablesPollutionGuard.NormalizeForComparison(string.Empty));
        }

        [Test]
        public void Settings_AfterSetDirtyAndReadingCurrentHash_NormalizedJsonIsEqual()
        {
            var settings = NewSettings();
            var before = Normalized(settings);

            EditorUtility.SetDirty(settings);
            _ = settings.currentHash; // 4.1.0 より前では、読むだけで m_currentHash のキャッシュが埋まる

            Assert.AreEqual(before, Normalized(settings));
        }

        [Test]
        public void Settings_AfterAddingLabel_NormalizedJsonDiffers()
        {
            var settings = NewSettings();
            var before = Normalized(settings);

            settings.AddLabel("pollution-guard-label", false);

            Assert.AreNotEqual(before, Normalized(settings));
        }

        [Test]
        public void Settings_AfterChangingProfileValue_NormalizedJsonDiffers()
        {
            var settings = NewSettings();
            settings.profileSettings.CreateValue("PollutionGuardVar", "a");
            var before = Normalized(settings);

            settings.profileSettings.SetValue(settings.activeProfileId, "PollutionGuardVar", "b");

            Assert.AreNotEqual(before, Normalized(settings));
        }

        [Test]
        public void Settings_AfterAddingAndRemovingGroup_NormalizedJsonDiffers()
        {
            var settings = NewSettings();
            var before = Normalized(settings);

            var group = settings.CreateGroup("PollutionGuardGroup", false, false, false, null);
            var added = Normalized(settings);
            Assert.AreNotEqual(before, added, "グループの追加");

            settings.RemoveGroup(group);
            Assert.AreNotEqual(added, Normalized(settings), "グループの削除");
        }

        [Test]
        public void Group_AfterAddingEntry_NormalizedJsonDiffers()
        {
            var settings = NewSettings();
            var group = settings.CreateGroup("PollutionGuardGroup", false, false, false, null);
            var before = Normalized(group);

            var entry = settings.CreateOrMoveEntry("guid-pollution-guard", group);
            var added = Normalized(group);
            Assert.AreNotEqual(before, added, "エントリの追加");

            group.RemoveAssetEntry(entry, false);
            Assert.AreNotEqual(added, Normalized(group), "エントリの削除");
        }
    }
}
