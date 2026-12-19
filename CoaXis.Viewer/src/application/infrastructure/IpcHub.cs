using CoaXis.Protocol.Viewer;
using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

/// <summary>
/// IPC メッセージの受信、振り分け、結果応答、およびViewer発通知を管理するハブ。
/// </summary>
public partial class IpcHub : BaseHub
{
    #region Fields

    /// <summary>受信スレッドからメインスレッドへ処理を引き渡すためのキュー Godot の Node/Signal API はメインスレッドでのみ安全に呼べるため、実際のディスパッチは _Process 側で行う。</summary>
    private readonly ConcurrentQueue<PendingRequest> _pendingRequests = new();

    /// <summary>受信タスクで検出した状態・受信通知をメインスレッドへ渡すキュー。</summary>
    private readonly ConcurrentQueue<PendingNotification> _pendingNotifications = new();

    /// <summary>メインスレッド処理の待機タイムアウト（ミリ秒）。</summary>
    private const int MainThreadTimeoutMilliseconds = 2000;
    /// <summary>IPCメッセージの送信元名。</summary>
    private const string ViewerSourceName = "Viewer";
    /// <summary>保持する送受信履歴の最大件数。</summary>
    private const int HistoryLimit = 500;
    /// <summary>メインスレッドで保持する送受信履歴。</summary>
    private readonly Queue<HistoryEntry> _history = new();

    /// <summary>IPC用の名前付きパイプサーバー。</summary>
    private NamedPipeServerStream _pipeServer;
    /// <summary>受信待機の取消しトークン。</summary>
    private CancellationTokenSource _cts;
    /// <summary>受信待機タスク。</summary>
    private Task _listenTask;
    /// <summary>現在接続中のクライアントへ書き込む送信セッション。</summary>
    private ConnectionSession _activeConnection;
    /// <summary>モデルイベントを購読済みかどうか。</summary>
    private bool _modelEventsSubscribed;
    /// <summary>最後に起動したパイプの名前。</summary>
    private string _pipeName;
    /// <summary>メインスレッドに反映済みの接続状態。</summary>
    private bool _isClientConnected;
    /// <summary>古いサーバーからの接続状態通知を区別する世代。</summary>
    private int _serverGeneration;

    #endregion

    #region Properties

    /// <summary>
    /// NamedPipeサーバーが稼働中かどうかを取得する。
    /// </summary>
    public bool IsPipeServerRunning =>
        _cts != null &&
        !_cts.IsCancellationRequested &&
        _listenTask is { IsCompleted: false };

    /// <summary>
    /// NamedPipeクライアントが現在接続中かどうかを取得する。
    /// </summary>
    public bool IsClientConnected => _isClientConnected;

    /// <summary>稼働中または最後に起動したパイプの名前を取得する。</summary>
    public string PipeName => _pipeName ?? Application.Settings.Current.Ipc.PipeName;

    /// <summary>送受信履歴を古い順に取得する。</summary>
    public HistoryEntry[] History => _history.ToArray();

    #endregion

    #region Signals

    /// <summary>
    /// NamedPipeサーバー稼働状態の通知。
    /// </summary>
    /// <param name="isRunning">サーバーが稼働中の場合は true</param>
    [Signal] public delegate void PipeServerStatusEventHandler(bool isRunning);

    /// <summary>
    /// NamedPipeサーバーへのクライアントの接続状態の通知。
    /// </summary>
    /// <param name="isConnected">クライアントが接続中の場合は true</param>
    [Signal] public delegate void ClientStatusEventHandler(bool isConnected);


    /// <summary>
    /// IPCメッセージ受信の通知。
    /// </summary>
    /// <param name="eventType">受信したメッセージの eventType</param>
    [Signal] public delegate void MessageReceivedEventHandler(string eventType);

