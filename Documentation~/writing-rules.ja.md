[English](./writing-rules.md)

# ルールの書き方

## AddressRuleBase

```csharp
public abstract class AddressRuleBase
{
    public virtual int Order => 0;          // 評価順序およびアドレスの優先順位。小さいほど勝つ
    public abstract void Configure(IAddressRuleBuilder rules);
}
```

`AddressRuleBase` を継承したクラスはアセンブリから自動収集されます（中央登録は不要）。`Editor` フォルダ配下に置いてください。

ルールクラスを独自の asmdef 内に定義する場合、その asmdef の `references` に `AddressTeller.Core` を追加してください。ルールクラスが触れる型（`AddressRuleBase` / `IAddressRuleBuilder` / `Match` / `AssetCondition` / `Naming` / `AssetContext`、および単体テストで使う `AddressTeller.Testing.RuleInspector`）はすべてこのアセンブリにあるため、ルール定義だけのアセンブリであればこれ以外の参照は不要です（`Rule Unit Test Helper` サンプルの asmdef がまさにこのケースで、`AddressTeller.Core` のみを参照しています）。

同じアセンブリから運用系 API（`AddressTellerService` / `ValidationResult` / `AddressTellerSnapshotService` / レポート系の型など）も呼ぶ場合に限り、`AddressTeller.Editor` も追加してください。これらは `AddressTeller.Editor` にありますが、シグネチャに Core の型を露出している（例: `ValidationResult.Context` は Core の `AddressTeller.AssetContext`）ため、`AddressTeller.Editor` を参照する場合は必ず `AddressTeller.Core` の参照も必要になります。

## Group / Where / Address / Label

```csharp
rules.Group("グループ名")
    .Where(Match.InFolder("Assets/X"))        // 1グループにつき1回のみ。Match.* を優先し、And / Or / Not で合成する（生ラムダ ctx => bool も可）
    .Address(ctx => /* string */)             // または .Address("固定文字列")
    .Label(ctx => /* string */)               // 複数回呼べる。.Label("固定文字列") も可
    .Label("もう一つのラベル");
```

