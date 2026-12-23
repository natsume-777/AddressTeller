using NUnit.Framework;
using System;
using System.IO;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// スナップショット削除の操作層（Plan / Execute）。ダイアログ・ウィンドウ・Addressables に依存しないので、
    /// 一時フォルダのファイルだけで確かめる（実プロジェクトのスナップショットフォルダには触れない）。
    /// </summary>
    public class SnapshotDeleteOperationTests
    {
        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "SnapshotDeleteOperationTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        }

        private string Write(string name, string content)
        {
            var path = Path.Combine(_folder, name);
            File.WriteAllText(path, content);
            return path;
        }

        private string WriteValidSnapshot(string name)
            => Write(name, new AddressTellerSnapshot { CapturedAtIso = "2026-01-01T00:00:00.0000000Z", Comment = "x" }.ToJson());

        [Test]
        public void Plan_OfAnExistingFile_IsReady_AndCarriesAFingerprintOfThePathAndContent()
        {
            var path = WriteValidSnapshot("AddressTellerSnapshot_A.json");

            var plan = SnapshotDeleteOperation.Plan(path);
            var again = SnapshotDeleteOperation.Plan(path);

            Assert.AreEqual(SnapshotDeletePlanState.Ready, plan.State);
            Assert.AreEqual(path, plan.Path);
            Assert.IsNotEmpty(plan.Fingerprint);
            Assert.AreEqual(plan.Fingerprint, again.Fingerprint, "同じ状態なら同じ指紋。");
            Assert.IsNull(plan.LoadError);
            Assert.IsNotNull(plan.Snapshot);
            Assert.IsFalse(plan.InsideAssets);
        }

        [Test]
        public void Plan_FingerprintChanges_WhenTheContentChanges_OrForAnotherPath()
        {
            var path = WriteValidSnapshot("AddressTellerSnapshot_A.json");
            var other = WriteValidSnapshot("AddressTellerSnapshot_B.json");
            var before = SnapshotDeleteOperation.Plan(path).Fingerprint;

            Assert.AreNotEqual(before, SnapshotDeleteOperation.Plan(other).Fingerprint, "同じ内容でも、パスが違えば別の Plan。");

            File.WriteAllText(path, File.ReadAllText(path) + "\n");
            Assert.AreNotEqual(before, SnapshotDeleteOperation.Plan(path).Fingerprint, "中身が変われば別の Plan。");
        }

        [Test]
        public void Plan_OfACorruptFile_IsStillReady_WithALoadError()
        {
            var path = Write("AddressTellerSnapshot_Bad.json", "{\"SchemaVersion\": 999, \"Entries\": []}");

            var plan = SnapshotDeleteOperation.Plan(path);

            Assert.AreEqual(SnapshotDeletePlanState.Ready, plan.State, "壊れたファイルも消せる。");
            Assert.IsNotEmpty(plan.LoadError);
            Assert.IsNull(plan.Snapshot);
            Assert.IsNotEmpty(plan.Fingerprint);
        }

        [Test]
        public void Plan_OfAMissingFile_IsNotFound_WithAnEmptyFingerprint()
        {
            var plan = SnapshotDeleteOperation.Plan(Path.Combine(_folder, "AddressTellerSnapshot_None.json"));

            Assert.AreEqual(SnapshotDeletePlanState.NotFound, plan.State);
            Assert.IsEmpty(plan.Fingerprint);
        }

        [Test]
        public void Execute_DeletesTheFile_CallsBeforeWriteOnceFirst_AndDoesNotTouchOtherFiles()
        {
            var path = WriteValidSnapshot("AddressTellerSnapshot_A.json");
            var other = WriteValidSnapshot("AddressTellerSnapshot_B.json");
            var plan = SnapshotDeleteOperation.Plan(path);
            var calls = 0;
            var existedAtCall = false;

            var result = SnapshotDeleteOperation.Execute(plan, () =>
            {
                calls++;
                existedAtCall = File.Exists(path);
            }, refreshAssetDatabase: false);

            Assert.AreEqual(SnapshotDeleteOutcome.Deleted, result.Outcome);
            Assert.AreEqual(1, calls);
            Assert.IsTrue(existedAtCall, "beforeWrite は削除の前に呼ぶ。");
            Assert.IsFalse(File.Exists(path));
            Assert.IsTrue(File.Exists(other));
            Assert.IsFalse(result.MetaDeleted);
        }

        [Test]
        public void Execute_WhenTheFileIsAlreadyGone_IsNotFound_WithoutCallingBeforeWrite()
        {
            var path = WriteValidSnapshot("AddressTellerSnapshot_A.json");
            var plan = SnapshotDeleteOperation.Plan(path);
            File.Delete(path);
            var calls = 0;

            var result = SnapshotDeleteOperation.Execute(plan, () => calls++, refreshAssetDatabase: false);

            Assert.AreEqual(SnapshotDeleteOutcome.NotFound, result.Outcome);
            Assert.AreEqual(0, calls);
        }

        [Test]
        public void Execute_OfAPlanThatIsNotReady_DeletesNothing()
        {
            var path = WriteValidSnapshot("AddressTellerSnapshot_A.json");
            var stopped = SnapshotDeletePlan.Stopped(SnapshotDeletePlanState.ReadFailed, path, "boom");
            var calls = 0;

            var result = SnapshotDeleteOperation.Execute(stopped, () => calls++, refreshAssetDatabase: false);

            Assert.AreEqual(SnapshotDeleteOutcome.PlanNotReady, result.Outcome);
            Assert.AreEqual(0, calls);
            Assert.IsTrue(File.Exists(path));
        }

        [Test]
        public void Execute_WhenTheFileCannotBeDeleted_ReturnsWriteFailedInsteadOfThrowing()
        {
            // 開いたままのファイルを消せないのは Windows の挙動。他の OS は消せてしまい、このテストの前提が成り立たないので、
            // 結果を見る前に理由つきで Ignore する。Windows で想定外に消せた場合は、下のアサーションで失敗させる（隠さない）。
            if (UnityEngine.Application.platform != UnityEngine.RuntimePlatform.WindowsEditor)
                Assert.Ignore("開いたままのファイルを消せないのは Windows の挙動。Windows 以外ではこのテストの前提（削除に失敗する状態）を作れない。");

            var path = WriteValidSnapshot("AddressTellerSnapshot_Locked.json");
            var plan = SnapshotDeleteOperation.Plan(path);

            // 読み取り専用では Windows 以外で消せてしまうので、開いたまま（共有なし）にして消せない状態を作る。
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                SnapshotDeleteResult result = null;
                try
                {
                    result = SnapshotDeleteOperation.Execute(plan, null, refreshAssetDatabase: false);
                }
                catch (Exception e)
                {
                    Assert.Fail($"例外を投げず、結果で返すこと: {e}");
                }

                Assert.AreEqual(SnapshotDeleteOutcome.WriteFailed, result.Outcome,
                    "Windows では、開いたままのファイルは消せず WriteFailed になる。Deleted なら前提が崩れている。");
                Assert.IsNotEmpty(result.Error);
                Assert.IsNotNull(result.Exception);
            }
        }
    }
}