    /// <summary>
    /// IPC メッセージの処理結果を通知する。
    /// </summary>
    /// <param name="eventType">処理したメッセージの eventType</param>
    /// <param name="ok">処理が成功した場合は true</param>
    /// <param name="errorCode">失敗時の標準化エラーコード</param>
    [Signal] public delegate void MessageHandledEventHandler(string eventType, bool ok, string errorCode);

    /// <summary>送受信履歴の変更を通知する。</summary>
    [Signal] public delegate void HistoryNotifiedEventHandler();

    #endregion

    #region Lifecycle

    public override void _Ready()
    {
        IpcSettings settings = Application.Settings.Current.Ipc;
        if (settings.StartPipeServerOnReady)
        {
            StartPipeServer(settings.PipeName);
        }
    }

    public override void _Process(double delta)
    {
        SubscribeModelEvents();

        bool historyChanged = false;
        while (_pendingNotifications.TryDequeue(out PendingNotification notification))
        {
            if (notification.Type == PendingNotificationType.ClientStatus)
            {
                if (notification.Generation != _serverGeneration || !IsPipeServerRunning)
                {
                    continue;
                }

                _isClientConnected = notification.IsConnected;
                EmitSignal(SignalName.ClientStatus, notification.IsConnected);
            }
            else if (notification.Type == PendingNotificationType.Warning)
            {
                Application.Log.Warn(notification.Message);
            }
            else
            {
                if (_history.Count == HistoryLimit)
                {
                    _history.Dequeue();
                }

                _history.Enqueue(new HistoryEntry(notification.Timestamp, notification.Type == PendingNotificationType.MessageSent, notification.EventType));
                historyChanged = true;
                if (notification.Type == PendingNotificationType.MessageReceived)
                {
                    EmitSignal(SignalName.MessageReceived, notification.EventType);
                }
            }
        }

        if (historyChanged)
        {
            EmitSignal(SignalName.HistoryNotified);
        }

        // 受信スレッドが溜めたリクエストを、メインスレッド上で順番にドメイン層へ振り分ける
        while (_pendingRequests.TryDequeue(out PendingRequest request))
        {
            if (!request.TryStart())
            {
                continue;
            }

            IpcResultPayload result = IpcCommandDispatcher.Dispatch(request.Envelope);
            EmitSignal(SignalName.MessageHandled, request.Envelope.EventType, result.Ok, result.ErrorCode);
            request.Complete(result);
        }
    }

    public override void _ExitTree()
    {
        UnsubscribeModelEvents();
        StopPipeServer();

        base._ExitTree();
    }

    #endregion

    #region Events

    /// <summary>
    /// モデルイベントの購読を開始する。
    /// ModelHubはIpcHubより後に構築されるため、Process開始後に一度だけ購読する。
    /// </summary>
    private void SubscribeModelEvents()
    {
        if (_modelEventsSubscribed)
        {
            return;
        }

        Application.Model.Entity.Selection.SelectionChanged += OnSelectionChanged;
        Application.Model.Property.Selection.SelectionChanged += OnPropertySelectionChanged;
        Application.Model.Entity.Manipulated += OnEntityManipulated;
        Application.Model.Property.Manipulated += OnPropertyManipulated;
        _modelEventsSubscribed = true;
    }

    /// <summary>
    /// モデルイベントの購読を解除する。
    /// </summary>
    private void UnsubscribeModelEvents()
    {
        if (!_modelEventsSubscribed)
        {
            return;
        }

        Application.Model.Entity.Selection.SelectionChanged -= OnSelectionChanged;
        Application.Model.Property.Selection.SelectionChanged -= OnPropertySelectionChanged;
        Application.Model.Entity.Manipulated -= OnEntityManipulated;
        Application.Model.Property.Manipulated -= OnPropertyManipulated;
        _modelEventsSubscribed = false;
    }

