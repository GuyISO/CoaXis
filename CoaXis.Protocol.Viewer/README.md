# CoaXis.Protocol.Viewer

`CoaXis.Protocol.Viewer` は、CoaXis.Viewerと外部クライアント間のIPCで共有する.NETクラスライブラリです。イベント名、メッセージ形式、payload DTOを共通化し、送信側と受信側で同じ型を使えるようにします。

## 役割と範囲

このライブラリが提供するもの:

- IPCメッセージの共通エンベロープと生成ヘルパー
- プロトコルバージョン、イベント名、標準エラーコードなどの定数
- Entity / Property DTOと各イベントのpayload型
- JSONシリアライズ設定と、イベント名からpayload型を引く対応表

このライブラリ自体はNamed Pipeの接続・読み書き、要求の実行、Viewer内のモデル状態管理を行いません。また、payloadを受け取っただけで業務上の妥当性を保証するものでもありません。通信と受信値の検証は各アプリケーションの責務です。

## メッセージの概念

すべてのメッセージは `IpcEnvelope` を共通の外枠として使います。

| 項目 | 意味 |
|---|---|
| `EventId` | メッセージごとの識別子 |
| `EventType` | イベント種別。`IpcEventType` の定数を使用 |
| `Version` | プロトコルバージョン。`IpcProtocolVersion.Current` を使用 |
| `Timestamp` | UTCの送信時刻 |
| `Source` | 送信元を示す文字列 |
| `CorrelationId` | 要求と応答を結ぶID。応答では要求の`EventId`を指定 |
| `Payload` | イベントごとのデータを格納するJSON値 |

要求に対する応答は `Result` イベントで返り、`CorrelationId` で元の要求と対応付けます。Viewerからの選択・Manipulate通知は要求応答ではないため、要求との対応付けには使いません。応答と通知は別々に届くことがあるため、イベント種別と相関IDの両方を確認してください。

### イベントの方向

| 定数 | 方向 | 用途 |
|---|---|---|
| `IpcEventType.ToViewer.ReplaceModelSet` | クライアント → Viewer | モデル集合を置換 |
| `IpcEventType.ToViewer.ClearModelSet` | クライアント → Viewer | モデル集合を消去 |
| `IpcEventType.ToViewer.AddModelSet` | クライアント → Viewer | モデル集合を追加 |
| `IpcEventType.ToViewer.RemoveModelSet` | クライアント → Viewer | IDを指定して削除 |
| `IpcEventType.ToViewer.ModifyModelSet` | クライアント → Viewer | 既存データを変更 |
| `IpcEventType.ToViewer.ReadModelSet` | クライアント → Viewer | IDを指定して読み出し |
| `IpcEventType.ToViewer.ReadEditableModelFields` | クライアント → Viewer | 編集可能項目の一覧を取得 |
| `IpcEventType.ToViewer.VerifyProtocol` | クライアント → Viewer | 副作用のないプロトコル確認 |
| `IpcEventType.Common.Result` | Viewer → クライアント | 要求の処理結果 |
| `IpcEventType.FromViewer.ModelEntitySelected` | Viewer → クライアント | Entity選択の通知 |
| `IpcEventType.FromViewer.ModelPropertySelected` | Viewer → クライアント | Property選択の通知 |
| `IpcEventType.FromViewer.ModelEntityManipulated` | Viewer → クライアント | EntityのManipulate操作通知 |
| `IpcEventType.FromViewer.ModelPropertyManipulated` | Viewer → クライアント | PropertyのManipulate操作通知 |

EntityとPropertyの選択通知は、それぞれ選択集合が変更されるたび、選択中の全IDを`payload.entityIds`または`payload.propertyIds`に格納します。全解除時は空配列を送ります。通知は接続中のクライアントにのみ送られ、接続時に現在の選択状態は再送されません。

## バージョンと接続確認

