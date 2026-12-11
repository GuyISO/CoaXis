using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using CoaXis.IpcTester;
using CoaXis.Protocol.Viewer;

await Run();
await CheckConnectionFailure(malformedMessage: false);
await CheckConnectionFailure(malformedMessage: true);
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
    await client.ConnectAsync();
    await connection;
    using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
    using var writer = new StreamWriter(server, new UTF8Encoding(false), 1024, leaveOpen: true)
    {
        AutoFlush = true,
        NewLine = "\n"
    };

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

        Check(first.IsFaulted != second.IsFaulted, "同時送信の一方だけが拒否されなかった");
        Task<string> rejected = first.IsFaulted ? first : second;
        Task<string> accepted = first.IsFaulted ? second : first;
        IpcEnvelope request = first.IsFaulted ? secondRequest : firstRequest;
        Check(rejected.Exception?.InnerException is InvalidOperationException,
            "重複した要求が想定外の例外で拒否された");

        string receivedJson = await reader.ReadLineAsync(timeout.Token);
        IpcEnvelope received = JsonSerializer.Deserialize<IpcEnvelope>(receivedJson, IpcJsonOptions.Default);
        Check(received?.EventId == request.EventId, "受理した要求と送信された要求が一致しない");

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
    await client.ConnectAsync();
    await connection;
    using var reader = new StreamReader(server, Encoding.UTF8, false, 1024, leaveOpen: true);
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

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