    /// <summary>
    /// Entityの選択状態が変わった場合、接続中のIPCクライアントへ最新の選択ID一覧を通知する。
    /// </summary>
    private void OnSelectionChanged()
    {
        ConnectionSession connection = Volatile.Read(ref _activeConnection);
        if (connection == null)
        {
            return;
        }

        var payload = new ModelEntitySelectedPayload
        {
            EntityIds = Application.Model.Entity.Selection.SelectedIds
                .OrderBy(entityId => entityId)
                .ToList()
        };
        IpcEnvelope notification = IpcEnvelopeBuilder.Create(
            IpcEventType.FromViewer.ModelEntitySelected,
            ViewerSourceName,
            payload);
        if (!connection.TryEnqueue(notification))
        {
            Application.Log.Warn("Ipc: unable to queue ModelEntitySelected notification.");
        }
    }

    /// <summary>
    /// Propertyの選択状態が変わった場合、接続中のIPCクライアントへ最新の選択ID一覧を通知する。
    /// </summary>
    private void OnPropertySelectionChanged()
    {
        ConnectionSession connection = Volatile.Read(ref _activeConnection);
        if (connection == null)
        {
            return;
        }

        var payload = new ModelPropertySelectedPayload
        {
            PropertyIds = Application.Model.Property.Selection.SelectedIds
                .OrderBy(propertyId => propertyId)
                .ToList()
        };
        IpcEnvelope notification = IpcEnvelopeBuilder.Create(
            IpcEventType.FromViewer.ModelPropertySelected,
            ViewerSourceName,
            payload);
        if (!connection.TryEnqueue(notification))
        {
            Application.Log.Warn("Ipc: unable to queue ModelPropertySelected notification.");
        }
    }

    /// <summary>
    /// Manipulate操作を接続中のIPCクライアントへ通知する。
    /// </summary>
    /// <param name="entityIdText">操作対象のEntity識別子</param>
    private void OnEntityManipulated(string entityIdText)
    {
        if (!Guid.TryParse(entityIdText, out Guid entityId) || entityId == Guid.Empty)
        {
            Application.Log.Warn($"Ipc: invalid manipulated entity ID '{entityIdText}'.");
            return;
        }

        ConnectionSession connection = Volatile.Read(ref _activeConnection);
        if (connection == null)
        {
            return;
        }

        var payload = new ModelEntityManipulatedPayload { EntityId = entityId };
        IpcEnvelope notification = IpcEnvelopeBuilder.Create(
            IpcEventType.FromViewer.ModelEntityManipulated,
            ViewerSourceName,
            payload);
        if (!connection.TryEnqueue(notification))
        {
            Application.Log.Warn("Ipc: unable to queue ModelEntityManipulated notification.");
        }
    }

    /// <summary>
    /// PropertyのManipulate操作を接続中のIPCクライアントへ通知する。
    /// </summary>
    /// <param name="propertyIdText">操作対象のProperty識別子</param>
    private void OnPropertyManipulated(string propertyIdText)
    {
        if (!Guid.TryParse(propertyIdText, out Guid propertyId) || propertyId == Guid.Empty)
        {
            Application.Log.Warn($"Ipc: invalid manipulated property ID '{propertyIdText}'.");
            return;
        }

        ConnectionSession connection = Volatile.Read(ref _activeConnection);
        if (connection == null)
        {
            return;
        }

        var payload = new ModelPropertyManipulatedPayload { PropertyId = propertyId };
        IpcEnvelope notification = IpcEnvelopeBuilder.Create(
            IpcEventType.FromViewer.ModelPropertyManipulated,
            ViewerSourceName,
            payload);
        if (!connection.TryEnqueue(notification))
        {
            Application.Log.Warn("Ipc: unable to queue ModelPropertyManipulated notification.");
        }
    }

    #endregion

    #region Methods

