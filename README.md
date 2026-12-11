# CoaXis

CoaXis は、3D モデルの可視化と事前アセット生成を分離して運用するプロジェクトです。このリポジトリでは主に Viewer・Protocol・IPC Tester を開発します。要件の変更時は、実装・仕様・運用ルールを同時に揃えます。

## プロジェクト

- CoaXis.Viewer
  - 3D 表示・操作・IPC 連携を担当する Godot プロジェクト
  - カメラの位置・回転・距離・正投影サイズ・視野角は、それぞれ新しい操作が同じ項目の移動アニメーションを中断する。
- CoaXis.Protocol.Viewer
  - 共通契約と IPC で使う DTO / 定義を管理するプロジェクト
- CoaXis.IpcTester
  - JSON/CSVや操作テストデータを使い、Viewerへモデル集合の読込・追加・削除・変更・読み出し要求を送り、要求と応答を確認するWindowsデスクトップツール
- CoaXis.Ui
  - WinFormsアプリケーション向けの共通UIライブラリ（詳細は [README](CoaXis.Ui/README.md)）
- CoaXis.SceneBuilder
  - 事前アセット生成プロジェクト。glbをscn形式に変換し、Viewer で利用可能な形式に変換する役割を持つ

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