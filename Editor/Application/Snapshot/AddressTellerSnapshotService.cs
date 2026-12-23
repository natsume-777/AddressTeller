using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>How to treat labels that are not present in the snapshot when restoring.</summary>
    public enum SnapshotRestoreMode
    {
        /// <summary>Writes only the Address/Label recorded in the snapshot. Labels added after the snapshot was taken are kept.</summary>
        Additive = 0,

        /// <summary>Strips labels not present in the snapshot (exact label match). Does not remove entries.</summary>
        Exact = 1,
    }

    /// <summary>
    /// Collects, writes back, and diffs state between AddressableAssetSettings and a snapshot.
    /// </summary>
    /// <remarks>
    /// Null contract for these arguments: <see cref="Capture(AddressableAssetSettings)"/>,
    /// <see cref="Restore"/>, <see cref="RestoreExactWithRemoval"/>,
    /// <see cref="BuildPredictedSnapshot(AddressableAssetSettings, IEnumerable{string})"/>, and
    /// <see cref="Diff"/> are public API entry points that consumers call explicitly, so they throw
    /// <see cref="ArgumentNullException"/> when a required argument is null (the same policy as
    /// <see cref="AddressTellerClearService.Clear"/>). This intentionally differs from the default-value
    /// fallback that each <see cref="AddressTellerService"/> method applies to its settings argument
    /// (using the current AddressableAssetSettings when omitted), which does not throw.
    /// </remarks>
    public static class AddressTellerSnapshotService
    {
        /// <summary>Currently supported snapshot schema version.</summary>
        public const int CurrentSchemaVersion = 1;

        /// <summary>Collects the current Addressables state as a snapshot.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public static AddressTellerSnapshot Capture(AddressableAssetSettings settings) => Capture(settings, "");

        /// <summary>
        /// Collects the current Addressables state as a snapshot.
        /// <paramref name="comment"/> is recorded as-is as a user-supplied free-form comment.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> is null.</exception>
        public static AddressTellerSnapshot Capture(AddressableAssetSettings settings, string comment)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var snapshot = new AddressTellerSnapshot();

            foreach (var group in settings.groups)
            {
                if (group == null) continue;

                foreach (var entry in group.entries)
                {
                    snapshot.Entries.Add(new SnapshotEntry
                    {
                        Guid = entry.guid,
                        Address = entry.address,
                        GroupName = group.Name,
                        Labels = entry.labels.OrderBy(l => l, StringComparer.Ordinal).ToList(),
                    });
                }
            }

            // List.Sort は不安定ソート（同値の相対順序が保証されない）。他箇所（Labels の OrderBy 等）と揃え、
            // 決定的な順序を保証する OrderBy + StringComparer.Ordinal を使う。
            snapshot.Entries = snapshot.Entries.OrderBy(e => e.Guid, StringComparer.Ordinal).ToList();

            snapshot.CapturedAtIso = DateTime.UtcNow.ToString("o");
            snapshot.Comment = comment ?? "";
            snapshot.UnityVersion = Application.unityVersion;
            snapshot.PackageVersion = GetPackageVersion();
            snapshot.SchemaVersion = CurrentSchemaVersion;

            return snapshot;
        }

        /// <summary>
        /// AddressTeller パッケージのバージョンを取得する。
        /// 取得に失敗した場合はログを出力し空文字を返す（呼び出し側で握りつぶさない）。
        /// </summary>
        internal static string GetPackageVersion()
        {
            try
            {
                var packageInfo = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(AddressTellerSnapshot).Assembly);
                return packageInfo?.version ?? "";
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[AddressTeller] Failed to retrieve package version: {e.Message}");
                return "";
            }
        }

        /// <summary>
        /// Loads a snapshot JSON file and reconstructs it as an <see cref="AddressTellerSnapshot"/>.
        /// If loading, parsing, or content validation fails, sets a message in <paramref name="error"/>
        /// and returns false.
        /// </summary>
        public static bool LoadFromFile(string path, out AddressTellerSnapshot snapshot, out string error)
            => LoadFromFile(path, out snapshot, out error, out _);

        /// <summary>
        /// <see cref="LoadFromFile(string, out AddressTellerSnapshot, out string)"/> の本体。読み込んだファイルの内容ハッシュ
        /// （<see cref="PlanFingerprint.HashText"/>）も返す。ファイルを読めなかったときは空文字。
        /// パースしたものと同じ内容からハッシュを作るので、読み込みの間にファイルが差し替わっても取り違えない
        /// （Plan の指紋が、実行するスナップショットの内容を指すため）。
        /// </summary>
        internal static bool LoadFromFile(string path, out AddressTellerSnapshot snapshot, out string error, out string contentHash)
        {
            snapshot = null;
            contentHash = string.Empty;

            string json;
            try
            {
                json = File.ReadAllText(path);
                contentHash = PlanFingerprint.HashText(json);
            }
            catch (Exception e)
            {
                error = $"Failed to load snapshot: {path} ({e.Message})";
                return false;
            }

            AddressTellerSnapshot parsed;
            try
            {
                parsed = AddressTellerSnapshot.FromJson(json);
            }
            catch (Exception e)
            {
                error = $"Failed to parse snapshot: {path} ({e.Message})";
                return false;
            }

            if (parsed == null || parsed.Entries == null)
            {
                error = $"Snapshot content is invalid: {path}";
                return false;
            }

            if (parsed.SchemaVersion > CurrentSchemaVersion)
            {
                error = $"Snapshot schema version ({parsed.SchemaVersion}) is not supported: {path}";
                return false;
            }

            var seenGuids = new HashSet<string>();
            foreach (var entry in parsed.Entries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.Guid))
                {
                    error = $"Snapshot content is invalid (an entry has an empty GUID): {path}";
                    return false;
                }

                if (!seenGuids.Add(entry.Guid))
                {
                    error = $"Snapshot content is invalid (duplicate GUID '{entry.Guid}'): {path}";
                    return false;
                }

                // GroupName/Labels は Restore() 実行時にも欠落チェックしているが（そちらは任意の
                // AddressTellerSnapshot を受け取れる公開 API のためのエントリ単位スキップ）、
                // ファイル読み込み時点で壊れた内容を検出できるよう、ここではファイル全体のロードを失敗させる
                // （fail-closed。1件のエントリ破損のせいで残り全件の復元が塞がれるのは意図した割り切りで、
                // 復旧手段としてはエラーメッセージの通り該当エントリを JSON から削除して再読込する）。
                if (string.IsNullOrEmpty(entry.GroupName))
                {
                    error = $"Snapshot content is invalid (an entry has an empty GroupName; GUID '{entry.Guid}'): {path}. "
                        + "Removing this entry from the JSON file allows the rest of the snapshot to be restored.";
                    return false;
                }

                // JsonUtility はここまで到達しない実測結果あり（"Labels": null を指定しても List<T> フィールドの
                // 初期化子由来の空リストが保持される。参照型フィールドへの null 反映自体を JsonUtility がサポート
                // していないため）。手動編集で Labels キー自体を削除した等、将来の入力パターンに備えた防御として維持する。
                if (entry.Labels == null)
                {
                    error = $"Snapshot content is invalid (an entry has no Labels list; GUID '{entry.Guid}'): {path}. "
                        + "Removing this entry from the JSON file allows the rest of the snapshot to be restored.";
                    return false;
                }
            }

            snapshot = parsed;
            error = null;
            return true;
        }

        /// <summary>
        /// Writes the snapshot's content back to Addressables.
        /// This method does not call <c>AssetDatabase.Refresh()</c>: callers should refresh beforehand so files
        /// added outside Unity are picked up. A GUID with no resolvable path (never imported) cannot be told
        /// apart from a deleted asset and is skipped as "no longer exists".
        /// Entries for assets that no longer exist, or that are on disk but not imported yet, are skipped and
        /// reported in the returned issues.
        /// If a group recorded in the snapshot does not exist, its entries are skipped and a message is
        /// returned. Since Addressables does not guarantee group name uniqueness, if the restore target
        /// group name is duplicated, the first group found is used and processing continues, with the
        /// duplication reported in issues (only for group names actually referenced by
        /// <paramref name="snapshot"/>; unrelated duplicate groups are not reported).
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="snapshot"/> or <paramref name="settings"/> is null.</exception>
        public static IReadOnlyList<string> Restore(
            AddressTellerSnapshot snapshot,
            AddressableAssetSettings settings,
            SnapshotRestoreMode mode = SnapshotRestoreMode.Additive)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var issues = new List<string>();

            // 重複グループ名の報告対象を、このスナップショットが実際に使うグループ名だけに絞り込む
            // （settings 全体の重複を無条件に報告すると、スナップショットと無関係なグループの重複まで
            // issues に混ざりノイズになるため）。
            var neededGroupNames = new HashSet<string>(
                snapshot.Entries
                    .Where(e => e != null && !string.IsNullOrEmpty(e.GroupName))
                    .Select(e => e.GroupName));

            // FindGroup は内部で settings.groups を毎回線形探索するため、
            // ループ外で一度だけ Dictionary 化して参照する。
            // グループ名は Addressables 上で一意性が保証されていない（UI からは一意性が強制されるが、
            // API 直接操作・アセット複製・別フォルダ配置等では重複しうる）ため、
            // ToDictionary（重複キーで例外）は使わず、重複を検出したら issues に報告した上で
            // 最初に見つかったグループを採用して処理を継続する。
            var groupsByName = BuildGroupsByName(settings, neededGroupNames, issues);

            foreach (var entry in snapshot.Entries)
            {
                var classification = ClassifyRestoreEntry(entry, groupsByName);
                if (classification.SkipIssue != null)
                {
                    issues.Add(classification.SkipIssue);
                    continue;
                }

                var group = classification.Group;

                var assetEntry = settings.CreateOrMoveEntry(entry.Guid, group);
                if (assetEntry == null)
                {
                    // 上の存在確認を通っても、Addressables 側が作成を拒否することはありうる（null が返る）。
                    // NRE でループを中断せず、このエントリだけをスキップして復元を継続する（部分的な復元中断防止）。
                    issues.Add($"Failed to create/move entry for GUID '{entry.Guid}' into group '{entry.GroupName}'. Skipped.");
                    continue;
                }

                assetEntry.SetAddress(entry.Address);

                if (mode == SnapshotRestoreMode.Exact)
                {
                    foreach (var existingLabel in assetEntry.labels.ToList())
                        if (!entry.Labels.Contains(existingLabel))
                            assetEntry.SetLabel(existingLabel, false);
                }

                foreach (var label in entry.Labels)
                {
                    settings.AddLabel(label);
                    assetEntry.SetLabel(label, true);
                }
            }

            return issues;
        }

        /// <summary>
        /// 名前 → グループの索引を作る。同名グループは最初の1件を採用し、<paramref name="neededGroupNames"/> に
        /// 含まれる名前の重複だけを <paramref name="issues"/> に報告する（null なら報告しない）。
        /// </summary>
        internal static Dictionary<string, AddressableAssetGroup> BuildGroupsByName(
            AddressableAssetSettings settings,
            ISet<string> neededGroupNames,
            List<string> issues)
        {
            var groupsByName = new Dictionary<string, AddressableAssetGroup>();
            foreach (var group in settings.groups.Where(g => g != null))
            {
                if (groupsByName.ContainsKey(group.Name))
                {
                    if (issues != null && neededGroupNames.Contains(group.Name))
                        issues.Add($"Multiple groups are named '{group.Name}'. The first one found will be used for restoring matching entries.");
                    continue;
                }

                groupsByName.Add(group.Name, group);
            }

            return groupsByName;
        }

        /// <summary>Restore が1件のスナップショットエントリを事前にスキップする理由。</summary>
        internal enum RestoreSkipReason
        {
            /// <summary>スキップしない（復元を試みる）。</summary>
            None = 0,

            /// <summary>エントリが null、または GroupName / Labels が欠けている。</summary>
            InvalidEntry = 1,

            /// <summary>復元先のグループが存在しない（グループは自動生成しない）。</summary>
            GroupNotFound = 2,

            /// <summary>アセットが存在しない（削除済み、または一度もインポートされていない）。</summary>
            Missing = 3,

            /// <summary>アセットはディスクにあるが未インポート（Refresh すれば復元できる）。<see cref="Missing"/> とは分けて扱う。</summary>
            PendingImport = 4,
        }

        /// <summary>Restore が1件のスナップショットエントリをどう扱うかの事前判定結果。</summary>
        internal readonly struct RestoreEntryClassification
        {
            /// <summary>復元先グループ。<see cref="SkipIssue"/> が null のときだけ有効。</summary>
            public AddressableAssetGroup Group { get; }

            /// <summary>スキップする場合の issue 文言。復元を試みる場合は null。</summary>
            public string SkipIssue { get; }

            /// <summary>スキップする場合の理由。復元を試みる場合は <see cref="RestoreSkipReason.None"/>。</summary>
            public RestoreSkipReason Reason { get; }

            public RestoreEntryClassification(AddressableAssetGroup group, string skipIssue, RestoreSkipReason reason = RestoreSkipReason.None)
            {
                Group = group;
                SkipIssue = skipIssue;
                Reason = reason;
            }
        }

        /// <summary>
        /// Restore がスナップショットエントリ1件を事前にスキップするか（null エントリ、GroupName/Labels の欠落、
        /// グループが無い、アセットが存在しない）を判定する。Restore と、復元件数を事前に見せる確認ダイアログが共用する。
        /// <c>CreateOrMoveEntry</c> が null を返すかどうかは呼んでみないと分からないため事前判定の対象外
        /// （Restore 側で実行時に issue として報告する）。
        /// </summary>
        internal static RestoreEntryClassification ClassifyRestoreEntry(
            SnapshotEntry entry,
            IReadOnlyDictionary<string, AddressableAssetGroup> groupsByName)
        {
            // Restore/RestoreExactWithRemoval は任意の AddressTellerSnapshot を受け取れる公開 API のため、
            // 呼び出し側が手で組み立てたスナップショット（LoadFromFile を経由しないもの）では
            // entry 自体や GroupName/Labels が null のまま渡ってくることがある。1件のスキップとして扱い、
            // 復元全体を止めない。
            if (entry == null)
                return new RestoreEntryClassification(null, "Snapshot entry is invalid (null entry). Skipped.", RestoreSkipReason.InvalidEntry);

            if (string.IsNullOrEmpty(entry.GroupName) || entry.Labels == null)
                return new RestoreEntryClassification(null, $"Snapshot entry is invalid (missing GroupName/Labels). Skipped entry '{entry.Guid}'.", RestoreSkipReason.InvalidEntry);

            if (!groupsByName.TryGetValue(entry.GroupName, out var group))
                return new RestoreEntryClassification(null, $"Group '{entry.GroupName}' not found. Skipped entry '{entry.Guid}'.", RestoreSkipReason.GroupNotFound);

            // 存在しないアセットの GUID は CreateOrMoveEntry に渡さない。削除済みでパスがまだ引ける GUID では
            // 通常のエントリが作られ、完全に未知の GUID では ReadOnly の placeholder が作られてしまい、
            // どちらも存在しないアセットのエントリを復活させる。
            switch (MissingAssetGuid.Classify(entry.Guid))
            {
                case AssetExistence.Missing:
                    return new RestoreEntryClassification(null, $"Asset no longer exists for GUID '{entry.Guid}' (group '{entry.GroupName}'). Skipped. Restore again once the asset is back.", RestoreSkipReason.Missing);
                case AssetExistence.PendingImport:
                    return new RestoreEntryClassification(null, $"Asset for GUID '{entry.Guid}' (group '{entry.GroupName}') is on disk but not imported yet, or its .meta could not be read. Skipped. Refresh the AssetDatabase and restore again.", RestoreSkipReason.PendingImport);
            }

            return new RestoreEntryClassification(group, null);
        }

        /// <summary>
        /// <paramref name="entries"/> のうち、<see cref="Restore"/> が事前判定でスキップするエントリの件数を返す
        /// （書き込みなし。<c>CreateOrMoveEntry</c> が null を返す分は含まない）。
        /// </summary>
        internal static int CountSkippedOnRestore(IEnumerable<SnapshotEntry> entries, AddressableAssetSettings settings)
        {
            if (entries == null) throw new ArgumentNullException(nameof(entries));
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            var groupsByName = BuildGroupsByName(settings, new HashSet<string>(), null);
            return entries.Count(e => ClassifyRestoreEntry(e, groupsByName).SkipIssue != null);
        }

        /// <summary>
        /// Restore logic dedicated to Undo Last Apply. Removes the entries for the GUIDs in
        /// <paramref name="guidsToRemove"/> first, then runs <see cref="Restore"/> in Exact mode.
        /// The general-purpose <see cref="Restore"/> never removes entries (an intentional design choice
        /// to avoid accidentally removing entries in groups AddressTeller does not own), so entry removal
        /// is only performed here, in a context like Undo Last Apply where "revert to the state
        /// immediately before Apply" is unambiguous, and only for GUIDs the caller has already filtered by
        /// ownership (ownedGroups).
        /// </summary>
        /// <exception cref="ArgumentNullException">
        /// <paramref name="snapshot"/>, <paramref name="settings"/>, or <paramref name="guidsToRemove"/> is null.
        /// </exception>
        public static IReadOnlyList<string> RestoreExactWithRemoval(
            AddressTellerSnapshot snapshot,
            AddressableAssetSettings settings,
            IEnumerable<string> guidsToRemove)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (guidsToRemove == null) throw new ArgumentNullException(nameof(guidsToRemove));

            foreach (var guid in guidsToRemove)
            {
                var entry = settings.FindAssetEntry(guid);
                if (entry?.parentGroup == null) continue;

                Debug.LogWarning($"[AddressTeller] Removing entry: guid={guid}, group='{entry.parentGroup.Name}', address='{entry.address}' (undo of last apply).");
                // フォルダのエントリを settings.RemoveAssetEntry(guid) で消すと、Addressables 4.2.0 以降は
                // 別グループへ移した配下アセットのエントリまで連鎖して消えるため、所属グループから直接消す。
                entry.parentGroup.RemoveAssetEntry(entry);
            }

            return Restore(snapshot, settings, SnapshotRestoreMode.Exact);
        }

        /// <summary>
        /// Without executing Apply, computes a snapshot representing the post-apply state as a diff
        /// against the current state.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> or <paramref name="paths"/> is null.</exception>
        public static DryRunResult BuildPredictedSnapshot(AddressableAssetSettings settings, IEnumerable<string> paths)
            => BuildPredictedSnapshot(settings, paths, CollectEnabledRulesIfSettingsLoaded());

        /// <summary>
        /// ルール収集（<see cref="RuleCollector.CollectEnabledRules"/>）は <see cref="AddressTellerSettingsAsset.Current"/>
        /// の無効化ルール一覧を読むため、設定ファイルが読み込めない状態で呼ぶと、直前まで残っていた古い
        /// メモリ上の値で収集してしまう恐れがある。ゲートに成功した場合のみ収集し、失敗時は空リストを返す
        /// ——どのみち3引数オーバーロードが同じゲートで失敗して <see cref="ValidationStatus.SettingsUnavailable"/>
        /// を返すため、ここで集めたルールは使われない（<see cref="AddressTellerService"/> の同名ヘルパーと
        /// 同じ考え方）。
        /// </summary>
        private static IReadOnlyList<AddressRuleBase> CollectEnabledRulesIfSettingsLoaded()
            => AddressTellerSettingsAsset.EnsureLoaded().Success
                ? RuleCollector.CollectEnabledRules()
                : Array.Empty<AddressRuleBase>();

        /// <summary>
        /// Overload that explicitly specifies the rule list. Used for dry-run computation in tests or a
        /// specific scope.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="settings"/> or <paramref name="paths"/> is null.</exception>
        public static DryRunResult BuildPredictedSnapshot(AddressableAssetSettings settings, IEnumerable<string> paths, IReadOnlyList<AddressRuleBase> rules)
            => BuildPredictedSnapshot(settings, paths, rules, isFullScan: false);

        /// <summary>
        /// <see cref="BuildPredictedSnapshot(AddressableAssetSettings, IEnumerable{string}, IReadOnlyList{AddressRuleBase})"/>
        /// の本体。<paramref name="isFullScan"/> は <paramref name="paths"/> がプロジェクト全体のアセットパスである
        /// ことを呼び出し側（メニュー・CLI）が保証するときだけ true にする。true のときだけ、1件もマッチしなかった
        /// アドレス産出ルールを <see cref="ValidationStatus.RuleMatchedNothing"/> として報告する
        /// （一部のパスだけを渡す範囲指定プレビューや公開 API の直接呼び出しでは、全体を走査したか分からない）。
        /// </summary>
        internal static DryRunResult BuildPredictedSnapshot(AddressableAssetSettings settings, IEnumerable<string> paths, IReadOnlyList<AddressRuleBase> rules, bool isFullScan)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (paths == null) throw new ArgumentNullException(nameof(paths));

            // メニュー・CLI・スナップショット系入口は既に入口でログ付きゲート（AddressTellerSettings.EnsureLoaded）
            // を通しているため、通常はここで失敗しない。このメソッドは公開 API であり、利用者が独自の
            // エディタ拡張から直接呼ぶ経路もゲートせず既定値のまま動かしてはいけないため、ここでも
            // ログを出さないゲート（AddressTellerSettingsAsset.EnsureLoaded）を通す。ログは呼び出し元の責務のまま。
            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            if (!gate.Success)
            {
                var failureIssues = new List<ValidationResult> { new ValidationResult(null, ValidationStatus.SettingsUnavailable, gate.Error) };
                return new DryRunResult(new SnapshotDiff(), failureIssues, after: new AddressTellerSnapshot());
            }

            // 重複 Order の警告は RuleCollector.CollectRules() のキャッシュ構築時（ドメインリロードごとに1回）に
            // 出力済みのため、dry-run では出さない（二重ログ防止）。
            // BuildPredictedRunState は ValidateAll と共有の計算（Capture 起点の afterMap 構築、無効パス掃除、
            // Predict による AddOrUpdate/Remove の反映）を行う。ValidateAll と別々に実装すると
            // 「予測される最終状態」の集合が食い違いうるため、ここに集約している
            // （PredictedRunState の XML doc 参照）。dry-run に progress/cancellation の概念は無いため
            // NullProgressReporter を渡す（state.Cancelled は常に false になる）。
            var state = RuleEvaluationPipeline.BuildPredictedRunState(settings, paths, rules, NullProgressReporter.Instance, isFullScan);

            // BuildPredictedSnapshot 独自の契約: GroupWillBeCreated はアセットごとの Issues ではなく
            // GroupsToCreate（作成予定グループ名の集合）で提示する（ValidateAll は逆にアセットごとの通知として
            // Issues に含める契約なので、共有元の PredictedRunState.Issues には両方の情報が入っている。
            // ここでだけ GroupWillBeCreated を取り除く）。
            var issues = state.Issues.Where(i => i.Status != ValidationStatus.GroupWillBeCreated).ToList();

            // 別アセット間のアドレス重複を検出する（同一アセットへの複数ルールの衝突とは別軸。
            // ValidationStatus.DuplicateAddress の XML doc 参照）。AfterMap は Capture(settings) から始まっているため、
            // このランで AddressTeller が触れなかった既存エントリも含め、予測される最終状態の全件が既に揃っている。
            issues.AddRange(DuplicateAddressDetector.Detect(
                state.AfterMap.Select(kvp => new KeyValuePair<string, string>(kvp.Key, kvp.Value.Address)),
                state.WrittenGuids));

            var after = new AddressTellerSnapshot();
            after.Entries.AddRange(state.AfterMap.Values.OrderBy(e => e.Guid, StringComparer.Ordinal));

            var diff = Diff(state.Before, after);
            var sortedGroupsToCreate = state.GroupsToCreate.OrderBy(g => g, StringComparer.Ordinal).ToList();
            return new DryRunResult(diff, issues, sortedGroupsToCreate, after, state.UnmatchedInDeclaredFolders, state.Overlaps);
        }

        /// <summary>
        /// Compares two snapshots per-GUID and returns the added/removed/changed diff.
        /// Throws <see cref="ArgumentNullException"/> if <paramref name="before"/>/<paramref name="after"/>
        /// is null (since this is a public API entry point that consumers call explicitly).
        /// If either snapshot has more than one entry for the same GUID (the same asset had an entry in two
        /// or more Addressables groups at once when it was captured), this does not throw: it keeps only the
        /// first entry for that GUID (in the snapshot's own <see cref="AddressTellerSnapshot.Entries"/> order)
        /// and ignores the rest. AddressTeller's own entry points (<c>ValidateAll</c>/<c>ApplyAll</c>/
        /// <c>BuildPredictedSnapshot</c>) instead detect this state up front as
        /// <see cref="ValidationStatus.DuplicateAssetEntry"/> and refuse to evaluate or write anything that
        /// run, so in practice this fallback only matters for a caller that hands this method two arbitrary
        /// snapshots directly (for example, comparing two snapshot files saved from different points in time).
        /// </summary>
        public static SnapshotDiff Diff(AddressTellerSnapshot before, AddressTellerSnapshot after)
        {
            if (before == null) throw new ArgumentNullException(nameof(before));
            if (after == null) throw new ArgumentNullException(nameof(after));

            var diff = new SnapshotDiff();
            var beforeMap = FirstEntryByGuid(before.Entries);
            var afterMap = FirstEntryByGuid(after.Entries);

            foreach (var entry in afterMap.Values)
            {
                if (!beforeMap.TryGetValue(entry.Guid, out var prev))
                {
                    diff.AddAdded(entry);
                    continue;
                }

                if (prev.Address != entry.Address
                    || prev.GroupName != entry.GroupName
                    || !prev.Labels.SequenceEqual(entry.Labels))
                    diff.AddChanged(prev, entry);
            }

            foreach (var entry in beforeMap.Values)
                if (!afterMap.ContainsKey(entry.Guid))
                    diff.AddRemoved(entry);

            return diff;
        }

        /// <summary>
        /// guid ごとに最初の1件だけを残した Dictionary を組み立てる。<see cref="Diff"/> の XML doc 参照——
        /// 同一 guid のエントリが複数あっても例外を出さないための対処で、通常は起こらない状態
        /// （AddressTeller 自身の入口は ValidationStatus.DuplicateAssetEntry として事前に検出し止める）に対する
        /// 最終防衛ライン。
        /// </summary>
        private static Dictionary<string, SnapshotEntry> FirstEntryByGuid(List<SnapshotEntry> entries)
        {
            var map = new Dictionary<string, SnapshotEntry>(entries.Count, StringComparer.Ordinal);
            foreach (var entry in entries)
                if (!map.ContainsKey(entry.Guid))
                    map[entry.Guid] = entry;
            return map;
        }
    }

    /// <summary>
    /// Diff between two snapshots.
    /// <see cref="Added"/>/<see cref="Removed"/>/<see cref="Changed"/> are read-only views; entries are
    /// added to the underlying mutable lists only through <see cref="AddAdded"/>/<see cref="AddRemoved"/>/
    /// <see cref="AddChanged"/> (internal, same-assembly only).
    /// </summary>
    public sealed class SnapshotDiff
    {
        private readonly List<SnapshotEntry> _added = new();
        private readonly List<SnapshotEntry> _removed = new();
        private readonly List<(SnapshotEntry Before, SnapshotEntry After)> _changed = new();

        /// <summary>
        /// <see cref="AddressTellerSnapshotService.Diff"/> でのみ構築される。外部からは意味を持たない
        /// 引数なしインスタンスを作れないよう internal 化している（テストは InternalsVisibleTo 経由で構築可能）。
        /// </summary>
        internal SnapshotDiff() { }

        /// <summary>Entries present in the after snapshot but not in the before snapshot.</summary>
        public IReadOnlyList<SnapshotEntry> Added => _added;

        /// <summary>Entries present in the before snapshot but not in the after snapshot.</summary>
        public IReadOnlyList<SnapshotEntry> Removed => _removed;

        /// <summary>Entries present in both snapshots whose Address/GroupName/Labels differ, as (Before, After) pairs.</summary>
        public IReadOnlyList<(SnapshotEntry Before, SnapshotEntry After)> Changed => _changed;

        /// <summary>True when there is no <see cref="Added"/>, <see cref="Removed"/>, or <see cref="Changed"/> entry.</summary>
        public bool IsEmpty => _added.Count == 0 && _removed.Count == 0 && _changed.Count == 0;

        /// <summary>追加差分を1件登録する。<see cref="AddressTellerSnapshotService.Diff"/> 専用。</summary>
        internal void AddAdded(SnapshotEntry entry) => _added.Add(entry);

        /// <summary>削除差分を1件登録する。<see cref="AddressTellerSnapshotService.Diff"/> 専用。</summary>
        internal void AddRemoved(SnapshotEntry entry) => _removed.Add(entry);

        /// <summary>変更差分を1件登録する。<see cref="AddressTellerSnapshotService.Diff"/> 専用。</summary>
        internal void AddChanged(SnapshotEntry before, SnapshotEntry after) => _changed.Add((before, after));
    }

    /// <summary>
    /// Result of <see cref="AddressTellerSnapshotService.BuildPredictedSnapshot"/>.
    /// Returns the diff that would result from running Apply, together with any problems (conflicts,
    /// missing groups, rule exceptions, etc.).
    /// </summary>
    public readonly struct DryRunResult
    {
        /// <summary>Predicted diff between the current state and the post-apply state.</summary>
        public SnapshotDiff Diff { get; }

        /// <summary>Validation results that had a problem, encountered while computing the prediction.</summary>
        public IReadOnlyList<ValidationResult> Issues { get; }

        /// <summary>
        /// With AutoCreateMissingGroups enabled, the set of group names this dry-run would create.
        /// Sorted in Ordinal order. The dry-run does not actually create them (zero side effects).
        /// </summary>
        public IReadOnlyList<string> GroupsToCreate { get; }

        /// <summary>
        /// All entries of the predicted post-apply state. Kept (not just the diff) for derived
        /// computations that need the placement of every asset, such as the logical bundle distribution
        /// summary (<see cref="BundleDistributionCalculator"/>).
        /// May be null when constructed outside the dry-run computation (e.g. in a test).
        /// </summary>
        public AddressTellerSnapshot After { get; }

        /// <summary>
        /// Paths of assets that lie under a folder some rule declared (see
        /// <see cref="AddressRuleEntry.DeclaredFolders"/>) but that no rule matched, so they get no address and no
        /// label. A path counts as under a declared folder at any depth, ignoring letter case, whether or not the
        /// declaration was recursive. Folder assets themselves are not listed, and neither is an asset for which a
        /// rule threw. Rules whose conditions declare no folder (a raw lambda <c>Where</c>) contribute nothing, so with
        /// no declared folders this is empty. Sorted in Ordinal order. Only the paths passed to the dry-run are
        /// examined.
        /// </summary>
        public IReadOnlyList<string> UnmatchedInDeclaredFolders { get; }

        /// <summary>
        /// Pairs of rule classes whose addresses overlap in the examined assets: both matched an asset and produced an
        /// address, and one won on <c>AddressRuleBase.Order</c> (see <see cref="RuleOverlap"/>). Each pair gives the number
        /// of assets and a few example paths. An asset with a tie (<see cref="ValidationStatus.ConflictingAddress"/>) or whose
        /// write is blocked by a rule error is not counted. Sorted by overridden then overriding rule name in Ordinal order, then by <see cref="RuleOverlap.IsDeclared"/>
        /// (undeclared first).
        /// Only the paths passed to the dry-run are examined, and the list is produced whether or not
        /// <see cref="AddressTellerSettings.StrictRuleOverlaps"/> is on; the setting only decides whether undeclared
        /// overlaps are also reported in <see cref="Issues"/> as <see cref="ValidationStatus.UndeclaredRuleOverlap"/>.
        /// </summary>
        public IReadOnlyList<RuleOverlap> Overlaps { get; }

        /// <summary>
        /// <see cref="AddressTellerSnapshotService.BuildPredictedSnapshot(AddressableAssetSettings, IEnumerable{string})"/>
        /// でのみ構築される。外部からは意味を持たないインスタンスを組み立てられないよう internal 化している
        /// （テストは InternalsVisibleTo 経由で構築可能）。
        /// </summary>
        internal DryRunResult(SnapshotDiff diff, IReadOnlyList<ValidationResult> issues, IReadOnlyList<string> groupsToCreate = null, AddressTellerSnapshot after = null, IReadOnlyList<string> unmatchedInDeclaredFolders = null, IReadOnlyList<RuleOverlap> overlaps = null)
        {
            Diff = diff;
            Issues = issues;
            GroupsToCreate = groupsToCreate ?? Array.Empty<string>();
            After = after;
            UnmatchedInDeclaredFolders = unmatchedInDeclaredFolders ?? Array.Empty<string>();
            Overlaps = overlaps ?? Array.Empty<RuleOverlap>();
        }
    }
}
