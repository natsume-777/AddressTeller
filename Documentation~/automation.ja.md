[English](./automation.md)

# 自動化 API

AddressTeller は、Unity Editor の中で動くコード（AI エージェント、スクリプト、Editor のメインスレッドで C# を実行できる任意のツール）から操作できます。入口は静的クラス `AddressTeller.Editor.AddressTellerAutomation`（アセンブリ `AddressTeller.Editor`）です。

読み取りは自由にできます。何かを変更するときは 2 段階です。まず何も書かない**プレビュー**（preview。変更内容を確認する第 1 段階）を呼んで `PlanId`（計画の識別子）を受け取り、次にその `PlanId` を渡して**実行**します。実行では計画をもう一度計算し、まだ同じ計画のときだけ実行します。

最初に `AddressTellerAutomation.Describe()`（自己記述）を呼んでください。操作の一覧と引数、`Outcome`（結果の区分）と `RefusalReason`（拒否の理由）の語彙と推奨行動、推奨ワークフロー、判断に効く設定値を JSON で返すので、エージェントはパッケージ自身から API を学べます。この文書は、実行手段によって変わる部分と、安全規則の理由を扱います。その JSON が何を約束し何を約束しないかは [Describe](#describe) を参照してください。

## Safety model

安全モデル（何を人間に確認させ、何を機械的に照合するか）の節です。

- **`PlanId` は照合であって、承認ではありません。** プレビューの `PlanId` を渡すと、AddressTeller は計画を計算し直し、同一のときだけ実行します。そうでなければ `Refused`（拒否）で `RefusalReason` は `PlanMismatch` です。`PlanId` を受け取った呼び出し側がそのまま渡し返せるので、人間が同意したかどうかは何も示しません。実行の前に、プレビューの `Summary.Text` と `Cautions`（注意）を人間に見せてください。
- **次の操作は、先に人間に確認します。** 2 段階操作は、どれも実行の前にプレビューを人が見る必要があります。特に次の操作のプレビューは、間違いの代償が大きいか AddressTeller では元に戻せないため、確認が必要だと明記しています。プレビューが `Details.StaleRemovalCount`（削除するエントリの件数）が 0 より大きい `ApplyAll`、`ClearAll`、`RestoreSnapshot`（どちらのモードも）、`RemoveEntriesForMissingAssets`、`DeleteSnapshot`。
- **件数上限は、確認済みの実行を止めません。** `MaxStaleRemovalsPerRun` は、対話しない経路（インポート時の自動適用、`ApplyAllCLI`、`ApplyWithValidateCLI`）の安全弁です。`PlanId` で確認済みの `ApplyAll` は、これでは止まりません。件数を確かめる場所はプレビューだからです。プレビューの `Details.ExceedsConfiguredLimit` が `true` なら、実行の前に人間に確認してください。
- **`AddressTellerService` ではなくファサード（`AddressTellerAutomation`）を使ってください。** `AddressTellerService.ApplyAll` などは、プレビューも `PlanId` も無しにすぐ書き込む、既存の公開 API です。エージェントは `AddressTellerAutomation` を使ってください。
- **インポート時の自動適用（Auto-apply on import）は、ファサードを経由しません。** ON のとき（`RefreshAssetDatabase` の `Details.AutoApplyOnImport`、`Describe()` の `AutoApplyOnImport`）、アセットのインポートはプレビューなしで Addressables のエントリを書き込み、`PlanId` も関わりません。ファイルを編集・チェックアウトしただけのエージェントが、それだけで書き込みを起こすことがあります。確認済みの操作が書き込んでいる間は、何を書くかは操作自身が決めるので、届いたインポート通知は自動適用が無視します。
- **`RefreshAssetDatabase` は、インポート時の自動適用を起動しうる操作です。** 取り込み自体が引き金になるためです。そのため Refresh は、プレビューや実行の中ではなく、1 段階の独立した操作にしています。
- AddressTeller の設定ファイル、ラベル台帳、スナップショットのファイルを、この API を通さずに自分で編集・削除しないでください（スナップショットの削除は `DeleteSnapshot` で行います）。壊れたファイルは `SettingsLoadFailed`・`LedgerLoadFailed`・`SnapshotLoadFailed` として報告されます。直すのは人間です。

## 操作の一覧

操作はすべて静的メソッドで、`AddressTellerOperationResult`（操作の結果）を返します。ただし `Describe` と `GetLastResultJson` は JSON テキストを返します。`GetLastResultJson` は、結果ファイルを読めない、または結果として解釈できないときは、理由を載せた `Failed` の結果の JSON を返します。どれも例外を投げません。前提を満たさなければ `Refused` と `RefusalReason`、想定外の例外は `Failed`（失敗）です。呼び出しは Editor のメインスレッドで行います。結果を返す操作は（`RefreshAssetDatabase` を除く）、省略可能な引数 `detailLimit` で結果の各詳細配列の長さを切り詰められます。`Summary` と変更セットの件数は常に全件の数で、何かを切ったときは `Truncated` が `true` になります。

| 分類 | 操作 | 備考 |
|---|---|---|
| Sync（同期） | `RefreshAssetDatabase` | Editor の外で変えられたファイルを取り込みます。1 段階。`Details.CompilationStarted` と `Details.AutoApplyOnImport` を返します。 |
| Read（読み取り） | `Validate`、`ListUnmatchedAssets`、`PreviewAssets`、`PreviewGroup`、`PreviewRule`、`Explain`、`ListSnapshots`、`CompareSnapshots`、`CompareSnapshotWithCurrent`、`GetLastResultJson`、`Describe` | 何も書きません。完了した読み取りの `Outcome` は `Executed` で、これは読み取りが終わったことだけを意味します。`PreviewAssets`・`PreviewGroup`・`PreviewRule` は読み取り専用のプレビューで、`PlanId` は返しません。 |
| AppendOnly（追加のみ） | `SaveSnapshot` | スナップショットのファイル（種別 `Manual`）を 1 つ足すだけです。`planId` は取りません。 |
| TwoStep（2 段階） | `ApplyAll`、`UndoLastApply`、`ClearAll`、`RestoreSnapshot`、`RemoveUnusedManagedLabels`、`RemoveEntriesForMissingAssets`、`DeleteSnapshot` | `planId` なしはプレビュー。そのプレビューの `PlanId` を渡すと、計算し直し、照合してから実行します。 |

`Validate` は `CheckCLI` と同じ評価を行い、`CheckCLI` が同じ状態で返す終了コードを `Details.CheckExitCode` に入れます（0 は差分も問題もなし、1 はルールを適用すると Addressables が変わる、2 は問題あり）。これは結果の中のデータです。`CheckCLI` プロセス自体の終了コードは別のもので、この API では変わりません。

`ApplyAll(planId = null, validateFirst = true)` は、Apply with Validate が止まる種類の問題があると `ValidationFailed` で拒否します。人間が問題を承知のうえで適用すると決めたときだけ `validateFirst: false` を渡してください。これは計画の一部なので、もう一方の値で取ったプレビューの `PlanId` は `PlanMismatch` になります。`ClearAll` は `scope`（既定は `Managed`＝AddressTeller が所有するグループのエントリだけ。`All` は全エントリ）を取り、`RestoreSnapshot` は既定値のない `mode`（`Additive` か `Exact`）を取ります。選択を意識的に行わせるためです。引数と既定値の全体は `Describe()` にあります。

## 推奨ワークフロー

1. 最初に `RefreshAssetDatabase()` を呼び、Editor の外で変えられたファイルを取り込みます。`Details.CompilationStarted` が `true` なら待ちます。コンパイルが終わってドメインがリロードされるまで、呼び出しは `Compiling` で `Refused` になります。`Details.AutoApplyOnImport` が `true` なら、Refresh 自体がエントリを書き込んだ可能性があります。
2. 読み取り系の操作で状態を調べます。普通は `Validate` から始めます。
3. 作業の開始時に `SaveSnapshot()` を呼びます。`UndoLastApply` と `RestoreSnapshot` の直前にも呼んでください。この 2 つは、AddressTeller では元に戻せません。
4. `planId` なしで呼んでプレビューを得ます。`Summary.Text` と `Cautions` を人間に見せます。`ApplyAll` では、`Details.StaleRemovalCount`・`Details.ExceedsConfiguredLimit`・`Details.UndoAvailable` も見ます。
5. プレビューの `PlanId` を渡して、もう一度呼びます。`AppliedChanges`（実際に変えた差分）をプレビューの `PlannedChanges`（計画していた差分）と比べます（`PlannedMatchesActual`）。
6. プレビューの後にファイルを変えたら、実行の前にもう一度 `RefreshAssetDatabase()` を呼びます。状態が変わったことは `PlanMismatch` で報告されます。何かが動いた合図として扱い、新しいプレビューを人間に見せ直してください。新しい `PlanId` で自動的にやり直すループにはしないでください。

## `RefusalReason` ごとの推奨行動

`Outcome` と `RefusalReason` は開いた語彙です。知らない値は、成功ではなく問題として扱ってください。

| `RefusalReason` | 意味 | すること |
|---|---|---|
| `PlayMode` | Editor が Play Mode です。 | 人間に Play Mode の停止を頼み、再試行します。 |
| `Compiling` | Editor がスクリプトをコンパイル中です。 | 待って再試行します。 |
| `Updating` | Editor がアセットをインポート中です（`isUpdating`）。 | 待って再試行します。 |
| `Reentrant` | AddressTeller の自動化操作がすでに実行中です。 | 待って再試行します。 |
| `AddressablesNotConfigured` | プロジェクトに Addressables の設定がありません。または、ルールを評価する操作（プレビューでも実行でも）で、設定に書き込み可能なグループが 1 つもありません（Addressables のデフォルトグループを読むとグループが作られてしまい、プレビューや読み取りは書き込んではならず、実行も計画していないものを書いてはならないため）。 | 人間に Addressables の設定、または Addressables Groups ウィンドウでの書き込み可能なグループの作成を頼みます。 |
| `SettingsLoadFailed`、`LedgerLoadFailed` | AddressTeller の設定ファイルまたはラベル台帳を読み込めませんでした（理由は `Message`）。 | 人間がファイルを直します。自分で編集・削除しないでください。 |
| `RuleConfigureFailed` | ルールの `Configure()` が例外を投げた、または設定が矛盾しています。 | 人間がルールを直します。 |
| `ValidationFailed` | `validateFirst` が、止めるべき問題を見つけました。 | `Validate` の結果を人間に見せます。 |
| `DuplicateAssetEntry` | 同じアセットのエントリが 2 つ以上のグループにあります。 | 人間が手動か、存在しないアセットの修復で整理します。[トラブルシューティング](operations.ja.md#トラブルシューティング)を参照。 |
| `SnapshotSaveFailed`、`SnapshotLoadFailed` | スナップショットを保存または読み込めませんでした。 | 人間に保存先フォルダまたはファイルの確認を頼みます。 |
| `NoUndoTarget` | 戻す先の自動スナップショットがありません。 | 何もせず、人間に伝えます。 |
| `PathOutOfScope` | パス引数が、操作の受け付ける範囲の外です。プロジェクトのアセットフォルダまたはスナップショットフォルダの外、スナップショットのファイル名の規則に合わない、存在しない、のいずれか。 | 引数を直します（どれかは `Message`）。ファイルを Editor の外で足したばかりなら、先に `RefreshAssetDatabase` を呼びます。 |
| `InvalidArgument` | 引数が、存在しないもの（グループ、ルールクラス、enum の値）を指しています。 | 引数を直します（どれかは `Message`）。 |
| `OwnershipUnknown` | スコープ `Managed` の `ClearAll` で、グループの所有を判定できませんでした。 | 人間に確認を頼みます。 |
| `PlanMismatch` | プレビューの後に状態が変わりました。結果は新しい計画と、前の計画との差の要約を含みます。 | 新しいプレビューを人間に提示し直します。新しい `PlanId` で自動的にループしないでください。 |
| `UnresolvedPackages` | manifest にあるパッケージが解決されていないため、その中のアセットが存在しないように見えるだけの可能性があります（`RemoveEntriesForMissingAssets`）。 | 人間にパッケージの導入・修復を頼み、`RefreshAssetDatabase` からやり直します。 |
| `AutoSnapshotProtected` | 自動スナップショットは AddressTeller が回すローテーションの対象で、API からは削除できません（`DeleteSnapshot`）。 | 何もせず、ローテーションに任せます。 |

## 戻し方

実行の後に戻る先が残るかどうかは、操作によって違います。結果の `PreExecutionSnapshotPath` は、書き込みの前に取ったスナップショットです（取っていれば）。Restore は、アセットが存在しなくなったエントリをスキップし、エントリを削除することは決してありません。

| 操作 | 実行前のスナップショット | 戻し方 |
|---|---|---|
| `ApplyAll` | `AutoSnapshotBeforeApplyAll` が ON のとき、`Auto/` のスナップショット（プレビューの `Details.UndoAvailable`）。 | `UndoLastApply`。OFF のときは何も取りません。自分で `SaveSnapshot` したスナップショットだけが、存在していたエントリのアドレス・グループ・ラベルを戻せます（`Exact` は、スナップショットにないラベル、たとえば適用が付けたラベルも外します）。適用が足したエントリは残ります。 |
| `UndoLastApply` | なし。 | 事前に `SaveSnapshot` していなければ、戻す手段はありません。していれば `RestoreSnapshot` で、そのスナップショットのエントリが戻ります。 |
| `ClearAll` | `Clear/` のスナップショット（常に）。保存できなければ何も削除しません。 | そのパスで `RestoreSnapshot`。 |
| `RemoveEntriesForMissingAssets` | `Clear/` のスナップショット（常に）。 | そのパスで `RestoreSnapshot`。Restore は、アセットがまだ無いエントリをスキップするので、アセットが戻るまでエントリは戻りません。 |
| `RestoreSnapshot`（どちらのモードも） | なし。 | 先に `SaveSnapshot` してください。`Additive` も、復元するエントリのアドレスとグループを上書きします。`Exact` は、スナップショットにないラベルも外します。 |
| `RemoveUnusedManagedLabels` | なし。 | 戻せません。ラベル定義はスナップショットに含まれません。 |
| `DeleteSnapshot` | なし（消す対象がスナップショット）。 | 戻せません。 |

`Auto/` フォルダはメニューと共有です。メニューの `Apply All` と `Apply with Validate`、およびこの API の `ApplyAll` は、同じフォルダに保存し、同じローテーション（`AutoSnapshotRetention`）で回ります。エージェントの `ApplyAll` の後、人間が `Tools/AddressTeller/Undo Last Apply` を実行すると、戻る先はエージェントの実行前の状態で、人間自身の前回の適用の前ではありません。

## 結果の受け取り方

基本は、呼び出しの返り値で受け取ることです。実行手段のタイムアウトは、操作に見合う長さにしてください。全アセットを全ルールで評価する操作（`Validate`、`ApplyAll` のプレビュー）は、プロジェクトが大きいほど時間がかかります。

実行手段がタイムアウトしても、始まった操作は最後まで走ります。その間に別の呼び出しをすると、Editor のメインスレッドがふさがっているため、待たされるか、まったく実行されないことがあります。つまりタイムアウトは失敗ではなく、まず操作をやり直すべきではありません。結果を回収する手順です。

1. 操作を呼び直す前に `GetLastResultJson()` を呼びます。結果ファイルの内容をそのまま返します。記録がなければ空文字です。
2. 自分の結果か確かめます。`Operation` が呼んだ操作と同じで、`RequestedPlanId` が渡した `PlanId` と同じなら自分のものです（`PlanId` だけは違うことがあります。状態が変わったことによる拒否は、新しい計画の ID を `PlanId` に入れるためです）。
3. `Outcome` と `FinishedAtUtc` が空の結果は、実行中の記録です。その `EditorPid` が現在の Editor の `EditorPid`（`Describe()` にもあります）と違えば、書き込み中に Editor が止まっています。`PreExecutionSnapshotPath` を人間に示し、`Validate` で状態を確かめます。同じなら Editor は再起動していません。少し待ってから、もう一度ファイルを読んでください。
4. 呼び出しが別のコマンドの後ろで待たされ、実行されなかったときは、少し待ってから呼び直します。
5. 同じ `PlanId` を 2 回実行しても、二重には適用されません。2 回目は `PlanMismatch` か `NoChanges` です。
6. 書き込み系の操作を、ジョブやコマンドの cancel で止めないでください。

結果ファイルは、プロジェクトルートの `Library/AddressTeller/LastOperationResult.json` です（パスは `Describe()` にも出ます）。書くのは、2 段階操作の実行呼び出し（`planId` ありの呼び出し）だけで、2 回書きます。Addressables への最初の書き込みの直前（実行前スナップショットの後）に、`Outcome` と `FinishedAtUtc` が空で `WriteStarted` が `true` の結果を 1 回、操作が終わったときに最終結果で上書きします。操作に入る前に止められた呼び出し（Play Mode、コンパイル中、インポート中、別の操作の実行中、設定または Addressables が使えない）は、ファイルに触りません。プレビュー、読み取り系、`Describe`、`GetLastResultJson`、`RefreshAssetDatabase`、`SaveSnapshot` は書かないので、回収したい結果を上書きしません。ファイルの書き込みに失敗しても、操作の結果は変わりません。メニューと Snapshot Manager ウィンドウの経路は書きません。

このファイルと結果 JSON のパスと構造は、[互換性ポリシー](compatibility.ja.md#10-automation-api-の結果-json)の対象です。

## 用語表

| 用語 | 意味 |
|---|---|
| Preview（プレビュー） | 2 つの意味を区別します。2 段階操作の**プレビュー**は、`planId` なしの呼び出しです。何も書かず、`PlanId` を返します（2 段階の第 1 段階）。**読み取り専用のプレビュー**（`PreviewAssets`・`PreviewGroup`・`PreviewRule`）は、ルールを適用すると何が変わるかを示す読み取り操作で、`PlanId` を返さず、何かの第 1 段階でもありません。 |
| `PlanId` | プレビューが計算した計画の識別子。渡し返すと、状態が変わっていなければ、その計画をそのまま実行します。形式は契約外です。人間の承認ではありません。 |
| `PlannedChanges` / `AppliedChanges` | `PlannedChanges` は操作が変えるつもりの差分（プレビュー、またはこれを埋める読み取り操作）。`AppliedChanges` は実行が実際に変えた差分で、実行の前後を測って得ます。`PlannedMatchesActual` は両者が等しいかを表します。 |
| `Drift` | `CheckCLI` のレポートのキーで、ルールと Addressables の間のまだ適用されていない差。1 つの操作に属する `PlannedChanges` とは別のものです（ただし `Validate` は、同じ種類の差を `PlannedChanges` に入れます）。 |
| Managed | `ClearAll` のスコープ `Managed` では、AddressTeller が所有するグループ（ルールが `Address()` で宣言したグループ）。`RemoveUnusedManagedLabels` では、AddressTeller がラベル台帳に名前を記録したラベル。 |
| `Outcome` | `Previewed`（プレビュー済み）、`NoChanges`（変更なし）、`Executed`（実行済み）、`Refused`（拒否）、`Failed`（失敗）。`Refused` は前提を満たさず何も書いていない状態。`Failed` は完了できなかった状態（例外、書き込みの失敗など）で、`WriteStarted` が `true` なら途中まで適用されたかもしれません（`PartiallyApplied`）。 |
| `WriteStarted` | 操作が Addressables への書き込み（`DeleteSnapshot` ではファイルの削除）に着手したか。`SaveSnapshot` はスナップショットのファイルしか書かないので、常に `false` です。 |

## 実行手段

Editor のメインスレッドで C# を実行できる手段なら何でも使えます。Unity CLI、Editor スクリプト、テストなどです。呼び出し自体は実行手段に依存しません。以下は Unity CLI を使った一例です。コマンドラインのオプションは Unity CLI のもので、バージョンによって変わりえます。ここに書いた `script eval`（`--timeout` と `--detach`）と `unity job status` の挙動は、`com.unity.pipeline` パッケージ 1.0.1 で確認したものです。

`unity command script eval` を使ってください。`--timeout` は秒単位です（既定は 30）。古い `unity command eval` は使わないでください。以前の `com.unity.pipeline`（0.6.0-exp.1）では、`--timeout` を指定しても 5 秒で呼び出しを打ち切りました。また Unity CLI は、これが非推奨で `script eval` を使うよう警告します。

```
unity command script eval --code "return AddressTeller.Editor.AddressTellerAutomation.Describe();" --project-path <project> --timeout 60
```

プレビュー、続いてそこで得た `PlanId` での実行です。

```
unity command script eval --code "return AddressTeller.Editor.AddressTellerAutomation.ApplyAll().ToJson();" --project-path <project> --timeout 300
unity command script eval --code "return AddressTeller.Editor.AddressTellerAutomation.ApplyAll(\"<PlanId>\").ToJson();" --project-path <project> --timeout 300
```

引用符の扱いはシェルによって違います。返した文字列がどう表示されるかは、ツールと出力形式によります（出力が JSON のときはエスケープされることがあります）。`ToJson()` のテキストを返し、それを解析してください。

### Unity CLI のジョブを使う場合

待ちたくないほど時間のかかりうる操作は、`unity command script eval --detach` でジョブとして開始でき、ジョブ ID が返ります。`unity job status <jobId>` は、ジョブの状態と、終わっていればその結果を返します（実行中でも応答します）。`unity job wait <jobId>` は終了を待ちます。2 つの制約があります。

- ジョブはドメインのリロードを越えません（Unity CLI がそう表示します）。`RefreshAssetDatabase` はジョブにせず、同期で呼んでください。スクリプトのコンパイルが始まることがあり、その後のリロードでジョブの結果が失われるおそれがあります。
- 書き込み系の操作を実行中のジョブを cancel（`unity job cancel`）しないでください。すでに実行中の同期処理にどう作用するかは確認しておらず、途中で切れた操作は中途半端な状態を残すおそれがあります。回収は `GetLastResultJson()` で行ってください。

結果ファイルは Unity CLI にもジョブにも依存しないので、どの実行手段を使っても `GetLastResultJson()` は同じように使えます。

## Describe

`Describe()` は、呼び出し側が最初に読むための JSON テキストを返します。含まれるのは、パッケージのバージョン、結果 JSON の `SchemaVersion`、Editor のプロセス ID、操作ごとの分類・引数・既定値、`Outcome` と `RefusalReason` の語彙と推奨行動、推奨ワークフロー、結果の受け取り方、安全上の注意、判断に効く設定値（`MaxStaleRemovalsPerRun`、`AutoSnapshotBeforeApplyAll`、`AutoApplyOnImport` など）です。拒否はしません。Play Mode 中、コンパイル中、設定ファイルが壊れているときでも動き、読めない値は空にして `Settings.Error` に理由を載せます。`Documentation` フィールドは、この文書を指します。

`Describe()` の JSON は**契約外**です。**英語のみ**で書かれ（この日本語版を読む場合も同じです）、キーや文言はどのリリースでも変わりえます。その形に依存するコードを組むのではなく、読んで使ってください。ほかの操作の結果 JSON（`AddressTellerOperationResult`）は契約です。[互換性ポリシー](compatibility.ja.md#10-automation-api-の結果-json)を参照してください。
