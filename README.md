# CoaXis

CoaXis は、3D モデルの可視化と事前アセット生成を分離して運用するプロジェクトです。このリポジトリでは主に Viewer・Protocol・IPC Tester を開発します。要件の変更時は、実装・仕様・運用ルールを同時に揃えます。

## プロジェクト

- CoaXis.Viewer
  - 3D 表示・操作・IPC 連携を担当する Godot プロジェクト
- CoaXis.Protocol.Viewer
  - 共通契約と IPC で使う DTO / 定義を管理するプロジェクト
- CoaXis.IpcTester
  - JSON/CSVや操作テストデータを使い、Viewerへモデル集合の読込・追加・削除・変更・読み出し要求を送り、要求と応答を確認するWindowsデスクトップツール
- CoaXis.Ui
  - WinFormsアプリケーション向けの共通UIライブラリ（詳細は [README](CoaXis.Ui/README.md)）
- CoaXis.SceneBuilder
  - 事前アセット生成プロジェクト。glbをscn形式に変換し、Viewer で利用可能な形式に変換する役割を持つ

## テスト

Godot 4.6.3 .NET版と.NET SDKを用意し、リポジトリルートのPowerShellで実行する。テスト起動時にはViewerの既定Named Pipeサーバーも起動するため、ほかのViewerやIPCクライアントを終了してから実行する。

```powershell
$godot = 'C:\Development\Godot\Godot_v4.6.3-stable_mono_win64_console.exe'
& $godot --headless --path .\CoaXis.Viewer --editor --quit
if ($LASTEXITCODE -ne 0) { throw 'Godot resource import failed.' }
dotnet build .\CoaXis.sln
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$tests = @(
    'model_hierarchy_contract_test.gd',
    'model_selection_contract_test.gd',
    'model_search_contract_test.gd',
    'model_property_selected_ipc_contract_test.gd',
    'viewport_interaction_contract_test.gd',
    'viewport_pick_contract_test.gd',
    'search_ui_focus_test.gd',
    'theme_contract_test.gd',
    'window_title_contract_test.gd'
)
foreach ($test in $tests) {
    & $godot --headless --path .\CoaXis.Viewer --script "res://tests/$test"
    if ($LASTEXITCODE -ne 0) { throw "Test failed: $test" }
}
```

`$godot`は実際のGodot実行ファイルのパスに合わせる。`input_hub_focus_test.gd`はヘッドレスでは実行できず、ウィンドウのフォーカスを切り替えられる表示環境で次のように実行する。

```powershell
& $godot --path .\CoaXis.Viewer --script res://tests/input_hub_focus_test.gd
if ($LASTEXITCODE -ne 0) { throw 'Input focus test failed.' }
```