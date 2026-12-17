using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using CoaXis.IpcTester;
using CoaXis.Protocol.Viewer;

await Run();
await CheckConnectionFailure(malformedMessage: false);
await CheckConnectionFailure(malformedMessage: true);
await CheckHandshakeFailure(versionMismatch: true);
await CheckHandshakeFailure(versionMismatch: false);
await CheckNotificationVersionMismatch();
Console.WriteLine("IPC client concurrency contract passed.");

static async Task Run()
{
    string pipeName = $"CoaXisIpcClientTest-{Guid.NewGuid():N}";
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
    using var server = new NamedPipeServerStream(
        pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    var notification = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var connectionLost = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    using var client = new IpcClient(pipeName, json => notification.TrySetResult(json),
        exception => connectionLost.TrySetResult(exception));
    Task connection = server.WaitForConnectionAsync(timeout.Token);
    Task connect = client.ConnectAsync();
    await connection;
    using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
    using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true)
    {
        AutoFlush = true,
        NewLine = "\n"
    };
    await ReplyToHandshake(reader, writer, timeout.Token);
    await connect;

    for (int i = 0; i < 300; i++)
    {
        var firstRequest = IpcEnvelopeBuilder.Create("probe", "test", new { });
        var secondRequest = IpcEnvelopeBuilder.Create("probe", "test", new { });
        Task<string> first = null;
        Task<string> second = null;
        using var ready = new CountdownEvent(2);
        using var start = new ManualResetEventSlim();
        var firstThread = new Thread(() =>
        {
            ready.Signal();
            start.Wait();
            first = client.SendAsync(firstRequest);
        }) { IsBackground = true };
        var secondThread = new Thread(() =>
        {
            ready.Signal();
            start.Wait();
            second = client.SendAsync(secondRequest);
        }) { IsBackground = true };
        firstThread.Start();
        secondThread.Start();
        Check(ready.Wait(TimeSpan.FromSeconds(5)), "送信スレッドを開始できない");
        start.Set();
        Check(firstThread.Join(TimeSpan.FromSeconds(5)) && secondThread.Join(TimeSpan.FromSeconds(5)),
            "送信呼び出しが返らない");

        string receivedJson = await reader.ReadLineAsync(timeout.Token);
        IpcEnvelope received = JsonSerializer.Deserialize<IpcEnvelope>(receivedJson, IpcJsonOptions.Default);
        Check(received?.EventId == firstRequest.EventId || received?.EventId == secondRequest.EventId,
            "同時送信した要求が受信されない");
        bool firstSent = received.EventId == firstRequest.EventId;
        IpcEnvelope request = firstSent ? firstRequest : secondRequest;
        Task<string> accepted = firstSent ? first : second;
        IpcEnvelope queuedRequest = firstSent ? secondRequest : firstRequest;
        Task<string> queued = firstSent ? second : first;
        Check(!queued.IsCompleted, "先行要求の完了前に後続要求が完了した");

        if (i == 0)
        {
            IpcEnvelope unrelated = IpcEnvelopeBuilder.Create(
                IpcEventType.Common.Result, "test", IpcResultPayload.Success("probe"), Guid.NewGuid().ToString());
            await writer.WriteLineAsync(JsonSerializer.Serialize(unrelated, IpcJsonOptions.Default));
            await notification.Task.WaitAsync(timeout.Token);
            Check(!accepted.IsCompleted, "別の要求への応答で待機中の要求が完了した");
        }

        IpcEnvelope response = IpcEnvelopeBuilder.Create(
            IpcEventType.Common.Result, "test", IpcResultPayload.Success("probe"), request.EventId);
        await writer.WriteLineAsync(JsonSerializer.Serialize(response, IpcJsonOptions.Default));
        string responseJson = await accepted.WaitAsync(timeout.Token);
        IpcEnvelope actual = JsonSerializer.Deserialize<IpcEnvelope>(responseJson, IpcJsonOptions.Default);
        Check(actual?.CorrelationId == request.EventId, "受理した要求に対応する応答を受信できない");

        receivedJson = await reader.ReadLineAsync(timeout.Token);
        received = JsonSerializer.Deserialize<IpcEnvelope>(receivedJson, IpcJsonOptions.Default);
        Check(received?.EventId == queuedRequest.EventId, "後続要求が送信されない");
        response = IpcEnvelopeBuilder.Create(
            IpcEventType.Common.Result, "test", IpcResultPayload.Success("probe"), queuedRequest.EventId);
        await writer.WriteLineAsync(JsonSerializer.Serialize(response, IpcJsonOptions.Default));
        responseJson = await queued.WaitAsync(timeout.Token);
        actual = JsonSerializer.Deserialize<IpcEnvelope>(responseJson, IpcJsonOptions.Default);
        Check(actual?.CorrelationId == queuedRequest.EventId, "後続要求の応答が不正");
    }

    IpcEnvelope pendingRequest = IpcEnvelopeBuilder.Create("probe", "test", new { });
    Task<string> pending = client.SendAsync(pendingRequest);
    await reader.ReadLineAsync(timeout.Token);
    client.Dispose();
    try
    {
        await pending.WaitAsync(timeout.Token);
        throw new InvalidOperationException("切断時に応答待ちが失敗しなかった");
    }
    catch (IOException)
    {
    }

    Check(!connectionLost.Task.IsCompleted, "明示的な切断が予期しない接続断として通知された");
}