- Viewerとクライアントは、同じ `CoaXis.Protocol.Viewer` の契約を使ってビルドし、組として配布する。`version` はプロトコル全体の識別子であり、要求ごとの番号ではない。
- `version` は `IpcProtocolVersion.Current` と文字列の完全一致を要求する。Viewerは不一致・欠落の要求を実行せず `VERSION_MISMATCH` を返す。クライアントも、応答と通知のバージョンを処理前に検証し、不一致なら接続を閉じてエラーを表示する。
- クライアントは接続後、変更要求より先に空payloadの `VerifyProtocol` を送る。バージョンが一致し、対応する成功 `Result` が届いた場合にのみ操作を開始する。未対応・失敗・タイムアウトの場合も操作しない。
- 公開済みプロトコルのイベント、payload、意味や検証条件などの契約を変更するときはバージョンを変更し、双方を再ビルドして一緒に更新する。`Current` は `const` なので、直接参照する既存バイナリへの定数埋め込みにも注意する。
- 未公開の開発中は `1.0.0` を維持する。異なる契約に同じ番号を使った既存ビルドは番号だけでは識別できないため、Viewerとクライアントを必ず一緒に再ビルドする。バージョン確認はクライアントの実装に依存し、通信相手の認証や改変の防止を保証しない。

## モデルの一括変更

`ModifyModelSet` は `entities` と `properties` の配列にそれぞれ対象IDと変更項目を指定します。配列は空でも構いませんが両方を空にはできません。省略または `null` の項目は変更しません。IDと親IDは変更できません。システム予約のRoot Entity自体も変更できません。不正なID・値・組み合わせがあれば検証時に全件拒否します。

| 対象 | JSON項目 | 値 |
|---|---|---|
| Entity | `type` | モデル種別の文字列 |
| Entity | `name` | モデル名の文字列 |
| Entity | `position` | 親に対するローカル位置。CATIA座標系、mm、有限数3要素 |
| Entity | `rotation` | CATIA座標系の有限数4要素 x, y, z, w。ゼロでないクォータニオン |
| Entity | `visibility` | `Inherit` / `Visible` / `Invisible` |
| Entity | `isCollapsed` | ツリーの折りたたみ状態（真偽値） |
| Entity | `iconId` | `ModelIconId` の値。空文字は既定アイコン |
| Entity | `isPropertyTreeVisible` | Property OverlayTreeの表示状態（真偽値） |
| Entity | `scenePath` | Sceneのパス。空文字はViewer内のSceneインスタンスを削除 |
| Property | `propertyType` | Property種別の文字列 |
| Property | `valueType` | 値の型の文字列 |
| Property | `value` | 文字列化された値 |
| Property | `visibility` | `Inherit` / `Visible` / `Invisible` |
| Property | `iconId` | `ModelIconId` の値。空文字はアイコンなし |
| Property | `particleColor` | `#RRGGBB`。空文字は既定色 |
| Property | `particleEmitterType` | `None` / `Point` / `Box` / `Sphere` / `Surface` |
| Property | `particleBehaviorType` | `None` / `Disperse` / `Sparkle` / `Emerge` |
| Property | `particleTextureId` | `Star` / `Kira`。空文字はパーティクルを表示しない |

発生源と挙動は、変更後の値が両方 `None` または両方指定である必要があります。片方だけ指定した場合、もう片方は現在値を使います。列挙値は大文字・小文字を区別せずに検証します。

`scenePath` の変更時は旧Sceneを外し、新しいパスが非空なら非同期に読み込みます。同一パスの再指定は何もしません。失敗時に旧Sceneは復元されず、Viewerの状態とログに記録されます。ロード結果のIPC通知・状態問い合わせはありません。再試行は一度空文字に変更してからパスを設定してください。元のファイルは削除せず、Entity、子Entity、Propertyは維持します。インスタンスの解放は共有リソースやメモリの即時解放を保証しません。応答成功は非同期ロード成功を意味せず、`ReadModelSet` の `scenePath` も設定値でありロード成功を示しません。

```json
{
  "entities": [
    { "id": "11111111-1111-1111-1111-111111111111", "position": [100, 200, 300], "scenePath": "" }
  ],
  "properties": [
    { "id": "22222222-2222-2222-2222-222222222222", "particleEmitterType": "Point", "particleBehaviorType": "Sparkle", "particleTextureId": "Star" }
  ]
}
```

