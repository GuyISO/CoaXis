using Godot;
using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

/// <summary>
/// スマートフォンのセンサー情報を UDP で受信し、Godot 座標系の姿勢として公開するハブ。
/// </summary>
public partial class SensorInputHub : BaseHub
{
    #region Fields

    /// <summary>センサー送信元と共通するUDP待受ポート。</summary>
    private const int ListenPort = 5005;
    /// <summary>UDPデータグラムとして受け付ける最大サイズ。</summary>
    private const int MaxDatagramSize = 65535;
    /// <summary>メインスレッド待ちの最新センサー値の保持件数。</summary>
    private const int PendingSampleLimit = 1;
    /// <summary>メインスレッド待ちの警告保持件数。</summary>
    private const int PendingWarningLimit = 8;
    /// <summary>UDPの更新間隔差を吸収する回転補間速度。</summary>
    private const float RotationSmoothingRatePerSecond = 24.0f;
    /// <summary>回転をIdentityと見なすQuaternion成分の極小誤差。</summary>
    private const float RotationIdentityThreshold = 0.0000001f;
    /// <summary>不正なUTF-8を例外として扱うエンコーダー。</summary>
    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
    /// <summary>UDPセンサーJSONの読み取りオプション。</summary>
    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    };
    /// <summary>受信タスクからメインスレッドへ姿勢を渡すキュー。</summary>
    private readonly Channel<Quaternion> _pendingSamples =
        CreateChannel<Quaternion>(PendingSampleLimit);
    /// <summary>受信タスクからメインスレッドへ警告を渡すキュー。</summary>
    private readonly Channel<string> _pendingWarnings =
        CreateChannel<string>(PendingWarningLimit);

    /// <summary>パケットを処理対象にするかどうか。</summary>
    private bool _isListening;
    /// <summary>UDP受信のキャンセル元。</summary>
    private CancellationTokenSource _cancellationTokenSource;
    /// <summary>UDP受信タスク。</summary>
    private Task _listenTask;
    /// <summary>受信中のUDPクライアント。</summary>
    private UdpClient _udpClient;
    /// <summary>カメラへ反映した回転の補間状態。</summary>
    private Quaternion _smoothedDeltaRotation = Quaternion.Identity;
    /// <summary>最後にカメラへ反映したカメラ操作回転。</summary>
    private Quaternion _lastAppliedCameraRotation = Quaternion.Identity;

    #endregion

    #region Properties

    /// <summary>UDPデータを受信して処理するかどうかを取得する。</summary>
    public bool IsListening => Volatile.Read(ref _isListening);

    /// <summary>UDP待受ポートを取得する。</summary>
    public int Port => ListenPort;

    /// <summary>カメラ回転要求を発行するかどうかを取得する。</summary>
    public bool IsTrackingEnabled { get; private set; }

    /// <summary>カメラ回転要求の全軸を反転するかどうかを取得する。</summary>
    public bool IsAllAxesInverted { get; private set; }

    /// <summary>正常なセンサーパケットを1件以上受信したかどうかを取得する。</summary>
    public bool HasReceivedData { get; private set; }

    /// <summary>最後の正常なセンサーパケットを反映した時刻を取得する。</summary>
    public DateTimeOffset LastReceivedAt { get; private set; }

    /// <summary>追跡開始時のセンサー姿勢を取得する。</summary>
    public Quaternion InitialSensorRotation { get; private set; } = Quaternion.Identity;

    /// <summary>最後に正常受信したセンサー姿勢を取得する。</summary>
    public Quaternion CurrentSensorRotation { get; private set; } = Quaternion.Identity;

    /// <summary>追跡開始姿勢からの相対回転を取得する。</summary>
    public Quaternion DeltaSensorRotation { get; private set; } = Quaternion.Identity;

    #endregion

    #region Signals

    /// <summary>UDP受信状態の変更を通知する。</summary>
    [Signal] public delegate void ListeningNotifiedEventHandler();

    /// <summary>カメラ追跡状態の変更を通知する。</summary>
    [Signal] public delegate void TrackingEnabledNotifiedEventHandler();

    /// <summary>カメラ回転の全軸反転状態の変更を通知する。</summary>
    [Signal] public delegate void AxisInversionNotifiedEventHandler();

    /// <summary>正常なセンサー姿勢の更新を通知する。</summary>
    [Signal] public delegate void RotationNotifiedEventHandler();

    #endregion

    #region Lifecycle

    /// <summary>
    /// 受信タスクから渡された姿勢をメインスレッドで処理する。
    /// </summary>
    public override void _Process(double delta)
    {
        while (_pendingWarnings.Reader.TryRead(out string warning))
        {
            Application.Log.Warn(warning);
        }

        if (!IsListening)
        {
            while (_pendingSamples.Reader.TryRead(out _))
            {
            }

            return;
        }

        while (_pendingSamples.Reader.TryRead(out Quaternion rotation))
        {
            CurrentSensorRotation = rotation;
            HasReceivedData = true;
            LastReceivedAt = DateTimeOffset.Now;
            if (IsTrackingEnabled)
            {
                DeltaSensorRotation =
                    NormalizeRotation(
                        CurrentSensorRotation * InitialSensorRotation.Inverse());
            }

            EmitSignal(SignalName.RotationNotified);
        }

        if (IsTrackingEnabled)
        {
            ApplySmoothedCameraRotation((float)delta);
        }
    }

    /// <summary>
    /// UDP受信を停止し、受信資源を解放する。
    /// </summary>
    public override void _ExitTree()
    {
        StopListener();
        Volatile.Write(ref _isListening, false);

        base._ExitTree();
    }

    #endregion

    #region Events

    #endregion

    #region Methods

    /// <summary>
    /// UDPパケットの処理有無を設定する。
    /// </summary>
    /// <param name="isListening">パケットを処理する場合は true</param>
    public void SetListening(bool isListening)
    {
        bool stateChanged = IsListening != isListening;
        Volatile.Write(ref _isListening, isListening);
        if (stateChanged)
        {
            EmitSignal(SignalName.ListeningNotified);
        }

        if (!isListening)
        {
            while (_pendingSamples.Reader.TryRead(out _))
            {
            }

            return;
        }

        if (_listenTask is { IsCompleted: false })
        {
            return;
        }

        StartListener();
    }

    /// <summary>
    /// センサー差分によるカメラ操作要求の発行有無を設定する。
    /// </summary>
    /// <param name="isEnabled">追跡を開始または継続する場合は true</param>
    public void SetTrackingEnabled(bool isEnabled)
    {
        if (IsTrackingEnabled == isEnabled)
        {
            return;
        }

        IsTrackingEnabled = isEnabled;
        if (isEnabled)
        {
            InitialSensorRotation = CurrentSensorRotation;
            DeltaSensorRotation = Quaternion.Identity;
            _smoothedDeltaRotation = Quaternion.Identity;
            _lastAppliedCameraRotation = Quaternion.Identity;
        }

        EmitSignal(SignalName.TrackingEnabledNotified);
    }

    /// <summary>
    /// カメラ回転要求の全軸反転を設定する。
    /// </summary>
    /// <param name="isInverted">全軸を反転する場合は true</param>
    public void SetAllAxesInverted(bool isInverted)
    {
        if (IsAllAxesInverted == isInverted)
        {
            return;
        }

        IsAllAxesInverted = isInverted;
        _lastAppliedCameraRotation = ToCameraRotation(_smoothedDeltaRotation);
        EmitSignal(SignalName.AxisInversionNotified);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// センサー差分を補間し、前回から変化した分だけを逆向きのCamera回転として要求する。
    /// </summary>
    /// <param name="delta">前フレームからの経過時間（秒）</param>
    private void ApplySmoothedCameraRotation(float delta)
    {
        Quaternion nextSmoothedRotation = NormalizeRotation(
            _smoothedDeltaRotation.Slerp(
                DeltaSensorRotation,
                1.0f - MathF.Exp(-RotationSmoothingRatePerSecond * delta)));
        Quaternion nextCameraRotation =
            NormalizeRotation(ToCameraRotation(nextSmoothedRotation));
        Quaternion cameraRotationIncrement = NormalizeRotation(
            _lastAppliedCameraRotation.Inverse() * nextCameraRotation);
        _smoothedDeltaRotation = nextSmoothedRotation;
        _lastAppliedCameraRotation = nextCameraRotation;

        if (IsIdentityRotation(cameraRotationIncrement))
        {
            return;
        }

        Application.Viewport.Camera.Rotate(
            cameraRotationIncrement,
            SpaceMode.Camera);
    }

    /// <summary>
    /// Android Z軸に対応するGodot Y軸だけ回転方向を反転する。
    /// </summary>
    /// <param name="sensorRotation">Godot座標系へ変換済みのセンサー差分</param>
    /// <returns>Camera操作へ適用する回転</returns>
    private Quaternion ToCameraRotation(Quaternion sensorRotation)
    {
        float inversion = IsAllAxesInverted ? -1.0f : 1.0f;
        return new Quaternion(
            sensorRotation.X * inversion,
            -sensorRotation.Y * inversion,
            sensorRotation.Z * inversion,
            sensorRotation.W);
    }

    /// <summary>
    /// Quaternionを有限な単位長へ正規化する。
    /// </summary>
    /// <param name="rotation">正規化する回転</param>
    /// <returns>正規化済み回転。長さがゼロの場合はIdentity</returns>
    private static Quaternion NormalizeRotation(Quaternion rotation)
    {
        double x = rotation.X;
        double y = rotation.Y;
        double z = rotation.Z;
        double w = rotation.W;
        double magnitude = Math.Sqrt(x * x + y * y + z * z + w * w);
        if (!double.IsFinite(magnitude) || magnitude <= double.Epsilon)
        {
            return Quaternion.Identity;
        }

        return new Quaternion(
            (float)(x / magnitude),
            (float)(y / magnitude),
            (float)(z / magnitude),
            (float)(w / magnitude));
    }

    /// <summary>
    /// Quaternionが実質的なIdentity回転か判定する。
    /// </summary>
    /// <param name="rotation">判定する回転</param>
    /// <returns>Identityと見なせる場合は true</returns>
    private static bool IsIdentityRotation(Quaternion rotation)
    {
        return MathF.Abs(rotation.X) <= RotationIdentityThreshold &&
            MathF.Abs(rotation.Y) <= RotationIdentityThreshold &&
            MathF.Abs(rotation.Z) <= RotationIdentityThreshold &&
            MathF.Abs(MathF.Abs(rotation.W) - 1.0f) <= RotationIdentityThreshold;
    }

    /// <summary>
    /// UDP受信タスクを起動する。
    /// </summary>
    private void StartListener()
    {
        UdpClient udpClient;
        try
        {
            udpClient = new UdpClient(
                new IPEndPoint(IPAddress.Any, ListenPort));
        }
        catch (SocketException ex)
        {
            Volatile.Write(ref _isListening, false);
            EmitSignal(SignalName.ListeningNotified);
            Application.Log.Error(
                $"SensorInput: unable to bind UDP port {ListenPort}: {ex.Message}");
            return;
        }

        var cancellationTokenSource = new CancellationTokenSource();
        CancellationToken token = cancellationTokenSource.Token;
        _udpClient = udpClient;
        _cancellationTokenSource = cancellationTokenSource;
        _listenTask = Task.Run(
            () => ReceiveLoopAsync(udpClient, token));
        Application.Log.Info($"SensorInput: listening on UDP port {ListenPort}.");
    }

    /// <summary>
    /// UDP受信タスクを停止する。
    /// </summary>
    private void StopListener()
    {
        _cancellationTokenSource?.Cancel();
        _udpClient?.Close();
        _cancellationTokenSource?.Dispose();
        _cancellationTokenSource = null;
        _udpClient = null;
    }

    /// <summary>
    /// UDPデータグラムを継続受信し、正常な姿勢だけをキューへ渡す。
    /// </summary>
    private async Task ReceiveLoopAsync(UdpClient udpClient, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    UdpReceiveResult result = await udpClient.ReceiveAsync(token);
                    if (!Volatile.Read(ref _isListening))
                    {
                        continue;
                    }

                    if (!TryDecodeRotation(
                        result.Buffer,
                        out Quaternion rotation,
                        out string warning))
                    {
                        _pendingWarnings.Writer.TryWrite(warning);
                        continue;
                    }

                    _pendingSamples.Writer.TryWrite(rotation);
                }
                catch (SocketException ex) when (!token.IsCancellationRequested)
                {
                    _pendingWarnings.Writer.TryWrite(
                        $"SensorInput: UDP receive failed: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            udpClient.Dispose();
        }
    }

    /// <summary>
    /// UTF-8 JSON のデータグラムを検証して Godot 座標系の Quaternion へ変換する。
    /// </summary>
    private static bool TryDecodeRotation(
        byte[] buffer,
        out Quaternion rotation,
        out string warning)
    {
        rotation = Quaternion.Identity;
        warning = string.Empty;
        if (buffer == null || buffer.Length == 0 || buffer.Length > MaxDatagramSize)
        {
            warning = "SensorInput: discarded an empty or oversized UDP packet.";
            return false;
        }

        SensorPacketDto packet;
        try
        {
            string json = StrictUtf8.GetString(buffer);
            packet = JsonSerializer.Deserialize<SensorPacketDto>(json, JsonOptions);
        }
        catch (DecoderFallbackException)
        {
            warning = "SensorInput: discarded a non-UTF-8 UDP packet.";
            return false;
        }
        catch (JsonException ex)
        {
            warning = $"SensorInput: discarded invalid JSON: {ex.Message}";
            return false;
        }

        if (packet == null ||
            packet.Timestamp == null ||
            !double.IsFinite(packet.Timestamp.Value))
        {
            warning = "SensorInput: discarded a packet with a missing or invalid timestamp.";
            return false;
        }

        if (!TryGetVector(packet.Accelerometer, false, out _, out string fieldWarning) ||
            !TryGetVector(packet.Gyro, false, out _, out fieldWarning) ||
            !TryGetVector(
                packet.RotationVector,
                true,
                out float[] rotationVector,
                out fieldWarning))
        {
            warning = $"SensorInput: discarded a packet: {fieldWarning}";
            return false;
        }

        double x = rotationVector[0];
        double y = rotationVector[1];
        double z = rotationVector[2];
        double w = rotationVector[3];
        double magnitude = Math.Sqrt(
            x * x +
            y * y +
            z * z +
            w * w);
        if (!double.IsFinite(magnitude) || magnitude <= double.Epsilon)
        {
            warning = "SensorInput: discarded a zero-length rotation vector.";
            return false;
        }

        Quaternion androidRotation = new Quaternion(
            (float)(x / magnitude),
            (float)(y / magnitude),
            (float)(z / magnitude),
            (float)(w / magnitude));
        rotation = CoordinateSystemUtility.AndroidSensorToGodot(androidRotation);
        return true;
    }

    /// <summary>
    /// センサーベクトルの構成要素がすべて存在し有限であることを検証する。
    /// </summary>
    private static bool TryGetVector(
        SensorVectorDto vector,
        bool requiresW,
        out float[] components,
        out string warning)
    {
        components = null;
        warning = string.Empty;
        if (vector == null)
        {
            warning = "required vector is missing";
            return false;
        }

        if (vector.X == null || vector.Y == null || vector.Z == null)
        {
            warning = "vector x, y and z components are required";
            return false;
        }

        if (requiresW && vector.W == null)
        {
            warning = "rotationVector w component is required";
            return false;
        }

        components = requiresW
            ? new[] { vector.X.Value, vector.Y.Value, vector.Z.Value, vector.W.Value }
            : new[] { vector.X.Value, vector.Y.Value, vector.Z.Value };

        foreach (float component in components)
        {
            if (!float.IsFinite(component))
            {
                warning = "vector contains a non-finite component";
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 最新値優先の固定容量チャネルを作成する。
    /// </summary>
    /// <typeparam name="T">チャネルで受け渡す型</typeparam>
    /// <param name="capacity">保持する最新値の最大件数</param>
    /// <returns>作成したチャネル</returns>
    private static Channel<T> CreateChannel<T>(int capacity)
    {
        return Channel.CreateBounded<T>(
            new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = true
            });
    }

    /// <summary>UDPセンサーパケットの受信境界用DTO。</summary>
    private sealed class SensorPacketDto
    {
        /// <summary>デフォルトコンストラクター。</summary>
        public SensorPacketDto()
        {
        }

        /// <summary>センサーの時刻値。</summary>
        [JsonPropertyName("timestamp")]
        public double? Timestamp { get; init; }

        /// <summary>加速度センサーの3軸値。</summary>
        [JsonPropertyName("accelerometer")]
        public SensorVectorDto Accelerometer { get; init; }

        /// <summary>ジャイロセンサーの3軸値。</summary>
        [JsonPropertyName("gyro")]
        public SensorVectorDto Gyro { get; init; }

        /// <summary>Android rotation vector。</summary>
        [JsonPropertyName("rotationVector")]
        public SensorVectorDto RotationVector { get; init; }
    }

    /// <summary>センサー3軸値またはQuaternion成分の受信境界用DTO。</summary>
    private sealed class SensorVectorDto
    {
        /// <summary>デフォルトコンストラクター。</summary>
        public SensorVectorDto()
        {
        }

        /// <summary>X成分。</summary>
        [JsonPropertyName("x")]
        public float? X { get; init; }

        /// <summary>Y成分。</summary>
        [JsonPropertyName("y")]
        public float? Y { get; init; }

        /// <summary>Z成分。</summary>
        [JsonPropertyName("z")]
        public float? Z { get; init; }

        /// <summary>QuaternionのW成分。</summary>
        [JsonPropertyName("w")]
        public float? W { get; init; }
    }

    #endregion
}