- `Where(predicate)` / `Where(predicate, description)` / `Where(condition)` / `Where(condition, description)` は、4つのオーバーロードを合わせて **1グループにつき1回のみ**呼び出せます。2回目を呼ぶと `InvalidOperationException`。
  `description` を指定すると、衝突時のエラーメッセージにその説明文が使われます。条件は、自分で説明を出す [`Match.*` ヘルパー](#match-静的クラス)で組み立てることを推奨します。`description` を手で書くのは、ヘルパーで書けない生ラムダのときだけにしてください。
- `Match.*` の条件に自分の説明を付けたいときは `Where(condition, description)` を使います。条件が宣言しているもの（フォルダ・除外）はそのまま保たれるので、フォルダ実在検査と未登録アセットの列挙は効いたままで、メッセージ上の説明だけが生成された説明の代わりに `description` になります（`null` なら説明なし）。`Where(Match.InFolder(...).Predicate, "text")` のように書いたり、条件を `Func<AssetContext, bool>` として渡したりしないでください。素の述語に変換され、宣言が落ちます。合成でも同じで、条件 `b` には `a.And(b, "text")` と `new AssetCondition(b, "text")` を使ってください（どちらも `Not(InFolder ...)` の除外を含む宣言が保たれます）。`b` がラムダなら従来どおり述語のオーバーロードです。説明の意味は2つの書き方で異なります。`Where(condition, "text")` はルール全体の説明を置き換え、`a.And(b, "text")` は `b` の説明だけを置き換えて `a` の説明に連結します（`A AND text`。`a.And(ラムダ, "text")` と同じ）。合成全体に説明を付けたいときは `Where(a.And(b), "text")` と書いてください。
- `Address()` を呼ばなければ、そのグループルールはアドレスを発行しません（ラベル付与だけのルールとして使えます）。
- `Label()` は**何度でも**呼び出せます。ルールのラベルは、そのルールのアドレスがアセットで勝ったときにだけ書き込まれます（[評価ルールと挙動](#評価ルールと挙動)参照）。`Order` で負けたルールのラベルは1つも書き込まれません。`Address()` を呼ばないルール（ラベルのみのルール）はアドレスを競わないため、マッチすれば常にラベルが書き込まれます。どのアドレスルールが勝つかに関わらずラベルを付けたい場合は、別の [`AnyGroup()`](#anygroup) ルールに分けて書いてください。
- 同じ `Configure()` 内で `Group()` を複数回呼び、複数のルールエントリを定義できます。ただし `Order` はルール**クラス**単位であり `Group()` 呼び出し単位ではないため、同じ `Configure()` 内の複数の `Group()` は必ず同じ `Order` を共有し、同一アセットに対して両方アドレスを発行すれば同点で衝突します（[アドレスの優先順位と競合](#評価ルールと挙動)参照）。優先順位で上書きしたい場合は、別々のクラスに分けて異なる `Order` を与えてください。
- `Group(groupName)` は `groupName` に `/` または `\` が含まれていると `ArgumentException` を投げます。Addressables はグループの作成・改名時にこれらの文字を `-` に置き換えるため、置換前の名前をルールに書いても、Addressables が実際に作るグループには一致しません。Addressables が実際に付ける名前を使ってください。この例外は `Configure()` 自体が投げるものであり、`Configure()` 内の他の例外と同じように扱われます——[`Configure()` 内での例外](#評価ルールと挙動)参照。

## GroupDefault

`Group("名前")` の代わりに `GroupDefault()` を使うと、Addressables の DefaultGroup にアドレス・ラベルを付与できます。
`Where`/`Address`/`Label` は `Group()` と同様にチェーンできます。

```csharp
rules.GroupDefault()
    .Where(Match.InFolder("Assets/Game/Misc"))
    .Address(ctx => ctx.FileNameWithoutExtension);
```

- DefaultGroup は評価時に `AddressableAssetSettings.DefaultGroup` から解決されるため、**DefaultGroup をリネームしても追従**します（グループ名をコードに書く必要がありません）。
- `Group("実名")` と `GroupDefault()` が同一の実グループを指している場合も、通常のグループルールと同様に競合検出の対象になります。

## AnyGroup

特定のグループを対象にしない、ラベルのみのルールには `AnyGroup()` を使います——返されるビルダーに `Address()` はありません。

```csharp
rules.AnyGroup()
    .Where(Match.Glob("Assets/**/Characters/**"))
    .Label("character");
```

- `AnyGroup()` はアドレスを一切発行せず、どのグループへもエントリを作成・移動しません。アセットが既に持っているエントリに対して、そのエントリが現在属しているグループを問わずラベルを加えるだけです。これによって AddressTeller がそのグループを所有することにはなりません（[設計上の決定事項: 削除は資産単位の所有権で判定する](design-decisions.ja.md#削除は資産単位の所有権で判定する)参照）。
- `Where`/`Label`/`IncludeFolders` は `Group()` と同様にチェーンできます。
- マッチすれば、そのアセットでどのアドレスルールが勝つかに関わらずラベルが書き込まれます。より狭く優先度の高いアドレスルールにアドレスを奪われても残したいラベルは、この形で書きます。例えば、すべての小道具にアドレスとラベルを付ける広い `Order = 100` のルールを、ある小道具だけ狭い `Order = 0` のルールが上書きした場合、その小道具には狭いルールのアドレスとラベル（広いルールのラベルは付かない）に加えて、マッチした `AnyGroup()` のラベルがすべて付きます。
- アセットの既存エントリ（またはそのグループ）が読み取り専用の場合、`AnyGroup()` はそのアセットに対して何もしません（ラベルは追加されず、報告もされません）。AddressTeller は読み取り専用のエントリ・グループを他の何かが所有しているものとみなし、エントリが存在しないアセットと同様に何もしません。この挙動は `AnyGroup()` に限らず、ラベルのみのルール全体（`AnyGroup()`、および `Address()` を呼ばない `Group()` ルール）に適用されます。アドレスルール（`Address()` を伴う `Group()`）には適用されません——アドレスルールは引き続き `CreateOrMoveEntry` 経由でエントリを移動し、その既存の（本件とは無関係な）副作用として `ReadOnly` を解除します。

## Match / Naming ヘルパー

条件述語とアドレス生成の定型パターンをヘルパークラスで簡潔に記述できます。

### Match 静的クラス

頻出の条件を組み立てる機能。自動生成される説明は Explain ウィンドウで確認でき、ルール検証時のエラーメッセージにも反映されます。

```csharp
using AddressTeller;

rules.Group("Characters")
    .Where(Match.InFolder("Assets/Game/Characters")
               .And(Match.OfType<GameObject>()))
    .Address(Naming.FileNameWithoutExtension())
    .Label("character");
```

主なメソッド:
- `Match.InFolder(string path)` — 指定フォルダ配下のアセットにマッチ（フォルダを宣言する。[宣言フォルダ](#宣言フォルダ)を参照）
- `Match.InFolderByGuid(string guid, bool recursive = true)` — `InFolder` と同じだが、フォルダをアセット GUID で指定する。フォルダを移動・改名してもルールが壊れない
- `Match.OfType<T>()` — 指定の型（GameObject, Sprite など）にマッチ
- `Match.Glob(string pattern)` — フルパスに対するワイルドカード照合（例: `Assets/**/*.prefab`。`*` は `/` をまたがないため、単に `*.prefab` と書いても、`/` を含まないアセットパスは存在しないので一件もマッチしない。詳しい構文は `Match.Glob` の XML doc を参照）
- `Match.WithExtension(params string[] extensions)` — 拡張子が指定したいずれかのファイルにマッチ。`"png"`・`".png"`・`".PNG"` は同じ扱い。ファイル名の最後の拡張子だけを見るため、`".tar.gz"` は黙って一件もマッチしない代わりに `ArgumentException` で拒否される。ワイルドカード（`*`・`?`）、拡張子内の空白、ファイル名に使えない文字も同様に拒否される。拡張子を1つも渡さない場合や null・空の要素も例外
- `Match.All()` — 常に真（条件なしルール）
- `Match.Any(params AssetCondition[] conditions)` — いずれかの条件にマッチ（OR）。`All()` と違い、条件を1つも渡さないと `ArgumentException`（空の OR は何にもマッチせず、うっかり書きやすいため）。null の要素は `ArgumentNullException`
- `condition.And(otherCondition)` — 条件を AND 合成
- `condition.Or(otherCondition)` — 条件を OR 合成
- `condition.Not()` — 条件を反転

説明は自動で合成されます。`Match.InFolder("Assets/A").And(Match.WithExtension("png", "jpg"))` の説明は `InFolder(Assets/A) AND WithExtension(.png, .jpg)`、OR は `(A OR B)`、NOT は `NOT A` です。OR や NOT の中の `A AND B` は専用の括弧で包まれ（`((A AND B) OR C)`、`NOT (A AND B)`）、入れ子が曖昧になりません。手で書いた説明に ` AND ` や ` OR ` が含まれていれば、同じように括弧で包まれます。完全な説明を持たないオペランド（生ラムダ、またはそれを含む AND）を含む OR / NOT は、一部だけを伝える誤解を招く説明を作らず、説明なしになります。`description` を手で書くより `Match.*` の合成を優先してください。説明が条件そのものから生成されるので、条件の中身と食い違うことがありません。

```csharp
// Art 配下のテクスチャ。ただし Raw フォルダは除く
.Where(Match.InFolder("Assets/Art")
           .And(Match.WithExtension("png", "jpg"))
           .And(Match.InFolder("Assets/Art/Raw").Not()))
```

同じルールファイルで `System.Text.RegularExpressions` も使う場合は、2つの `Match` 型を区別するため `using Match = AddressTeller.Match;` を追加してください。

### 宣言フォルダ

`Match.InFolder`・`Match.InFolderByGuid`・`Match.Glob` で組み立てた条件は、依存するフォルダを記録します（`AssetCondition.Folders`。`Where()` に渡すと `AddressRuleEntry.DeclaredFolders` に引き継がれます）。`And()`・`Or()`・`Match.All()`・`Match.Any()` は各条件のフォルダの和集合になり、`Not()` は内側の条件のフォルダをそのまま保ちます。AddressTeller はルールを評価するたび（Apply・Validate・ドライラン）に、宣言された各フォルダが実在するかを検査します。

- 実在しないフォルダは `ValidationStatus.DeclaredFolderMissing`（ブロッキング）として、フォルダごとに1件、宣言したルール名つきで報告されます。実在しないフォルダに依存するルールは何にもマッチしません。多くは綴りの誤りか、移動・削除されたフォルダです。（`Not()` の内側では逆になります。`Match.InFolder("Assets/Missing").Not()` は何も除外しないので、これを使ったルールは、ほかの条件を満たすすべてのアセットにマッチして書き込みます。素の `ApplyAll` や import 時の自動適用は、欠落フォルダの問題では止まらないため、そこでも書き込まれます。）宣言フォルダが1つでも欠けている間は、Configure() に失敗したルールがあるときと同じく、そのランの stale エントリ掃除も止まります。何にもマッチしないルールのせいで、本来は対象のエントリが「無マッチ」に見えているだけかもしれず、それを削除してはいけないためです。素の `ApplyAll` 呼び出しや import 時の自動適用では、それ以外（ほかのルール・ほかのアセット）は通常どおり評価・書き込みされます。ただしブロッキングの問題なので、Apply with Validate（メニュー項目と `ApplyWithValidateCLI`）は Apply 全体を中止し、`CheckCLI` / `ApplyWithValidateCLI` は終了コード 2 になり、`ApplyAllCLI` はそれ以外を書き込んだうえで終了コード 2 になります。
- 実在するが宣言と大小文字だけ異なるフォルダ（例: `Assets/art` と宣言、実際は `Assets/Art`）は、ブロッキングでない通知 `ValidationStatus.DeclaredFolderCaseMismatch` として報告されます。フォルダの照合は大小文字を区別しないのでルールは効きますが、宣言を実際の名前に直してください。
- `Match.Glob` は、最初のワイルドカードより前にある、完結したパスセグメントだけから成るフォルダを宣言します。`Assets/Art/*.png` は `Assets/Art`、`Assets/Art*/x` は `Assets` です。先頭がワイルドカードのパターン（例: `**/foo`）には固定のプレフィックスが無く、何も宣言されないため、フォルダの欠落は報告できません。固定プレフィックスは実在検査にだけ使い、[未登録アセット](operations.ja.md#未登録アセットと一致-0-件のルール)の一覧の*範囲*にはなりません。`Match.Glob("Assets/**/Characters/**")` で `Assets` 全体が範囲になることはないので、範囲は `Match.InFolder` で宣言してください（例: `Match.InFolder("Assets/Characters").And(...)`）。これは `And()`・`Or()`・`Not()` の下でも同じです。どれかのオペランドが `InFolder` や `InFolderByGuid` で宣言したフォルダは範囲になり、`Glob` の接頭辞だけが宣言したフォルダは検査専用のままで、`Not()` をかけても範囲にはなりません。
- `Not()` の内側で宣言されたフォルダ（`Match.InFolder("Assets/Raw").Not()`）は、実在検査の対象のままですが（存在しないフォルダを除外しても黙って何も起きないので、気づけるようにするため）、ルールが対象とする*範囲*にはなりません。[未登録アセット](operations.ja.md#未登録アセットと一致-0-件のルール)の一覧は、ルールが対象とする範囲だけを見ます。よくある形 `Match.InFolder("Assets/Art").And(Match.InFolder("Assets/Art/Raw").Not())` では、ルールの範囲は `Assets/Art` から否定した条件にマッチするものを除いたものなので、`Assets/Art/Raw` の配下のアセットが、このルールが取らないというだけで載ることはありません。これは `Not` を `Match.InFolder`・`Match.InFolderByGuid`・`Match.Glob` に直接適用し、それを `And()` で合成した場合に働きます（`Glob` は固定プレフィックス全体ではなく、パターンにマッチするパスだけが除外されます）。複数の `And()` オペランドの除外は足し合わされます。除外はそれを宣言したルールだけのものです。別のルールが同じフォルダを範囲にしていれば、そのルールや他のルールがアドレスやラベルを付けない限り、そのアセットは載ります。それ以外の条件への `Not`（`Or(...).Not()` など）は実在検査だけを残します。`Not(Not(x))` は `x` に戻ります。`Or()` と `Match.Any()` は範囲のフォルダを範囲のまま保ち、オペランドの除外は落とします（片方のオペランドだけに掛かっていたため）。そのぶん載る件数は増えることはあっても減りません。同じフォルダが再帰と `recursive: false` の両方で宣言された場合、`Or` では再帰が範囲になり、`And()` では直下の子に絞られます。
- 生ラムダの条件（`Where(ctx => ctx.IsInFolder("Assets/Foo"))`）は何も宣言せず、報告の対象になりません。検査が欲しい場合は `Match.InFolder` を使ってください。
- `Match.InFolderByGuid` は、ルールを評価するたびに GUID を現在のフォルダパスへ解決します（引いた結果は、次のランの開始か次の import のどちらか早いほうまで保持されます）。フォルダに引けない GUID は `DeclaredFolderMissing` として報告され、条件は何にもマッチしません。GUID は条件を評価するたびに引かれるため、Editor の単体テストでの `RuleInspector.Collect` でも AddressTeller 自身の評価と同じ結果になります。GUID を引く手段が無い環境（Unity Editor の AssetDatabase の外）では、条件は常にマッチしません。同じ GUID が `Or()` の中で再帰と `recursive: false` の両方で宣言されたときは、パスの場合と同じく再帰の宣言が範囲になります。パスで宣言したフォルダと GUID で宣言したフォルダが同じフォルダに解決される組は、この合成の対象になりません。その場合、Unmatched の一覧に必要以上のアセットが載ることがあります。

ドメインリロードの間、import 時の自動適用（`AddressTellerPostprocessor`）はこの検査結果を再利用し、そのフォルダ自身か上位のフォルダが import で作成・削除・移動・改名されたときだけ検査し直します。Apply All・Validate・CLI の各入口は毎回検査し直します。

### Naming 静的クラス

アドレス値を生成する頻出パターン。パス正規化の細部を気にせずに記述できます。

```csharp
.Address(Naming.FileNameWithoutExtension())
.Address(Naming.ParentFolderName())
.Address(Naming.RelativePath("Assets/Game"))
```

主なメソッド:
- `Naming.FileName()` — 拡張子付きファイル名
- `Naming.FileNameWithoutExtension()` — 拡張子なしファイル名
- `Naming.ParentFolderName()` — 親フォルダ名
- `Naming.RelativePath(string root)` — 指定フォルダ起点の相対パス

## AssetContext

ルールに渡されるアセット1件分の情報です。

| プロパティ | 説明 | 例 |
|---|---|---|
| `Guid` | アセットの GUID | |
| `Path` | `Assets/` 起点のパス（`/` 区切りに正規化済み） | `"Assets/Game/Characters/Player.prefab"` |
| `Type` | アセットの型 | `typeof(GameObject)` |
| `FileNameWithoutExtension` | 拡張子なしファイル名 | `"Player"` |
| `FileName` | 拡張子ありファイル名 | `"Player.prefab"` |
| `Directory` | ディレクトリパス | `"Assets/Game/Characters"` |
| `Extension` | ファイル拡張子 | `".prefab"` |
| `IsInFolder(string)` | フォルダ配下判定メソッド | `ctx.IsInFolder("Assets/Game")` → `true` |
| `IsFolder` | このアセットがファイルではなくフォルダかどうか | `"Assets/Game/Characters"` に対して `true` |
| `PathSegments` | パスを `/` で分割した配列 | `["Assets", "Game", "Characters", "Player.prefab"]` |
| `RelativePathFrom(string root)` | 指定フォルダ起点の相対パス | `ctx.RelativePathFrom("Assets/Game")` → `"Characters/Player.prefab"` |

## 評価対象から除外されるアセット

一部のパスはどのルールの `Where()` にも渡されません。ルールが除外したのではなく、Addressables 自身がエントリ登録を拒否するパスを AddressTeller が事前にフィルタしているためです（Groups ウィンドウへのドラッグや Inspector の Addressable チェックボックスと同じパス有効性の判定。ただし Inspector のチェックボックスはこれに加えて、メインアセットの型がエディタアセンブリに属するものも拒否しており、その判定は AddressTeller では再現していません）。これにより、手動では作れないエントリを AddressTeller 経由でだけ作ってしまうことを防いでいます。

`IncludeFolders()` の有無に関わらず除外されるもの:
- `Assets/` 配下でもパッケージ自身のフォルダ配下でもないパス（`ProjectSettings/` や `Library/` 配下のファイル等）、およびパッケージ直下の `package.json` 自体。
- 次のいずれかの拡張子を持つファイル: `.cs`, `.js`, `.boo`, `.exe`, `.dll`, `.meta`, `.preset`, `.asmdef`。
- パスの途中に `Editor` という名前のセグメントを含むもの（例: `Assets/Game/Editor/Foo.asset`）。
- 拡張子がなく、パスがちょうど `Assets` であるか、`Editor` という名前のフォルダ自体であるか、または `Editor` という名前のフォルダの配下にあるもの（実際にフォルダかどうかは問わない。下記の注記を参照）。
- 設定済みの Addressables Config Folder 自体とその配下（`AddressableAssetSettings.asset` 等が置かれているフォルダ）。Addressables 本体と同じ単純な前方一致で判定するため、名前が同じ文字列で**始まっているだけ**の別フォルダ（例: `Assets/AddressableAssetsData_Backup`）も、Config Folder の実際の配下ではなくても除外されます。

これは Addressables 本体が内部で行っているエントリ有効性の判定を移植したもので、パス文字列のみで判定します。そのため、拡張子のないパスは実体が通常のファイルであってもフォルダ扱いになります。例えば、拡張子なしで `Assets/Game/Editor` という名前の実ファイルが存在すれば、それも除外されます。`AssetContext.IsFolder`（下記の `IncludeFolders()` の opt-in 判定で使用）はこれとは別の、実際のフォルダかどうかの判定であり、この除外には関与しません。

## フォルダ（IncludeFolders）

既定では、ルールはフォルダを一切見ません。ルールが `IncludeFolders()` で明示的に opt-in しない限り、フォルダに対して `Where()` は呼ばれません。これにより、ファイルを前提に書かれた既存ルールが、`Match.InFolder(...)` のような前方一致条件で意図せずサブフォルダにマッチしてしまうことを防いでいます。

```csharp
rules.Group("Bundles")
    .Where(ctx => ctx.IsFolder && ctx.FileName == "StreamingContent")
    .IncludeFolders()
    .Address(ctx => ctx.FileName);
```

- `IncludeFolders()` は1ルールにつき1回のみ呼び出せます（`Where()` / `Address()` と同じ制約）。2回目を呼ぶと `InvalidOperationException`。
- opt-in したルールの `Where` / `Address` / `Label` の中では、`ctx.IsFolder` でファイルとフォルダを区別できます。
- Addressables 側でフォルダをエントリ化すると、配下の全アセットが暗黙に含まれます。フォルダのラベルは配下アセットにも継承されます。フォルダと配下のアセットを別々のルールでそれぞれマッチさせると、同じアセット群を指す2つのエントリが別々に管理される状態になるため、意図した挙動か確認してください。
- Addressables 4.2.0 以降では、コンテンツ更新でフォルダから別グループへ移したアセットは、フォルダのアドレスとラベルに追従し続けます。ルールでフォルダのアドレスやラベルが変わると、そのアセットも Addressables によって更新され、プレビューの件数には含まれません。AddressTeller がフォルダのエントリを削除しても、移したアセットのエントリは残ります。
- 拡張子のないファイル（`LICENSE` など）は通常のファイルであり、フォルダではありません。`IncludeFolders()` を宣言していても `IsFolder` は `false` のままです。ただし拡張子なしパスの一部（`Assets` ルート自体、`Editor` という名前のフォルダ自体、`Editor` という名前のフォルダ配下）は、実際にフォルダかどうかを問わず評価対象から除外されます。詳しくは上記の[評価対象から除外されるアセット](#評価対象から除外されるアセット)を参照してください。
- `IncludeFolders()` を宣言していても、[評価対象から除外されるアセット](#評価対象から除外されるアセット)に挙げた除外は変わらず適用されます（いずれにせよ Addressables 側がそれらのパスへのエントリ登録を拒否するため）。

## ルールの重なり（OverriddenBy）

広いルールを狭いルールが意図して上書きする場合（[評価ルールと挙動](#評価ルールと挙動)の `Order` の使い方）と、意図せずルールが重なっている場合は、結果が同じです。`Order` の小さいほうが勝ち、何も報告されません。AddressTeller は、このように重なっているルールクラスの組——両方がアセットにマッチしてアドレスを出し、一方が `Order` で勝った組——を、アセット数と数件の例パスつきで、結果ウィンドウの `Overlaps` タブ（1件以上あるときだけ表示）と `json` レポートの `Overlaps[]` に一覧します。同点は重なりではなく競合で、ルール例外で書き込みが止まったアセットも、ラベル専用ルールも数えません。数えるのはその実行が調べたアセットだけなので、プロジェクトの一部だけを見るプレビューには、そのアセットの間の重なりだけが載ります。

意図した上書きは、アドレスが上書きされる側のルールで宣言します。

```csharp
rules.Group("Audio")
    .Where(ctx => ctx.IsInFolder("Assets/Audio"))
    .Address(ctx => ctx.FileNameWithoutExtension)
    .OverriddenBy<BossAudioRule>();
```

`OverriddenBy<TRule>()` は、どのルールが勝つかも書き込まれる内容も変えません。（このルールクラス, `TRule`）の組が想定どおりだと印を付けるだけです。宣言はその `Group()` の連鎖に属し、ルールクラス全体のものではありません。1つのクラスに `Group()` が2つあって一方だけが宣言した場合、もう一方の重なりは未宣言のままです。複数のルールを許可するときは複数回呼びます。

`OverriddenBy<TRule>()` はアドレスを出すルール（`Address()` を呼ぶ `Group()` の連鎖）でだけ意味を持ちます。`TRule` には具象のルールクラスを指定してください。組の照合はクラス名だけで行うため、名前空間が違う同名のルールクラスは区別できません。どの重なりにも当たらなくなった古い宣言（相手のルールを変えた後など）は報告されません。

**厳格モード**（`AddressTellerSettings.StrictRuleOverlaps`、既定 OFF。[適用と運用](operations.ja.md#project-settings)参照）を ON にすると、宣言されていない重なりが、ルールクラスの組ごとに1件、`ValidationStatus.UndeclaredRuleOverlap`（ブロッキング）として報告されます。メッセージにはアセット数と数件の例パスが入ります。すると Apply with Validate は中止され、`CheckCLI` / `ApplyWithValidateCLI` は exit code 2 で終わります。この検査は `ApplyAll` では行わないため、import 時の自動適用も `ApplyAllCLI` も強制しません。どのルールが勝つか、何が書き込まれるかは変わりません。例パスについて関与したルールをすべて見るには、そのパスで `Assets > AddressTeller > Explain` を使ってください。[適用と運用: ルールの重なり](operations.ja.md#ルールの重なり)も参照してください。

## テスト

`AddressRuleBase` のサブクラスは、Addressables プロジェクトなしで、公開 API の `RuleInspector`（名前空間 `AddressTeller.Testing`、`AddressTeller.Core` アセンブリへの参照が必要）と「Rule Unit Test Helper」サンプルを使って単体テストできます。

推奨は期待値表です。アセット 1 つにつき `RuleExpectation` を 1 行書き、ルールがそのアセットに何を決めるべきかを並べて、`RuleInspector.Verify` で検査します。

```csharp
var failures = RuleInspector.Verify(new AddressRuleBase[] { new CharacterRules() }, new[]
{
    new RuleExpectation("Assets/Characters/Hero.prefab", typeof(GameObject))
        { Group = "Characters", Address = "Hero", Labels = new[] { "character" } },
    new RuleExpectation("Assets/Characters/Hero.png", typeof(Texture2D)),   // どのルールにもマッチしない
});
CollectionAssert.IsEmpty(failures);   // NUnit。失敗した行がまとめて表示される
```

- `Verify` はアサートせず、食い違った行ごとにメッセージを返します（全部合格なら空）。そのためパッケージはテストフレームワークに依存しません。行で未設定の項目は検査されず、すべて未設定なら「どのルールにもマッチしない」を期待し、`Labels` だけを指定すると「何かにマッチする」（アドレスまたはラベル専用ルール）を受け入れます。`LabelsOnly` と `Address` を区別したいとき、または `Conflict`・`InvalidAddress`・`BlockedByRuleError` を期待するときは `Kind` を指定します（`BlockedByRuleError` を期待する行は、勝者を止めた例外では失敗しません）。失敗メッセージは行番号とアセットのパスで始まり、期待どうしが矛盾する行はその旨が報告されます。
- 相互作用をテストしたいルールクラスをすべて渡してください。`Apply`・`Validate`・dry-run と同じ勝者決定とラベルの規則で一緒に評価されます。最も小さい `Order` が勝ち、報告されるラベルは勝者のラベルとラベル専用ルールのラベルだけです。
- 詳細を検査したいときは、`RuleInspector.Evaluate(rules, context)` が 1 アセット分の `RuleOutcome`（種別・グループ・アドレス・ラベル・勝ったルール・メッセージ）を返します。
- `RuleInspector.Collect()` は、1 つのルールの `Configure()` が登録したエントリを返します。ルールの形のテスト用です。
- Addressables プロジェクトが無いため検査できないのは、勝ったルールのグループが実在するかと、既定グループの実名です（`GroupDefault()` は `UsesDefaultGroup` として報告されます）。`Configure()` が投げた例外はテストへ伝播します。条件やセレクタが投げた例外は `Messages` に報告され、`Verify` ではその行が失敗します。

完全な例は、Package Manager の Samples タブから「Rule Unit Test Helper」をインポートし、同梱の README を参照してください。

## 評価ルールと挙動

- **評価順序**: 全ルールを `Order` の昇順で評価します。同じ `Order` 値を持つルールクラスが複数ある場合、`Apply All` / `Validate` 実行時に警告が出ます。同じアセットに対してどちらもアドレスを発行した場合は競合になるためです（下記参照）。
- **アドレスの優先順位と競合**: `Order` は優先順位も兼ねます。マッチしたルールのうち2件以上が同一アセットに対して `Address()` を呼んだ場合、`Order` が最小のものが採用され、そのアドレスが書き込まれます。これが、広いルールを特定のルールで上書きするための標準的な書き方です。

  ```csharp
  public class DefaultAudioRule : AddressRuleBase
  {
      public override int Order => 100; // 広い・優先度低

      public override void Configure(IAddressRuleBuilder rules)
      {
          rules.Group("Audio")
              .Where(ctx => ctx.IsInFolder("Assets/Audio"))
              .Address(ctx => ctx.FileNameWithoutExtension);
      }
  }

  public class BossAudioRule : AddressRuleBase
  {
      public override int Order => 0; // 特定・優先度高 — DefaultAudioRule に勝つ

      public override void Configure(IAddressRuleBuilder rules)
      {
          rules.Group("BossAudio") // このグループは事前に作成しておくこと（AutoCreateMissingGroups は既定OFF）
              .Where(ctx => ctx.IsInFolder("Assets/Audio/Boss"))
              .Address(ctx => $"boss/{ctx.FileNameWithoutExtension}");
      }
  }
  ```

  **競合エラー**になるのは、*Order が最小*のマッチしたルールが2件以上で同点だった場合のみです。この場合、そのアセットへの書き込みは行われません（Apply・Validate 共通）。なぜこの挙動にしているかは [設計上の決定事項: アドレスの優先順位と競合](design-decisions.ja.md#アドレスの優先順位と競合) を参照してください。意図した上書きは宣言しておくと、意図しない重なりと区別できます。[ルールの重なり](#ルールの重なりoverriddenby)を参照してください。
- **アセット間のアドレス重複**: 上記の競合は1アセットに対する複数ルール候補の話です。別々のアセットが同じアドレス文字列になってしまうケース——例えば、異なるフォルダにある同名ファイルにそれぞれ `Naming.FileNameWithoutExtension()` を使うルールが適用された場合——はここには含まれません。`Validate` / `Apply All` はこれを別途スキャンし、`ValidationStatus.DuplicateAddress` として報告します。書き込みを止めることはありませんが、重複しているアドレスのどちらかをこのランで AddressTeller 自身が書く場合はエラーとして報告されます。上記の競合との違いは [設計上の決定事項: アドレスの優先順位と競合](design-decisions.ja.md#アドレスの優先順位と競合) を参照してください。
- **ラベルは勝者ルールに従う**: アセットに書き込まれるラベルは、勝ったアドレスルールのラベルと、マッチしたラベルのみのルール（`AnyGroup()`、および `Address()` を呼ばない `Group()` ルール）すべてのラベルです。`Order` で負けたアドレスルールのラベルは書き込まれません。競合（同点）やルール例外によるブロックの場合は、ラベルも一切書き込まれません。エントリに既にあるラベルは、`RemoveStaleManagedLabels`（既定: OFF）を有効にしない限りそのまま残ります。有効にすると、AddressTeller 自身が過去に書き、そのアセットに対してどのルールももう出さなくなったラベルが外れます。名前がラベル台帳（[Apply と運用](operations.ja.md#project-settings)参照）にないラベルは外れません。理由は [設計上の決定事項: ラベルは勝者ルールに従う](design-decisions.ja.md#ラベルは勝者ルールに従う) を参照してください。
- **マッチするルールが0件の場合**: そのアセットは対象外としてスキップされます。`CleanupStaleEntries`（[適用と運用](operations.ja.md) を参照。既定 OFF）が有効な場合のみ、AddressTeller が所有するグループ——いずれかのルールが `Address()` を宣言しているグループ。[設計上の決定事項: 削除は資産単位の所有権で判定する](design-decisions.ja.md#削除は資産単位の所有権で判定する) 参照——に残った既存エントリが削除されます。この削除はアドレス・ラベルのいずれも生成しない「真に無マッチ」の場合のみ適用されます。ラベルのみルール（`AnyGroup()` や `Address()` を呼ばない `Group()` ルール）がマッチしている場合はエントリは削除されず、そのラベルが更新されます。このラベルのみのケースでは、既存エントリの address / group は変更されません。そのアセットに対して最後にアドレスルールがマッチした時点の値のまま保持されます。ラベルの更新は、既存エントリがどのグループに属していても——`Address()` を宣言しているルールが無いグループであっても——行われます（ラベルの書き込みは加算のみで非破壊であり、所有権では門番しません。[設計上の決定事項: 削除は資産単位の所有権で判定する](design-decisions.ja.md#削除は資産単位の所有権で判定する) 参照）。ただし読み取り専用のエントリ・グループは例外で、変更されずに残ります（[AnyGroup](#anygroup) 参照）。そのアセットに既存エントリが無い場合は何も作られません——ラベルのみルール単体では新規エントリを作りません。
- **グループが存在しない場合**: `GroupNotFound` エラーになります。グループの自動作成は行いません。事前に Addressable Groups ウィンドウで作成してください。既定OFFのオプトイン設定**存在しないグループを自動作成する**（`AutoCreateMissingGroups`）を有効にすると、Apply がグループを自動作成するようになります。[Project Settings](operations.ja.md#project-settings) を参照してください。詳しくは [設計上の決定事項: 存在しないグループは作らない（既定）](design-decisions.ja.md#存在しないグループは作らない既定) も参照してください。
- **ルール内で例外が発生した場合**: そのルールだけが `RuleError` として個別に報告され、他のルール・他のアセットの処理は継続されます。そのアセットがどうなるかは、例外を送出したルールの優先度が、実際にそのアセットの勝者になったルールとどう比較されるかによって決まります。勝者が、例外を送出したルールより純粋に優先度が高い（Order がより小さい）場合は、そのアドレスは通常どおり書き込まれます——例外を送出したルールは、そもそもその勝者に優先度で勝てなかったはずだからです。しかし例外を送出したルールの Order が勝者の Order 以下（同点含む・つまり勝者と同等以上に優先される立場）だった場合は、そのアセットには一切書き込みが行われません——アドレスもラベルも書かれず、`RuleError` と合わせて `ValidationStatus.BlockedByRuleError` が報告されます。これはアドレスを産出しうるルール（`Address()` を呼んでいるルール）が失敗した場合にのみ適用され、ラベルのみルールの例外はこの形で書き込みをブロックしません（アドレスルールと優先度を争う立場にそもそも無いため）。優先度の低い勝者のアドレスをそのまま書いてしまうと、本来は決着がつけられない曖昧な状態を黙って解決したことになってしまいます——例外が無ければ例外を送出したルールが勝者を上回っていたかもしれないためです。これは上記の同点競合を黙って解決しないのと同じ考え方です。このブロックは、そのアセットに対して単独の勝者候補が実際に確定した場合にのみ適用されます（「確定」の意味は上記の競合の説明を参照）。アドレス産出ルールが例外を送出した結果、そのアセットに候補が1件も残らなかった場合（そのルールが唯一マッチしうるアドレスルールだった、あるいは他にマッチしうるアドレスルールも軒並み例外を送出した場合）は、ブロックすべき勝者自体が存在しません——他に何もマッチしなければ下記の「マッチするルールが0件の場合」に、ラベルのみルールがマッチしていればラベルのみのケースに、それぞれ該当します。いずれの場合も `ValidationStatus.BlockedByRuleError` は報告されません（ブロックする対象の書き込みがそもそも存在しないため）。この状況での `Skipped` は、他のルール例外の場合と同様、そのアセットの `CleanupStaleEntries` を抑止します（下記参照）。
- **`Configure()` 内での例外**: 上記とは別の話で、個々のルールの predicate/selector があるアセットを評価中に例外を投げたのではなく、**ルールクラス自体**がルール構築に失敗したケースです（例: `Group()` に `/` `\` を含む名前を渡して例外が投げられる、[Group / Where / Address / Label](#group--where--address--label) 参照）。この場合、そのルールクラスはこの回、一切のエントリを提供しません——例外を投げた1回の呼び出しだけでなく、同じ `Configure()` 内の他の `Group()`/`AnyGroup()` 呼び出し——例外より前に実行されたものも後に実行されるはずだったものも——もすべて破棄されます。そのクラスが構築したエントリの集合はまとめて捨てられるためです。他のルールクラスは影響を受けず通常どおり評価されます。失敗したクラスが所有していたグループを信頼できなくなるため、この回は stale エントリのクリーンアップ（`CleanupStaleEntries`）もそのクラスだけでなく実行全体でスキップされます。失敗は `ValidationStatus.RuleConfigureFailed` として1件報告されます（特定のアセットに関するものではないため `Context` は null）。
