using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 1つの <see cref="AddressRuleEntry"/>（Configure() 内の Group() 1回分）から抽出した表示用メタ情報。
    /// </summary>
    internal readonly struct RuleEntryOverview
    {
        /// <summary>Group() に渡したグループ名。</summary>
        public string GroupName { get; }

        /// <summary>Where に渡した説明文。未指定の場合は null。</summary>
        public string Description { get; }

        /// <summary>Address() が呼ばれていれば true（アドレスを付与する）。</summary>
        public bool HasAddress { get; }

        /// <summary>Label() が呼ばれた回数。</summary>
        public int LabelCount { get; }

        /// <summary>Configure() 内で Group() が呼ばれた順序（0始まり）。Description が null の場合のフォールバック表示に使う。</summary>
        public int RuleIndex { get; }

        public RuleEntryOverview(string groupName, string description, bool hasAddress, int labelCount, int ruleIndex)
        {
            GroupName = groupName;
            Description = description;
            HasAddress = hasAddress;
            LabelCount = labelCount;
            RuleIndex = ruleIndex;
        }
    }

    /// <summary>
    /// AddressRuleBase 1クラス分の概要。Configure() が例外を投げた場合は <see cref="ConfigureError"/> に
    /// メッセージが入り、<see cref="Entries"/> は空になる。
    /// </summary>
    internal readonly struct RuleClassOverview
    {
        /// <summary>ルールクラスの型。</summary>
        public Type RuleType { get; }

        /// <summary>評価順序。</summary>
        public int Order { get; }

        /// <summary>Configure() が成功した場合のグループ一覧。例外時は空。</summary>
        public IReadOnlyList<RuleEntryOverview> Entries { get; }

        /// <summary>Configure() 実行時に発生した例外のメッセージ。発生していない場合は null。</summary>
        public string ConfigureError { get; }

        /// <summary>
        /// ルールクラスに対応する MonoScript アセット。見つからない場合は null。
        /// <see cref="AddressTellerProjectSettings.RefreshRuleOverviewCache"/> が
        /// <see cref="AddressTellerProjectSettings.BuildRuleOverviewCache"/> の構築結果に対して一度だけ解決する
        /// （UI 再構築のたびに <see cref="AssetDatabase.FindAssets"/> を呼ばないようにするため）。
        /// </summary>
        public MonoScript Script { get; }

        public RuleClassOverview(Type ruleType, int order, IReadOnlyList<RuleEntryOverview> entries, string configureError, MonoScript script)
        {
            RuleType = ruleType;
            Order = order;
            Entries = entries;
            ConfigureError = configureError;
            Script = script;
        }
    }

    /// <summary>
    /// 同一 Order 値を持つルールクラス名のグループ。Order 重複警告の表示に使う。
    /// </summary>
    internal readonly struct DuplicateOrderGroup
    {
        public int Order { get; }
        public IReadOnlyList<string> RuleClassNames { get; }

        public DuplicateOrderGroup(int order, IReadOnlyList<string> ruleClassNames)
        {
            Order = order;
            RuleClassNames = ruleClassNames;
        }
    }

    /// <summary>
    /// Project Settings 画面で表示するルール概要一式。<see cref="AddressTellerProjectSettings.BuildRuleOverviewCache"/>
    /// で構築し、構築結果は activateHandler から static キャッシュとして参照する想定（UI 組み立て時に
    /// Configure() を毎回実行しないため）。
    /// </summary>
    internal readonly struct RuleOverviewCache
    {
        /// <summary>Order 昇順・同順位はクラス名昇順のルール概要一覧。</summary>
        public IReadOnlyList<RuleClassOverview> Rules { get; }

        /// <summary>Order が重複しているルールクラスのグループ一覧。</summary>
        public IReadOnlyList<DuplicateOrderGroup> DuplicateOrders { get; }

        public RuleOverviewCache(IReadOnlyList<RuleClassOverview> rules, IReadOnlyList<DuplicateOrderGroup> duplicateOrders)
        {
            Rules = rules;
            DuplicateOrders = duplicateOrders;
        }
    }

    /// <summary>
    /// Project Settings ウィンドウに AddressTeller の設定項目・ルール一覧を表示する。
    /// </summary>
    internal static class AddressTellerProjectSettings
    {
        // ルール概要キャッシュ。ドメインリロードで自動的にリセットされる。
        private static RuleOverviewCache? s_ruleOverviewCache;

        [SettingsProvider]
        public static SettingsProvider CreateSettingsProvider()
        {
            return new SettingsProvider("Project/AddressTeller", SettingsScope.Project)
            {
                label = "AddressTeller",
                activateHandler = BuildUI,
                keywords = new[] { "AddressTeller", "Addressables", "Address", "Label" },
            };
        }

        /// <summary>
        /// root 直下に並べるバナー（HelpBox）を作る。.at-ps-banner は flex-shrink: 0 を指定する USS クラスで、
        /// 長い ScrollView に押されて潰れ、中の文字がはみ出すのを防ぐ。
        /// </summary>
        private static HelpBox MakeBanner(string text, HelpBoxMessageType type)
        {
            var box = new HelpBox(text, type);
            box.AddToClassList("at-ps-banner");
            return box;
        }

        private static void BuildUI(string searchContext, VisualElement root)
        {
            // USS ロード
            var commonSS = UnityEditor.AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Packages/com.natsume777.addressteller/Editor/EntryPoints/StyleSheets/AddressTellerCommon.uss");
            var psSS = UnityEditor.AssetDatabase.LoadAssetAtPath<StyleSheet>(
                "Packages/com.natsume777.addressteller/Editor/EntryPoints/StyleSheets/AddressTellerProjectSettings.uss");
            if (commonSS != null) root.styleSheets.Add(commonSS);
            if (psSS != null) root.styleSheets.Add(psSS);

            // 設定ファイルの読み込みに失敗していても、画面自体は開ける（直せるように）。失敗した場合は
            // 警告と復旧ボタンを表示し、以降の描画で各設定項目を無効化する（setter が
            // InvalidOperationException を投げるようになった以上、操作させても意味が無いため）。
            var settingsGate = AddressTellerSettings.EnsureLoaded();
            var gateOk = settingsGate.Success;
            if (!gateOk && AddressTellerSettingsAsset.LoadSettingsFile().Success)
            {
                // 設定ファイル自体は読めているので、壊れているのはラベル台帳。設定ファイルの復旧ボタンは出さない
                // （正常な設定を既定値に戻してしまうため）。台帳は削除すれば空の台帳として扱われる。
                root.Add(MakeBanner(
                    $"{settingsGate.Error} The values below are disabled until the label ledger is fixed or deleted.",
                    HelpBoxMessageType.Error));
            }
            else if (!gateOk)
            {
                root.Add(MakeBanner(
                    "AddressTeller's settings file could not be loaded (see the Console for details). " +
                    "The values below may not reflect what is currently saved, and are disabled until the " +
                    "file is fixed or recreated.",
                    HelpBoxMessageType.Error));

                var recoverButton = new Button(() =>
                {
                    if (!EditorUtility.DisplayDialog(
                        "AddressTeller",
                        "If the settings file still cannot be read, this backs it up and recreates it with " +
                        "default values, resetting all settings — including \"Auto-apply on import\" and " +
                        "\"Remove unmatched entries\" — to their defaults. (If it turns out to already be " +
                        "readable, nothing is changed.) Continue?",
                        "Recreate with Defaults",
                        "Cancel"))
                        return;

                    if (AddressTellerSettingsAsset.TryRecoverFromBrokenFile(out var recoverError))
                    {
                        // 復旧に成功したら画面を作り直し、最新状態（既定値、またはボタンを押すまでの間に
                        // 既に直っていた場合はその内容）を反映する。
                        root.Clear();
                        BuildUI(searchContext, root);
                    }
                    else
                    {
                        EditorUtility.DisplayDialog("AddressTeller", $"Failed to recover the settings file: {recoverError}", "OK");
                    }
                })
                { text = "Back Up Broken File (.bak) and Recreate with Defaults" };
                recoverButton.AddToClassList("at-ps-banner");
                root.Add(recoverButton);
            }
            else if (!settingsGate.FileExists)
            {
                root.Add(MakeBanner(
                    "Showing default values (no settings file exists yet). Changing any value below will create one.",
                    HelpBoxMessageType.Info));
            }

            var overviewCache = GetRuleOverviewCache();

            var scroll = new ScrollView();
            scroll.AddToClassList("at-ps-scroll");
            root.Add(scroll);

            var container = new VisualElement();
            container.AddToClassList("at-ps-container");
            scroll.Add(container);

            // ---- Apply / Validate Behavior ----
            container.Add(MakeSectionLabel("Apply / Validate Behavior"));

            var autoApplyToggle = new Toggle("Auto-apply on import") { value = AddressTellerSettings.PostprocessEnabled };
            autoApplyToggle.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () => AddressTellerSettings.PostprocessEnabled = e.newValue,
                () => autoApplyToggle.SetValueWithoutNotify(AddressTellerSettings.PostprocessEnabled)));
            autoApplyToggle.SetEnabled(gateOk);
            container.Add(autoApplyToggle);
            container.Add(MakeDescription("Runs ApplyAll whenever assets are imported, moved, or deleted. Off by default; recommended as the second step of adoption, once a manual Apply All does what you expect (see the README's Quick Start)."));

            // isDelayed: フォーカスが外れる/Enter が押されるまで値の変更を通知しない。
            // キーストロークごとに ProjectSettings/*.json へ書き出すことを防ぐ。
            var orderField = new IntegerField("Postprocessor order") { value = AddressTellerSettings.PostprocessOrder, isDelayed = true };
            orderField.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () => AddressTellerSettings.PostprocessOrder = e.newValue,
                () => orderField.SetValueWithoutNotify(AddressTellerSettings.PostprocessOrder)));
            orderField.SetEnabled(gateOk);
            container.Add(orderField);
            container.Add(MakeDescription("Value passed to AssetPostprocessor.GetPostprocessOrder(). Lower values run before other postprocessors. Default is 1000 (runs later)."));

            var cleanupToggle = new Toggle("Remove unmatched entries") { value = AddressTellerSettings.CleanupStaleEntries };
            cleanupToggle.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () => AddressTellerSettings.CleanupStaleEntries = e.newValue,
                () => cleanupToggle.SetValueWithoutNotify(AddressTellerSettings.CleanupStaleEntries)));
            cleanupToggle.SetEnabled(gateOk);
            container.Add(cleanupToggle);
            container.Add(MakeDescription("Automatically removes assets that no longer match any rule from groups managed by AddressTeller. The entry itself is deleted, so both the address and labels (in Addressables) are lost. Off by default; recommended as the third step of adoption, once you know which groups your rules own — turn it on and run Apply All from the menu right afterward. While off, an entry that would be removed is instead reported as a non-blocking UnmatchedEntryKept notice."));

            // isDelayed: フォーカスが外れる/Enter が押されるまで値の変更を通知しない。
            // キーストロークごとに ProjectSettings/*.json へ書き出すことを防ぐ。
            var maxRemovalsField = new IntegerField("Max stale removals per run") { value = AddressTellerSettings.MaxStaleRemovalsPerRun, isDelayed = true };
            maxRemovalsField.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () =>
                {
                    AddressTellerSettings.MaxStaleRemovalsPerRun = e.newValue;
                    // セッターは負の値を 0 へ正規化する。UI 表示にも正規化後の値を反映する（retention と同じ理由）。
                    maxRemovalsField.SetValueWithoutNotify(AddressTellerSettings.MaxStaleRemovalsPerRun);
                },
                () => maxRemovalsField.SetValueWithoutNotify(AddressTellerSettings.MaxStaleRemovalsPerRun)));
            maxRemovalsField.SetEnabled(gateOk);
            container.Add(maxRemovalsField);
            container.Add(MakeDescription("Safety valve for \"Remove unmatched entries\": if one run of ApplyAll (including the automatic apply on import, ApplyAllCLI, and ApplyWithValidateCLI) would remove more entries than this, it removes none of them and reports a blocking StaleRemovalLimitExceeded issue instead. 0 means unlimited (default). The Apply All and Apply with Validate menu items are not limited; their confirmation dialog shows the number of removals first."));

            var staleLabelsToggle = new Toggle("Remove stale managed labels") { value = AddressTellerSettings.RemoveStaleManagedLabels };
            staleLabelsToggle.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () => AddressTellerSettings.RemoveStaleManagedLabels = e.newValue,
                () => staleLabelsToggle.SetValueWithoutNotify(AddressTellerSettings.RemoveStaleManagedLabels)));
            staleLabelsToggle.SetEnabled(gateOk);
            container.Add(staleLabelsToggle);
            container.Add(MakeDescription("When Apply writes an entry, removes the labels AddressTeller wrote earlier (recorded by name in ProjectSettings/AddressTellerLabelLedger.json) that no rule produces for that asset any more. Labels not in the ledger are never touched; a label with the same name that you added by hand to an entry AddressTeller writes is removed too. Each removal is logged as a warning. Off by default; while off, such labels are reported as a non-blocking StaleManagedLabelKept notice by Validate and dry-run previews. Delete label definitions nobody uses with Tools/AddressTeller/Remove Unused Managed Labels."));

            var strictOverlapsToggle = new Toggle("Strict rule overlaps") { value = AddressTellerSettings.StrictRuleOverlaps };
            strictOverlapsToggle.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () => AddressTellerSettings.StrictRuleOverlaps = e.newValue,
                () => strictOverlapsToggle.SetValueWithoutNotify(AddressTellerSettings.StrictRuleOverlaps)));
            strictOverlapsToggle.SetEnabled(gateOk);
            container.Add(strictOverlapsToggle);
            container.Add(MakeDescription("Reports, as a blocking UndeclaredRuleOverlap issue, a rule whose address is overridden by another rule class (both match an asset, the one with the lower Order wins) when the overridden rule did not declare it with OverriddenBy<TRule>(). Which rule wins and what is written do not change. Checked by Validate, Apply with Validate, CheckCLI, ApplyWithValidateCLI and the previews; not by the automatic apply on import or ApplyAllCLI. The Apply All menu item shows it in its dry-run but does not stop the apply. Off by default; the list of overlaps is available in the Result Window and the JSON report either way."));

            var autoCreateToggle = new Toggle("Auto-create missing groups") { value = AddressTellerSettings.AutoCreateMissingGroups };
            autoCreateToggle.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () => AddressTellerSettings.AutoCreateMissingGroups = e.newValue,
                () => autoCreateToggle.SetValueWithoutNotify(AddressTellerSettings.AutoCreateMissingGroups)));
            autoCreateToggle.SetEnabled(gateOk);
            container.Add(autoCreateToggle);
            container.Add(MakeDescription("When a group referenced by a rule does not exist, Apply will create it by duplicating the DefaultGroup schema. Validate/Predict only displays it as a pending creation and does not actually create the group."));

            // ---- Managed Groups Foldout ----
            // Registered Rules / Operations セクションでも使うため、ここで一度だけ取得する。
            var addressablesSettings = AddressableAssetSettingsDefaultObject.Settings;
            var managedGroups = CollectManagedGroups(overviewCache, addressablesSettings);
            var managedFoldout = new Foldout { text = $"Managed Groups ({managedGroups.Count})", value = false };
            if (managedGroups.Count == 0)
            {
                var emptyLabel = new Label("(No enabled rule declares Address() for any group)");
                emptyLabel.AddToClassList("at-muted");
                managedFoldout.Add(emptyLabel);
            }
            else
            {
                foreach (var groupName in managedGroups)
                {
                    managedFoldout.Add(new Label(groupName));
                }
            }
            container.Add(managedFoldout);
            container.Add(MakeDescription("Groups where at least one enabled rule declares Address(). These are the groups AddressTeller owns, and the targets of \"Remove unmatched entries\" and \"Auto-create missing groups\". Entries manually registered in these groups will be removed if no rule matches them."));

            // ---- Registered Rules ----
            container.Add(MakeSpacer());
            container.Add(MakeSectionLabel("Registered Rules"));

            foreach (var duplicate in overviewCache.DuplicateOrders)
            {
                var ruleNames = string.Join(", ", duplicate.RuleClassNames);
                container.Add(new HelpBox(
                    $"Order={duplicate.Order} is duplicated: {ruleNames}. If two of these match the same asset and both produce an address, it will be reported as a conflict.",
                    HelpBoxMessageType.Warning));
            }

            // ルール一覧の「このルールだけ Validate/Apply」ボタン用に、型からインスタンスを引けるようにしておく。
            // RuleCollector.CollectRules() 自体はキャッシュ済みのため、Dictionary 化のみ。
            var ruleInstancesByType = RuleCollector.CollectRules().ToDictionary(r => r.GetType());

            var overviewRules = overviewCache.Rules;
            if (overviewRules.Count == 0)
            {
                container.Add(new HelpBox(
                    "No class inheriting AddressRuleBase was found.\n" +
                    "Inherit AddressRuleBase and define address/label rules in Configure().",
                    HelpBoxMessageType.Info));
            }

            foreach (var overview in overviewRules)
            {
                var type = overview.RuleType;
                container.Add(BuildRuleRow(overview, type, addressablesSettings, ruleInstancesByType, gateOk));
            }

            // ---- Operations ----
            container.Add(MakeSpacer());
            container.Add(MakeSectionLabel("Operations"));

            if (addressablesSettings == null)
                container.Add(new HelpBox("AddressableAssetSettings not found. Please initialize Addressables.", HelpBoxMessageType.Warning));

            var opsRow = new VisualElement();
            opsRow.AddToClassList("at-ops-row");
            // AddressTellerMenu.Validate() には internal オーバーロード（settings, rules）もあるため、
            // メソッドグループ参照だとオーバーロード解決に依存してしまう。引数なし版を明示的に呼ぶ。
            var validateBtn = new Button(() => AddressTellerMenu.Validate()) { text = "Run Validate" };
            validateBtn.SetEnabled(addressablesSettings != null);
            var previewBtn = new Button(AddressTellerMenu.ApplyWithValidate) { text = "Preview (with Validate)" };
            previewBtn.SetEnabled(addressablesSettings != null);
            var applyBtn = new Button(AddressTellerMenu.ApplyAll) { text = "Run Apply" };
            applyBtn.SetEnabled(addressablesSettings != null);
            opsRow.Add(validateBtn);
            opsRow.Add(previewBtn);
            opsRow.Add(applyBtn);
            container.Add(opsRow);

            // ---- Snapshot ----
            container.Add(MakeSpacer());
            container.Add(MakeSectionLabel("Snapshot"));

            // isDelayed: フォーカスが外れる/Enter が押されるまで値の変更を通知しない。
            // キーストロークごとに ProjectSettings/*.json へ書き出すことを防ぐ。
            var snapshotField = new TextField("Snapshot folder") { value = AddressTellerSettings.SnapshotFolder, isDelayed = true };
            snapshotField.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () =>
                {
                    AddressTellerSettings.SnapshotFolder = e.newValue;
                    // SnapshotFolder のセッターは空文字・空白のみを既定値へ正規化する。UI 表示にも
                    // 正規化後の値を反映し、入力欄に空欄が表示され続けないようにする（retention と同じ理由）。
                    snapshotField.SetValueWithoutNotify(AddressTellerSettings.SnapshotFolder);
                },
                () => snapshotField.SetValueWithoutNotify(AddressTellerSettings.SnapshotFolder)));
            snapshotField.SetEnabled(gateOk);
            container.Add(snapshotField);
            container.Add(MakeDescription("Relative path from the project root (parent directory of Assets). Default is \"AddressTellerSnapshots\" (outside Assets, not imported by Unity)."));

            var browseRow = new VisualElement();
            browseRow.AddToClassList("at-browse-row");
            var browseBtn = new Button(() => TrySetSettingsValue(
                () =>
                {
                    PickSnapshotFolder();
                    // フォルダ選択後に TextField へ反映する
                    snapshotField.SetValueWithoutNotify(AddressTellerSettings.SnapshotFolder);
                },
                () => snapshotField.SetValueWithoutNotify(AddressTellerSettings.SnapshotFolder)))
            { text = "Browse...", style = { width = 120 } };
            browseBtn.SetEnabled(gateOk);
            browseRow.Add(browseBtn);
            container.Add(browseRow);

            var autoSnapshotToggle = new Toggle("Auto-snapshot before Apply") { value = AddressTellerSettings.AutoSnapshotBeforeApplyAll };
            autoSnapshotToggle.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () => AddressTellerSettings.AutoSnapshotBeforeApplyAll = e.newValue,
                () => autoSnapshotToggle.SetValueWithoutNotify(AddressTellerSettings.AutoSnapshotBeforeApplyAll)));
            autoSnapshotToggle.SetEnabled(gateOk);
            container.Add(autoSnapshotToggle);
            container.Add(MakeDescription("Applies only to the Apply All / Apply with Validate menu actions. Auto-apply on import and CLI execution are not covered. If saving the snapshot fails, Apply itself is aborted (see the Console for details)."));

            // isDelayed: フォーカスが外れる/Enter が押されるまで値の変更を通知しない。
            // キーストロークごとに ProjectSettings/*.json へ書き出すことを防ぐ。
            var retentionField = new IntegerField("Auto-snapshot retention count") { value = AddressTellerSettings.AutoSnapshotRetention, isDelayed = true };
            retentionField.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () =>
                {
                    AddressTellerSettings.AutoSnapshotRetention = e.newValue;
                    // AutoSnapshotRetention のセッターは最小値1へクランプする。UI 表示にもクランプ後の値を反映し、
                    // 入力欄に無効な値（0以下）が表示され続けないようにする。
                    retentionField.SetValueWithoutNotify(AddressTellerSettings.AutoSnapshotRetention);
                },
                () => retentionField.SetValueWithoutNotify(AddressTellerSettings.AutoSnapshotRetention)));
            retentionField.SetEnabled(gateOk);
            container.Add(retentionField);
            container.Add(MakeDescription("Auto snapshots exceeding this count are automatically deleted. Minimum is 1."));
        }

        /// <summary>
        /// 設定値を変更する操作（各 Toggle/Field の変更コールバック、および Browse ボタン）を共通で
        /// 受け止めるラッパー。<paramref name="apply"/>（実際の setter 呼び出し）が何らかの例外——
        /// ゲート失敗中の <see cref="InvalidOperationException"/> だけでなく、ディスクへの書き込み自体が
        /// 失敗した場合の <see cref="IOException"/> 等も含む——を投げた場合、エラーをログし、
        /// <paramref name="revertUi"/>（対象コントロールを現在値へ SetValueWithoutNotify で戻す処理）を
        /// 呼んで表示だけを元に戻す。これにより、書き込みに失敗して値が変わっていないにもかかわらず
        /// UI 表示だけが新しい値のまま残る（中身と表示が食い違う）事態を防ぐ。ゲート失敗中は各コントロールを
        /// <c>SetEnabled(gateOk)</c> で無効化しているが、それとは独立に必要な保護——ゲートが成功していても
        /// 書き込み自体は失敗しうるため。
        /// </summary>
        private static void TrySetSettingsValue(Action apply, Action revertUi)
        {
            try
            {
                apply();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[AddressTeller] {ex.Message}");
                revertUi();
            }
        }

        /// <summary>ルール1件分の行（有効無効トグル + Foldout + ボタン群）を組み立てる。</summary>
        private static VisualElement BuildRuleRow(
            in RuleClassOverview overview,
            Type type,
            AddressableAssetSettings addressablesSettings,
            Dictionary<Type, AddressRuleBase> ruleInstancesByType,
            bool gateOk)
        {
            var wrapper = new VisualElement();
            wrapper.AddToClassList("at-rule-row");

            var header = new VisualElement();
            header.AddToClassList("at-rule-row__header");

            var enabledToggle = new Toggle { value = AddressTellerSettings.IsRuleEnabled(type.FullName) };
            enabledToggle.AddToClassList("at-rule-row__toggle");
            enabledToggle.RegisterValueChangedCallback(e => TrySetSettingsValue(
                () => AddressTellerSettings.SetRuleEnabled(type.FullName, e.newValue),
                () => enabledToggle.SetValueWithoutNotify(AddressTellerSettings.IsRuleEnabled(type.FullName))));
            enabledToggle.SetEnabled(gateOk);
            header.Add(enabledToggle);

            var ruleFoldout = new Foldout { text = $"{type.Name}  (Order: {overview.Order})", value = false };

            // 有効/無効に応じてラベルのアルファを下げる
            void SyncFoldoutEnabled(bool enabled)
            {
                ruleFoldout.style.opacity = enabled ? 1f : 0.5f;
            }
            SyncFoldoutEnabled(AddressTellerSettings.IsRuleEnabled(type.FullName));
            enabledToggle.RegisterValueChangedCallback(e => SyncFoldoutEnabled(e.newValue));

            // Foldout の toggle 部分が展開コンテンツを切り替えるので、詳細はその中に入れる。
            BuildRuleOverviewContent(in overview, ruleFoldout);
            header.Add(ruleFoldout);

            // Select / Validate-Apply ボタンは右揃え
            var buttonsRow = new VisualElement();
            buttonsRow.AddToClassList("at-rule-row__buttons");

            var script = overview.Script;
            var selectBtn = new Button(() => Selection.activeObject = script) { text = "Select" };
            selectBtn.SetEnabled(script != null);
            buttonsRow.Add(selectBtn);

            var previewBtn = new Button(() => AddressTellerScopedPreview.RunRulePreview(addressablesSettings, ruleInstancesByType[type]))
            {
                text = "Validate/Apply this rule only"
            };
            previewBtn.SetEnabled(addressablesSettings != null);
            buttonsRow.Add(previewBtn);

            header.Add(buttonsRow);
            wrapper.Add(header);

            return wrapper;
        }

        /// <summary>ルール Foldout の展開コンテンツ（Configure() 結果の概要）を組み立てる。</summary>
        private static void BuildRuleOverviewContent(in RuleClassOverview overview, Foldout foldout)
        {
            if (overview.ConfigureError != null)
            {
                foldout.Add(new HelpBox($"An exception occurred during Configure(): {overview.ConfigureError}", HelpBoxMessageType.Error));
                return;
            }

            if (overview.Entries.Count == 0)
            {
                foldout.Add(new Label("(Group() was not called)"));
                return;
            }

            foreach (var entry in overview.Entries)
            {
                var where = entry.Description ?? $"(condition #{entry.RuleIndex})";
                var address = entry.HasAddress ? "dynamic" : "none";
                var groupName = AddressRuleBuilderImpl.DisplayGroupName(entry.GroupName);
                var entryLabel = new Label(
                    $"Group: \"{groupName}\"  Where: \"{where}\"  Address: {address}  Labels: {entry.LabelCount}");
                entryLabel.AddToClassList("at-detail-label");
                foldout.Add(entryLabel);
            }
        }

        /// <summary>フォルダ選択ダイアログを開き、選択結果をプロジェクトルートからの相対パスで保存する。</summary>
        private static void PickSnapshotFolder()
        {
            var current = AddressTellerSettings.GetSnapshotFolderAbsolutePath();
            var selected = EditorUtility.OpenFolderPanel("Snapshot Folder", current, "");
            if (string.IsNullOrEmpty(selected)) return;

            var projectRoot = Path.GetDirectoryName(Application.dataPath);
            AddressTellerSettings.SnapshotFolder = Path.GetRelativePath(projectRoot, selected);
        }

        private static Label MakeSectionLabel(string text)
        {
            var label = new Label(text);
            label.AddToClassList("at-section-header");
            return label;
        }

        private static Label MakeDescription(string text)
        {
            var label = new Label(text);
            label.AddToClassList("at-description");
            return label;
        }

        private static VisualElement MakeSpacer()
        {
            var spacer = new VisualElement();
            spacer.AddToClassList("at-spacer");
            return spacer;
        }

        /// <summary>
        /// 有効なルールクラスが Address() を宣言しているグループ名を、<see cref="RuleEvaluationPipeline.BuildSetup"/>
        /// の OwnedGroups（<see cref="AddressTellerSettings.CleanupStaleEntries"/> /
        /// <see cref="AddressTellerSettings.AutoCreateMissingGroups"/> の対象）と同じ条件で集約する。
        /// AnyGroup() 由来の GroupName（null）、Group() だけ宣言して Address() を呼んでいないエントリは、
        /// BuildSetup の OwnedGroups 計算と同じく除外する。GroupDefault() のセンチネルは、
        /// <paramref name="settings"/> から実際の DefaultGroup 名へ解決した上で（BuildSetup と同じロジック）
        /// 所有グループに含める——DefaultGroup が解決できる限り GroupDefault() は実グループを所有・削除可能に
        /// するため、この一覧がそれを反映しないと利用者に誤った「削除されうる範囲」を伝えてしまう。
        /// settings が null、または DefaultGroup の取得に失敗した場合のみ、BuildSetup の
        /// DefaultGroupUnavailable 相当としてセンチネル由来のエントリを除外する。表示順序は決定的にするため
        /// Ordinal でソートする。
        /// </summary>
        internal static IReadOnlyList<string> CollectManagedGroups(in RuleOverviewCache overviewCache, AddressableAssetSettings settings)
        {
            // GroupDefault() のセンチネルを使う有効エントリが1件も無ければ DefaultGroup を取得しない
            // （BuildSetup と同じく、不要な Addressables アクセスを避ける）。
            var usesDefaultGroupSentinel = overviewCache.Rules.Any(rule =>
                AddressTellerSettings.IsRuleEnabled(rule.RuleType.FullName)
                && rule.Entries.Any(e => e.HasAddress && e.GroupName == AddressRuleBuilderImpl.DefaultGroupSentinel));

            string resolvedDefaultGroupName = null;
            if (usesDefaultGroupSentinel && settings != null)
            {
                // settings.DefaultGroup は通常 null を返さず未設定時は自動作成するが、その自動作成自体が
                // 失敗する異常系に備えて BuildSetup と同様に try/catch する。
                try
                {
                    resolvedDefaultGroupName = settings.DefaultGroup?.Name;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[AddressTeller] Failed to retrieve AddressableAssetSettings.DefaultGroup: {ex.Message}.");
                }
            }

            var groups = new HashSet<string>();
            foreach (var rule in overviewCache.Rules)
            {
                if (!AddressTellerSettings.IsRuleEnabled(rule.RuleType.FullName)) continue;
                foreach (var entry in rule.Entries)
                {
                    if (entry.GroupName == null || !entry.HasAddress) continue;

                    var groupName = entry.GroupName == AddressRuleBuilderImpl.DefaultGroupSentinel
                        ? resolvedDefaultGroupName
                        : entry.GroupName;
                    if (groupName == null) continue; // センチネルが未解決（DefaultGroup 取得不可）
                    groups.Add(groupName);
                }
            }
            return groups.OrderBy(g => g, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// 現在キャッシュされているルール概要を返す。未構築の場合は <see cref="RefreshRuleOverviewCache"/> で構築する。
        /// </summary>
        internal static RuleOverviewCache GetRuleOverviewCache()
            => s_ruleOverviewCache ??= RefreshRuleOverviewCache();

        /// <summary>
        /// <see cref="RuleCollector.CollectRules()"/> からルール概要キャッシュを再構築し、static キャッシュへ格納する。
        /// <see cref="BuildRuleOverviewCache"/>（純粋関数）で組み立てた後、ここで各ルールクラスの MonoScript を
        /// 解決して詰め直す。AssetDatabase.FindAssets はルール数に比例したコストがかかるため、
        /// この再構築のタイミング（ドメインリロードごとに1回）でのみ呼び、UI 再構築（Project Settings 画面の
        /// 描画のたび）では呼ばないようにする。
        /// </summary>
        internal static RuleOverviewCache RefreshRuleOverviewCache()
        {
            var cache = BuildRuleOverviewCache(RuleCollector.CollectRules());

            var rulesWithScript = cache.Rules
                .Select(r => new RuleClassOverview(r.RuleType, r.Order, r.Entries, r.ConfigureError, FindScriptForType(r.RuleType)))
                .ToArray();
            cache = new RuleOverviewCache(rulesWithScript, cache.DuplicateOrders);

            s_ruleOverviewCache = cache;
            return cache;
        }

        /// <summary>
        /// 与えられたルール一覧から概要キャッシュを構築する純粋関数。Configure() はルールごとに try/catch し、
        /// 例外が発生したルールも他のルールの処理をブロックせずスキップする（例外時は <see cref="RuleClassOverview.ConfigureError"/>
        /// にメッセージを記録し <see cref="RuleClassOverview.Entries"/> は空）。
        /// AssetDatabase 等の Unity API には依存しないため、各 <see cref="RuleClassOverview.Script"/> は常に null
        /// になる（MonoScript の解決は呼び出し元の <see cref="RefreshRuleOverviewCache"/> が別途行う）。
        /// </summary>
        internal static RuleOverviewCache BuildRuleOverviewCache(IReadOnlyList<AddressRuleBase> rules)
        {
            var ruleOverviews = new List<RuleClassOverview>(rules.Count);

            foreach (var rule in rules)
            {
                var type = rule.GetType();
                IReadOnlyList<RuleEntryOverview> entryOverviews = Array.Empty<RuleEntryOverview>();
                string configureError = null;

                try
                {
                    var builder = new AddressRuleBuilderImpl(type.Name);
                    rule.Configure(builder);
                    entryOverviews = builder.Entries
                        .Select(e => new RuleEntryOverview(e.GroupName, e.Description, e.AddressSelector != null, e.LabelSelectors.Count, e.RuleIndex))
                        .ToArray();
                }
                catch (Exception ex)
                {
                    configureError = $"{ex.GetType().Name}: {ex.Message}";
                }

                ruleOverviews.Add(new RuleClassOverview(type, rule.Order, entryOverviews, configureError, script: null));
            }

            ruleOverviews = ruleOverviews
                .OrderBy(r => r.Order)
                .ThenBy(r => r.RuleType.Name, StringComparer.Ordinal)
                .ToList();

            var duplicateOrders = RuleCollector.FindDuplicateOrders(rules)
                .OrderBy(g => g.Key)
                .Select(g => new DuplicateOrderGroup(
                    g.Key,
                    g.Select(r => r.GetType().Name).OrderBy(n => n, StringComparer.Ordinal).ToArray()))
                .ToArray();

            return new RuleOverviewCache(ruleOverviews, duplicateOrders);
        }

        private static MonoScript FindScriptForType(System.Type type)
        {
            foreach (var guid in AssetDatabase.FindAssets($"t:MonoScript {type.Name}"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                if (script != null && script.GetClass() == type)
                    return script;
            }

            return null;
        }
    }
}
