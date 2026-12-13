using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// Restore / Undo Last Apply / Clear All / Remove Unused Managed Labels / Remove Entries for Missing Assets の
    /// 対話フロー特性テストが共有する土台。確認ダイアログ・お知らせダイアログ・Clear の中止通知は
    /// <see cref="AddressTellerDialogs"/> と <see cref="AddressTellerMenu.s_notifyClearAborted"/> のシームを記録用に差し替え、
    /// 実モーダルを開かずに本文・ボタン名・タイトルと「どの順で何が呼ばれたか」（<see cref="Events"/>）を取れるようにする。
    /// 設定ファイルはテストごとに専用の一時ファイルへ切り替える（AddressTellerApplyFlowDialogTests と同じ理由。
    /// SnapshotFolder の書き換えを本番の設定に残さない）。スナップショットの保存先も一時フォルダにする。
    /// シームの差し替えは SetUp の最後で行い、TearDown で必ず元へ戻す。
    /// </summary>
    public abstract class AddressTellerOperationDialogFixture : LabelLedgerIsolatedFixture
    {
        protected const string TestParentFolder = "Assets/_AddressTellerTestTemp";
        protected const string StubFolder = TestParentFolder + "/OperationDialog";

        // ConfigFolder は評価対象から除外されるため、テストアセット配下と衝突しない別パス（実在しなくてよい）にする。
        private const string FakeConfigFolder = "Assets/_AddressTellerTestTempOperationDialogConfig";

        protected const string StubGroupName = "StubGroup";
        protected const string OtherGroupName = "OtherGroup";

        // Clear All の中止通知・確認ダイアログが出すタイトル（実運用の値）。
        protected const string ClearTitle = "AddressTeller - Clear All Addresses & Labels";

        // ImportAsset で取り込める最小のテキストアセット用 .meta の importer ブロック。
        private const string TextImporterBlock =
            "TextScriptImporter:\n  externalObjects: {}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n";

        /// <summary>確認ダイアログ（2択）への呼び出しの記録。</summary>
        public sealed class DialogCall
        {
            public string Title;
            public string Message;
            public string Ok;
            public string Cancel;
        }

        /// <summary>お知らせダイアログ（OK のみ）への呼び出しの記録。</summary>
        public sealed class NoticeCall
        {
            public string Title;
            public string Message;
        }

        /// <summary>所有グループ（StubGroup）を宣言するだけのルール。評価対象には一致しない（ownedGroups を作るためだけに使う）。</summary>
        protected sealed class OwnStubGroupRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group(StubGroupName)
                    .Where(ctx => false)
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>Configure() が例外を投げるルール（ルール構成エラーの経路を作る）。</summary>
        protected sealed class ThrowingConfigureRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules) => throw new InvalidOperationException("boom");
        }

        protected AddressableAssetSettings Settings;
        protected AddressableAssetGroup StubGroup;
        protected AddressableAssetGroup OtherGroup;

        /// <summary>スナップショットの保存先（SnapshotFolder に設定する一時フォルダ）。</summary>
        protected string SnapshotRoot;

        /// <summary>確認ダイアログへの呼び出しを順に記録する。</summary>
        protected readonly List<DialogCall> ConfirmCalls = new();

        /// <summary>お知らせダイアログへの呼び出しを順に記録する。</summary>
        protected readonly List<NoticeCall> NoticeCalls = new();

        /// <summary>Clear All の中止通知（<see cref="AddressTellerMenu.s_notifyClearAborted"/>）のメッセージを順に記録する。</summary>
        protected readonly List<string> ClearAbortNotices = new();

        /// <summary>
        /// 呼び出し順の記録。"confirm" / "notice" / "clearNotice" はダイアログ、"refresh" は <see cref="RefreshProbe"/>。
        /// </summary>
        protected readonly List<string> Events = new();

        /// <summary>確認ダイアログの選択（true = ok 側）。既定は false（Cancel。何も書かない）。</summary>
        protected bool ConfirmAnswer;

        /// <summary>
        /// true の間、ダイアログが出た瞬間に Console へ "[Test] ..." のログを1行出す。ダイアログと Console ログの
        /// 前後関係（確認の前に全件をログへ出す、など）を LogAssert.Expect の順序で固定したいテストだけが使う。
        /// </summary>
        protected bool LogDialogEvents;

        /// <summary>Refresh の注入点として渡す処理。呼ばれたら "refresh" を記録する。</summary>
        protected Action RefreshProbe => () => Events.Add("refresh");

        private string _originalSettingsOverride;
        private string _settingsFilePath;

        private Func<string, string, string, string, bool> _originalConfirm;
        private Action<string, string> _originalNotify;
        private Action<string> _originalNotifyClearAborted;

        private readonly List<string> _writtenPaths = new();

        /// <summary>派生クラスが SetUp の最後（シーム差し替えの直前）に行う追加準備。</summary>
        protected virtual void OnSetUp() { }

        [SetUp]
        public void SetUpOperationDialogFixture()
        {
            // シームの元の値は、ディレクトリ作成など失敗しうる準備より前に退避する（途中で失敗しても TearDown が元へ戻せるように）。
            _originalConfirm = AddressTellerDialogs.s_confirm;
            _originalNotify = AddressTellerDialogs.s_notify;
            _originalNotifyClearAborted = AddressTellerMenu.s_notifyClearAborted;

            // AddressTellerAddressablesPollutionGuard が切り替え済みの設定ファイルの上書きを退避してから、
            // このテスト専用の一時ファイルへ切り替える。必ず元の値へ戻す（null と決め打ちしない）。
            _originalSettingsOverride = AddressTellerSettingsAsset.FilePathOverride;
            _settingsFilePath = Path.Combine(Path.GetTempPath(), $"AddressTellerOperationDialogTests_{System.Guid.NewGuid():N}.json");
            AddressTellerSettingsAsset.FilePathOverride = _settingsFilePath;
            AddressTellerSettingsAsset.ResetInMemoryState();

            SnapshotRoot = Path.Combine(Path.GetTempPath(), "AddressTellerOperationDialogTests_" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(SnapshotRoot);
            AddressTellerSettings.SnapshotFolder = SnapshotRoot;

            ConfirmCalls.Clear();
            NoticeCalls.Clear();
            ClearAbortNotices.Clear();
            Events.Clear();
            _writtenPaths.Clear();
            ConfirmAnswer = false;
            LogDialogEvents = false;

            Settings = AddressTellerTestSettingsFactory.CreateInMemory(FakeConfigFolder, "AddressTellerOperationDialogTestSettings");
            StubGroup = Settings.CreateGroup(StubGroupName, false, false, false, null);
            OtherGroup = Settings.CreateGroup(OtherGroupName, false, false, false, null);

            if (!AssetDatabase.IsValidFolder(TestParentFolder))
                AssetDatabase.CreateFolder("Assets", "_AddressTellerTestTemp");
            if (!AssetDatabase.IsValidFolder(StubFolder))
                AssetDatabase.CreateFolder(TestParentFolder, "OperationDialog");

            OnSetUp();

            // シームの差し替えは SetUp の最後に行う（上の準備が途中で失敗しても、差し替えが残らないようにする）。
            AddressTellerDialogs.s_confirm = (title, message, ok, cancel) =>
            {
                Events.Add("confirm");
                ConfirmCalls.Add(new DialogCall { Title = title, Message = message, Ok = ok, Cancel = cancel });
                if (LogDialogEvents) Debug.Log("[Test] confirm dialog shown");
                return ConfirmAnswer;
            };
            AddressTellerDialogs.s_notify = (title, message) =>
            {
                Events.Add("notice");
                NoticeCalls.Add(new NoticeCall { Title = title, Message = message });
                if (LogDialogEvents) Debug.Log("[Test] notice dialog shown");
            };
            AddressTellerMenu.s_notifyClearAborted = message =>
            {
                Events.Add("clearNotice");
                ClearAbortNotices.Add(message);
                if (LogDialogEvents) Debug.Log("[Test] clear notice dialog shown");
            };
        }

        [TearDown]
        public void TearDownOperationDialogFixture()
        {
            AddressTellerDialogs.s_confirm = _originalConfirm;
            AddressTellerDialogs.s_notify = _originalNotify;
            AddressTellerMenu.s_notifyClearAborted = _originalNotifyClearAborted;

            // 設定値はこのテスト専用の一時ファイルにだけ書いてあるため、値を戻す代わりにファイルごと捨てる。
            AddressTellerSettingsAsset.FilePathOverride = _originalSettingsOverride;
            AddressTellerSettingsAsset.ResetInMemoryState();
            if (_settingsFilePath != null && File.Exists(_settingsFilePath))
                File.Delete(_settingsFilePath);

            // 未インポートのまま置いたファイルは、AssetDatabase.DeleteAsset では消えない。先にディスクから消す。
            foreach (var path in _writtenPaths)
            {
                var full = Path.GetFullPath(path);
                if (File.Exists(full)) File.Delete(full);
                if (File.Exists(full + ".meta")) File.Delete(full + ".meta");
            }

            // 他のテストが同じ親を使うため親ごとは消さず、自分のサブフォルダだけを消す。
            // 親が空になっていれば親も消す（テスト後に Assets 直下へ残さない）。
            AssetDatabase.DeleteAsset(StubFolder);
            if (_writtenPaths.Count > 0)
            {
                var folderOnDisk = Path.GetFullPath(StubFolder);
                if (Directory.Exists(folderOnDisk)) Directory.Delete(folderOnDisk, true);
                if (File.Exists(folderOnDisk + ".meta")) File.Delete(folderOnDisk + ".meta");
                AssetDatabase.Refresh();
            }
            if (AssetDatabase.IsValidFolder(TestParentFolder)
                && AssetDatabase.FindAssets(string.Empty, new[] { TestParentFolder }).Length == 0)
                AssetDatabase.DeleteAsset(TestParentFolder);

            DestroySettings(Settings);

            if (Directory.Exists(SnapshotRoot))
                Directory.Delete(SnapshotRoot, true);
        }

        private static void DestroySettings(AddressableAssetSettings settings)
        {
            if (settings == null) return;

            foreach (var group in settings.groups.Where(g => g != null).ToList())
                UnityEngine.Object.DestroyImmediate(group, true);

            UnityEngine.Object.DestroyImmediate(settings, true);
        }

        // ---------------------------------------------------------------------------------
        // アセット・エントリの用意
        // ---------------------------------------------------------------------------------

        /// <summary>StubFolder 配下に空のプレハブを作り、そのパスを返す（インポート済みの実在アセット）。</summary>
        protected string CreatePrefab(string fileName)
        {
            var path = StubFolder + "/" + fileName;
            var go = new GameObject(Path.GetFileNameWithoutExtension(fileName));
            try
            {
                PrefabUtility.SaveAsPrefabAsset(go, path);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }

            return path;
        }

        protected static string GuidOf(string assetPath) => AssetDatabase.AssetPathToGUID(assetPath);

        /// <summary>32 桁の固定 GUID（アセットとしては存在しない）。n を 16 進 2 桁で埋めるので、n が同じ桁数なら Ordinal 順と数値順が一致する。</summary>
        protected static string FakeGuid(int n) => n.ToString("x2").PadLeft(32, '0');

        protected AddressableAssetEntry AddEntry(string guid, AddressableAssetGroup group, string address, params string[] labels)
        {
            var entry = Settings.CreateOrMoveEntry(guid, group);
            entry.SetAddress(address);
            foreach (var label in labels)
                entry.SetLabel(label, true);
            return entry;
        }

        /// <summary>
        /// 「ファイルと .meta はディスクにあるが、AssetDatabase に反映されていない」取り込み待ちのアセットの GUID を返す
        /// （一度取り込んでから消して Refresh し、同じ GUID の .meta ごと書き戻す。Refresh は呼ばない）。
        /// </summary>
        protected string CreatePendingImportGuid(string fileName)
        {
            var path = StubFolder + "/" + fileName;
            var guid = System.Guid.NewGuid().ToString("N");
            WriteToDisk(path, guid);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

            var full = Path.GetFullPath(path);
            File.Delete(full);
            File.Delete(full + ".meta");
            AssetDatabase.Refresh();

            WriteToDisk(path, guid);
            return guid;
        }

        /// <summary>ファイルと、指定の GUID の .meta をディスクへ書く（取り込まない）。TearDown が後片付けする。</summary>
        protected void WriteToDisk(string path, string guid)
        {
            var full = Path.GetFullPath(path);
            File.WriteAllText(full + ".meta", $"fileFormatVersion: 2\nguid: {guid}\n{TextImporterBlock}");
            File.WriteAllText(full, "hello");
            if (!_writtenPaths.Contains(path)) _writtenPaths.Add(path);
        }

        // ---------------------------------------------------------------------------------
        // スナップショットファイル
        // ---------------------------------------------------------------------------------

        /// <summary>現在の Settings の状態をスナップショットとして取る（ファイルには書かない）。</summary>
        protected AddressTellerSnapshot Capture() => AddressTellerSnapshotService.Capture(Settings);

        protected static SnapshotEntry SnapEntry(string guid, string address, string groupName, params string[] labels)
            => new SnapshotEntry { Guid = guid, Address = address, GroupName = groupName, Labels = labels.ToList() };

        /// <summary>スナップショットを SnapshotRoot 直下へ書き、そのファイルの情報（Snapshot Manager が持つ形）を返す。</summary>
        internal SnapshotFileInfo WriteSnapshotFile(AddressTellerSnapshot snapshot, string fileName)
        {
            var path = Path.Combine(SnapshotRoot, fileName);
            File.WriteAllText(path, snapshot.ToJson());
            return new SnapshotFileInfo { Path = path, FileName = fileName };
        }

        /// <summary>スナップショットを SnapshotRoot/Auto へ書き（Undo Last Apply が探す場所）、そのパスを返す。</summary>
        protected string WriteAutoSnapshotFile(AddressTellerSnapshot snapshot)
        {
            var folder = AddressTellerAutoSnapshotService.GetAutoSnapshotFolder();
            var path = SnapshotFileHelper.ResolveUniquePath(folder, DateTime.Now);
            File.WriteAllText(path, snapshot.ToJson());
            return path;
        }

        protected string[] FilesIn(string subFolder)
        {
            var folder = Path.Combine(SnapshotRoot, subFolder);
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : Array.Empty<string>();
        }

        // ---------------------------------------------------------------------------------
        // 検証ヘルパー
        // ---------------------------------------------------------------------------------

        protected void AssertSingleConfirm(string title, string message, string ok, string cancel)
        {
            Assert.AreEqual(1, ConfirmCalls.Count, "確認ダイアログはちょうど1回出るべき。");
            var call = ConfirmCalls[0];
            Assert.AreEqual(title, call.Title);
            Assert.AreEqual(message, call.Message);
            Assert.AreEqual(ok, call.Ok);
            Assert.AreEqual(cancel, call.Cancel);
        }

        protected void AssertNoDialogs()
        {
            Assert.AreEqual(0, ConfirmCalls.Count, "確認ダイアログは出ないはず。");
            Assert.AreEqual(0, NoticeCalls.Count, "お知らせダイアログは出ないはず。");
            Assert.AreEqual(0, ClearAbortNotices.Count, "Clear の中止通知は出ないはず。");
        }
    }
}