static async Task CheckConnectionFailure(bool malformedMessage)
{
    string pipeName = $"CoaXisIpcClientTest-{Guid.NewGuid():N}";
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    using var server = new NamedPipeServerStream(
        pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
    var connectionLost = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
    int notificationCount = 0;
    int connectionLostCount = 0;
    using var client = new IpcClient(pipeName, _ => Interlocked.Increment(ref notificationCount),
        exception =>
        {
            Interlocked.Increment(ref connectionLostCount);
            connectionLost.TrySetResult(exception);
        });
    Task connection = server.WaitForConnectionAsync(timeout.Token);
    Task connect = client.ConnectAsync();
    await connection;
    using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
    using (var handshakeWriter = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true)
    {
        AutoFlush = true,
        NewLine = "\n"
    })
    {
        await ReplyToHandshake(reader, handshakeWriter, timeout.Token);
    }
    await connect;
    IpcEnvelope request = IpcEnvelopeBuilder.Create("probe", "test", new { });
    Task<string> pending = client.SendAsync(request);
    string receivedJson = await reader.ReadLineAsync(timeout.Token);
    IpcEnvelope received = JsonSerializer.Deserialize<IpcEnvelope>(receivedJson, IpcJsonOptions.Default);
    Check(received?.EventId == request.EventId, "接続断テストの要求を受信できない");

    if (malformedMessage)
    {
        await server.WriteAsync(Encoding.UTF8.GetBytes("{\n"), timeout.Token);
    }
    else
    {
        server.Dispose();
    }

    Exception reason = await connectionLost.Task.WaitAsync(timeout.Token);
    Check(malformedMessage ? reason is JsonException : reason is IOException,
        "予期しない接続断の原因が通知されない");
    try
    {
        await pending.WaitAsync(timeout.Token);
        throw new InvalidOperationException("接続断後に応答待ちが失敗しなかった");
    }
    catch (IOException)
    {
    }

    client.Dispose();
    Check(Volatile.Read(ref connectionLostCount) == 1, "接続断が重複して通知された");
    Check(Volatile.Read(ref notificationCount) == 0, "不正なデータが通知として扱われた");
}

    static async Task ReplyToHandshake(StreamReader reader, StreamWriter writer, CancellationToken token)
    {
        string json = await reader.ReadLineAsync(token);
        IpcEnvelope request = JsonSerializer.Deserialize<IpcEnvelope>(json, IpcJsonOptions.Default);
        Check(request?.EventType == IpcEventType.ToViewer.VerifyProtocol
            && request.Version == IpcProtocolVersion.Current, "最初の要求がプロトコル確認ではない");
        IpcEnvelope response = IpcEnvelopeBuilder.Create(
            IpcEventType.Common.Result, "test",
            IpcResultPayload.Success(IpcEventType.ToViewer.VerifyProtocol), request.EventId);
        await writer.WriteLineAsync(JsonSerializer.Serialize(response, IpcJsonOptions.Default));
    }

    static async Task CheckHandshakeFailure(bool versionMismatch)
    {
        string pipeName = $"CoaXisIpcClientTest-{Guid.NewGuid():N}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var client = new IpcClient(pipeName, _ => { }, _ => { });
        Task connection = server.WaitForConnectionAsync(timeout.Token);
        Task connect = client.ConnectAsync();
        await connection;
        using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
        string json = await reader.ReadLineAsync(timeout.Token);
        IpcEnvelope handshake = JsonSerializer.Deserialize<IpcEnvelope>(json, IpcJsonOptions.Default);
        Check(handshake?.EventType == IpcEventType.ToViewer.VerifyProtocol, "確認要求が送信されない");
        Task<string> pending = client.SendAsync(IpcEnvelopeBuilder.Create("mutating", "test", new { }));
        IpcResultPayload payload = versionMismatch
            ? IpcResultPayload.Success(IpcEventType.ToViewer.VerifyProtocol)
            : IpcResultPayload.Failure(IpcEventType.ToViewer.VerifyProtocol, IpcErrorCode.UnsupportedEventType, "unsupported");
        IpcEnvelope response = IpcEnvelopeBuilder.Create(
            IpcEventType.Common.Result, "test", payload, handshake.EventId);
        if (versionMismatch)
        {
            response.Version = "1.0.1";
        }
        await server.WriteAsync(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(response, IpcJsonOptions.Default) + "\n"), timeout.Token);
        try
        {
            await connect.WaitAsync(timeout.Token);
            throw new InvalidOperationException("不正なプロトコル確認が受理された");
        }
        catch (InvalidDataException)
        {
        }
        try
        {
            await pending.WaitAsync(timeout.Token);
            throw new InvalidOperationException("確認失敗後に操作が受理された");
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains("プロトコル確認"))
        {
        }
        string extra = await reader.ReadLineAsync(timeout.Token);
        Check(extra == null, "確認失敗前に操作要求が送信された");
    }

    static async Task CheckNotificationVersionMismatch()
    {
        string pipeName = $"CoaXisIpcClientTest-{Guid.NewGuid():N}";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var server = new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var lost = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        int notificationCount = 0;
        using var client = new IpcClient(pipeName, _ => Interlocked.Increment(ref notificationCount),
            exception => lost.TrySetResult(exception));
        Task connection = server.WaitForConnectionAsync(timeout.Token);
        Task connect = client.ConnectAsync();
        await connection;
        using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
        using (var handshakeWriter = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        })
        {
            await ReplyToHandshake(reader, handshakeWriter, timeout.Token);
        }
        await connect;
        IpcEnvelope notification = IpcEnvelopeBuilder.Create("notification", "test", new { });
        notification.Version = "1.1.0";
        await server.WriteAsync(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(notification, IpcJsonOptions.Default) + "\n"), timeout.Token);
        Exception reason = await lost.Task.WaitAsync(timeout.Token);
        Check(reason is InvalidDataException && notificationCount == 0,
            "異なるバージョンの通知が受理されるか、接続断の理由が失われた");
    }

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
