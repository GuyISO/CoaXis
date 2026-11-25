# Viewer

どこかにアプリケーションのバージョンを表示する

Androidから加速度センサーでViewportの向きを制御する
UDP通信で外部からViewportの向きを制御する

向きを持ったPointに対応するsceneを作る

Overlayに表示する、特定の座標を指すリサイズ可能なUIコンポーネントを作成する、あらゆるContainerを保有できるようにする
ModelProertyTreeは、Containerの中に配置する形で使用する

Particleなどのアセット、アイコン整理

範囲選択がマジで遅い、もっとなんとかしないと
20261125 KeelBeamAssy全体で
Rect pick shape: queries=2, hits=1194157, results=1478, query_ms=5135.37, processing_ms=7185.46
selected=1478, delesected=0
total: results=1478, pick_ms=12321.51, notify_ms=51.03

## 3D表示関係
コマンド化、IPC化進める

## UI
設定画面
    設定変更したら、Settings.jsonに保存する
各種パネル
    フローティングor右側でタブから選んで使用できるように配置する

## 細かい修正

## 先延ばしにしたやつとか
Dockable Window
    各UIをDock可能なContainerの入れ子として使えるようにする
断面表示
    需要があれば実装する、今のところは必要ない
干渉・クリアランスチェック
    需要があれば実装する、今のところは必要ない
Modelの移動機能
    選択したモデルを移動できるようにする、移動可否はModelの属性で制御する
    ワールド移動、ローカル移動、Snapping機能は欲しい
選択セット・表示セットの保存・復元
    選択セット・表示状態、ツリーの展開状態などのセットを保存して、後で復元する機能、しばらくは需要がなさそう
プラン未承認のものが表示されている場合のNotAuthorizedの透かし、でもドメインなのでドウシヨウ、背景を外部から制御できるようにする？
三面図などの複数Viewportに対応できるように、各Viewportごとに独立したカメラやオーバーレイを管理する仕組みを検討する
    ViewportCameraHubにCamera実体を持たせ、ViewportからはそのHubを介してカメラを表示できるようにする、各Viewportごとに独立したカメラ制御を可能にする
    FocalPointは1点のみでよい、各ViewportはそのFocalPointを共有する

## 既知のバグ
レイキャスト
    glbからロードしたモデルがレイキャストを受け付けない場合がある
    LineSetも角度によってはレイキャストを受け付けない場合がある
範囲選択
    至近距離になるとPickByShapeが効かなくなる場合がある
    Joltなどの物理演算設定を見直す？