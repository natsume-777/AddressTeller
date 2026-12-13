using System.IO;
using System.Linq;
using NUnit.Framework;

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
    }
}
