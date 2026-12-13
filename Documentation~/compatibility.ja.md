[English](./compatibility.md)

# 互換性ポリシー

## 適用範囲と発効時期

`0.x` の間は、破壊的変更がマイナーリリースに含まれることがあります。含まれる場合は [CHANGELOG.ja.md](../CHANGELOG.ja.md) で **BREAKING** と明記します。`1.0.0` 以降は、この文書が契約になります。破壊的変更はメジャーリリースに限定され、対象APIを `[Obsolete]` にするリリースを少なくとも1回挟んでから行われます（[廃止プロセス](#廃止プロセス10以降)を参照）。

この文書は列挙主義です。網羅的な説明ではなく、以下に明示的に列挙したものだけが SemVer の保証対象です。列挙されていないものは、現状たまたま安定していても、予告なくマイナー・パッチリリースで変わりえます。[保証対象外のもの](#保証対象外のもの)も参照してください。

このポリシーが発効した（`1.0.0` 以降の）SemVer 適用ルール:

- **メジャー** — [保証対象](#保証対象)に列挙したものへの破壊的変更
- **マイナー** — 後方互換な追加（新規型・新規メンバー・enum値の末尾追加・新規CLIフラグ・安全な既定値を持つ新規設定フィールド等）
- **パッチ** — 以下の契約を一切変更しないバグ修正

## 保証対象

### 1. 公開C# API

対象アセンブリ: `AddressTeller.Core`（namespace `AddressTeller`。ルール検査ヘルパー `AddressTeller.Testing.RuleInspector` もこのアセンブリに属する）と `AddressTeller.Editor`（namespace `AddressTeller.Editor`）。この2アセンブリの public/protected サーフェスが契約です。

正本は承認テストのベースラインファイルです: `Tests/Editor/PublicApiApproval/PublicAPI.AddressTeller.Core.approved.txt` と `PublicAPI.AddressTeller.Editor.approved.txt`。これらのファイルへの変更のうち純粋な追加でないものは、下記の破壊的/非破壊的リストに照らして分類してください。承認ベースラインは機械的な検知手段であり、それ自体が分類基準ではありません（例: 既存メソッドへの既定値付きオプション引数の追加は承認ファイルの既存行を書き換えますが、下記では非破壊的に分類されます）。承認テスト（`PublicApiApprovalTests`）は未承認のサーフェス変更を検知して失敗するため、リリース時点でのこの2ファイルの差分は、その分類の出発点であり、結論そのものではありません。

**破壊的（メジャー）**:
- public/protected な型・メンバーの削除
- public/protected な型・メンバーのリネーム
- メソッド/プロパティのシグネチャ変更（引数の型・順序、戻り値の型、必須引数の追加）
- 可視性の縮小（例: `public` → `internal`、継承可能なクラスからの `protected` メンバー削除）
- 型の namespace またはアセンブリの変更
- これまで unsealed だった public クラスの sealed 化、その他拡張ポイントの除去
- public/protected なフィールド・イベントの型の変更（より抽象的な型への変更を含む）

**非破壊的（マイナー）**:
- public/protected な型・メンバーの新規追加
- 既存メソッドへの、既定値付きオプション引数の追加（既存の呼び出し元から見えるシグネチャは変わらない）
- 引数の型をより汎用的な型へ拡張すること（既存呼び出し元のオーバーロード解決に影響しない場合）
- ルールビルダーのインターフェース（`IAddressRuleBuilder` / `IAddressRuleGroupBuilder` / `ILabelRuleBuilder`）への新規メソッド追加。これらのインターフェースは内部（`AddressRuleBuilderImpl`）でのみ実装され、ルール作成者は利用するだけで実装することを想定していないため、通常のインターフェース破壊的変更（メンバー追加が全実装者を壊す）の懸念は当てはまらない。

### 2. `-executeMethod` エントリポイント

コマンドラインから完全修飾名で呼び出されるため、リネームをコンパイラが検知できず、実際にCIを実行して初めて壊れていることが分かります。上記の公開API一般則とは独立に保証対象とし、公開APIの承認テストで既に検知される場合であっても、リネームは破壊的変更として扱います。

- `AddressTeller.Editor.AddressTellerMenu.ApplyAllCLI`
- `AddressTeller.Editor.AddressTellerMenu.ApplyWithValidateCLI`
- `AddressTeller.Editor.AddressTellerMenu.CheckCLI`
- `AddressTeller.Editor.AddressTellerMenu.ClearCLI`

### 3. コマンドライン引数

`AddressTellerCliArgs.TryParse` がパースします（正本: `Editor/EntryPoints/AddressTellerCliArgs.cs`）。

| フラグ | 値 | 省略時の既定 |
|---|---|---|
| `-addressTellerReport <path>` | 任意のファイルパス | レポートを出力しない |
| `-addressTellerReportFormat <format>` | `json`, `junit` | `-addressTellerReport` の拡張子から推定（`.xml` → `junit`、それ以外 → `json`）。レポートパスも未指定なら値なし |
| `-addressTellerDisableRules <names>` | カンマ区切りのルールクラス完全修飾名 | 空（追加除外なし） |
| `-addressTellerConfirmClear` | 値を取らない存在フラグ | 未指定（`ClearCLI` は意図的な拒否として扱う） |
| `-addressTellerClearScope <scope>` | `all`, `managed` | `managed` |
| `-addressTellerFailOnUnmatched` | 値を取らない存在フラグ | 未指定（`CheckCLI` は未登録のアセットを失敗として扱わない。ほかのエントリポイントはこのフラグを無視する） |

`managed` が対象にするのは AddressTeller が所有するグループである。所有権の現在の定義は
[設計上の決定事項: 削除は資産単位の所有権で判定する](design-decisions.ja.md#削除は資産単位の所有権で判定する)
を参照。本節が固定するのはフラグの名前と値語彙であり、この所有権の定義そのものではない——
何を所有とみなすかの変更は CHANGELOG.md に記載されるが、本節の変更にはあたらない。

`-addressTeller` で始まらない引数は無視されます——Unity 自身がこのパッケージと無関係な引数を数多く渡してくるためです。`-addressTeller` で始まるのに上記いずれのフラグにも一致しない引数はパースエラー（exit code 3）になります。これは、成功したように見えながら実は何もしていないフラグ名の typo（例: `-addressTellerRepot`）を検知するためです。

**非破壊的**: 新規フラグの追加、既存フラグの値語彙への新しい値の追加（例: `-addressTellerClearScope` の3つ目の値）。

**破壊的**: フラグ名の変更、値語彙からの値の削除、フラグ省略時の既定値の変更、`-addressTeller` で始まる未知の引数をエラーとして扱うかどうかの変更。

### 4. Exit Code

`Documentation~/operations.ja.md` より。

`CheckCLI`（読み取り専用。書き込みを一切行わない）:

| exit code | 意味 |
|---|---|
| 0 | 差分なし・問題なし |
| 1 | ドリフトあり（差分あり、Validation エラーなし） |
| 2 | Validation エラーあり、または（`-addressTellerFailOnUnmatched` 指定時のみ）ルールが宣言したフォルダ配下に、どのルールからもアドレスもラベルも付かないアセットが1件以上ある |
| 3 | 実行環境エラー（`AddressableAssetSettings` 不在・引数不正・`-addressTellerDisableRules` に未知のルールクラス名を指定・レポート書き込み失敗・設定ファイルの読み込み失敗、または予期しない例外） |

`ApplyAllCLI` / `ApplyWithValidateCLI`（成功時に書き込みを行う。exit code は差分の有無に依存しない）:

| exit code | 意味 |
|---|---|
| 0 | 差分の有無を問わず、適用に成功した |
| 2 | Validation エラーあり |
| 3 | 実行環境エラー（`AddressableAssetSettings` 不在・引数不正・`-addressTellerDisableRules` に未知のルールクラス名を指定・レポート書き込み失敗・設定ファイルの読み込み失敗、または予期しない例外） |

この2メソッドは 1 を返しません——Apply が完了した以上、何かを変更したこと自体は失敗ではないからです。差分だけを（適用せずに）検出したい場合は `CheckCLI` を使ってください。

`ClearCLI`:

| exit code | 意味 |
|---|---|
| 0 | クリア完了 |
| 2 | 同一アセットが2つ以上の Addressables グループに同時にエントリを持つ状態（`ValidationStatus.DuplicateAssetEntry`）を検出し、クリア前スナップショットを保存する前に中止した |
| 3 | 実行環境エラー（`AddressableAssetSettings` 不在・引数不正・`scope=managed` で `ownedGroups` の信頼性を損なうルール構成エラー・スナップショット保存失敗・設定ファイルの読み込み失敗、または予期しない例外） |
| 4 | `-addressTellerConfirmClear` が指定されていないため拒否 |

上記いずれの `-executeMethod` 入口（`CheckCLI` を含む）も、各表に列挙した分岐のどれにも該当しない例外が到達した場合はそれを catch してログに出し、exit code 1（ドリフトありと区別できない）で終了させる代わりに exit code 3 で終了します。既知の失敗系（同一 GUID が2つ以上のグループに存在する状態など——`ValidationStatus.DuplicateAssetEntry`、[Enum](#enum) 参照）は、例外が送出される前に通常の結果として検出・報告されるため、実際にはこの catch に到達すること自体まれです。

新しい exit code 値の追加（いずれのCLI系統でも）は、既知のコードだけをチェックするCIスクリプトを必ずしも壊さないとしても、**メジャー**変更として扱います。理由は、CIスクリプトは既知コードごとの等値判定で分岐し「それ以外」を予期しない失敗区分として扱う書き方が一般的だからです（例: `case 0/1/2/3: ... ; default: ビルド失敗`）。新しいコードを追加すると、既存の分岐の意味が変わらなくても「それ以外」が捕捉する範囲が変わってしまいます。

### 5. レポート出力（JSON / JUnit XML）

内部型 `AddressTellerReportBuilder`（ここではロジックの所在を示すためだけに名前を挙げています。これ自体は公開APIの一部ではありません。[保証対象外のもの](#保証対象外のもの)参照）が生成し、公開型 `AddressTellerReportWriter` がファイルに書き出します。元となるのは公開型 `AddressTellerReport`（`Editor/Application/Reporting/AddressTellerReport.cs`）です。`JsonUtility` でシリアライズされるため、C# のフィールド名がそのまま（キャメルケース変換なしで）JSON キーになります。

**JSON キー**（インデントはネストを表す）:

```
Summary
  Added, Removed, Changed, Issues, ExitCode         (いずれも System.Int32)
Drift[]
  Guid, Path, ChangeType                            (System.String)
  Before / After
    Address, GroupName                              (System.String)
    Labels[]                                        (System.String)
Issues[]
  Path, Status, Message                             (System.String)
  Blocking, Ok                                      (System.Boolean)
Unmatched[]                                         (System.String。アセットパス、Ordinal 順)
Overlaps[]
  OverriddenRule, OverridingRule                      (System.String。ルールクラス名)
  Count                                               (System.Int32)
  ExamplePaths[]                                      (System.String。アセットパス、最大3件、Ordinal 順)
  Declared                                            (System.Boolean)
BundleDistribution                                  (常に存在する。詳細は下記の注記を参照)
  Bundles[]
    GroupName, Mode, SplitKey                        (System.String)
    AssetCount                                        (System.Int32)
  TotalLogicalBundleCount, UnknownGroupCount          (System.Int32)
  Disclaimer                                          (System.String)
SchemaVersion                                         (System.Int32)
```

**`Unmatched[]`**: いずれかのルールが宣言したフォルダ（`AddressRuleEntry.DeclaredFolders`。深さを問わず、大小文字を区別しない）の配下にあるのに、どのルールからもアドレスもラベルも付かなかったアセットのパス。`Match.InFolder(path, recursive: false)` で宣言したフォルダは直下の子だけが対象です。フォルダ自体、ルールが例外を送出したアセット、ラベル専用ルールだけにマッチしたアセットは含まれません。フォルダを宣言しないルール（生ラムダの `Where`）は何も寄与しません。`Match.Glob` の固定プレフィックスだけ、または `Not()` の内側にだけ宣言されたフォルダは、実在検査の対象ですが範囲にはなりません。報告専用で `Summary.ExitCode` には影響しませんが、`CheckCLI -addressTellerFailOnUnmatched` では空でないとき exit code 2 になります。このキーの追加では `SchemaVersion` を変えていません（任意キーの追加）。

**`Overlaps[]`**: 調べたアセットでアドレスが重なっているルールクラスの組ごとに1件。両方がアセットにマッチしてアドレスを出し、`OverridingRule` が `OverriddenRule` に `Order` で勝った組です（名前は `AddressRuleBase` 派生クラスの型名）。`OverriddenRule`、`OverridingRule`（Ordinal）、`Declared`（false が先）の順に並びます。`Count` はアセット数、`ExamplePaths` はそのうち Ordinal 順で小さいもの、`Declared` は上書きされる側のルールが `OverriddenBy<TRule>()` で宣言していれば true です。上書きされるクラスの一部の `Group()` の連鎖だけが宣言した場合、同じ組が `Declared` の値ごとに2回現れます。同点、ルール例外で書き込みが止まったアセット、ラベル専用ルールは数えません。一覧は `_strictRuleOverlaps` が ON かどうかに関わらず作られ、`Summary.ExitCode` には影響しません。`_strictRuleOverlaps` が ON のとき、未宣言の重なりは `Status` が `"UndeclaredRuleOverlap"` の `Issues[]` の要素にもなり、実行を失敗させうるのはこちらです。`ApplyAllCLI` は（検証しないので）この `Issues[]` の要素を除きますが、`Overlaps[]` は残します。JUnit 出力に重なり専用の testcase はなく、`UndeclaredRuleOverlap` は通常の Validation testcase です。このキーの追加では `SchemaVersion` を変えていません（任意キーの追加）。

**`Summary.Issues`**: `Issues[]` の総件数（`Summary.ExitCode` に影響しない報告専用の通知、例えば `DuplicateAddress` も含む）。`Summary.Issues` が0でないことは、それ自体では実行が失敗したことを意味しません——合否は `Summary.ExitCode` を確認してください。

**`BundleDistribution`**: このキーは常に JSON 出力に含まれ、省略されることも JSON の `null` になることもありません。`JsonUtility` は `UnityEngine.Object` を継承しない `[Serializable]` クラスの null 参照を表現する手段を持たないため、`BundleDistribution` が null であっても、全フィールドが C# の既定値（`Bundles: []`、`TotalLogicalBundleCount: 0`、`UnknownGroupCount: 0`、`Disclaimer: ""`）を持つオブジェクトとしてシリアライズされます（省略や `null` にはなりません）。この全既定値の形は、dry-run の `After` が null な場合、`AddressableAssetSettings` が渡されなかった場合、あるいはバンドル分布の算出処理自体が例外を投げた場合（内部でキャッチされ警告ログのみ出力）に現れます。消費者は、この「件数がすべて0・`Bundles[]` が空・`Disclaimer` が空文字」という組み合わせを「算出されなかった」ことを示すものとして扱うべきであり、「バンドル数0」を意味するわけではありません。

**値の語彙**:

- `ChangeType`: 固定文字列 `"Added"` / `"Removed"` / `"Changed"`。
- `Status`: `ValidationStatus` メンバーの名前（例: `"ConflictingAddress"`）。この一覧がどう増えうるかは [Enum](#enum) を参照。
- `Blocking`（`Issues[]` 内）: そのエントリの元になった issue の `ValidationResult.IsBlocking` をそのまま反映します——書き込み（Apply）を中止すべき issue なら true、報告専用の通知（例えば Apply を止めない `DuplicateAddress` エントリ）なら false です。これはレポートを生成したエントリポイントに関わらず Apply 自身のブロック基準を表します。`CheckCLI` の exit code は中止すべき書き込みが無いためこれとは異なる、より広い基準（`Ok` の否定のみ）を使います——ステータスごとの `Ok` と `Blocking` の固定された関係は [Enum](#enum) を参照してください。
- `Ok`（`Issues[]` 内）: そのエントリの元になった issue の `ValidationResult.IsOk` をそのまま反映します——issue が問題を表す場合は false、常に問題にならないステータスの場合は true、書き込み対象を含まない `DuplicateAddress` 通知の場合も true です（`Ok` が false かつ `Blocking` が false に同時になるのは、書き込み対象を含む方の `DuplicateAddress`——`HasWritableDuplicate` が true——です）。`Blocking` と組み合わせることで、ある issue が `CheckCLI` の exit code 2 判定（`!Ok` を使う）と Apply 系 CLI の exit code 2 判定（`Blocking` を使う——dry-run に関する但し書きは上の項目を参照）のどちらに数えられるかを消費者は判別できます。どちらの値も単独では実際の exit code を再現しません——`CheckCLI` の exit 1 は `Drift[]` にも依存し、実行の実際の exit code は常に `Summary.ExitCode` です。
- `Mode`（`Bundles[]` 内）: `BundleModeKind` メンバーの名前（`PackTogether`、`PackSeparately`、`PackTogetherByLabel`、`Unknown`）。
- `SplitKey`（`Bundles[]` 内）: `PackTogether` の場合は固定文字列 `"all"`。`Unknown` の場合は固定文字列 `"(unknown)"`（`BundleDistributionCalculator.UnknownSplitKey`）。`PackTogetherByLabel` の場合は、そのバンドルに属するアセットにラベルが無ければ固定文字列 `"(no labels)"`（`BundleDistributionCalculator.NoLabelsSplitKey`）、そうでなければアセットのラベルを Ordinal でソートして `|` で連結したもの。`PackSeparately` の場合はアセット識別子（この固定語彙には含まれません）。
- `Bundles[]` の順序: `GroupName`（Ordinal）→ `Mode` の基底の数値（文字列比較ではない）→ `SplitKey`（Ordinal）の順でソートされます。`BundleModeKind` に新しいメンバーを、既存メンバーの数値の間に挟まる値で追加するとこの並び順が変わります（[Enum](#enum)参照）。

**`SchemaVersion`**: 現在は `1`（`AddressTellerReport.CurrentSchemaVersion`）。上記の形状が、JSON を構造的にパースする消費者にとって暗黙に後方非互換になる変更を行うたびにインクリメントします（新規の任意フィールドを読むだけの場合は対象外）。`AddressTellerReport.FromJson` は、現在サポートしているバージョンより大きい `SchemaVersion` を拒否し、`null` を返して警告ログを出力します（このログにはバージョン番号のみが含まれ、読み込み元のファイルパスは含まれません）。対称なのはこの拒否ポリシーのみです。`LoadFromFile` と異なり、`FromJson` はそれ以外の内容検証を一切行わず、内部で呼び出している `JsonUtility` が投げる例外もキャッチしません。不正な形式のJSONを渡した場合、戻り値ではなく `JsonUtility` が投げる例外がそのまま伝播します。`SchemaVersion` キー自体を含まないJSON（手動編集ファイル、またはこのフィールドが追加される前に生成されたレポート）を読み込んだ場合、`SchemaVersion` は `AddressTellerReport.CurrentSchemaVersion` として読み込まれます。`JsonUtility.FromJson` は新規構築したインスタンスに対してJSON上に存在するフィールドのみを上書きする実装のため、キーが欠落している場合はその型のゼロ値ではなくフィールド初期化子の値が残るためです。現状 `FromJson` を呼んでレポートファイルを再読込するCLI経路は無いものの、これらのレポートを直接パースする外部ツールも同じ「より大きい値は未対応として扱う」ルールを適用すべきであり、またキー欠落を「バージョン不明」の意味だと決め付けるべきではありません。

**JUnit XML**（`AddressTellerReportWriter.ToJUnitXml`）:

- `<testsuite name="AddressTeller" tests="..." failures="...">` — `name` 属性は `"AddressTeller"` に固定。
- drift 全体で1つの `<testcase>`: `name="drift"`、`classname="AddressTeller.Drift"`。`Drift[]` が空でないときにこの testcase へ入れ子の `<failure>` を付けるかどうかは、そのレポートを書き出した際の `treatDriftAsFailure` パラメータ（後述）に依存する——`CheckCLI` は `true` で書き出す（drift の検出自体が目的のため）。`ApplyAllCLI` / `ApplyWithValidateCLI` は `false` で書き出す（Apply は既に成功しており、その drift 自体は失敗ではないため）。
- レポートの issues に含まれる `ValidationStatus` の種類ごとに1つの `<testcase>`: `name="<ステータス名>"`（例: `"ConflictingAddress"`）、`classname="AddressTeller.Validation"`。`treatDriftAsFailure` の影響を受けない。このステータスが存在する限り、入れ子の `<failure>` が付くかどうかにかかわらずこの testcase 自体は必ず存在します——`<failure>` が付くかどうかは次の項目を参照。
- Validation の `<testcase>` に入れ子の `<failure>` が付くかどうかは、そのステータスの `ValidationResult` に `IsOk=false` のものが1件でもあるかだけでなく、呼び出し元エントリポイント自身の exit code 判定基準に依存します。`CheckCLI` は `IsOk=false` の結果を1件でも持つステータスに `<failure>` を付けます（自身の exit code 2 判定と一致）。`ApplyAllCLI` / `ApplyWithValidateCLI` は、Apply を中止すべき問題として扱われるステータスにのみ `<failure>` を付けます（自身の exit code 2 判定と一致）——報告専用の `DuplicateAddress` 通知は、`IsOk=false` として報告されている場合でも、この2つのエントリポイントからは Apply を中止しないため `<failure>` が付きません。dry-run で予測できる issue については、`failures="0"` だけを見るCIジョブは、任意の `IsOk=false` issue の有無ではなく、そのエントリポイント自身の実際の exit code を追跡することになります。ただし、実際に書き込みを行って初めて発生しうるステータス（例えば `ValidationStatus.EntryRejectedByAddressables`。`ApplyAll` 自身のエントリ作成処理内でのみ発生し、dry-run の `Predict` からは発生しません）はこの限りではありません——`ApplyAllCLI` / `ApplyWithValidateCLI` は、実際の exit code の根拠となる実行結果ではなく、Apply 前の dry-run 結果からレポートを組み立てるため、そのようなステータスは exit code に影響しうる一方で、この JUnit 出力には一切現れないことがあります。
- `tests` / `failures` の件数、および入れ子の `<failure>` 要素の有無は、標準的なJUnit消費者の期待に従います（`<failure>` の無い `<testcase>` は成功、有る場合は失敗）。
- `Unmatched[]` が空でないとき、`<testcase>` がもう1つ付きます: `name="unmatched"`、`classname="AddressTeller.Unmatched"`（空のときは出ないので、未登録アセットのないレポートの testcase 構成は従来のままです）。入れ子の `<failure>`（パス一覧）が付くのは `treatUnmatchedAsFailure` を true にして書いたときだけで、これを行うのは `CheckCLI -addressTellerFailOnUnmatched` だけです。
- `treatDriftAsFailure`（`AddressTellerReportWriter.ToJUnitXml` / `WriteToFile`、既定 `true`）: 上記どちらの挙動になるかを切り替えるパラメータ。どの CLI エントリポイントがどちらの値を渡すかは前述の通りであり、既定値そのものが契約ではない——将来のエントリポイントがどちらを必要とするかは個別に妥当。

**消費者側の義務**: 未知のJSONフィールドは無視する（追加で失敗しない）こと。`SchemaVersion` を自分が理解している最大バージョンと比較し、それより大きければ形状を推測せず未対応として扱うこと。

**明示的に対象外**: `Disclaimer` 文字列の正確な文言、およびJUnitの `<failure>` 要素の `message` 属性・本文。いずれも自由記述であり随時変更されうるため、内容ではなく有無のみを検証してください。ただし、`BundleDistribution` が実際に算出された場合、`Disclaimer` は必ず非空になります（`AddressTellerReportBuilder` はその経路で常に固定の非空文字列を代入します）。`Disclaimer` が空文字であることは、上記の「算出されなかった」全既定値の形になっていることを示すシグナルの1つですが、非空である場合の文言そのものには何の保証もありません。

### 6. スナップショットファイル

`AddressTellerSnapshotService.Capture` が組み立てた `AddressTellerSnapshot` を `JsonUtility` でシリアライズしたものです。実際のファイル書き込みは `Capture` 自身ではなく、`AddressTellerAutoSnapshotService`・`AddressTellerClearSnapshotService`・Save Snapshot メニューが行います。読み込みは `AddressTellerSnapshotService.LoadFromFile`（`Editor/Application/Snapshot/AddressTellerSnapshotService.cs`）が行います。こちらも `JsonUtility` でシリアライズされるため、同じくフィールド名そのままのルールが適用されます。

**JSON キー**:

```
Entries[]
  Guid, Address, GroupName                (System.String)
  Labels[]                                (System.String)
CapturedAtIso, Comment, UnityVersion, PackageVersion   (System.String)
SchemaVersion                             (System.Int32)
```

**`SchemaVersion`**: 現在は `1`（`AddressTellerSnapshotService.CurrentSchemaVersion`）。スナップショット形式・レポート形式のいずれも、現在サポートしているバージョンより大きい `SchemaVersion` を拒否します（[レポート出力](#5-レポート出力json--junit-xml)参照）。両者が異なるのは次の2点です。(a) `0` の扱い — スナップショットでは `0` は「このフィールドが存在する前の旧形式JSON、または初期化直後のインスタンス」を意味し受け入れられます（`AddressTellerSnapshot.SchemaVersion` のフィールド初期化子自体が `0` であり CLR の既定値と同じであるため、このキーを欠くスナップショットJSONも同様に `0` として読み込まれます）。レポート形式にはこれに相当する `0` の意味付けはありません。`AddressTellerReport.SchemaVersion` のフィールド初期化子は `AddressTellerReport.CurrentSchemaVersion`（現在は `1` であり `0` ではありません）だからです（キーを欠くレポートJSONがどう読み込まれるかは[レポート出力](#5-レポート出力json--junit-xml)参照）。(b) 検証が行われる層 — スナップショットはサービス層（`LoadFromFile`）で検証し、ファイルの他の内容（重複GUID・空GUID等）も検証したうえで、ログではなく `out error` で失敗を返します。レポートは DTO 型自身（`AddressTellerReport.FromJson`）が検証を行い、それ以外の内容検証は行いません。

**フォルダ構成**: スナップショットは `AddressTellerSettings.SnapshotFolder`（設定変更可能、既定はプロジェクトルート直下の `AddressTellerSnapshots/`）以下に書き出されます。契約上の意味を持つ予約サブフォルダが2つあります。

- `SnapshotFolder/Auto/` — メニューから `Apply All` / `Apply with Validate` を実行する直前と、`AddressTellerAutomation.ApplyAll` の実行の直前（`Comment` は `AddressTellerAutomation.ApplyAll`）に取得される自動セーフティスナップショット。`Tools/AddressTeller/Undo Last Apply` と `AddressTellerAutomation.UndoLastApply` が利用します。ローテーション対象です（`AddressTellerSettings.AutoSnapshotRetention`。実装は `AddressTellerAutoSnapshotService`）。保持件数を超えた古いファイルは自動的に削除されます。メニューと API はフォルダとローテーションを共有します。API のスナップショットも保持件数に数えられ、戻し（undo）は誰が取ったものでも最新のスナップショットに戻すので、API の `ApplyAll` の後にメニューから `Undo Last Apply` を実行すると、戻る先はその実行の前の状態までです。
- `SnapshotFolder/Clear/` — `Tools/AddressTeller/Clear All Addresses & Labels...` / `ClearCLI` の実行前、および `Tools/AddressTeller/Remove Entries for Missing Assets...` がエントリを削除する前に取得される専用スナップショット。Auto 側のローテーション対象外であり、Clear 側自体にもローテーションの仕組みがありません（`AddressTellerClearSnapshotService`）。このフォルダ内のファイルが自動削除されることはありません。人が明示的に削除することはできます。管理ウィンドウの Delete ボタン（確認ダイアログつき）と、`AddressTellerAutomation.DeleteSnapshot`（2 段階。Clear のスナップショットは Missing 修復・Clear の復旧用なので、プレビューが人間に確認してから実行するよう注意します）です。`Auto/` のスナップショットは API からは削除できません（`AutoSnapshotProtected`）。ローテーションに任せます。

これらのサブフォルダを走査して最新の自動スナップショット・クリア用スナップショットを探すツールは、フォルダ名と、Clear サブフォルダが Auto のローテーションによって間引かれることが無い点に依拠できます。

### 7. Settings Asset

`ProjectSettings/AddressTellerSettings.json`（`Editor/Application/AddressTellerSettingsAsset.cs`）に永続化され、バージョン管理に含めてチームで共有されることを想定しています。

**JSON キー**（すべてトップレベル）:

| キー | 型 | 既定値 |
|---|---|---|
| `_cleanupStaleEntries` | `bool` | `false` |
| `_postprocessEnabled` | `bool` | `false` |
| `_snapshotFolder` | `string` | `"AddressTellerSnapshots"` |
| `_autoSnapshotBeforeApplyAll` | `bool` | `true` |
| `_autoSnapshotRetention` | `int` | `10` |
| `_autoCreateMissingGroups` | `bool` | `false` |
| `_postprocessOrder` | `int` | `1000` |
| `_disabledRuleClassNames` | `string[]` | 空 |
| `_maxStaleRemovalsPerRun` | `int` | `0`（無制限） |
| `_removeStaleManagedLabels` | `bool` | `false` |
| `_strictRuleOverlaps` | `bool` | `false` |
| `_marker` | `string` | 内部専用、利用者が設定するものではない（後述） |

これらのキーをリネームすることは禁止です。`JsonUtility` は、JSON に対応するキーが無いフィールドをその C# の初期化子の値のまま残すため、リネームすると、既に `AddressTellerSettings.json` をコミット済みのすべてのプロジェクトで、該当設定がエラーも警告もなく既定値へ黙って戻ってしまいます。キーの既定値の変更は**メジャー**（破壊的）変更です。明示的に設定していないプロジェクトの挙動が変わるためです。

**`_marker`** は、そのファイルが AddressTeller 自身が書き出したものであることを示す鍵です。このキーが無い、または値が AddressTeller の認識するものと一致しないファイルは無条件に拒否されます——AddressTeller はエラーをログし、ファイルが修正または置き換えられるまで Apply/Validate/Preview/Explain/CLI の実行を拒否します（Project Settings 画面自体は開けるため、そこから直せます）。この文字列の実際の値は内部実装の詳細であり、この契約の対象外です——保証されるのは、認識可能な `_marker` の有無だけです。

Project Settings の UI 自体（`Project Settings > AddressTeller`、プロバイダーパス `Project/AddressTeller` で登録）は保証対象**外**です。レイアウト・項目順序・説明文は自由に変更されえます。

**ラベル台帳。** AddressTeller は `ProjectSettings/AddressTellerLabelLedger.json`（`Editor/Application/AddressTellerLabelLedger.cs`）も永続化します。設定ファイルと一緒にバージョン管理に含めることを想定しています。AddressTeller が書いたラベルの名前をすべて記録するファイルで、`AddressTellerSettings.RemoveStaleManagedLabels` が AddressTeller 自身のラベルとそれ以外を見分けるのに使います。トップレベルのキーは `_marker`（`string`、内部専用、設定ファイルと同じ役割）と `labels`（`string[]`、ラベル名を Ordinal 順に、重複なしで並べたもの）で、リネーム禁止の規則も同じです。ファイルが無い場合は空の台帳として扱われ、エラーではありません。ファイルが存在するのに読めない、または認識可能な `_marker` が無い場合は、壊れた設定ファイルと同じ扱いになります。修正または削除されるまで AddressTeller は実行を拒否し、該当する `AddressTellerService` / `AddressTellerSnapshotService` の入口は、メッセージに台帳を示す単一の `ValidationStatus.SettingsUnavailable` を返します。台帳が増えるのは AddressTeller がラベルを書いたときだけで、`Tools/AddressTeller/Remove Unused Managed Labels...` がラベル定義を削除したときに減ります。2つのブランチが両方変更してマージ衝突した場合は、両側の名前の和集合を取って解消してください。ファイルを削除しても安全です（名前を忘れると除去が減るだけです）。ランはラベルを書いた名前を、ランの最後に1回だけ、その時点のディスク上の内容とマージして記録します。その書き込みが失敗した場合、そのランは `ValidationStatus.LabelLedgerWriteFailed` を報告します。

### 8. メニューパス

`Editor/EntryPoints/` 配下の全 `[MenuItem]` パス:

- `Tools/AddressTeller/Apply All`
- `Tools/AddressTeller/Preview Group...`
- `Tools/AddressTeller/Clear All Addresses & Labels...`
- `Tools/AddressTeller/Remove Unused Managed Labels...`
- `Tools/AddressTeller/Remove Entries for Missing Assets...`
- `Tools/AddressTeller/Validate`
- `Tools/AddressTeller/Show Unmatched Assets`
- `Tools/AddressTeller/Apply with Validate`
- `Tools/AddressTeller/Snapshot/Save Snapshot`
- `Tools/AddressTeller/Snapshot/Manage Snapshots...`
- `Tools/AddressTeller/Undo Last Apply`
- `Assets/AddressTeller/Explain`
- `Assets/AddressTeller/Preview (Apply Preview)`

これらのパスのリネーム・削除は破壊的変更です（ドキュメント・利用者の操作記憶・記録済みマクロが文字列としてこれらを参照するため）。新規メニュー項目の追加は非破壊的です。

### 9. ルール記述の挙動

`AddressRuleBase` サブクラスの収集・評価に関する以下の挙動は保証対象です。利用者のルールクラスはこの挙動を前提に書かれるためです。

- **収集方法**: ロード済みの全アセンブリ（`nunit.framework` を参照するアセンブリを除く）からリフレクションで検出します。abstract でない型で、public な引数なしコンストラクタを持つことが条件です。オープンジェネリック型は別途フィルタされているわけではありません。コンストラクタの存在チェック自体は通過しますが、実際のインスタンス化時に `Activator.CreateInstance` が例外を投げるため、コンストラクタが例外を投げるルールクラスと同じ扱い（警告ログを出したうえでスキップ、収集全体は中断しない）になります。
- **Order**: `Order` の昇順で評価されます。評価順序の同値タイブレークはルールクラスの完全修飾型名（Ordinal）で決定的に行われます。`Order` はアドレス競合を解決する優先順位も兼ねており（下記の**競合**を参照）、値が小さい方が勝ちます。クラス間で `Order` が重複していると警告が出ます。同じ `Order` の2ルールが同一アセットに対してともにアドレスを発行すると競合するためです。
- **競合**: 同一アセットに対して2件以上のマッチしたルールが `Address()` を呼んだ場合、`Order` が最小の候補が勝ちそのアドレスが書き込まれます。`Order` がより大きい候補は単に採用されません。競合（`ValidationStatus.ConflictingAddress`）——そのアセットへのアドレス・ラベルとも書き込まれない（アドレスだけでなく、そのアセットへの書き込み自体がスキップされる）——になるのは、*Order が最小*の候補が2件以上で同点だった場合のみです。
- **例外と勝者の優先度**: 単独の勝者候補が確定した後（同点なし）、勝者以下の `Order`（アドレスを産出しうるルール、`AddressSelector != null`）に例外があった場合、そのアセットには一切書き込みが行われません——勝者のアドレスも、マッチした他のルールのラベルも書かれず、その例外を送出したルールの `RuleError` と合わせて `ValidationStatus.BlockedByRuleError` が報告されます。純粋に優先度がより低い（Order がより大きい）ルールの例外は勝者の書き込みに影響しません。ラベルのみルール（`AddressSelector == null`）の例外は、その `Order` に関わらず `BlockedByRuleError` を発生させません——勝者候補を争う立場にそもそも無いためです。詳しい説明は [Writing Rules: Evaluation Rules and Behavior](writing-rules.ja.md#評価ルールと挙動) を参照してください。
- **ラベルは勝者ルールに従う**: アセットに書き込まれるラベルは、勝ったアドレスルールのラベルと、マッチしたラベルのみのルール（`AnyGroup()`、および `Address()` を呼ばない `Group()` ルール）すべてのラベルです。`Order` で負けたアドレスルールのラベルは書き込まれません。勝者を決められない場合（`ConflictingAddress`）や書き込みがブロックされる場合（`BlockedByRuleError`）は、ラベルも一切書き込まれません。ラベルの書き込みは加算のみで、既存エントリがどのグループに属していても（所有権を問わず）行われます。マッチしなくなったルールが、既定ではそのラベルを削除することはありません。ラベルを削除するオプトインの経路は2つです: `CleanupStaleEntries`（エントリ全体の削除）と `RemoveStaleManagedLabels`（AddressTeller が書き込むエントリから、名前がラベル台帳にあり、かつそのアセットのルールがもう出さないラベルを外す）。
- **重なりと `OverriddenBy<TRule>()`**: アセットに対して2つ以上のマッチしたルールがアドレスを出し、一方が `Order` で勝った（同点でなく、ブロックするルール例外もない）とき、（上書きされたルールクラス, 勝ったルールクラス）の組ごとに重なりとして数え、`DryRunResult.Overlaps`、結果ウィンドウ、レポートの `Overlaps[]` で報告します。`Group()` の連鎖に付けた `OverriddenBy<TRule>()` は、その連鎖についてこの組が意図どおりだと宣言します。勝者も書き込まれる内容も変えません。宣言する名前はルールクラスの型名（`typeof(TRule).Name`。`AddressCandidate.SourceClass` と同じ文字列）なので、名前空間だけが違う同名の型は区別できません。`AddressTellerSettings.StrictRuleOverlaps` が ON のとき、未宣言の組ごとに、dry-run とフルスキャン系の経路（`ApplyAll` を除く）でブロッキングの `ValidationStatus.UndeclaredRuleOverlap` になります。
- **`Where()` / `Address()` / `IncludeFolders()` の単回呼び出し制約**: 同一ルールチェーン上でこれらのいずれかを2回呼び出すと `InvalidOperationException` を投げます。
- **`GroupDefault()` の解決**: `Configure()` 実行時ではなく評価時に `AddressableAssetSettings.DefaultGroup` から解決されるため、DefaultGroup のリネームに自動的に追従します。
- **フォルダ**: ルールが `IncludeFolders()` で明示的に opt-in しない限り、フォルダ資産はそのルールの `Where()` に一切渡りません（Predicate 自体が呼ばれません）。ファイルを前提に書かれた既存ルールが、広めの `Where` 条件で意図せずフォルダにマッチしてしまうことを防ぐためです。
- **stale エントリ掃除の対象範囲**: `CleanupStaleEntries`（"Remove unmatched entries"）が有効な場合、「どのルールにもマッチしなくなったエントリ」だけでなく、所有グループ（[設計上の決定事項: 削除は資産単位の所有権で判定する](design-decisions.ja.md#削除は資産単位の所有権で判定する)参照）内でアセットパスが構造的に無効なエントリ（拡張子・`Editor` という名前のフォルダ等で判定される、旧バージョンの AddressTeller が作成した残骸等）も掃除対象に含まれます。パスがそもそも解決できない（`AddressableAssetEntry.AssetPath` が空文字になる。ブランチ切替中・パッケージ未導入・未インポート等で一時的に資産へアクセスできないケースを含む）エントリはこの掃除の対象外です。削除済みのアセットでも `AssetPath` が空になるとは限らない（`AssetDatabase.GUIDToAssetPath` が旧パスを返し続けることがあり、エントリも旧パスをキャッシュし続ける）ため、この掃除は削除済みアセットのエントリを片付けません。それは別経路（`RemoveEntriesForDeletedAssets`、削除通知を起点にするもの）と `Tools/AddressTeller/Remove Entries for Missing Assets...` メニューが担当します。この判定は Apply（その dry-run/Preview を含む）に渡されたパスとは独立に、現在 Addressables 上に存在する所有エントリ全件に対して毎回行われます。

評価挙動を変える新規設定を、明示的に有効化した場合にのみ挙動が変わる形（既定OFFのオプトイン）で追加することは非破壊的です。オプトインしないプロジェクトの挙動は変わらないためです。

### 10. Automation API の結果 JSON

自動化操作の結果型である公開型 `AddressTellerOperationResult`（`Editor/Application/Automation/AddressTellerOperationResult.cs`）が生成します。`JsonUtility` でシリアライズされるため、C# のフィールド名がそのまま（キャメルケース変換なしで）JSON キーになります。全操作が 1 つの型を共有します。`JsonUtility` は継承を扱えず、空のオブジェクトを省略することもできないため、操作固有の情報は以下の共通の部品に入れ、操作が使わない部品は空（空配列・0・空文字・`false`）のままにします。すべてのキーが常に存在します。

**JSON キー**（インデントはネストを表す）:

```
SchemaVersion                                         (System.Int32)
PackageVersion, Operation, Outcome, RefusalReason, Message   (System.String)
OperationId, PlanId, RequestedPlanId, StartedAtUtc, FinishedAtUtc   (System.String)
EditorPid                                             (System.Int32)
WriteStarted, PartiallyApplied, PlannedMatchesActual, Truncated   (System.Boolean)
PreExecutionSnapshotPath                              (System.String)
Summary
  Text                                                (System.String)
  IssueCount, NoticeCount, ItemCount                  (System.Int32)
  ItemCounts[]
    Name                                              (System.String)
    Count                                             (System.Int32)
Cautions[]                                            (System.String)
Issues[]
  Path, Status, Message                               (System.String)
  Blocking, Ok                                        (System.Boolean)
PlannedChanges, AppliedChanges                        (同じ形)
  AddedCount, RemovedCount, ChangedCount              (System.Int32)
  Entries[]
    Guid, Path, ChangeType, Note                      (System.String)
    Before / After
      Address, GroupName                              (System.String)
      Labels[]                                        (System.String)
Items[]
  Kind, Id, Name, GroupName, Path, Reason, Detail     (System.String)
  Labels[]                                            (System.String)
Snapshots[]
  Path, FileName, Kind, CapturedAtIso, Comment, LoadError   (System.String)
  EntryCount                                          (System.Int32)
ExplainAssets[]
  Path, ValidationStatus, ValidationMessage           (System.String)
  IsExcluded                                          (System.Boolean)
  Rules[]
    RuleSource, GroupName, Description, Outcome, ProducedAddress, ErrorMessage   (System.String)
    ProducedLabels[]                                  (System.String)
PlanMismatch
  PreviousPlanId, CurrentPlanId                       (System.String)
  PreviousPlanAvailable, Complete                     (System.Boolean)
  AppearedCount, DisappearedCount, ModifiedCount      (System.Int32)
  Examples[]
    Change, Kind, Id, Path, Description               (System.String)
Details
  StaleRemovalCount, MaxStaleRemovalsPerRun, CheckExitCode, SnapshotEntryCount, PendingImportCount   (System.Int32)
  ExceedsConfiguredLimit, UndoAvailable, CompilationStarted, AutoApplyOnImport   (System.Boolean)
  PackageCheck
    Checked                                           (System.Boolean)
    Names[], Error                                    (System.String)
```

**値の語彙**:

- `Outcome`: `"Previewed"`（何も書いていない。`PlanId` が確認用の Plan を指す）、`"NoChanges"`（やることが無い。プレビューの `NoChanges` は `PlanId` を持たない。実行呼び出しの `NoChanges` は、渡された Plan が照合を通り、書くものが無かったときだけ `PlanId` を持ち、作り直した Plan がすでに `NoChanges` だったときは空。結果と要求の対応は `PlanId` ではなく `RequestedPlanId` で取る）、`"Executed"`（完了。読み取り専用の操作もこれを返す）、`"Refused"`（前提を満たさず何も書いていない。`RefusalReason` を参照）、`"Failed"`（例外またはキャンセルで終わった。`WriteStarted` が true なら部分適用の可能性があり、`PartiallyApplied` を参照）。
- `RefusalReason`（`Outcome` が `"Refused"` のときだけ入る。設定ファイルが壊れていれば `SettingsLoadFailed`、ラベル台帳が壊れていれば `LedgerLoadFailed` で、`Message` に読み込みゲートが返した理由が入る）: `PlayMode`、`Compiling`、`Updating`、`AddressablesNotConfigured`、`SettingsLoadFailed`、`LedgerLoadFailed`、`RuleConfigureFailed`、`ValidationFailed`、`DuplicateAssetEntry`、`SnapshotSaveFailed`、`SnapshotLoadFailed`、`NoUndoTarget`、`PathOutOfScope`、`InvalidArgument`、`OwnershipUnknown`、`PlanMismatch`、`Reentrant`、`UnresolvedPackages`、`AutoSnapshotProtected`。いずれも `AddressTellerRefusalReasons` の `const string` です（`Outcome` の値は `AddressTellerOutcomes`）。このため承認テストのベースラインがすべての値を記録します。
- `Entries[].ChangeType`: `"Added"` / `"Removed"` / `"Changed"`。`Entries[]` は削除、変更、追加の順で、それぞれ `Guid` の Ordinal 順に並びます。切り詰めたときに影響の大きいものが残るようにするためです。
- `Entries[].Note`: 操作が入れる自由記述のヒント。入れない操作では空です。`RemoveEntriesForMissingAssets` では、エントリがキャッシュしているアセットパス（`Path`）の分類で、`"UnderAssets"`・`"UnderPackages"`・`"NoCachedPath"` のいずれかです。
- `Items[].Kind`（開いた語彙）: `"RestoreSkipped"`（`Reason` は `InvalidEntry`・`GroupNotFound`・`Missing`・`PendingImport`）、`"RestoreIssue"`（Plan が予告しなかった問題）、`"UnusedLabel"`、`"RemovedLabel"`、`"GroupToCreate"`、`"KeptBecauseExists"`、`"KeptBecausePendingImport"`、`"UnmatchedAsset"`。`Id` は `Kind` によって GUID・ラベル名・グループ名・アセットパスのいずれかです。`Items[]` は `Kind`、`Id`（Ordinal）の順に並びます。
- `Snapshots[].Kind`: `"Manual"`（SnapshotFolder 直下）、`"Auto"`、`"Clear"`（予約されたサブフォルダ。[スナップショットファイル](#6-スナップショットファイル)参照）。
- `PlanMismatch.Examples[].Change`: `"Appeared"` / `"Disappeared"` / `"Modified"`。

**フィールド**:

- `PlannedChanges` は、Plan または読み取り専用のプレビューが「変わる」と言っている内容です（`Validate` も埋めます。ルールを適用したときに Addressables に起きる変更で、チェックの終了コード 1 の中身にあたります）。`AppliedChanges` は実行後に測った実際の変化です。両者が等しいとき `PlannedMatchesActual` が true になります。どちらも[レポート出力](#5-レポート出力json--junit-xml)の `Drift[]` とは別の概念です。`Drift[]` は `CheckCLI` が報告する「ルールと Addressables の、まだ適用されていない差」で、`PlannedChanges` は 1 つの操作がこれから書こうとしている内容です。
- `Summary.IssueCount`・`Summary.NoticeCount`・`Summary.ItemCount`・`Summary.ItemCounts[]`、および `PlannedChanges` / `AppliedChanges` の `*Count` は常に全件の数です。呼び出し側の詳細件数の上限で配列を切り詰めたときは `Truncated` が true になり、配列には上記の並び順の先頭の要素だけが入ります。
- `Issues[]` の `Path` / `Status` / `Blocking` / `Ok` の意味はレポートの `Issues[]` と同じです。問題（`Ok` が false）が先に並びます。
- `Details.CheckExitCode`（`Validate` 操作）は、同じ状態で `CheckCLI` が返す終了コードです。結果にはデータとして載せるだけで、`CheckCLI` のプロセスの終了コードとは別物であり、自動化 API では変わりません。
- `PlanId` は不透明な識別子です。形式は契約外で、プレビューから状態が変わっていないことを示すだけです。人間の承認ではありません。
- ルールを評価する操作（`Validate`、`ListUnmatchedAssets`、`PreviewAssets`、`PreviewGroup`、`PreviewRule`、`Explain`、`ApplyAll`、`UndoLastApply`、スコープ `Managed` の `ClearAll`）は、Addressables の設定に書き込み可能なグループが 1 つも無いとき、プレビューでも実行でも `AddressablesNotConfigured` で Refused になります。そのとき `AddressableAssetSettings.DefaultGroup` を読むと Addressables がグループを作ってしまい、プレビューや読み取りは書き込んではならないためです。メニュー・CLI・`AddressTellerService` にはこの検査はありません。防げないケースが 1 つあります。`m_DefaultGroup` の参照先が無い、または ReadOnly で、別の書き込み可能なグループがあるとき、ルールの評価中に Addressables が `m_DefaultGroup` を書き換えることがあります（グループは作られません）。
- `RequestedPlanId` は、実行呼び出しで呼び出し元が渡した `planId` をそのまま返したものです。プレビューと読み取り専用の操作では空です。結果と要求の対応は `PlanId` ではなく `RequestedPlanId` と `Operation` で取ってください。状態が変わったための拒否では、`PlanId` に新しい Plan の id が入るためです。
- `Details.StaleRemovalCount`・`Details.MaxStaleRemovalsPerRun`・`Details.ExceedsConfiguredLimit`・`Details.UndoAvailable` は ApplyAll のプレビューが埋めます。順に、削除するエントリ数、設定の上限（0 は無制限）、件数が 1 以上の上限を超えるか、実行前に自動スナップショットを取るか（UndoLastApply の戻り先があるか）です。上限を超えてもプレビューは止まらず、`PlanId` で確認済みの実行も止まりません。上限を適用するのは非対話の経路です。
- UndoLastApply のプレビューの `NoChanges` は、実際には何も変わらないことを表します。最後の自動スナップショットとの差分があっても、それが残される（所有グループの外）かスキップされるエントリだけなら `NoChanges` で、`Cautions` と `Items` には載ります。一方 ApplyAll のプレビューが `NoChanges` になるのは、計画した差分が空で、かつ `Ok` が false の issue（未宣言のルールの重なりを除く）が無いときだけです。差分が空でもそうした issue があれば `Previewed`（`PlanId` あり）になり、issue は `Issues[]` に載ります。これはメニューの挙動に合わせています。差分が空の `Previewed` の ApplyAll は実行されません。`PlanId` の照合を通った後、実行呼び出しはその `PlanId` を持つ `NoChanges`（issue は `Issues[]` に残り、何も書かず、実行前スナップショットも取りません）を返すため、同じ `PlanId` で `Executed` が繰り返されることはありません。この `NoChanges` の結果は `Details.UndoAvailable` を false にします。何も実行していないので、戻せる状態が無いためです。
- `Summary.ItemCount` は、その操作の主配列（`Items`・`Snapshots`・`ExplainAssets` のうち埋めるもの）の切り詰め前の全件数です。`Summary.ItemCounts[]` は `Items` だけの内訳です。
- `WriteStarted` は Addressables への書き込みに着手したことを表します（`DeleteSnapshot` では、ファイルの削除に着手したこと。削除の直前に true になります）。実行中の結果を書いた時点（実行前スナップショットの後、最初の書き込みの直前）から true になり、最終結果でも `Outcome` によらず true のままです。そのため、実行呼び出しが `NoChanges` で終わっても `WriteStarted` が true のことがあります（`RemoveEntriesForMissingAssets` の全エントリが最後の瞬間に残された場合、`RestoreSnapshot` が何も変えなかった場合）。このとき `PreExecutionSnapshotPath` も残ります。SaveSnapshot が書くのはスナップショットのファイルだけなので、その `WriteStarted` は常に false です。
- `AppliedChanges` は、操作が申告した内容ではなく、実行の前後で測った変更です（`ClearAll` と `RemoveEntriesForMissingAssets` も同じです）。この 2 つの操作では、削除したエントリがこの実測の変更から 1 件ずつ Warning でログされ、操作が途中で失敗した場合も実際に消えた分は記録に残ります。`ApplyAll` が stale として消すエントリと `UndoLastApply` が消すエントリは、消す層が消す直前に 1 件ずつログします。`RestoreSnapshot` の Exact モードと `UndoLastApply` は、エントリから外したラベルも実測の変更から 1 件ずつログし、`RestoreSnapshot` は復元が報告した issue も 1 件ずつログします。実行したのに実測で何も変わらなかった `RestoreSnapshot` は、`Executed` ではなく `NoChanges` で、`WriteStarted` は true です。
- `PreExecutionSnapshotPath` は、書き込みの前に取ったスナップショットです。取る操作は、`ApplyAll`（`AutoSnapshotBeforeApplyAll` が ON のときの `Auto/` のスナップショット）、`ClearAll` と `RemoveEntriesForMissingAssets`（常に取る `Clear/` のスナップショット。`RestoreSnapshot` で戻せます）です。`RestoreSnapshot`・`RemoveUnusedManagedLabels`・`UndoLastApply`・`DeleteSnapshot`（削除対象そのものがスナップショットのため）は取らないので空のままで、プレビューの `Cautions` が AddressTeller からは元に戻せないことを伝えます（`RestoreSnapshot` は両方のモードで。Additive はアドレスとグループを上書きし、Exact はさらにラベルを外します）。
- `RemoveUnusedManagedLabels` が変えるのはエントリではなくラベル定義です。変更は `Items`（プレビューでは `UnusedLabel`、実行後は `RemovedLabel`）に載り、`PlannedChanges` と `AppliedChanges` は空のままで、`PlannedMatchesActual` は 2 つのラベル一覧を比べます。`RemoveEntriesForMissingAssets` は `Details.PendingImportCount` と `Details.PackageCheck` を埋めます。Missing のエントリがあり、`PackageCheck.Checked` が true で `Names` が空でないとき、プレビューは `UnresolvedPackages` で `Refused` になります。`Checked` が false のときは拒否せず、`Cautions` が `PackageCheck.Error` を伝えます。実行時に残したエントリ（アセットが戻っていた、または取り込み待ち）は `Items` の `KeptBecauseExists` と `KeptBecausePendingImport` に載ります。
- スナップショットの `path` 引数（`RestoreSnapshot`・`CompareSnapshots`・`CompareSnapshotWithCurrent`・`DeleteSnapshot`）は、スナップショットフォルダ内のスナップショットファイルでなければならず、そうでなければ `PathOutOfScope` で拒否されます。検査はパスを正規化する前の文字列で行い、末尾がドットまたは空白のフォルダ名・ファイル名、および `:` を含む名前（`Auto::$INDEX_ALLOCATION` のような NTFS の代替データストリーム名。先頭のドライブ指定だけは `:` を含められます）は拒否します。Windows が別の名前として扱い、`Auto/` の保護をすり抜けうるためです。`.` と `..` の区間は解決し、結果がフォルダの中に収まっていなければなりません。
- `DeleteSnapshot` はスナップショットのファイル 1 つ（スナップショットフォルダが `Assets/` 配下なら `.meta` も）を削除し、Addressables は変えません。ファイルは `Snapshots[]` に載り、`PlannedChanges` と `AppliedChanges` は空のままです。他の書き込み系の操作と同じ 2 段階・結果ファイル・ログの規則に従い（削除したファイルを Warning でログします）、`WriteStarted` はファイルを削除する直前に true になり、その意味だけを持ちます。Plan はパスとファイルの内容を含むので、プレビューの後にファイルが変わると `PlanMismatch` です。スナップショットフォルダ内のスナップショットファイルでないパスは `PathOutOfScope`、`Auto/` 配下は `AutoSnapshotProtected`、存在しないファイルは `NoChanges`（ファイルが消えた後の再試行が安全）です。AssetDatabase は Refresh しません。スナップショットフォルダが `Assets/` 配下のときは、`Cautions` が `RefreshAssetDatabase` を呼ぶよう伝えます。Addressables は読まず保存もしないので、未保存の Addressables 設定はそのままです。範囲の検査はパスを文字列として比較し、ジャンクションやシンボリックリンクは解決しません。スナップショットフォルダ内に置いたリンクを通したスナップショットファイルは、実体の場所で削除されます。スナップショットフォルダの中に他のフォルダへのリンクを置かないでください。
- `PartiallyApplied` が true になるのは `Outcome` が `"Failed"` で `WriteStarted` が true のときだけで、`AppliedChanges` に実際に反映した分が載ります。載った分が空でないときだけ true です。失敗の後に反映した分を実測できなかったときは false のままで、`Cautions` が状態を確かめるよう伝えます。`DeleteSnapshot` は Addressables を変えないので `PartiallyApplied` は false のままです。スナップショットのファイル本体を消した後に失敗した場合（たとえば `.meta` を消せなかった場合）は、`Failed` で `WriteStarted` が true になり、ファイルは既に消えています（`Snapshots[]` に載り、`Cautions` が、残った `.meta` を手で消し、`RefreshAssetDatabase` を呼ぶよう伝えます）。
- `PlanMismatch` は `RefusalReason` が `"PlanMismatch"` のときだけ意味を持ちます。そのとき結果は新しい Plan も持ち、その `PlanId` は `PlanMismatch.CurrentPlanId` と一致し、`Summary.Text` は新しいプレビューの文言です（拒否の理由は `Message`）。3 つの件数が全部 0 なのに id が違うときは、`Examples[]` に `Kind` が `"PlanInputs"` の例が 1 件入ります。一覧にある行の外（設定・引数・所有グループ。`DeleteSnapshot` ではファイルの中身）が変わったことを表します。前回の Plan の内容がもう分からないとき `PreviousPlanAvailable` は false で、件数は 0 です。どちらかの Plan が切り詰められていたとき `Complete` は false で、件数は下限です。

**結果ファイル**: 書き込みを行う操作は `planId` を取り、実行したときに結果を `Library/AddressTeller/LastOperationResult.json` へ 1 つの `AddressTellerOperationResult` JSON として保存します。パスと構造はこのポリシーの保証対象です。`FinishedAtUtc` が空のファイルは実行中の結果です。実行前スナップショットの後、Addressables への最初の書き込みの直前に 1 回だけ書かれるため、書き込みに着手した後にしか現れず、必ず `WriteStarted` が true で `Outcome` は空です（実行中は `Outcome` の値ではありません）。操作が終わると最終結果で上書きされます。ファイルを書くのは、操作に入った実行呼び出しだけです。その前に止めた呼び出し（Play 中、コンパイル中、インポート中、別の操作の実行中、設定や Addressables が使えない）は、ファイルに触れずに拒否を返すので、直前の実行結果と実行中の記録は残ります。操作に入った後で `Refused`（`PlanMismatch` など）・`NoChanges`・`Failed` で終わった呼び出しは、その結果を書きます。`EditorPid` が現在の Editor と違う実行中のファイルが残っていれば、書き込み中に Editor が止まったことを示し、`PreExecutionSnapshotPath` が戻す先のスナップショットです。

**`SchemaVersion`**: 現在は `1`（`AddressTellerOperationResult.CurrentSchemaVersion`）。JSON キーの削除・改名、または既存キーの意味の変更で増やします。**`1.0.0` より前でも増やします**（`0.x` で破壊的変更を許すこのポリシーの他の項目とは異なります）。キーの追加では増やしません。`AddressTellerOperationResult.FromJson` は、サポートしている版より大きい `SchemaVersion` を `null` で拒否し、版番号だけを含む警告ログを出します。不正な JSON で `JsonUtility` が投げる例外は catch しません。

**開いた語彙**: `Outcome`・`RefusalReason`・`Items[].Kind`・`Entries[].Note`・`Snapshots[].Kind`・`PlanMismatch.Examples[].Change` は開いた語彙で、マイナーリリースで値を追加することがあります。値の削除・改名は破壊的変更です。消費者側の義務は [Enum](#enum) と同じです。

**消費者側の義務**: 未知の JSON フィールドは無視すること。`SchemaVersion` を確認すること。未知の `Outcome` や `RefusalReason` は、成功ではなく問題として扱う（フェイルクローズ）こと。`PlanId` を解析しないこと。

**明示的に対象外**: `Message`・`Summary.Text`・`Cautions[]`・`Issues[].Message`・`Items[].Detail`・`PlanMismatch.Examples[].Description` の文言、`OperationId` と `PlanId` の形式、`Examples[]` に選ばれる要素、そして `AddressTellerAutomation.Describe()` が返す JSON テキスト（英語のみで、キーや文言はどのリリースでも変わりえます。読むためのもので、固定された形として解析しないでください。`GetLastResultJson()` は結果 JSON を返すので対象です）。

## Enum

`ValidationStatus`、`ClearScope`、`ReportFormat`、`DistributionFormat`、`SnapshotRestoreMode`、`BundleModeKind` はいずれも **open enum** です。このパッケージはマイナーリリースでこれらのいずれにも新しいメンバーを追加できます。メンバーのリネーム・削除、または既存メンバーに割り当てられた数値の変更（別のメンバーへの数値の使い回しを含む）は**メジャー**（破壊的）変更です。`1.0.0` 以降は、これらの enum のメンバーと数値の対応関係が凍結されます。新しいメンバーは常に既存の最大値の後ろにのみ追加されます。ソースコード上の宣言順だけを、いずれのメンバーの割り当て数値も変えずに入れ替えることは、破壊的でも検知可能でもありません（[この文書がどう強制されるか](#この文書がどう強制されるか)を参照）。`1.0.0` より前であっても、意図しないリネーム・削除・数値のずれは同じ節の記載の通り機械的に検知されます。

[Automation API の結果 JSON](#10-automation-api-の結果-json) の `Outcome` と `RefusalReason` も、同じ種類の開いた語彙です。`JsonUtility` が enum を数値で書き出すため C# の enum ではなく文字列で持ちます。上の 6 つの enum には数えませんが、この節の規則は同じように当てはまります。マイナーリリースで値を追加することがあり、値の削除・改名は破壊的変更で、消費者は未知の値を問題として扱わなければなりません。

**メンバー追加がコンパイルを壊さずに実行時の挙動を壊しうる理由**: `default` アームの無い `switch` 文は、認識していない新しいenum値に対してもコンパイル・実行ができてしまいます。ただ何もしない（あるいは周辺コード次第でフォールスルーする）だけで、これは呼び出し元が見たことのないステータスに対してはたいてい誤った挙動です。追加をパッチではなくマイナーとして扱うのはこのためです。ビルドは失敗しないものの、CHANGELOGで可視化され、これらの型を網羅的に `switch` しているコードの持ち主に検討してもらうことを意図しています。

具体的に、`ValidationStatus` は現在 `Ok`、`Skipped`、`LabelsOnly`、`ConflictingAddress`、`GroupNotFound`、`InvalidAddress`、`RuleError`、`GroupWillBeCreated`、`GroupCreationFailed`、`DefaultGroupUnavailable`、`RuleConfigureFailed`、`EntryRejectedByAddressables`、`DuplicateAddress`、`SettingsUnavailable`、`UnmatchedEntryKept`、`BlockedByRuleError`、`DuplicateAssetEntry`、`DeclaredFolderMissing`、`DeclaredFolderCaseMismatch`、`StaleRemovalLimitExceeded`、`AssetTypeUnresolved`、`StaleManagedLabelKept`、`LabelLedgerWriteFailed`、`RuleMatchedNothing`、`UndeclaredRuleOverlap` を持ちます。これはパッケージの汎用的な「このアセットに何が起きたか」を表す結果型であり、最も増える可能性が高い enum であるため、これに対する `switch` にこそ `default` アームを置く重要性が高いといえます。

`SettingsUnavailable` は、設定ファイル（`ProjectSettings/AddressTellerSettings.json`）またはラベル台帳（`ProjectSettings/AddressTellerLabelLedger.json`）が読み込めなかった場合に、結果リストの唯一のエントリとして返されます。`Context` は `RuleConfigureFailed`・`DuplicateAddress`・`DuplicateAssetEntry` と同様 null です（特定の1アセットに関するものではないため）。

`UnmatchedEntryKept` は、`CleanupStaleEntries` が OFF のときに `ValidateAll` と `BuildPredictedSnapshot` の全呼び出し元が報告する、書き込みを止めない通知専用ステータス（`IsOk` は常に true）です。`CleanupStaleEntries` が ON なら削除されていたはずの所有グループ内エントリ——どのルールにもマッチしなくなったもの、またはパスが Addressables のエントリとして構造的に無効なもの（[適用と運用](operations.ja.md#project-settings) 参照）——を示し、設定を ON にする前にその影響範囲を確認できるようにするためのものです。`Context` は「どのルールにもマッチしなくなった」場合は常に設定されます。「パスが構造的に無効」な場合はベストエフォートで設定されます——パスが Addressables のエントリとして無効（拡張子除外・`Editor` フォルダ等）というだけで、AssetDatabase 上のアセット自体が解決できないとは限らないためです——本当に解決できない場合のみ null になります（`RuleConfigureFailed` や `DuplicateAddress` と同様）。このステータスは `ApplyAll` 自体（`AddressTellerPostprocessor` によるインポートごとの差分適用を含む）からは一切生成されません——上記の `ValidateAll` と `BuildPredictedSnapshot` からのみ現れます。

`BlockedByRuleError`（`IsOk=false`、`IsBlocking=true`）は、あるアセットに対して単独の勝者アドレス候補が確定した（同点なし）にもかかわらず、勝者以下の `Order` を持つアドレス産出ルールがそのアセットの評価中に例外を送出した場合に報告されます——詳細は上記 [ルール記述の挙動: 例外と勝者の優先度](#9-ルール記述の挙動) を参照してください。これは通常、勝者とは別の、勝者と同等以上に優先されるルールですが、勝者となったルールそのものである場合もあります（`AddressSelector` は成功して勝者候補を出したものの、同じルールチェーン上の後続の `LabelSelector` が例外を送出したケース）。`Context` は他のアセット単位のステータスと同様に設定されます。`ApplyAll`・`ValidateAll`・`BuildPredictedSnapshot` はいずれも同じ評価処理を共有するため、どの経路からも同じように生成されます。例外を送出したルールの `RuleError` が必ず同じ `IReadOnlyList<ValidationResult>` の中で合わせて報告されます——`RuleError` が原因（ルールが例外を投げた事実）、`BlockedByRuleError` が結果（そのためこのアセットへの書き込みが見送られたこと）であり、どちらか一方が他方の代わりになることはありません。Explain ウィンドウは単一の結果リストの代わりに同じ内容を UI 上で表示します——例外を送出したルールはそのアセットの `[Error]` 行として現れ、そのアセットの結論行は「Blocked by rule error」になります。

`DuplicateAssetEntry`（`IsOk=false`、`IsBlocking=true`）は、同一アセット（GUID）が2つ以上の Addressables グループに同時にエントリを持つ場合に報告されます。たとえば2つのブランチが別々のグループへ同じアセットを追加した状態を VCS のマージが合成してしまった場合などに起こります。既存の重複エントリのうちどれがそのアセットのエントリか（アドレス・ラベル・手動編集を含む）が一意に決まらず、どれが生き残る/参照されるかがルールと無関係に（たとえばグループの並び順で）決まってしまいます。グループアセットの import 時に Addressables が重複を自動で外すことがありますが、常にそうなるとは限りません。`ApplyAll`・`ValidateAll`・`BuildPredictedSnapshot` はこれをそのランで*いずれかの*アセットを評価・書き込みする前に検出し、`DuplicateAssetEntry` のエントリ（重複しているアセットごとに1件）だけを返します——そのランではどのルールも評価されず、何も書き込まれません。`RemoveEntriesForDeletedAssets` は `ValidationResult` を返せないため、同じ内容をエラーとしてログに出し、そのランでは何も削除しない点だけが異なります。`Context` は `RuleConfigureFailed`・`DuplicateAddress`・`SettingsUnavailable` と同様 null です——検出はどのアセット単位の評価よりも前に走るためで、メッセージには GUID とその時点で存在するグループ／アドレスの一覧が含まれます。Explain ウィンドウは読み取り専用の per-asset 診断ツールであり、この状態で止まりません。公開 `AddressTellerSnapshotService.Diff` も、渡されたどちらのスナップショットでこの状態に遭遇しても例外を出しません——重複した GUID についてはそのスナップショット自身のエントリ順で先に現れた方を採用し、残りは無視します。`ValidationResult` を一切返さない入口——`Undo Last Apply`・`Save Snapshot`・`Apply All`/`Apply with Validate` が実行前に取る自動スナップショット・`Clear All Addresses & Labels...`/`ClearCLI`・Snapshot Manager ウィンドウからの Restore——も同じ方法でこの状態を検出し、同じ理由で何も書き込まずに中止します。利用者向けの直し方は [Apply & Operations: トラブルシューティング](operations.ja.md#トラブルシューティング) を参照してください。

`DeclaredFolderMissing`（`IsOk=false`、`IsBlocking=true`）は、ルールの条件が依存すると宣言したフォルダが実在しない場合（`Match.InFolderByGuid` では GUID がフォルダに引けない場合）に報告されます。宣言は `Match.InFolder`、`Match.Glob` の固定プレフィックス、`Match.InFolderByGuid` から生じます（`AssetCondition.Folders` / `AddressRuleEntry.DeclaredFolders`）。生ラムダの条件は何も宣言せず、先頭がワイルドカードの `Match.Glob` パターンも何も宣言しません。実在しないフォルダごとに1件、宣言したルール名つきで報告されます。これがある間は、`RuleConfigureFailed` があるときと同じく、そのラン全体で stale エントリ掃除（無マッチのエントリ・無効パスのエントリ・資産削除への追従）が止まります。素の `ApplyAll` と import 時の自動適用はそれ以外を通常どおり評価・書き込みしますが、ブロッキングなので、Apply with Validate（メニュー項目と `ApplyWithValidateCLI`）は Apply 全体を中止し、`CheckCLI` / `ApplyWithValidateCLI` は終了コード 2 になり、`ApplyAllCLI` はそれ以外を書き込んだうえで終了コード 2 になります。`Context` は `RuleConfigureFailed` と同様 null です（特定の1アセットに関するものではないため）。`ApplyAll`・`ValidateAll`・`BuildPredictedSnapshot` のいずれでも生成されます（import 時の増分適用は、ドメインリロードの間は検査結果を再利用し、そのフォルダ自身か上位のフォルダが変わったときだけ検査し直します。公開の `ApplyAll` とそのほかの入口は毎回検査し直します）。[ルールの書き方: 宣言フォルダ](writing-rules.ja.md#宣言フォルダ)も参照してください。

`DeclaredFolderCaseMismatch`（`IsOk=true`）は、宣言フォルダが実在するが宣言と大小文字だけ異なる場合の、ブロッキングでない通知です。フォルダの照合は大小文字を区別しないためルールは効きますが、宣言を直すよう促します。`Context` は `DeclaredFolderMissing` と同様 null です。何も止めません。

`StaleRemovalLimitExceeded`（`IsOk=false`、`IsBlocking=true`）は、`AddressTellerService.ApplyAll`——したがって import 時の自動適用（`AddressTellerPostprocessor`）と `ApplyAllCLI` / `ApplyWithValidateCLI`——で、1回のランが `AddressTellerSettings.MaxStaleRemovalsPerRun` を超える数のエントリを削除しようとしたときに報告されます。件数には、どのルールにもマッチしなくなったエントリと、パスが Addressables のエントリとして構造的に無効なエントリの両方を数えます。超過したときは（超過分だけでなく）全件を削除せず、件数・上限・先頭数件のパスを含むメッセージの結果を1件返します。アドレスとラベルは通常どおり書き込まれます。`Context` は `DeclaredFolderMissing` と同様 null（特定の1アセットに紐づかないため）で、報告されると `ApplyAllCLI` / `ApplyWithValidateCLI` は終了コード 2 になります。この上限は `Apply All` / `Apply with Validate` のメニュー項目（確認ダイアログが削除件数を見せてから適用するため）、`PlanId` で確認済みの `AddressTellerAutomation.ApplyAll`（適用の前に、プレビューが件数と `Details.ExceedsConfiguredLimit` を報告するため）、資産自体の削除への追従（`RemoveEntriesForDeletedAssets`）には適用されません。設定の既定は 0（無制限）で、負の値は 0 として扱われます。このステータスは `ApplyAll` でのみ生成され、`ValidateAll` や `BuildPredictedSnapshot` は生成しないため、dry-run は見送られる削除を予測しません。`ApplyAllCLI` / `ApplyWithValidateCLI` が書き出すレポートでは、このステータスが Issues に載り（JUnit 出力では failure になります）、見送られた削除は Removed の drift から除かれます。

`AssetTypeUnresolved`（`IsOk=true`）は、GUID はあるが `AssetDatabase.GetMainAssetTypeAtPath` で型を解決できなかったアセット（たとえばスクリプトが欠落している ScriptableObject）についての、ブロッキングでない通知です。アセットの文脈を構築するには型が必要なため、そのアセットにはどのルールも評価できずそのランではスキップされます。この通知は、それを黙って無マッチにせず見えるようにするものです。そのアセットの既存エントリは、stale エントリ掃除でも削除されません。型がないと文脈を構築できないため `Context` は null で、メッセージにアセットのパスが入ります。`ApplyAll`・`ValidateAll`・`BuildPredictedSnapshot` のいずれでも生成されます。アセットですらないパス（GUID なし）は報告されません。何も止めません。

`StaleManagedLabelKept`（`IsOk=true`）は、`RemoveStaleManagedLabels` が OFF のときに `ValidateAll` と `BuildPredictedSnapshot` の全呼び出し元が報告する、ブロッキングでない通知です。AddressTeller が書き込むエントリに、AddressTeller が過去に書いた（名前がラベル台帳にある）が、そのアセットのルールがもう出さないラベルが付いており、設定が ON なら外されることを示します。アセットごとに1件報告され、`Context` は設定され、メッセージにラベルが並びます。設定が ON のときは何も報告されず、除去は dry-run の差分に変更されたエントリとして現れます。`UnmatchedEntryKept` と同様、`ApplyAll` 自体（アセットの import ごとの増分適用を含む）からは生成されません。何も止めません。

`LabelLedgerWriteFailed` は、`AddressTellerService.ApplyAll` がラベルを書いたものの、その名前をラベル台帳に記録できなかった場合（たとえばファイルがバージョン管理で read-only）に報告されます。ラベルはエントリに書かれており、AddressTeller のものとしてまだ記録されていないだけなので、後のランが記録するまで `RemoveStaleManagedLabels` はそれらを外しません。除去自体は、ラン開始時の台帳に基づくため影響を受けません。重大度は `AddressTellerSettings.RemoveStaleManagedLabels` で決まります（結果の生成時に読みます）。ON のときはブロッキング（`IsOk=false`、`IsBlocking=true`）で、`ApplyAllCLI` / `ApplyWithValidateCLI` は終了コード 2 になります。ランが書いたラベルが後から除去されないのは、この設定が約束する動作に反するためです。OFF のときは台帳に依存する機能がまだ働いていないので、書き込みを止めない通知（`IsOk=true`）で、終了コードにも影響しません。`ValidationStatus` の値はどちらでも同じです。`Context` は特定の1アセットに関するものではないため null です。生成するのは `ApplyAll` だけです。

`RuleMatchedNothing`（`IsOk=true`）は、アドレスを付けうる（`AddressSelector` が非 null の）ルールが、プロジェクト全体の走査でどのアセットにもマッチせず、評価中に例外も送出しなかったことを知らせる、ブロッキングでない通知です。ルールごとに1件、ルール名を示して報告され、`Context` は null です。宣言したフォルダが実在しないルールは報告されません（`DeclaredFolderMissing` が原因を示すため）。プロジェクト全体を走査する `ValidateAll` と dry-run 系のエントリポイント（`CheckCLI`、Apply All / Apply with Validate メニュー）が報告します。`ApplyAll`、範囲指定プレビュー、`BuildPredictedSnapshot` の直接呼び出しは報告しません——一部のアセットの中でマッチしなかったルールも、ほかの場所ではマッチするかもしれないためです。ラベル専用ルールは報告されません。何も止めません。

`UndeclaredRuleOverlap`（`IsOk=false`、`IsBlocking=true`）は、`AddressTellerSettings.StrictRuleOverlaps` が ON のとき、2つのルールクラスが重なっている——あるアセットで両方がアドレスを出し、一方が `Order` で勝った——のに、上書きされる側のルールが `OverriddenBy<TRule>()` で宣言していない場合に報告されます。ルールクラスの組ごとに1件（上書きされるクラスの一部の `Group()` の連鎖だけが宣言した組は、未宣言のアセットについて）報告され、メッセージにアセット数と数件の例パスが入ります。特定の1アセットについてのものではないため `Context` は null です。同点（`ConflictingAddress`）と、ルール例外で書き込みが止まったアセットは重なりではありません。`ValidateAll` と `BuildPredictedSnapshot`（つまり Validate メニュー、Apply All / Apply with Validate の dry-run、`CheckCLI`、プレビュー。それぞれが調べるアセットについて）が生成し、`ApplyAll` は決して生成しません。import 時の自動適用は報告せず、`ApplyAllCLI` は dry-run から作るレポートからこれを除いて、代わりに警告を1行ログします。ブロッキングなので、Apply with Validate（メニューと `ApplyWithValidateCLI`）は中止され、`CheckCLI` / `ApplyWithValidateCLI` は exit code 2 で終わります。どのルールが勝つか、何が書き込まれるかは変えません。[ルールの書き方: ルールの重なり](writing-rules.ja.md#ルールの重なりoverriddenby)を参照してください。

`DuplicateAddress`（`IsOk` は `ValidationResult.HasWritableDuplicate` に依存し、`IsBlocking` は常に false）は、`ValidateAll`・`BuildPredictedSnapshot` に加えて `ApplyAll`——アセットの import のたびに `AddressTellerPostprocessor` が行う増分適用を含む——でも報告されます。`ApplyAll` はラン末尾に、アドレスを1件以上割り当てた場合だけ検査します（アドレスが変わらない再 import でも、書き込み可能なグループに解決されていれば割り当てた扱いです）。Addressables の全エントリからアドレス索引を作り、そのランが割り当てたアドレスを別のアセットも持っていれば報告します。アドレスを1件も割り当てなかったランでは索引を作りません。そのランが割り当てたアドレスと無関係な既存の重複は `ValidateAll` と dry-run だけが報告します。検査は stale エントリの削除後に行うため、同じランで削除されたエントリは数えません。書き込みを止めることはありません。

**今後の `ValidationStatus` メンバーに対する重大度の方針**: 各ステータスは「`IsOk=false` かつ `IsBlocking=true`」（`IsOk=false` として数えられ、かつ Apply を中止させる問題）か、「`IsOk=true`」（通知であり、問題として扱われない）のどちらか一方の重大度に固定します。`DuplicateAddress` だけが唯一の例外であり、今後もこの位置づけのまま変わりません——その `IsOk` は `ValidationResult.HasWritableDuplicate` に依存し、`IsBlocking` は `IsOk` の値に関わらず常に false です（単独では書き込みを止めないため。正確な規則は `ValidationResult.IsBlocking` と `HasWritableDuplicate` のXMLドキュメントを参照）。`DuplicateAddress` より後に追加するメンバーで、2つ目の「`IsOk=false` だが `IsBlocking=false`」や「`IsOk` がステータス自身以外の何かに依存する」ケースを持ち込んではならず、上記2つの単純な重大度のどちらかを選ぶこと。

これらの enum のいずれにも `[Flags]` は意図的に採用していません。`ValidationStatus` は特に組み合わせ可能に見えるかもしれませんが、`ValidationResult` は1アセットにつきちょうど1つの結果を表します。`[Flags]` にすると組み合わせに意味があるという前提を持ち込んでしまい、JSON・enum名のシリアライズのされ方も変わってしまいます（`[Flags]` の `ToString()` は組み合わせ値に対してカンマ区切りの名前を生成しうる）。これはこのパッケージがコミットしたくない、より大きな互換性の保証範囲です。

**消費者側の義務**:
- これらの enum を `switch` する箇所には必ず `default` アームを置き、デフォルトケースを「未知・要注意」として扱うこと。黙って無視しないこと。
- これらの値は（スナップショット・ログ・外部設定などに）メンバー**名**で永続化し、内部の数値では永続化しないこと。数値の安定性は `1.0.0` 以降にしか保証されず、その場合でも、名前ベースの永続化フォーマットの方が、仮に将来enumが全面刷新された場合にも数値ベースより持ちこたえます。
- 自分のコードが認識しない enum 値に遭遇した場合は、黙って問題なしとして扱うのではなく、フェイルクローズ（要注意な問題として扱う）側に倒すこと。

**レポートの並び順に露出しているenumの数値**: `BundleModeKind` の基底の数値は、JSONレポート（[レポート出力](#5-レポート出力json--junit-xml)参照）と `LogicalBundle` のメモリ上の並び順（`BundleDistributionCalculator.Calculate`）の両方で、`Bundles[]` 配列のソートのタイブレークに使われています。`BundleModeKind` に既存メンバーの最大値より大きい値で新しいメンバーを追加しても既存モードの並び順は変わりませんが、既存メンバーの数値の間に挟まる値を割り当てると変わります。

## 保証対象外のもの

- `internal` な型・メンバー（`InternalsVisibleTo` 経由でテスト・サンプルアセンブリから見えるものを含む）。ただし上記で明示的に列挙したもの（例: [Settings Asset](#7-settings-asset) の設定ファイルの JSON キー）を除く
- ログメッセージの文言、ダイアログの文言、ウィンドウのタイトル・レイアウト、USS/UIスタイル
- この文書が明示的に「順序が決まっている」と述べていないコレクションの順序（順序が決まっている公開APIの多くはXMLドキュメントで明記しています。明記が無ければ順序は保証されません）
- `Samples~/` 配下のサンプルパッケージのソースの正確な内容（わかりやすさのために編集されることがあります。サンプルが示すAPI自体は保証対象です）
- 性能特性（実行時間・アロケーション量）
- 対応する Unity / Addressables の最低バージョン。いずれかの最低要件の引き上げは**メジャーではなくマイナー**リリースで行います。このパッケージ自身のAPIは変わりませんが、古いEditor/Addressablesバージョンの利用者には対応が必要になるため、CHANGELOG.ja.mdで明示的に告知します。

## 廃止プロセス（1.0以降）

`1.0.0` 以降、[保証対象](#保証対象)に列挙したものを削除・変更するには以下が必要です。

1. 対象メンバーを `[Obsolete]`（可能なら代替APIを示すメッセージ付き）にするマイナーリリースを少なくとも1回事前に挟むこと
2. 実際の削除・変更は次のメジャーリリースで行い、それより早く行わないこと

`1.0.0` より前は、このプロセスは保証されません。上記の[適用範囲と発効時期](#適用範囲と発効時期)の通り、CHANGELOG.ja.md の **BREAKING** 表記のみが唯一の告知手段です。

## この文書がどう強制されるか

- [公開C# API](#1-公開c-api) については、承認テストのベースラインファイルが機械的なチェックです。未承認の差分は `PublicApiApprovalTests` を失敗させます。これらの `.approved.txt` ファイルの変更は、同じ変更の中でCHANGELOG.ja.mdへの記載（該当する場合は **BREAKING** 表記）とセットにしてください。これは [Enum](#enum) で述べたメンバー・数値対応にも及びます。ベースラインは各メンバーを `EnumMember <名前> = <数値>`（`PublicApiSurfaceFormatter.FormatType`）として記録するため、リネーム・削除、または既存メンバーに割り当てられた数値の変更はいずれもこの記録行を変化させ、他の公開API変更と同じ仕組みで検知されます（破壊的かどうかの分類自体は引き続き [Enum](#enum) の規則に従い、承認ファイルの差分は検知シグナルにすぎません）。この6つの enum のすべてのメンバーが（コンパイラの自動採番に頼らず）明示的な数値を持つため、検知されないのは、ソースコード上の宣言順だけを、いずれのメンバーの割り当て数値も変えずに入れ替えるケースです。承認ファイル上のテキストは宣言順ではなくメンバー名でソートされているため、この入れ替えは記録に現れません。また実行時の挙動にも影響しません。これらの enum に対するソート・比較（例: [レポート出力](#5-レポート出力json--junit-xml) の `Bundles[]` のタイブレーク）はソースファイル上の位置ではなく数値そのものを使うためです。 [Automation API の結果 JSON](#10-automation-api-の結果-json) のキーは、シリアライズしたキー名を比べるゴールデンテストで固定されており、キーの削除・改名はそこで検出されます。`Outcome` と `RefusalReason` の語彙の値は `AddressTellerOutcomes` と `AddressTellerRefusalReasons` の `const string` フィールドで、ベースラインは `Field static const System.String <名前> = "<値>"` として記録します。そのため改名・削除は同じ仕組みで検知されます。
- この文書のそれ以外の項目（CLIエントリポイント・引数・exit code・レポート/スナップショット形式・設定フィールド名・メニューパス・ルール記述の挙動）には自動検知の仕組みがありません。これらのいずれかが黙って変わってもCIは失敗しません。この文書の列挙が、意図しない変更と壊れた消費者との間にある唯一の防波堤です。上記で参照したソースファイルを変更する際は、その変更がここに列挙した項目に触れていないか確認してください。
