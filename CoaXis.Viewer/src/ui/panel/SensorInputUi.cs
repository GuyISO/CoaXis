using Godot;

/// <summary>
/// センサーUDP入力の受信状態、姿勢、操作切替を表示するパネル。
/// </summary>
public partial class SensorInputUi : PanelContainer
{
    #region Fields

    private Label _port = null!;
    private Label _status = null!;
    private Label _lastReceived = null!;
    private CheckButton _listening = null!;
    private CheckButton _tracking = null!;
    private CheckButton _invertAllAxes = null!;
    private Label _initialRotation = null!;
    private Label _currentRotation = null!;
    private Label _deltaRotation = null!;

    #endregion

    #region Lifecycle

    public override void _Ready()
    {
        EnsureChildNodes();
        SubscribeUiEvents();
        SubscribeApplicationEvents();
        RefreshState();
        RefreshRotation();
    }

    public override void _ExitTree()
    {
        UnsubscribeUiEvents();
        UnsubscribeApplicationEvents();

        base._ExitTree();
    }

    #endregion

    #region Events

    /// <summary>
    /// 子ノードを解決し、フィールドに保持する。
    /// </summary>
    private void EnsureChildNodes()
    {
        _port = GetNode<Label>("MarginContainer/VBoxContainer/Port");
        _status = GetNode<Label>("MarginContainer/VBoxContainer/Status");
        _lastReceived = GetNode<Label>("MarginContainer/VBoxContainer/LastReceived");
        _listening = GetNode<CheckButton>("MarginContainer/VBoxContainer/Listening");
        _tracking = GetNode<CheckButton>("MarginContainer/VBoxContainer/Tracking");
        _invertAllAxes = GetNode<CheckButton>(
            "MarginContainer/VBoxContainer/InvertAllAxes");
        _initialRotation = GetNode<Label>(
            "MarginContainer/VBoxContainer/RotationGrid/InitialRotation");
        _currentRotation = GetNode<Label>(
            "MarginContainer/VBoxContainer/RotationGrid/CurrentRotation");
        _deltaRotation = GetNode<Label>(
            "MarginContainer/VBoxContainer/RotationGrid/DeltaRotation");
    }

    /// <summary>
    /// 操作UIイベントの購読を開始する。
    /// </summary>
    private void SubscribeUiEvents()
    {
        _listening.Toggled += OnListeningToggled;
        _tracking.Toggled += OnTrackingToggled;
        _invertAllAxes.Toggled += OnInvertAllAxesToggled;
    }

    /// <summary>
    /// 操作UIイベントの購読を解除する。
    /// </summary>
    private void UnsubscribeUiEvents()
    {
        _listening.Toggled -= OnListeningToggled;
        _tracking.Toggled -= OnTrackingToggled;
        _invertAllAxes.Toggled -= OnInvertAllAxesToggled;
    }

    /// <summary>
    /// センサーHubの状態通知の購読を開始する。
    /// </summary>
    private void SubscribeApplicationEvents()
    {
        Application.SensorInput.ListeningNotified += OnListeningNotified;
        Application.SensorInput.TrackingEnabledNotified += OnTrackingEnabledNotified;
        Application.SensorInput.AxisInversionNotified += OnAxisInversionNotified;
        Application.SensorInput.RotationNotified += OnRotationNotified;
    }

    /// <summary>
    /// センサーHubの状態通知の購読を解除する。
    /// </summary>
    private void UnsubscribeApplicationEvents()
    {
        Application.SensorInput.ListeningNotified -= OnListeningNotified;
        Application.SensorInput.TrackingEnabledNotified -= OnTrackingEnabledNotified;
        Application.SensorInput.AxisInversionNotified -= OnAxisInversionNotified;
        Application.SensorInput.RotationNotified -= OnRotationNotified;
    }

    /// <summary>
    /// UDP受信切替ボタンの操作をHubへ要求する。
    /// </summary>
    /// <param name="isEnabled">受信を有効にする場合は true</param>
    private void OnListeningToggled(bool isEnabled)
    {
        Application.SensorInput.SetListening(isEnabled);
        RefreshState();
    }

    /// <summary>
    /// センサー追跡切替ボタンの操作をHubへ要求する。
    /// </summary>
    /// <param name="isEnabled">追跡を有効にする場合は true</param>
    private void OnTrackingToggled(bool isEnabled)
    {
        Application.SensorInput.SetTrackingEnabled(isEnabled);
        RefreshState();
        RefreshRotation();
    }

    /// <summary>
    /// 全軸反転切替ボタンの操作をHubへ要求する。
    /// </summary>
    /// <param name="isInverted">全軸を反転する場合は true</param>
    private void OnInvertAllAxesToggled(bool isInverted)
    {
        Application.SensorInput.SetAllAxesInverted(isInverted);
        RefreshState();
    }

    /// <summary>
    /// UDP受信状態の変更通知を処理する。
    /// </summary>
    private void OnListeningNotified()
    {
        RefreshState();
    }

    /// <summary>
    /// 追跡状態の変更通知を処理する。
    /// </summary>
    private void OnTrackingEnabledNotified()
    {
        RefreshState();
        RefreshRotation();
    }

    /// <summary>
    /// 全軸反転状態の変更通知を処理する。
    /// </summary>
    private void OnAxisInversionNotified()
    {
        RefreshState();
    }

    /// <summary>
    /// センサー姿勢の更新通知を処理する。
    /// </summary>
    private void OnRotationNotified()
    {
        RefreshState();
        RefreshRotation();
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Hubの受信・追跡状態をUIへ反映する。
    /// </summary>
    private void RefreshState()
    {
        SensorInputHub sensorInput = Application.SensorInput;
        _port.Text = $"UDP Port: {sensorInput.Port}";
        _status.Text = !sensorInput.IsListening
            ? "Status: Stopped"
            : sensorInput.HasReceivedData ? "Status: Receiving" : "Status: Waiting";
        _lastReceived.Text = sensorInput.HasReceivedData
            ? $"Last Received: {sensorInput.LastReceivedAt:HH:mm:ss.fff}"
            : "Last Received: Never";
        _listening.SetPressedNoSignal(sensorInput.IsListening);
        _tracking.SetPressedNoSignal(sensorInput.IsTrackingEnabled);
        _invertAllAxes.SetPressedNoSignal(sensorInput.IsAllAxesInverted);
    }

    /// <summary>
    /// HubのQuaternion状態をUIへ反映する。
    /// </summary>
    private void RefreshRotation()
    {
        SensorInputHub sensorInput = Application.SensorInput;
        _initialRotation.Text = FormatQuaternion(sensorInput.InitialSensorRotation);
        _currentRotation.Text = FormatQuaternion(sensorInput.CurrentSensorRotation);
        _deltaRotation.Text = FormatQuaternion(sensorInput.DeltaSensorRotation);
    }

    /// <summary>
    /// Quaternionを画面表示用の固定小数点文字列へ変換する。
    /// </summary>
    /// <param name="rotation">表示するQuaternion</param>
    /// <returns>X/Y/Z/W順の表示文字列</returns>
    private static string FormatQuaternion(Quaternion rotation)
    {
        return $"({rotation.X:F4}, {rotation.Y:F4}, {rotation.Z:F4}, {rotation.W:F4})";
    }

    #endregion
}
