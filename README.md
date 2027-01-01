# CoaXis

CoaXis は、製造技術業務を支援するために開発している、複数のアプリケーション・モジュールが連携するシステムです。単一の Viewer アプリケーションではなく、データ管理から設計データの活用、製造工程の計画、3D 表示までを支援するモジュールから構成されます。

## CoaXis 全体のモジュール構成

以下は各モジュールの役割の概要です。モジュール間の詳細な責務分担や依存関係を示すものではありません。

| モジュール | 役割 |
|---|---|
| Database | CoaXis で利用するデータの永続化・管理 |
| Core | システム共通のドメインモデルや基本機能 |
| Extractor | CATIA などの設計データから必要な情報を抽出 |
| Importer | 抽出されたデータを CoaXis で利用できる形式に取り込む |
| Planner | 製造工程の計画・管理を支援するアプリケーション |
| Api | モジュール間や外部クライアントに機能を提供する API |
| Viewer | 3D モデルと関連情報の表示・操作 |

## このリポジトリの位置づけ

このリポジトリは CoaXis 全体の一部を管理しており、単独でシステム全体が完結するわけではありません。Database、Core、Extractor、Importer、Planner、Api は職場側で別途管理され、このリポジトリの変更対象ではありません。

ここでは主に `CoaXis.Viewer`、`CoaXis.Protocol.Viewer`、`CoaXis.IpcTester`、`CoaXis.Ui`、`CoaXis.IpcTester.Tests` を開発します。Viewer とアセットの事前生成を分けて扱い、Viewer がモデルの階層や属性を管理して画面上での確認・操作を担います。また、外部クライアントとの IPC 契約と、接続・応答を確認するツールを提供します。

`CoaXis.SceneBuilder` は関連プロジェクトとして同居していますが、外部管理であり、このリポジトリの通常の変更対象には含めません。

## プロジェクトと責務

ここでは、このリポジトリ内のプロジェクトを説明します。

| プロジェクト | 目的・責務 | 詳細 |
|---|---|---|
| `CoaXis.Viewer` | Godot .NET 製の実行時アプリケーション。3D 表示、Entity / Property のモデル状態、選択、Viewport と UI の操作、および IPC 要求の処理を担当します。IPC の DTO を Viewer 内のモデルへ変換する境界でもあります。カメラの位置・回転・距離・正投影サイズ・視野角は、それぞれ同じ項目への新しい操作で移動アニメーションを中断します。 | [Viewer プロジェクト](CoaXis.Viewer/) |
| `CoaXis.Protocol.Viewer` | Viewer と IPC クライアントが共有する wire 契約。Envelope、イベント名、プロトコルバージョン、payload / DTO、JSON 設定などを定義します。Named Pipe の通信処理や Viewer のドメイン状態は所有しません。IPC の契約を変更するときは、まずこの[Protocol README](CoaXis.Protocol.Viewer/README.md)を確認してください。 | [Protocol README](CoaXis.Protocol.Viewer/README.md) |
| `CoaXis.IpcTester` | Windows Forms 製の検証用クライアント。サンプルの JSON / CSV を使って Viewer へ要求を送り、Result と Viewer からの通知を確認します。IPC 契約の手動確認に使います。 | [IPC Tester ガイド](CoaXis.IpcTester/README.md) |
| `CoaXis.Ui` | Windows Forms アプリケーションで共有するテーマ、フォーム、コントロール、アイコン等を提供するライブラリです。`CoaXis.IpcTester` が利用します。Godot 製の `CoaXis.Viewer` の UI ライブラリではありません。 | [UI README](CoaXis.Ui/README.md) |
| `CoaXis.IpcTester.Tests` | IPC Tester のクライアント契約を検証するテストプロジェクトです。テスト用の一意な Named Pipe を使い、通常の Viewer 接続と分離して実行します。 | [テストプロジェクト](CoaXis.IpcTester.Tests/) |
| `CoaXis.SceneBuilder` | GLB / LineSet JSON 等から Viewer で利用する Godot シーンアセットを事前生成する、独立した Godot プロジェクトです。成果物を介して Viewer と関係しますが、プロジェクト参照ではなく、別の solution でビルドされます。外部管理のため、ここでの実装変更対象には含めません。 | [SceneBuilder README](CoaXis.SceneBuilder/README.md) |

### 参照関係

下図はこのリポジトリ内の参照関係を示します。矢印は、左側が右側のプロジェクトを参照することを表します。SceneBuilder から Viewer への線はプロジェクト参照ではなく、SceneBuilder が生成するシーンアセットの利用関係です。

```text
CoaXis.Viewer ───────────────▶ CoaXis.Protocol.Viewer
CoaXis.IpcTester ────────────▶ CoaXis.Protocol.Viewer
       │
       └────────────────────▶ CoaXis.Ui
CoaXis.IpcTester.Tests ──────▶ CoaXis.IpcTester

CoaXis.SceneBuilder ──(.scn アセット)──▶ CoaXis.Viewer
```

リポジトリルートの `CoaXis.sln` には Viewer、Protocol、IPC Tester、共通 UI、IPC Tester.Tests が含まれます。SceneBuilder は独自の `CoaXis.SceneBuilder.sln` を持ち、ルート solution には含まれません。

## 設計の考え方