    /// <summary>
    /// NamedPipe サーバーを起動する。
    /// </summary>
    /// <param name="pipeName">待ち受けるパイプ名</param>
    public void StartPipeServer(string pipeName)
    {
        if (_cts != null && _listenTask is { IsCompleted: false })
        {
            return;
        }

        Task previousListenTask = _listenTask;
        _cts = new CancellationTokenSource();
        CancellationToken token = _cts.Token;
        _pipeName = pipeName;
        int generation = ++_serverGeneration;
        // 連続停止・再起動でも古い受信処理が終了してから次のサーバーを起動する。
        _listenTask = Task.Run(async () =>
        {
            if (previousListenTask != null)
            {
                try
                {
                    await previousListenTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (previousListenTask.IsCanceled)
                {
                }
                catch (Exception exception) when (previousListenTask.IsFaulted)
                {
                    GD.PushError($"Ipc: previous server failed: {exception}");
                }
            }

            token.ThrowIfCancellationRequested();
            await AcceptLoopAsync(pipeName, generation, token).ConfigureAwait(false);
        });

        Application.Log.Info($"Ipc: server started on pipe '{pipeName}'.");
        
        EmitSignal(SignalName.PipeServerStatus, true);
    }

    /// <summary>
    /// NamedPipe サーバーを停止する。
    /// </summary>
    public void StopPipeServer()
    {
        if (_cts == null)
        {
            return;
        }

        _cts.Cancel();

        try
        {
            _pipeServer?.Dispose();
        }
        catch (Exception)
        {
            // 停止処理は継続するため、切断済みパイプの Dispose 例外は無視する
        }

        CancelPendingRequests();

        _cts.Dispose();
        _cts = null;
        ++_serverGeneration;
        if (_isClientConnected)
        {
            _isClientConnected = false;
            EmitSignal(SignalName.ClientStatus, false);
        }

        Application.Log.Info("Ipc: server stopped.");

        EmitSignal(SignalName.PipeServerStatus, false);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// クライアント接続を待ち受け、切断されるたびに次の接続待ちへ戻る。
    /// </summary>
    private async Task AcceptLoopAsync(string pipeName, int generation, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                _pipeServer = pipe;

                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                _pendingNotifications.Enqueue(PendingNotification.ClientStatusChanged(true, generation));
                try
                {
                    await HandleConnectionAsync(pipe, token).ConfigureAwait(false);
                }
                finally
                {
                    _pendingNotifications.Enqueue(PendingNotification.ClientStatusChanged(false, generation));
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (IOException)
            {
                // クライアント切断時は次の接続待ちへ戻る
            }
        }
    }

    /// <summary>
    /// 1接続分の受信ループ。1行1メッセージのJSONを読み、Result応答を1行返す。
    /// </summary>
    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
        using var connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        CancellationToken connectionToken = connectionCancellation.Token;
        ConnectionSession connection = null;
        connection = new ConnectionSession(
            pipe,
            connectionCancellation,
            eventType => _pendingNotifications.Enqueue(PendingNotification.MessageSent(eventType)),
            message =>
            {
                Interlocked.CompareExchange(ref _activeConnection, null, connection);
                _pendingNotifications.Enqueue(PendingNotification.Warning(message));
            });
        Volatile.Write(ref _activeConnection, connection);
        Task writeTask = connection.WriteLoopAsync(connectionToken);
        try
        {
            while (pipe.IsConnected && !connectionToken.IsCancellationRequested)
            {
                string line = await reader.ReadLineAsync(connectionToken).ConfigureAwait(false);
                if (line == null)
                {
                    break;
                }

                IpcEnvelope response = await ProcessLineAsync(line, connectionToken).ConfigureAwait(false);
                await connection.SendAndWaitAsync(response, connectionToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (connectionToken.IsCancellationRequested && !token.IsCancellationRequested)
        {
        }
        finally
        {
            Interlocked.CompareExchange(ref _activeConnection, null, connection);
            connection.Complete();
            connectionCancellation.Cancel();
            await writeTask.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 受信した1行を検証・振り分けし、Result応答エンベロープを組み立てる。
    /// </summary>
    private async Task<IpcEnvelope> ProcessLineAsync(string line, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            _pendingNotifications.Enqueue(PendingNotification.MessageReceived(string.Empty));
            return BuildResponse(null, IpcResultPayload.Failure(string.Empty, IpcErrorCode.EmptyMessage, "Received an empty message."));
        }

        IpcEnvelope envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<IpcEnvelope>(line, IpcJsonOptions.Default);
        }
        catch (JsonException ex)
        {
            _pendingNotifications.Enqueue(PendingNotification.MessageReceived(string.Empty));
            return BuildResponse(null, IpcResultPayload.Failure(string.Empty, IpcErrorCode.InvalidJson, ex.Message));
        }

        if (envelope == null)
        {
            _pendingNotifications.Enqueue(PendingNotification.MessageReceived(string.Empty));
            return BuildResponse(null, IpcResultPayload.Failure(string.Empty, IpcErrorCode.InvalidJson, "Message payload could not be parsed."));
        }

        _pendingNotifications.Enqueue(PendingNotification.MessageReceived(envelope.EventType ?? string.Empty));

        if (string.IsNullOrWhiteSpace(envelope.EventType))
        {
            return BuildResponse(envelope, IpcResultPayload.Failure(string.Empty, IpcErrorCode.MissingEventType, "eventType is required."));
        }

        if (!IpcProtocolVersion.IsCompatible(envelope.Version))
        {
            return BuildResponse(envelope, IpcResultPayload.Failure(envelope.EventType, IpcErrorCode.VersionMismatch, $"Unsupported protocol version: '{envelope.Version}'."));
        }

        var request = new PendingRequest(envelope);
        _pendingRequests.Enqueue(request);
        if (token.IsCancellationRequested)
        {
            request.TryCancelBeforeExecution();
        }

        Task<IpcResultPayload> completion = request.CompletionSource.Task;
        Task timeoutTask = Task.Delay(MainThreadTimeoutMilliseconds, token);
        Task completed = await Task.WhenAny(completion, timeoutTask).ConfigureAwait(false);

        if (completed == completion || completion.IsCompleted)
        {
            return BuildResponse(envelope, await completion.ConfigureAwait(false));
        }

        if (token.IsCancellationRequested)
        {
            request.TryCancelBeforeExecution();
            throw new OperationCanceledException(token);
        }

        IpcResultPayload result;
        if (request.TryCancelBeforeExecution())
        {
            result = IpcResultPayload.Failure(
                envelope.EventType,
                IpcErrorCode.MainThreadTimeout,
                "Main-thread processing did not start before the timeout; the request was not executed.");
        }
        else
        {
            // 実行開始後はメインスレッド処理を中断できないため、結果不明として返す。
            result = IpcResultPayload.Failure(
                envelope.EventType,
                IpcErrorCode.MainThreadTimeout,
                "Main-thread processing started but did not finish before the timeout; the outcome is unknown.");
        }

        return BuildResponse(envelope, result);
    }

    /// <summary>
    /// 停止時にキュー内の未実行要求を無効化する。
    /// </summary>
    private void CancelPendingRequests()
    {
        while (_pendingRequests.TryDequeue(out PendingRequest request))
        {
            if (request.TryCancelBeforeExecution())
            {
                request.CompletionSource.TrySetResult(IpcResultPayload.Failure(
                    request.Envelope.EventType,
                    IpcErrorCode.MainThreadTimeout,
                    "The IPC server stopped before the request was executed."));
            }
        }
    }

    /// <summary>
    /// Result エンベロープを組み立てる。
    /// </summary>
    /// <param name="request">元の受信エンベロープ。パース不能時は null</param>
    /// <param name="payload">処理結果</param>
    private static IpcEnvelope BuildResponse(IpcEnvelope request, IpcResultPayload payload)
    {
        return IpcEnvelopeBuilder.Create(
            IpcEventType.Common.Result,
            ViewerSourceName,
            payload,
            request?.EventId);
    }

    /// <summary>
    /// 接続中クライアントへの応答と通知を直列化して書き込むセッション。
    /// </summary>
    private sealed class ConnectionSession
    {
        /// <summary>送信中を含むメッセージの上限件数。</summary>
        private const int MessageLimit = 4096;
        /// <summary>送信中を含むUTF-8データの上限バイト数。</summary>
        private const int ByteLimit = 16 * 1024 * 1024;
        /// <summary>行区切り。</summary>
        private static readonly byte[] NewLine = { (byte)'\n' };
        /// <summary>接続先の書き込みストリーム。</summary>
        private readonly NamedPipeServerStream _pipe;
        /// <summary>接続単位の処理を中断するトークン。</summary>
        private readonly CancellationTokenSource _connectionCancellation;
        /// <summary>送信完了を受信スレッド側へ記録するコールバック。</summary>
        private readonly Action<string> _onMessageSent;
        /// <summary>送信失敗の警告をメインスレッドへ渡すコールバック。</summary>
        private readonly Action<string> _onWarning;
        /// <summary>応答と通知を順番に送るキュー。</summary>
        private readonly Channel<OutboundMessage> _outgoing = Channel.CreateUnbounded<OutboundMessage>(
            new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });
        /// <summary>キューの上限と予約済み容量を保護する。</summary>
        private readonly object _outgoingLock = new();
        /// <summary>送信中を含むメッセージ数。</summary>
        private int _messageCount;
        /// <summary>送信中を含むUTF-8データのバイト数。</summary>
        private long _byteCount;
        /// <summary>送信の受付を終了したかどうか。</summary>
        private bool _closed;

        /// <summary>
        /// 接続セッションの書き込み先を設定する。
        /// </summary>
        /// <param name="pipe">接続に対応するパイプ</param>
        /// <param name="connectionCancellation">接続単位の取消し</param>
        /// <param name="onMessageSent">書き込み完了時の通知</param>
        /// <param name="onWarning">書き込み失敗時の警告</param>
        public ConnectionSession(
            NamedPipeServerStream pipe,
            CancellationTokenSource connectionCancellation,
            Action<string> onMessageSent,
            Action<string> onWarning)
        {
            _pipe = pipe;
            _connectionCancellation = connectionCancellation;
            _onMessageSent = onMessageSent;
            _onWarning = onWarning;
        }

        /// <summary>
        /// 応答または非同期通知を送信キューへ追加する。
        /// </summary>
        /// <param name="envelope">送信するIPCエンベロープ</param>
        /// <returns>キューへ追加できた場合はtrue</returns>
        public bool TryEnqueue(IpcEnvelope envelope)
        {
            return TryEnqueue(envelope, null);
        }

        /// <summary>
        /// IPC応答を送信キューへ追加し、書き込み完了を待機する。
        /// </summary>
        /// <param name="envelope">送信する応答エンベロープ</param>
        /// <param name="token">接続の取消しトークン</param>
        public async Task SendAndWaitAsync(IpcEnvelope envelope, CancellationToken token)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!TryEnqueue(envelope, completion))
            {
                throw new IOException("IPC connection is closed or its outgoing queue limit was exceeded.");
            }

            await completion.Task.WaitAsync(token).ConfigureAwait(false);
        }

        /// <summary>容量を予約して送信メッセージを追加する。</summary>
        private bool TryEnqueue(IpcEnvelope envelope, TaskCompletionSource<bool> completion)
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(envelope, IpcJsonOptions.Default);
            long size = (long)data.Length + NewLine.Length;
            lock (_outgoingLock)
            {
                if (_closed)
                {
                    return false;
                }

                if (_messageCount < MessageLimit && size <= ByteLimit - _byteCount)
                {
                    _messageCount++;
                    _byteCount += size;
                    if (_outgoing.Writer.TryWrite(new OutboundMessage(data, envelope.EventType ?? string.Empty, completion)))
                    {
                        return true;
                    }

                    _messageCount--;
                    _byteCount -= size;
                    return false;
                }

                _closed = true;
                _outgoing.Writer.TryComplete();
                _connectionCancellation.Cancel();
            }

            _onWarning($"Ipc: outgoing queue limit exceeded ({MessageLimit} messages or {ByteLimit} bytes); disconnecting client.");
            return false;
        }

        /// <summary>
        /// 送信キューを順次ストリームへ書き込む。
        /// </summary>
        /// <param name="token">接続の取消しトークン</param>
        public async Task WriteLoopAsync(CancellationToken token)
        {
            try
            {
                await foreach (OutboundMessage message in _outgoing.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    try
                    {
                        await _pipe.WriteAsync(message.Data, token).ConfigureAwait(false);
                        await _pipe.WriteAsync(NewLine, token).ConfigureAwait(false);
                        _onMessageSent(message.EventType);
                        message.Completion?.TrySetResult(true);
                    }
                    catch (Exception exception) when (exception is IOException or ObjectDisposedException)
                    {
                        message.Completion?.TrySetException(exception);
                        FailPending(exception);
                        _onWarning($"Ipc: client disconnected during message write. {exception.Message}");
                        _connectionCancellation.Cancel();
                        return;
                    }
                    finally
                    {
                        Release(message);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                FailPending(new IOException("IPC connection was cancelled."));
            }
            finally
            {
                _outgoing.Writer.TryComplete();
                FailPending(new IOException("IPC connection was closed."));
            }
        }

        /// <summary>
        /// 新しい送信メッセージの受付を停止する。
        /// </summary>
        public void Complete()
        {
            lock (_outgoingLock)
            {
                _closed = true;
                _outgoing.Writer.TryComplete();
            }
        }

        /// <summary>
        /// 書き込みに失敗した場合、キュー内の応答待機を失敗させる。
        /// </summary>
        private void FailPending(Exception exception)
        {
            while (_outgoing.Reader.TryRead(out OutboundMessage message))
            {
                message.Completion?.TrySetException(exception);
                Release(message);
            }
        }

        /// <summary>送信または破棄したメッセージの予約容量を返す。</summary>
        private void Release(OutboundMessage message)
        {
            lock (_outgoingLock)
            {
                _messageCount--;
                _byteCount -= (long)message.Data.Length + NewLine.Length;
            }
        }
    }

    /// <summary>
    /// 送信エンベロープと、必要に応じて応答書き込みの完了通知を保持する。
    /// </summary>
    private sealed class OutboundMessage
    {
        /// <summary>送信するUTF-8データ。</summary>
        public byte[] Data { get; }
        /// <summary>送信するイベント種別。</summary>
        public string EventType { get; }
        /// <summary>応答書き込み完了通知。非同期通知ではnull。</summary>
        public TaskCompletionSource<bool> Completion { get; }

        /// <summary>
        /// 送信エンベロープと完了通知を設定する。
        /// </summary>
        /// <param name="data">送信するUTF-8データ</param>
        /// <param name="eventType">送信するイベント種別</param>
        /// <param name="completion">書き込み完了通知</param>
        public OutboundMessage(byte[] data, string eventType, TaskCompletionSource<bool> completion)
        {
            Data = data;
            EventType = eventType;
            Completion = completion;
        }
    }

    /// <summary>
    /// 受信スレッドからメインスレッドへ引き渡す1件分のリクエスト。
    /// </summary>
    private sealed class PendingRequest
    {
        private const int Queued = 0;
        private const int Executing = 1;
        private const int Cancelled = 2;
        private const int Completed = 3;

        private int _state = Queued;

        public IpcEnvelope Envelope { get; }
        public TaskCompletionSource<IpcResultPayload> CompletionSource { get; }

        /// <summary>
        /// 要求がキュー待ちの場合に限り、メインスレッドでの実行権を取得する。
        /// </summary>
        /// <returns>実行を開始できる場合は true</returns>
        public bool TryStart()
        {
            return Interlocked.CompareExchange(ref _state, Executing, Queued) == Queued;
        }

        /// <summary>
        /// 要求がまだ開始されていない場合に限り、実行前に取り消す。
        /// </summary>
        /// <returns>実行前の取り消しに成功した場合は true</returns>
        public bool TryCancelBeforeExecution()
        {
            return Interlocked.CompareExchange(ref _state, Cancelled, Queued) == Queued;
        }

        /// <summary>
        /// 実行済みの要求結果を待機中の受信処理へ通知する。
        /// </summary>
        /// <param name="result">要求の処理結果</param>
        public void Complete(IpcResultPayload result)
        {
            CompletionSource.TrySetResult(result);
            Interlocked.Exchange(ref _state, Completed);
        }

        /// <summary>
        /// 受信エンベロープからメインスレッド処理要求を作成する。
        /// </summary>
        /// <param name="envelope">処理対象のIPCエンベロープ</param>
        public PendingRequest(IpcEnvelope envelope)
        {
            Envelope = envelope;
            CompletionSource = new TaskCompletionSource<IpcResultPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>メインスレッドで発火するIPC通知の種類。</summary>
    private enum PendingNotificationType
    {
        ClientStatus,
        MessageReceived,
        MessageSent,
        Warning
    }

    /// <summary>IPCタスクからメインスレッドへ渡すIPC通知。</summary>
    private readonly struct PendingNotification
    {
        /// <summary>通知の種類。</summary>
        public PendingNotificationType Type { get; }
        /// <summary>クライアント接続通知の値。</summary>
        public bool IsConnected { get; }
        /// <summary>受信メッセージのイベント種別。</summary>
        public string EventType { get; }
        /// <summary>メインスレッドで出力する警告。</summary>
        public string Message { get; }
        /// <summary>送受信を検出した時刻。</summary>
        public DateTimeOffset Timestamp { get; }
        /// <summary>接続状態通知のサーバー世代。</summary>
        public int Generation { get; }

        private PendingNotification(PendingNotificationType type, bool isConnected, string eventType, int generation, string message = null)
        {
            Type = type;
            IsConnected = isConnected;
            EventType = eventType;
            Message = message;
            Timestamp = DateTimeOffset.Now;
            Generation = generation;
        }

        /// <summary>クライアント接続状態通知を生成する。</summary>
        /// <param name="isConnected">接続中の場合は true</param>
        /// <param name="generation">サーバーの世代</param>
        public static PendingNotification ClientStatusChanged(bool isConnected, int generation) =>
            new(PendingNotificationType.ClientStatus, isConnected, string.Empty, generation);

        /// <summary>受信メッセージ通知を生成する。</summary>
        /// <param name="eventType">イベント種別。解析できない場合は空文字列</param>
        public static PendingNotification MessageReceived(string eventType) =>
            new(PendingNotificationType.MessageReceived, false, eventType, 0);

        /// <summary>送信完了通知を生成する。</summary>
        /// <param name="eventType">送信したイベント種別</param>
        public static PendingNotification MessageSent(string eventType) =>
            new(PendingNotificationType.MessageSent, false, eventType, 0);

        /// <summary>メインスレッドで出力する警告を生成する。</summary>
        /// <param name="message">警告の内容</param>
        public static PendingNotification Warning(string message) =>
            new(PendingNotificationType.Warning, false, string.Empty, 0, message);
    }

    /// <summary>IPCの送受信履歴の1件。</summary>
    public readonly struct HistoryEntry
    {
        /// <summary>送受信を検出した時刻。</summary>
        public DateTimeOffset Timestamp { get; }
        /// <summary>送信の場合はtrue、受信の場合はfalse。</summary>
        public bool IsSent { get; }
        /// <summary>イベント種別。解析できない場合は空文字列。</summary>
        public string EventType { get; }

        /// <summary>履歴項目を生成する。</summary>
        /// <param name="timestamp">送受信を検出した時刻</param>
        /// <param name="isSent">送信の場合はtrue</param>
        /// <param name="eventType">イベント種別</param>
        public HistoryEntry(DateTimeOffset timestamp, bool isSent, string eventType)
        {
            Timestamp = timestamp;
            IsSent = isSent;
            EventType = eventType;
        }
    }

    #endregion
}
