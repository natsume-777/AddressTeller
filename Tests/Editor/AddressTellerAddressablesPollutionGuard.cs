using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// EditMode テストの実行中、本番の Addressables 設定
    /// （AddressableAssetSettings.asset / AddressableAssetGroupSortSettings.asset / 各グループ .asset の
    /// entries を含む）および ProjectSettings/AddressTellerSettings.json が変更されていないかを
    /// アセンブリ全体で監視する安全網であり、あわせてテストアセンブリの実行中は AddressTellerPostprocessor
    /// （Auto-apply on import）を無効化する。
    /// テストが Assets/ 配下に実アセットを作成する際（AssetDatabase.CreateAsset / PrefabUtility 等）、
    /// そのインポートで本番の AddressTellerPostprocessor が発火し、本番の管理グループに対して
    /// ApplyAll（CleanupStaleEntries 等）が走ってしまうことを防ぐ。
    /// テストアセンブリ内のどこかで isPersisted: true な AddressableAssetSettings.Create を
    /// 呼んでしまった場合などに、本番設定への副作用（sortOrder への余分な GUID 追加、
    /// m_GroupAssets への {fileID: 0} 残骸、グループ内 entries の増減、
    /// ProjectSettings/AddressTellerSettings.json への意図しない書き込み等）を検出する。
    /// </summary>
    [SetUpFixture]
    public sealed class AddressTellerAddressablesPollutionGuard
    {
        private string _settingsJsonBefore;
        private string _sortSettingsJsonBefore;
        private readonly Dictionary<AddressableAssetGroup, string> _groupJsonBefore = new();

        private string _addressTellerSettingsPath;
        private byte[] _addressTellerSettingsBytesBefore;
        private string _addressTellerSettingsTempOverridePath;

        // ProjectSettings/AddressTellerLabelLedger.json も設定ファイルと同じ扱い（Apply がラベルを書くたびに
        // 更新されるため、隔離しないと多くのテストが本番の台帳へ書いてしまう）。
        private string _labelLedgerPath;
        private byte[] _labelLedgerBytesBefore;
        private string _labelLedgerTempOverridePath;

        // 本番の設定が指すスナップショットフォルダ（既定ではプロジェクトルート直下の AddressTellerSnapshots/）。テストが本番のスナップショットフォルダへ
        // 書いていないことを、実行前後のファイル一覧の差（_watchedRoots）で確かめる。実行前から在るファイルは消さない。
        private string _productionSnapshotFolder;

        [OneTimeSetUp]
        public void CaptureBaselineAndDisablePostprocessor()
        {
            // AddressTellerPostprocessor.SuppressForTests はプロセスメモリ上だけで完結する static bool
            // であり、いかなる設定ファイルとも接続していない。このメソッドの最初の1行に置く（防御的措置）。
            AddressTellerPostprocessor.SuppressForTests = true;

            var settings = AddressableAssetSettingsDefaultObject.Settings;
            _settingsJsonBefore = settings != null ? EditorJsonUtility.ToJson(settings) : null;

            var sort = AddressableAssetGroupSortSettings.GetSettings();
            _sortSettingsJsonBefore = sort != null ? EditorJsonUtility.ToJson(sort) : null;

            _groupJsonBefore.Clear();
            if (settings != null)
            {
                foreach (var group in settings.groups)
                {
                    if (group == null) continue;
                    _groupJsonBefore[group] = EditorJsonUtility.ToJson(group);
                }
            }

            // 設定の読み替え（下の FilePathOverride）より前の、本番の設定が指す保存先を見る。設定が読めなければ既定の保存先へフォールバックする。
            try
            {
                _productionSnapshotFolder = AddressTellerSettings.GetSnapshotFolderAbsolutePath();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AddressTeller] 本番のスナップショットフォルダを設定から求められなかったため、既定の保存先を監視する: {ex.Message}");
                _productionSnapshotFolder = Path.GetFullPath(Path.Combine(
                    Path.GetDirectoryName(Application.dataPath), AddressTellerSettings.DefaultSnapshotFolder));
            }

            // 本番の AddressTeller 設定ファイルをバイト列として退避する（不在なら null）。
            _addressTellerSettingsPath = AddressTellerSettingsAsset.AbsoluteFilePath;
            _addressTellerSettingsBytesBefore = File.Exists(_addressTellerSettingsPath)
                ? File.ReadAllBytes(_addressTellerSettingsPath)
                : null;

            // テスト実行中は設定ファイルの読み書き先をテスト専用の一時ファイルへ切り替える。これにより、
            // 個々のテストが AddressTellerSettings.* の setter を正規の経路で呼んでも、本番の
            // ProjectSettings/AddressTellerSettings.json には一切触れない
            // （AddressTellerApplyFlow.s_notifyApplyAborted / AddressTellerPostprocessor.SuppressForTests と
            // 同じ「テスト用シーム」の考え方）。
            _addressTellerSettingsTempOverridePath = Path.Combine(
                Path.GetTempPath(), $"AddressTellerSettings_PollutionGuard_{Guid.NewGuid():N}.json");
            AddressTellerSettingsAsset.FilePathOverride = _addressTellerSettingsTempOverridePath;
            AddressTellerSettingsAsset.ResetInMemoryState();

            // ラベル台帳も同様に、本番のバイト列を退避してから一時ファイルへ切り替える。
            _labelLedgerPath = AddressTellerLabelLedger.AbsoluteFilePath;
            _labelLedgerBytesBefore = File.Exists(_labelLedgerPath)
                ? File.ReadAllBytes(_labelLedgerPath)
                : null;
            _labelLedgerTempOverridePath = Path.Combine(
                Path.GetTempPath(), $"AddressTellerLabelLedger_PollutionGuard_{Guid.NewGuid():N}.json");
            AddressTellerLabelLedger.FilePathOverride = _labelLedgerTempOverridePath;
            AddressTellerLabelLedger.ResetInMemoryState();

            // 実行中に増えたファイルを終了時に掃除するため、監視する場所の実行前の状態を記録する。
            // 設定ファイルと台帳は上の CheckAndRestoreFile が扱うので、ここでは除く。
            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            var handled = new[] { _addressTellerSettingsPath, _labelLedgerPath };
            _watchedRoots.Clear();
            // 既定の保存先（プロジェクトルート直下の AddressTellerSnapshots/）は掃除の対象になる。設定が指す保存先がプロジェクトルート自身、
            // 予約フォルダ、ルートの外のときは、増減の報告だけにする（IsSafeToCleanSnapshotFolder）。
            // 見る範囲は製品が書く場所だけ（再帰しない）: 直下と Auto/・Clear/ にある AddressTellerSnapshot_*.json とその .meta。
            // 保存先がルートや Assets や外部パスを指していても、関係のないファイルは列挙も削除もしない。
            var snapshotRoot = CaptureRoot(
                _productionSnapshotFolder,
                new[] { string.Empty, AddressTellerAutoSnapshotService.AutoFolderName, AddressTellerClearSnapshotService.ClearFolderName },
                new[] { SnapshotFileHelper.FilePrefix + "*.json", SnapshotFileHelper.FilePrefix + "*.json.meta" },
                trackDirs: true, handled);
            snapshotRoot.MayDelete = IsSafeToCleanSnapshotFolder(projectRoot, snapshotRoot.Dir);
            _watchedRoots.Add(snapshotRoot);
            _watchedRoots.Add(CaptureRoot(
                Path.Combine(projectRoot, "ProjectSettings"), new[] { string.Empty }, new[] { "AddressTeller*" }, trackDirs: false, handled));
            _watchedRoots.Add(CaptureRoot(
                Path.Combine(projectRoot, "Library", "AddressTeller"), new[] { string.Empty }, new[] { "*" }, trackDirs: true, handled));
        }

        // スナップショットフォルダとして掃除の対象にしてはならない、プロジェクトルート直下のフォルダ名。
        private static readonly string[] ReservedProjectFolders =
            { "Assets", "Library", "Temp", "Logs", "ProjectSettings", "Packages", "UserSettings" };

        /// <summary>
        /// スナップショットフォルダを掃除してよいか。プロジェクトルートの配下で（ルート自身は不可）、予約フォルダ
        /// （<see cref="ReservedProjectFolders"/>）とその配下のどれでもないときだけ true。設定しだいで保存先が
        /// ルート自身・Assets・外部の絶対パスになりうるため、この確認を通らない保存先では、増えたスナップショットファイルを報告するだけにする。
        /// </summary>
        internal static bool IsSafeToCleanSnapshotFolder(string projectRoot, string folder)
        {
            try
            {
                var root = Path.GetFullPath(projectRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var full = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var prefix = root + Path.DirectorySeparatorChar;
                if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false; // 外、またはルート自身
                var first = full.Substring(prefix.Length).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                return !ReservedProjectFolders.Contains(first, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>掃除の対象として監視する 1 か所の、実行前の状態。</summary>
        private sealed class WatchedRoot
        {
            public string Dir;
            /// <summary>Dir からの相対で見るフォルダ（空文字は Dir 自身）。サブフォルダは再帰せず、ここに挙げたものだけ。</summary>
            public string[] SubDirs;
            /// <summary>各フォルダで見るファイル名のパターン（再帰しない）。</summary>
            public string[] Patterns;
            /// <summary>実行前に無く、いま空になったフォルダを消すか（見ているフォルダだけが対象）。</summary>
            public bool TrackDirs;
            public string[] Excluded;
            public Dictionary<string, (long length, long ticks)> FilesBefore;
            public HashSet<string> DirsBefore;
            /// <summary>実行前の一覧を最後まで取れたか。取れていなければ「一覧に無い」を削除の根拠にしない。</summary>
            public bool BeforeComplete;
            /// <summary>この場所を掃除してよいか（範囲の確認。false なら増減を報告するだけ）。</summary>
            public bool MayDelete = true;
        }

        private readonly List<WatchedRoot> _watchedRoots = new();

        private static string NormalizePath(string path) => Path.GetFullPath(path);

        private static WatchedRoot CaptureRoot(string dir, string[] subDirs, string[] patterns, bool trackDirs, string[] excluded)
        {
            var root = new WatchedRoot
            {
                Dir = NormalizePath(dir),
                SubDirs = subDirs,
                Patterns = patterns,
                TrackDirs = trackDirs,
                Excluded = excluded.Select(NormalizePath).ToArray(),
            };
            root.BeforeComplete = ScanRoot(root, out root.FilesBefore, out root.DirsBefore);
            return root;
        }

        /// <summary>一覧を取る。最後まで取れたときだけ true（途中で例外が出たら false で、files / dirs は途中まで）。</summary>
        private static bool ScanRoot(
            WatchedRoot root, out Dictionary<string, (long length, long ticks)> files, out HashSet<string> dirs)
        {
            files = new Dictionary<string, (long length, long ticks)>(StringComparer.OrdinalIgnoreCase);
            dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var sub in root.SubDirs)
                {
                    var dir = sub.Length == 0 ? root.Dir : NormalizePath(Path.Combine(root.Dir, sub));
                    if (!Directory.Exists(dir)) continue;
                    // ジャンクション・シンボリックリンクのサブフォルダは辿らない。
                    if (sub.Length > 0 && (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;

                    if (root.TrackDirs) dirs.Add(dir);
                    foreach (var pattern in root.Patterns)
                    {
                        foreach (var file in Directory.GetFiles(dir, pattern, SearchOption.TopDirectoryOnly))
                        {
                            var full = NormalizePath(file);
                            if (root.Excluded.Any(e => string.Equals(e, full, StringComparison.OrdinalIgnoreCase))) continue;
                            var info = new FileInfo(full);
                            files[full] = (info.Length, info.LastWriteTimeUtc.Ticks);
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[AddressTeller] 掃除対象の一覧取得に失敗した ('{root.Dir}'): {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 実行前の一覧に無かったファイルだけを消し、実行前に無かった空フォルダも消す。実行前からあるファイルは、
        /// 中身が変わっていても消さず、変更として返す。「一覧に無い」ことを削除の根拠にするのは、実行前と終了時の
        /// 両方の一覧を最後まで取れ、かつ範囲の確認（<see cref="WatchedRoot.MayDelete"/>）を通った場所だけ。
        /// それ以外は、増えたファイルを <paramref name="notDeletedAdded"/> に載せるだけで消さない。
        /// </summary>
        private static void CleanupRoot(
            WatchedRoot root, List<string> deleted, List<string> notDeletedAdded, List<string> failed,
            List<string> removed, List<string> modified, List<string> scanIssues)
        {
            var afterComplete = ScanRoot(root, out var filesAfter, out var dirsAfter);
            if (!root.BeforeComplete) scanIssues.Add($"{root.Dir}（実行前の一覧）");
            if (!afterComplete) scanIssues.Add($"{root.Dir}（終了時の一覧）");
            var canDelete = root.BeforeComplete && afterComplete && root.MayDelete;

            // 両方の一覧が完全なときだけ、無くなったファイルを言える。
            if (root.BeforeComplete && afterComplete)
                removed.AddRange(root.FilesBefore.Keys.Where(k => !filesAfter.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal));

            foreach (var kvp in filesAfter.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (root.FilesBefore.TryGetValue(kvp.Key, out var before))
                {
                    if (before != kvp.Value) modified.Add(kvp.Key);
                    continue;
                }

                if (!canDelete)
                {
                    notDeletedAdded.Add(kvp.Key);
                    continue;
                }

                try
                {
                    File.Delete(kvp.Key);
                    deleted.Add(kvp.Key);
                }
                catch (Exception ex)
                {
                    failed.Add($"{kvp.Key} ({ex.Message})");
                }
            }

            // 深いフォルダから順に、実行前に無く、いま空のものを消す。
            if (!canDelete) return;
            foreach (var dir in dirsAfter.Where(d => !root.DirsBefore.Contains(d)).OrderByDescending(d => d.Length))
            {
                try
                {
                    if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch (Exception ex)
                {
                    failed.Add($"{dir} ({ex.Message})");
                }
            }
        }

        [OneTimeTearDown]
        public void RestorePostprocessorAndAssertNoPollution()
        {
            AddressTellerPostprocessor.SuppressForTests = false;

            // テスト専用の一時ファイルを片付け、パスを本番へ戻してメモリを読み直させる。
            try
            {
                if (File.Exists(_addressTellerSettingsTempOverridePath))
                    File.Delete(_addressTellerSettingsTempOverridePath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AddressTeller] テスト用の設定ファイル一時パスの削除に失敗した " +
                    $"('{_addressTellerSettingsTempOverridePath}'): {ex.Message}");
            }

            AddressTellerSettingsAsset.FilePathOverride = null;
            AddressTellerSettingsAsset.ResetInMemoryState();

            try
            {
                if (File.Exists(_labelLedgerTempOverridePath))
                    File.Delete(_labelLedgerTempOverridePath);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AddressTeller] テスト用のラベル台帳一時パスの削除に失敗した " +
                    $"('{_labelLedgerTempOverridePath}'): {ex.Message}");
            }

            AddressTellerLabelLedger.FilePathOverride = null;
            AddressTellerLabelLedger.ResetInMemoryState();

            var settingsPolluted = CheckAndRestore(
                AddressableAssetSettingsDefaultObject.Settings,
                _settingsJsonBefore,
                "AddressableAssetSettings.asset");

            var sortSettingsPolluted = CheckAndRestore(
                AddressableAssetGroupSortSettings.GetSettings(),
                _sortSettingsJsonBefore,
                "AddressableAssetGroupSortSettings.asset");

            var groupsPolluted = false;
            foreach (var kvp in _groupJsonBefore)
            {
                var group = kvp.Key;
                if (group == null)
                {
                    // UnityEngine.Object の == null はオーバーロードされており、破棄済み(Destroyed)の
                    // オブジェクトも null 相当になる。JSON 復元では元に戻せないため、検出のみ行う。
                    Debug.LogError("[AddressTeller] EditMode テストの実行中に本番の Addressables グループの1つが破棄された。" +
                        "復元できないため、原因となったテストクラスを確認し、本番 .asset の状態を目視確認すること。");
                    groupsPolluted = true;
                    continue;
                }

                if (CheckAndRestore(group, kvp.Value, $"group '{group.Name}' ({AssetDatabase.GetAssetPath(group)})"))
                    groupsPolluted = true;
            }

            var addressTellerSettingsPolluted = CheckAndRestoreAddressTellerSettingsFile();
            var labelLedgerPolluted = CheckAndRestoreFile(
                _labelLedgerPath, _labelLedgerBytesBefore, "ProjectSettings/AddressTellerLabelLedger.json");

            var addressablesPolluted = settingsPolluted || sortSettingsPolluted || groupsPolluted;

            // 実行中に増えたファイル（スナップショットフォルダ、ProjectSettings の AddressTeller のファイル、
            // Library/AddressTeller）を消す。消したことは下の失敗メッセージに載せる（汚すテストが直されずに残らないよう、失敗にもする）。
            // 実行前に無くなったファイルと、中身が変わったファイルは、復元せず報告するだけ。
            var deletedFiles = new List<string>();
            var notDeletedAdded = new List<string>();
            var failedDeletes = new List<string>();
            var removedFiles = new List<string>();
            var modifiedFiles = new List<string>();
            var scanIssues = new List<string>();
            foreach (var root in _watchedRoots)
                CleanupRoot(root, deletedFiles, notDeletedAdded, failedDeletes, removedFiles, modifiedFiles, scanIssues);
            var filesCleaned = deletedFiles.Count > 0 || notDeletedAdded.Count > 0 || failedDeletes.Count > 0
                || removedFiles.Count > 0 || modifiedFiles.Count > 0
                || scanIssues.Count > 0; // 一覧を取れなかった場所があると、汚染の検出が不完全なので失敗にする。

            if (addressablesPolluted || addressTellerSettingsPolluted || labelLedgerPolluted || filesCleaned)
            {
                var causes = new List<string>();
                if (addressablesPolluted)
                {
                    causes.Add("本番 Addressables 設定（AddressableAssetSettings.asset / " +
                        "AddressableAssetGroupSortSettings.asset / グループ .asset の entries を含む）");
                }
                if (addressTellerSettingsPolluted)
                {
                    causes.Add("ProjectSettings/AddressTellerSettings.json の内容");
                }
                if (labelLedgerPolluted)
                {
                    causes.Add("ProjectSettings/AddressTellerLabelLedger.json の内容");
                }

                if (filesCleaned)
                {
                    causes.Add("本番のスナップショットフォルダ（" + _productionSnapshotFolder + "）・ProjectSettings の AddressTeller のファイル・Library/AddressTeller のファイル");
                }

                var message = "EditMode テストが" + string.Join(" または ", causes) + "を変更した。" +
                    "原因となったテストクラスを確認する必要がある。";

                if (addressablesPolluted)
                {
                    message += " 本番 Addressables 設定はベースラインへ復元済み。" +
                        "isPersisted: true で AddressableAssetSettings.Create を呼んでいるテストクラスや、" +
                        "本番設定に対して ApplyAll 等を呼んでいるテストクラスがないか確認せよ。";
                }
                if (addressTellerSettingsPolluted)
                {
                    message += " ProjectSettings/AddressTellerSettings.json はベースラインへ復元済み。" +
                        "AddressTellerSettingsAsset.FilePathOverride を切り替えずに本番パスへ直接書き込んでいる" +
                        "テストクラスがないか確認せよ。";
                }
                if (labelLedgerPolluted)
                {
                    message += " ProjectSettings/AddressTellerLabelLedger.json はベースラインへ復元済み。" +
                        "AddressTellerLabelLedger.FilePathOverride を切り替えずに本番パスへ直接書き込んでいる" +
                        "テストクラスがないか確認せよ。";
                }

                if (filesCleaned)
                {
                    message += " AddressTellerSettings.SnapshotFolder を一時フォルダへ切り替えずにスナップショットを書く操作や、" +
                        "結果ファイルの置き場（LastOperationResultFile.s_pathOverride）を切り替えずに実行する操作を呼んでいる" +
                        "テストクラスがないか確認せよ。";
                }
                if (deletedFiles.Count > 0)
                    message += $" 実行中に増えた {deletedFiles.Count} 件のファイルを削除した: " + string.Join(", ", deletedFiles) + "。";
                if (notDeletedAdded.Count > 0)
                    message += $" 増えたが削除しなかった {notDeletedAdded.Count} 件（掃除の対象外、または実行前後の一覧を完全には取れなかった。手動で確認すること）: " + string.Join(", ", notDeletedAdded) + "。";
                if (failedDeletes.Count > 0)
                    message += $" 削除に失敗した {failedDeletes.Count} 件（手動で消すこと）: " + string.Join(", ", failedDeletes) + "。";
                if (removedFiles.Count > 0)
                    message += $" 実行前にあったが無くなったファイル {removedFiles.Count} 件（復元しない）: " + string.Join(", ", removedFiles) + "。";
                if (modifiedFiles.Count > 0)
                    message += $" 実行前からあったファイルのうち中身が変わったもの {modifiedFiles.Count} 件（消していない）: " + string.Join(", ", modifiedFiles) + "。";
                if (scanIssues.Count > 0)
                    message += " 一覧を完全に取れなかった場所（削除はしていない）: " + string.Join(", ", scanIssues) + "。";

                Assert.Fail(message);
            }
        }

        // Addressables 4.1.0 より前は、遅延計算のキャッシュ m_currentHash が設定アセットにシリアライズされる。
        // 0 の状態で始まると FindAssetEntry のような読み取りだけで計算値が入り、設定は何も変わっていないのに JSON が変わる。
        // これを汚染とみなすと、復元がディスク上の正しい値を 0 で上書きし、以後も毎回失敗する。
        // 4.1.0 以降はシリアライズされない。
        private static readonly Regex CurrentHashPattern = new(
            "(\"m_currentHash\":\\{\"serializedVersion\":\"2\",\"Hash\":\")[0-9a-f]{32}(\"\\})", RegexOptions.CultureInvariant);

        /// <summary>
        /// 比較用に、m_currentHash のハッシュ値だけを固定値へ置き換えた JSON を返す。項目が無い、または想定の形でない
        /// ときは入力をそのまま返す（検出が厳しい側に倒れる）。復元には正規化前の JSON を使うこと。
        /// </summary>
        internal static string NormalizeForComparison(string json)
        {
            if (string.IsNullOrEmpty(json))
                return json;
            return CurrentHashPattern.Replace(json, "${1}00000000000000000000000000000000${2}");
        }

        /// <summary>
        /// 対象オブジェクトをベースラインの JSON と比較する。差分があれば復元してログ警告を出し true を返す。
        /// 対象オブジェクトが null（Addressables 未構成環境）、またはベースライン未取得の場合は何もせず false を返す。
        /// 差分がない場合は対象オブジェクトに一切触れない。
        /// </summary>
        /// <remarks>
        /// この復元は best-effort であり、汚染を検出して報告することが本来の目的。
        /// <see cref="EditorJsonUtility.FromJsonOverwrite"/> はオブジェクト参照を含むフィールド
        /// （<c>m_GroupAssets</c> 等）まで完全に元の状態へ戻せるとは限らないため、
        /// Assert.Fail が出た場合は復元結果を過信せず、原因テストを特定したうえで
        /// 本番 .asset の状態を目視確認すること。
        /// </remarks>
        private static bool CheckAndRestore(UnityEngine.Object target, string jsonBefore, string assetLabel)
        {
            if (target == null || jsonBefore == null)
                return false;

            var jsonAfter = EditorJsonUtility.ToJson(target);
            if (jsonAfter == jsonBefore)
                return false;
            // 差がハッシュのキャッシュだけなら汚染ではない（NormalizeForComparison を参照）。
            if (NormalizeForComparison(jsonAfter) == NormalizeForComparison(jsonBefore))
                return false;

            Debug.LogWarning($"[AddressTeller] EditMode テストの実行により {assetLabel} が変更されたため、ベースラインに復元します。");

            EditorJsonUtility.FromJsonOverwrite(jsonBefore, target);
            EditorUtility.SetDirty(target);
            AssetDatabase.SaveAssets();

            return true;
        }

        /// <summary>
        /// 本番の ProjectSettings/AddressTellerSettings.json のバイト列（または不在という状態）を、
        /// ベースラインへそのまま退避・復元するだけの安全網。テスト実行中は
        /// <see cref="AddressTellerSettingsAsset.FilePathOverride"/> により本番パスへの読み書きは経路として
        /// 発生しないはずなので、ここで差分が見つかること自体が「そのシームを経由せず本番パスへ直接
        /// 触れたテストがある」ことを意味する。JSON 化に伴い、値の往復シリアライズによる比較・復元は
        /// 不要になった——ファイルの中身（またはファイルが元々存在しなかったという事実）をそのまま
        /// バイト列で退避し、差分があればそのまま書き戻す（削除されていた場合は削除された状態へ戻す）。
        /// </summary>
        /// <returns>ベースラインとバイト列が一致しなかった場合 true。</returns>
        private bool CheckAndRestoreAddressTellerSettingsFile()
            => CheckAndRestoreFile(_addressTellerSettingsPath, _addressTellerSettingsBytesBefore, "ProjectSettings/AddressTellerSettings.json");

        /// <summary>
        /// <see cref="CheckAndRestoreAddressTellerSettingsFile"/> の本体。<paramref name="path"/> のファイルを
        /// <paramref name="bytesBefore"/>（null は不在）と比較し、差分があれば書き戻す。ラベル台帳にも同じ安全網を使う。
        /// </summary>
        private static bool CheckAndRestoreFile(string path, byte[] bytesBefore, string displayName)
        {
            byte[] bytesAfter;
            try
            {
                bytesAfter = File.Exists(path)
                    ? File.ReadAllBytes(path)
                    : null;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AddressTeller] {displayName} の読み取りに失敗した: {ex.Message}");
                return true;
            }

            if (BytesEqual(bytesAfter, bytesBefore))
                return false;

            Debug.LogWarning($"[AddressTeller] EditMode テストの実行により {displayName} が変更されたため、ベースラインに復元します。");

            try
            {
                if (bytesBefore == null)
                {
                    if (File.Exists(path))
                        File.Delete(path);
                }
                else
                {
                    File.WriteAllBytes(path, bytesBefore);
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AddressTeller] {displayName} の復元処理自体が失敗した: {ex.Message}");
            }

            return true;
        }

        /// <summary>2つのバイト列の内容が完全に一致するかどうかを返す。両方 null なら true。</summary>
        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null)
                return a == b;
            if (a.Length != b.Length)
                return false;
            for (var i = 0; i < a.Length; i++)
                if (a[i] != b[i])
                    return false;
            return true;
        }
    }
}
