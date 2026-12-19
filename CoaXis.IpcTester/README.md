# IPCテスターガイド

## 目的

IPC Testerからモデル集合の読み込み・追加・削除・変更・読み出し要求を送り、Viewerの応答を確認する。接続中はViewerからの非同期通知を通信履歴に記録し、要求への応答は`correlationId`が一致する`Result`として識別する。

## 起動

1. `dotnet build .\CoaXis.sln` を実行する。
2. CoaXis.Viewerを起動する。Viewerは既定で `CoaXisViewerPipe` を待ち受ける。
3. `dotnet run --project .\CoaXis.IpcTester\CoaXis.IpcTester.csproj` を実行する。
4. `CoaXis.IpcTester/samples` フォルダーを検出できた場合、モデル実体に `model-entity.csv`、属性に `model-property.csv`、操作テストデータに `modelset-test-data.json` が初期表示される。別の入力を使う場合は各「選択...」から変更する。
5. 「接続」を押すとViewerからの通知を待ち受ける。未接続のまま要求を送信した場合も自動接続し、応答後も接続を維持する。「切断」で接続を閉じる。
6. 「ReplaceModelSetを送信」でCSVのモデル集合を読み込む。追加などの操作は要求選択欄から要求を選び、「選択した要求を送信」を押す。`ClearModelSet`と`ReadEditableModelFields`はテストデータJSONなしで送信できる。
7. `AddModelSet`の追加対象にはCSV内のEntityを親としているテストEntityと、その子Entity・Propertyを含む。同じ追加を再送するとID衝突で拒否される。`RemoveModelSet`はこの追加データを削除するので、追加後に実行すれば試験データを片付けられる。
8. `ModifyModelSet`はCSV内のEntity位置・表示状態とProperty値・色を変更する。`ReadModelSet`はそのEntityとPropertyを指定IDで読み出す。サンプルIDは現行CSVに対応する。
9. 左側の通信履歴から要求や通知を選ぶと、送信JSONと受信JSONを確認できる。通知のJSONは「応答JSON」に表示される。Read結果の`modelSet`も応答JSON欄で確認できる。

Viewerは同時に1クライアントだけ接続できる。別のクライアントを使うときはIPC Testerを切断する。
同一接続で応答待ちにできる要求は1件であり、応答待ちの間に別の要求を送ると拒否される。

EntityとPropertyの選択が変わると、それぞれ`ModelEntitySelected`または`ModelPropertySelected`を履歴へ記録し、選択件数と全IDを確認できる。全解除の通知ではID配列は空になる。

## ウィンドウとテーマ

- 左側のナビゲーションレールで「IPC操作」と仮の「開発中1」「開発中2」画面を切り替える。アイコンにマウスを合わせると画面名が表示される。「開発中1」「開発中2」に機能はなく、IPC操作画面の入力内容と通信履歴は切り替え後も保持される。
- 起動時はダークテーマを使用する。右上のテーマボタンでライト・ダークを切り替える。テーマはWinForms共通UIライブラリが提供し、IPC Testerの実行中だけ適用される。Viewerのテーマ設定とは共有せず、終了時にも保存されない。
- タイトル部分をドラッグして移動し、ダブルクリックで最大化・元に戻す。右上のボタンで最小化・最大化・終了できる。
- ウィンドウ枠のサイズ変更とWindowsのスナップ操作は引き続き利用できる。
- JSON表示は「送信JSON」「応答JSON」で切り替える。切替ボタンにフォーカスがある場合は左右キー、JSON表示欄にフォーカスがある場合はCtrl+Tabでも切り替えられる。スクロールバーはWindows標準の表示に従う。

## 入力形式

- JSON実体: `ModelEntityDto` の配列。
- 操作テストデータJSON: `add`、`remove`、`modify`、`read`の各payloadを持つ。`samples/modelset-test-data.json`をひな形として使う。各要求は現在のViewer Protocol payload形式に従う。
- Entity/PropertyのアイコンはProtocol定義の`IconId`を指定する。使用可能な値は`Annotation`、`AnnotationSet`、`Body`、`Component`、`HybridBody`、`Instance`、`Line`、`Point`、`Product`、`Surface`、`Target`。`IconId`の省略または空欄はアイコンなしを意味し、既定アイコンはない。画像パスでは指定しない。JSONで明示的に`null`を指定した場合は不正値となる。
- 実体CSV: ヘッダー付き15列、または末尾に`IsPropertyTreeVisible`（`true`/`false`、Viewport上のProperty OverlayTree初期表示）を加えた16列。`Id,ParentId,Type,Name,PositionX,PositionY,PositionZ,RotationX,RotationY,RotationZ,RotationW,Visibility,IsCollapsed,IconId,ScenePath[,IsPropertyTreeVisible]`。15列の場合は`false`として扱う。JSONの`ModelEntityDto`も`IsPropertyTreeVisible`（省略時`false`）を持つ。
- 属性CSV: ヘッダー付き5列（`Id,ParentId,PropertyType,ValueType,Value`）、または表示設定とパーティクル指定を含む11列（`Id,ParentId,PropertyType,ValueType,Value,Visibility,IconId,ParticleEmitterType,ParticleBehaviorType,ParticleTextureId,ParticleColor`）。11列形式の空欄は既定値（`Inherit`・アイコンなし・発生源`None`・挙動`None`・`Star`・白）として扱う。発生源は`None`/`Point`/`Box`/`Sphere`/`Surface`、挙動は`None`/`Disperse`/`Sparkle`/`Emerge`。発生源と挙動は両方`None`か両方指定する。未指定の場合は空配列を送る。
- 現行のプロトコルバージョンは`IpcProtocolVersion.Current`を参照する。接続時に`VerifyProtocol`で完全一致を確認し、受信した応答・通知も検証する。画像パスを送信するクライアントは`IconId`を使う現行契約に合わせる。
- 初期`Visibility`をJSONで省略した場合は`Inherit`。明示値は`Inherit`・`Visible`・`Invisible`のみで、`null`・空文字・数値などは不正として要求全体を拒否する。部分更新では`null`は従来どおり変更なしを意味する。
- 数値はカルチャに依存しない小数点表記とする。CSVは引用符内のカンマと二重引用符を扱う。

## 切り分け

- 接続できない場合はViewerが起動していることとPipe名を確認する。
- Viewerの処理結果は応答JSON内の `payload.ok`、`payload.errorCode`、`payload.message` で確認する。
- ファイル読込、接続、応答待ちの失敗は履歴と応答JSON欄で確認する。ViewerからResultが返らない場合も接続・タイムアウトを切り分ける。
- `MAIN_THREAD_TIMEOUT`で処理開始後の結果が不明と返された場合、処理は継続する可能性がある。変更要求を再送する前に`ReadModelSet`などで現在の状態を確認する。処理開始前のタイムアウトでは要求は実行されない。
- Viewerからの送信待ちと送信中の合計が4096件またはUTF-8で16 MiBを超えると、Viewerは警告を記録し、そのクライアントを切断する。単一の応答が16 MiBを超える場合も切断される。未受信の応答や通知は保証されないため、再接続後に状態を確認する。選択状態など、現在取得手段のない状態は再接続だけでは復元されない。この上限は送信データの制限であり、シリアライズ中の一時メモリや受信データの上限ではない。
