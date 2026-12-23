[English](./testing-guidelines.md)

# テストガイドライン

AddressTeller のテスト（EditMode）を書く・レビューする際に守るべき事項をまとめる。
第1部は実装全体が守るべき不変条件、第2部はテストコード特有のルール。

## 第1部: 設計が守る不変条件

- **「Project」スコープの設定はプロジェクト配下に永続化する**: `Project Settings` に表示される設定は `ProjectSettings/AddressTellerSettings.json` のようなプロジェクト配下のファイルに保存し、バージョン管理・チーム共有の対象にする。マシン全体に紐づく保存先（個人のエディタ設定のみが使うもの）には置かない。
- **横断処理は結果を返し、握りつぶさない**: `ApplyAll`/`ValidateAll` のようにアセットを横断処理するメソッドは `IReadOnlyList<ValidationResult>` のような結果を必ず呼び出し元に返す。Menu/CLI/Postprocessor などすべての呼び出し側は、返された結果を必ずログ等でユーザーに提示する。
- **破壊的操作は資産単位の所有権で判定し、既定は安全側にする**: エントリ削除やラベル変更のような不可逆操作は、「そのエントリ・ラベルが AddressTeller によって作成・管理されているか」を資産単位で判定する。所有権の判定が難しい場合、関連する自動削除系オプションの既定値はOFFにする。削除を実行した場合は対象（パス・GUID・理由）を Warning 以上のログで個別に出す。
- **Fluent API の重複呼び出しは例外にする**: `Where()` のように「複数回呼ぶと意図が曖昧になる」メソッドは、2回目以降の呼び出しで `InvalidOperationException` を投げ、サイレントな上書きを許さない。
- **ユーザールールの例外はルール/アセット単位で分離する**: リフレクションで読み込むユーザー定義の `Configure()`・述語・アドレス生成処理は、ルール単位・アセット単位で `try/catch` する。例外発生時は `RuleError` のような専用ステータスで個別に報告し、1つのルールの不具合で全体の処理を止めない。
- **ユーザー指定ファイルの読込はtry/catch + スキーマ検証**: ファイル選択ダイアログ等で読み込む JSON などは、パースを `try/catch` し、パース成功後も必須フィールド（例: エントリ一覧が空でないこと）を検証する。想定外の内容を「成功」として扱わない。
- **設定フラグは全エントリポイントで一貫評価する**: オン/オフ設定を追加する場合、それを参照すべき全エントリポイント（インポート時自動適用・メニュー・CLI）を洗い出し、共通のチェック関数を経由させる。一部の経路だけがチェックする非対称な実装を避ける。
- **再入ガードは役割をコメントで明示する**: 再入防止フラグを追加・変更する際は、どの呼び出し経路から再入しうるか、他のガードとの役割分担をコメントで残す。複数ガードがある場合は、それぞれが機能するケースをテストでカバーする。
- **高頻度処理の不変計算はキャッシュする**: `OnGUI`、毎資産ループ、インポート時処理の中で、結果が変わらない計算（リフレクションによるルール収集、`AssetDatabase` 系API呼び出し、LINQ の集合演算など）を直接呼ばない。static フィールドや辞書にキャッシュし、ドメインリロード以外で無効化が必要な場合のみ明示的に無効化する。
- **同値順序が意味を持つソートは決定的タイブレークにする**: 評価順序や衝突メッセージの並びのように、同値要素間の相対順序が結果に影響する場合は `OrderBy(...).ThenBy(...)` のように決定的なキーを指定し、不安定ソートに依存しない。

## 第2部: テストを書く際の固有ルール

- **テスト用 `AddressableAssetSettings` は必ず非永続（メモリ上）で生成する**: テストがプロジェクトの Addressables 設定を汚染すると、AssetPostprocessor 連携が副作用を残してしまうため。本番の `.asset` をディスクに書き出してはならない。`AddressTellerTestSettingsFactory.CreateInMemory(configFolder, ...)`（`Tests/Editor/AddressTellerTestSettingsFactory.cs`）を使うこと。
- **`ConfigFolder` を参照するAPIのテストにはテスト用フォルダパスの注入が必要**: `ConfigFolder` を内部で参照するAPI（`ApplyAll`/`ValidateAll` 等）をテストする場合、テスト用のフォルダパスを設定に注入する。`ConfigFolder` を参照しないAPIのみをテストする場合は不要。
- **グループ生成は静的変更イベントを発火させない**: テスト内でグループを作成する際は `postEvent: false` を指定し、Addressables の静的変更イベントを発火させない。
- **テストアセンブリ全体の汚染検出ガードを壊さない**: 各テストアセンブリには `AddressTellerAddressablesPollutionGuard`（`[SetUpFixture]`、`Tests/Editor/AddressTellerAddressablesPollutionGuard.cs`）が常設されており、実行前後で本番 Addressables 設定のシリアライズ状態を比較し、差分があれば失敗する。新規テストを追加する際はこのガードを壊さないこと（非永続設定の使用・後始末を徹底する）。
- **設定の永続化を触るテストは、他のテストへ影響を漏らさない**: 設定ファイルを直接操作するテストは、まず `AddressTellerSettingsAsset.FilePathOverride`（テスト専用シーム）でテスト専用の一時パスへ切り替え、`TearDown` で `FilePathOverride` を元の値へ戻し `AddressTellerSettingsAsset.ResetInMemoryState()` を呼び、作成した一時ファイルを削除すること。`AddressTellerAddressablesPollutionGuard` がテストアセンブリ全体でこのシームを一時パスへ切り替え、終了後に本番ファイルのバイト列をそのまま復元する安全網を備えているが、個々のテストはそれだけに頼らず、自分専用の一時パスを使い後始末まで行うこと。
- **ルール評価の振る舞いは `RuleInspector.Evaluate`/`Verify` でテストし、dry-run との一致を保つ**: どのルールが勝つか、どのラベルが書かれるか、何を競合とみなすか、といったテストは、勝者決定をテスト内で再実装せず、期待値表で `RuleInspector`（`Tests/Editor/RuleInspectorEvaluateTests.cs`）を駆動すること。同じファイルの `RuleInspectorDryRunConsistencyTests` が、同じルール・同じアセットで `RuleInspector.Evaluate` と `AddressTellerApplier.Predict` を突き合わせている。新しい種類の結果を足すときは、それを引き起こすアセットをこの突き合わせに加える。
- **テスト内で差し替えた静的なシームは必ず戻す**: テスト内で差し替えた静的なシーム（`FolderGuidResolver.Resolver` など）は `finally`/`TearDown` で必ず戻すこと。
- **テストで `Assert.Inconclusive` / `Assume.That` を使わない**: Unity Test Framework は、Inconclusive のテストが 1 件でもあると失敗と同じ非 0 の終了コードを返す。コマンドラインで実行したとき、本当の失敗と見分けがつかなくなる。環境によらず必ず何かを検証する形に書く。期待値を環境から導く（例: Addressables の設定が無いプロジェクトでは、Addressables 本体と同じく null と突き合わせる）か、環境に依存しない書き方にする。前提が満たせない場合（例: Windows にしか無い挙動）は、冒頭で `Assert.Ignore("<理由>")` にする。Ignore は終了コードに影響しない。結果が出た後に、それを隠すために `Assert.Ignore` を使わない。Addressables へのリフレクションで対象が見つからないのは検知したい版差なので、何が見つからず何を直すかを書いた `Assert.Fail` にする。

Ignore になる条件は [CONTRIBUTING.ja.md](../CONTRIBUTING.ja.md#テストの実行) にまとめている。