このJSONは `ModifyModelSet` のpayloadです。`ReadEditableModelFields` は空payloadで要求し、成功Resultの `fields` 配列に対象種別 `target`、JSON項目名 `name`、値の型 `type`、制約の説明 `description`、`nullBehavior` に省略・null時の扱いを返します。結果は `ReadEditableModelFieldsResultPayload` で読み取れます。

## 使い方

リポジトリ内のプロジェクトからは、プロジェクト参照を追加して利用します。

```xml
<ProjectReference Include="..\CoaXis.Protocol.Viewer\CoaXis.Protocol.Viewer.csproj" />
```

### 要求を作成する

次の例は、Root直下にEntityを1件作って `ReplaceModelSet` 要求のJSONを生成します。生成したJSONをNamed Pipeへ送る処理は呼び出し側で行います。

```csharp
using System;
using System.Collections.Generic;
using System.Text.Json;
using CoaXis.Protocol.Viewer;

var entities = new List<ModelEntityDto>
{
    new ModelEntityDto
    {
        Id = Guid.NewGuid(),
        ParentId = ViewerConstants.RootModelEntityId,
        Type = "Part",
        Name = "Sample"
    }
};

ModelSetPayload payload = ModelSetPayload.Create(
    entities,
    new List<ModelPropertyDto>());

IpcEnvelope request = IpcEnvelopeBuilder.Create(
    IpcEventType.ToViewer.ReplaceModelSet,
    "MyClient",
    payload);

string json = JsonSerializer.Serialize(request, IpcJsonOptions.Default);
string line = json + "\n";
```

`IpcEnvelopeBuilder.Create` はイベントID、現在のプロトコルバージョン、UTC時刻を設定します。応答ではないメッセージを作る場合、`correlationId`は省略します。応答を作る場合は第4引数に対応する要求の`EventId`を渡してください。

### 受信メッセージを処理する

エンベロープは共通設定で読み込み、イベントに対応するpayload型がある場合は `IpcPayloadTypeMap` で型を取得できます。

```csharp
using System;
using System.Text.Json;
using CoaXis.Protocol.Viewer;

IpcEnvelope message = JsonSerializer.Deserialize<IpcEnvelope>(
    json,
    IpcJsonOptions.Default);

if (message != null &&
    IpcPayloadTypeMap.TryGetPayloadType(message.EventType, out Type payloadType))
{
    object payload = message.Payload.Deserialize(
        payloadType,
        IpcJsonOptions.Default);
}
```

`IpcPayloadTypeMap` に登録されていないイベントもあり得るため、取得できない場合の扱いは呼び出し側で決めてください。`Result` の通常payloadは `IpcResultPayload` です。`ReadModelSet` の成功応答は追加の `modelSet` を持つ `ReadModelSetResultPayload` なので、その結果を読む場合は該当する派生型としてデシリアライズします。

要求への応答を待つクライアントは、受信したメッセージの `EventType` が `Result` であることと、`CorrelationId` が送信要求の `EventId` と一致することを確認します。通知は応答と誤認せず、別のイベントとして処理します。

## 型とバージョンの使い分け

- `ModelEntityDto` と `ModelPropertyDto` は、IPCでモデルデータを受け渡すためのDTOです。Viewer内部のドメインモデルではありません。
- payload生成には、一覧のコピーや引数確認を行う `Create` メソッドがある型では、そのメソッドを利用します。たとえば `ModelSetPayload.Create` はEntity一覧が空の場合に例外を送出します。
- JSONのプロパティ名は `IpcJsonOptions.Default` によりcamelCaseになります。送受信の両方でこの設定を使ってください。
- バージョン値を固定文字列で重複定義せず、`IpcProtocolVersion.Current` を参照してください。互換性を確認する場合は `IpcProtocolVersion.IsCompatible` を使います。
- `IpcErrorCode` はViewerの `Result` が返す標準エラーコードです。具体的な検証条件はViewer側で判定されます。

## 動作確認

Viewerとの接続、要求送信、応答・通知の確認には、リポジトリ内の[CoaXis.IpcTesterガイド](../CoaXis.IpcTester/README.md)を参照してください。