- **契約と実装を分ける:** Protocol は外部との通信形式を定義し、Viewer はその DTO を内部モデルへ変換して処理します。通信契約に Viewer のドメイン型や状態管理を持ち込まず、Protocol 側だけで要求の実行結果まで保証しないようにします。
- **状態の所有者を明確にする:** Viewer の状態は責務を持つ Hub が所有します。Node や UI は状態の投影として扱い、同じ状態を独立に複製して持たせません。状態変更通知は値を運ばず、対象を示す場合も ID のみにし、通知自体を状態の正本にしません。一過性イベントは必要な payload を持てます。
- **モデル集合を一貫して扱う:** Entity と Property の階層・ID・親子関係を整合させて扱います。集合を追加・置換する入口では全体を検証し、不正な階層の一部だけが状態に残る実装にしません。
- **層の責務と依存方向を保つ:** Protocol、Viewer 内のモデル・状態・表示、UI の各責務を混在させず、Hub 間の循環依存や、UI への状態複製を増やさないようにします。
- **動作と文書を同期する:** 仕様・契約・手順を変更した場合は、対応する正本も同じ変更で更新します。計画中・未実装のイベントや動作を、利用可能な機能として記述しません。

## AI エージェント向けの読み進め方

このリポジトリは CoaXis 全体の一部です。リポジトリ外のモジュールの実装を前提とする変更は慎重に扱い、内部仕様を推測で補完せず、このリポジトリ内で確認できる契約と実装を優先してください。リポジトリの責務を超える変更は勝手に行わないでください。

1. まず変更対象プロジェクトの README と実装を確認し、責務と既存動作を特定します。
2. IPC の仕様・payload・イベントを変更する場合は [Viewer IPC 仕様](CoaXis.Protocol.Viewer/README.md)を正本として確認します。Viewer 側の変換処理と IPC Tester の利用方法も併せて確認してください。
3. Godot の責務分割や状態所有を変更する場合は[設計方針](.github/instructions/design-philosophy.instructions.md)、C# コメントを編集する場合は[C# コメント規約](.github/instructions/csharp-commenting.instructions.md)に従います。
4. 要件変更では実装・仕様・運用手順の対応箇所を一緒に更新し、未実装範囲を完了済みとして説明しないでください。

README は全体像を案内する文書です。イベントの詳細な仕様、入力制約、応答形式は個別仕様の正本を参照し、ここに複製しないでください。

## テスト

Godot 4.6.3 .NET版と.NET SDKを用意し、リポジトリルートのPowerShellで実行する。ヘッドレステストはViewerの既定Named Pipeサーバーを起動せず、IPC契約テストは専用の一意なパイプを使用する。設定ファイルなどは通常のViewerと共有するため、テスト中の設定変更は避ける。

```powershell
$godot = 'C:\Development\Godot\Godot_v4.6.3-stable_mono_win64_console.exe'
& $godot --headless --path .\CoaXis.Viewer --editor --quit
if ($LASTEXITCODE -ne 0) { throw 'Godot resource import failed.' }
dotnet build .\CoaXis.sln
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$tests = @(
    @('model_hierarchy_contract_test.gd', 'Model hierarchy contract passed.'),
    @('model_selection_contract_test.gd', 'Model selection contract passed.'),
    @('model_search_contract_test.gd', 'Model search contract passed.'),
    @('model_property_selected_ipc_contract_test.gd', 'ModelPropertySelected IPC contract passed.'),
    @('viewport_interaction_contract_test.gd', 'Viewport interaction contract passed.'),
    @('viewport_camera_tween_contract_test.gd', 'Viewport camera tween contract passed.'),
    @('viewport_pick_contract_test.gd', 'Viewport pick contract passed.'),
    @('search_ui_focus_test.gd', 'Search UI focus and result tree contracts passed.'),
    @('theme_contract_test.gd', 'Viewer theme contract passed.'),
    @('window_title_contract_test.gd', 'Window title contract passed.')
)
foreach ($test in $tests) {
    $output = & $godot --headless --path .\CoaXis.Viewer --script "res://tests/$($test[0])" 2>&1 | Out-String
    $code = $LASTEXITCODE
    Write-Host $output
    if ($code -ne 0 -or -not $output.Contains($test[1]) -or $output -match '(?i)ERROR:|leaked') {
        throw "Test failed: $($test[0])"
    }
}
```

`$godot`は実際のGodot実行ファイルのパスに合わせる。`input_hub_focus_test.gd`はヘッドレスでは実行できず、既定Named Pipeサーバーも起動するため、ほかのViewerやIPCクライアントを終了し、ウィンドウのフォーカスを切り替えられる表示環境で次のように実行する。

```powershell
$output = & $godot --path .\CoaXis.Viewer --script res://tests/input_hub_focus_test.gd 2>&1 | Out-String
$code = $LASTEXITCODE
Write-Host $output
if ($code -ne 0 -or $output -notmatch 'Input hub focus contract passed\.' -or $output -match '(?i)ERROR:|leaked') {
    throw 'Input focus test or shutdown failed.'
}
```

IPC Testerのクライアント契約は、一意なテスト用Named Pipeを使って検証する。

```powershell
dotnet run --project .\CoaXis.IpcTester.Tests\CoaXis.IpcTester.Tests.csproj
if ($LASTEXITCODE -ne 0) { throw 'IPC client contract failed.' }
```