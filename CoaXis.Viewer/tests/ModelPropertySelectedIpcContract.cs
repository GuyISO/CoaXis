using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CoaXis.Protocol.Viewer;
using Godot;

/// <summary>Property選択通知のIPC契約を検証する。</summary>
public partial class ModelPropertySelectedIpcContract : Node
{
    /// <summary>分離されたNamed Pipeでテストを実行する。</summary>
    public async void Run()
    {
        try
        {
            await RunChecks();
            GD.Print("ModelPropertySelected IPC contract passed.");
            GetTree().Quit(0);
        }
        catch (Exception exception)
        {
            GD.PushError(exception.ToString());
            GetTree().Quit(1);
        }
    }

    private async Task RunChecks()
    {
        Check(IpcPayloadTypeMap.TryGetPayloadType(IpcEventType.FromViewer.ModelPropertySelected, out Type payloadType)
            && payloadType == typeof(ModelPropertySelectedPayload), "payload型の対応が不正");

        Guid entityId = Guid.NewGuid();
        Guid firstId = Guid.NewGuid();
        Guid secondId = Guid.NewGuid();
        Application.Model.ModelSet.Add(
            new[] { new ModelEntityDto { Id = entityId, Name = "IPC selection test" } },
            new[]
            {
                new ModelPropertyDto { Id = firstId, ParentId = entityId, PropertyType = "First" },
                new ModelPropertyDto { Id = secondId, ParentId = entityId, PropertyType = "Second" }
            });

        Application.Ipc.StopPipeServer();
        string pipeName = $"CoaXisSelectionTest-{Guid.NewGuid():N}";
        for (int i = 0; i < 3; i++)
        {
            Application.Ipc.StartPipeServer(pipeName);
            Application.Ipc.StopPipeServer();
        }

        Application.Ipc.StartPipeServer(pipeName);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(timeout.Token);
        while (!Application.Ipc.IsClientConnected)
        {
            timeout.Token.ThrowIfCancellationRequested();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        using var reader = new StreamReader(client, Encoding.UTF8, false, 1024, leaveOpen: true);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        await writer.WriteLineAsync("{");
        IpcEnvelope response = await ReadNotification(reader, timeout.Token);
        Check(response.EventType == IpcEventType.Common.Result && response.CorrelationId == null,
            "不正JSONの応答エンベロープが不正");
        var result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(result != null && !result.Ok && result.ErrorCode == IpcErrorCode.InvalidJson,
            "不正JSONが拒否されない");

        IpcEnvelope request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.ReadModelSet,
            "Test",
            new ModelSetIdsPayload
            {
                EntityIds = new List<Guid> { entityId },
                PropertyIds = new List<Guid> { firstId }
            });
        request.Version = "999.0.0";
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, timeout.Token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.EventType == IpcEventType.Common.Result && response.CorrelationId == request.EventId
            && result != null && !result.Ok && result.ErrorCode == IpcErrorCode.VersionMismatch,
            "非互換バージョンの応答が不正");

        request.Version = IpcProtocolVersion.Current;
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, timeout.Token);
        var readResult = response.Payload.Deserialize<ReadModelSetResultPayload>(IpcJsonOptions.Default);
        Check(response.EventType == IpcEventType.Common.Result && response.CorrelationId == request.EventId
            && readResult != null && readResult.Ok && readResult.ModelSet != null
            && readResult.ModelSet.Entities.Single().Id == entityId
            && readResult.ModelSet.Properties.Single().Id == firstId,
            "ReadModelSetの応答が不正");

        request = IpcEnvelopeBuilder.Create(IpcEventType.ToViewer.ClearModelSet, "Test", new IpcEmptyPayload());
        Application.Ipc.SetProcess(false);
        try
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
            response = await ReadNotification(reader, timeout.Token);
            result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
            Check(response.CorrelationId == request.EventId && result != null && !result.Ok
                && result.ErrorCode == IpcErrorCode.MainThreadTimeout
                && result.Message.Contains("was not executed"),
                "未実行要求のタイムアウト応答が不正");
        }
        finally
        {
            Application.Ipc.SetProcess(true);
        }

        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Check(Application.Model.Entity.Registry.Get(entityId) != null,
            "タイムアウトした未実行要求が後から実行された");

        request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.ModifyModelSet,
            "Test",
            new ModelSetModificationPayload
            {
                Entities = new List<ModelEntityModificationDto>
                {
                    new ModelEntityModificationDto { Id = entityId, Visibility = "Visible" }
                }
            });
        using var responseReceived = new ManualResetEventSlim();
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        bool responseArrivedWhileHandling = false;
        void WaitForTimeout(string changedEntityId)
        {
            if (changedEntityId == entityId.ToString())
            {
                responseArrivedWhileHandling = responseReceived.Wait(TimeSpan.FromSeconds(8));
            }
        }

        // メインスレッドの更新通知を待機させ、別スレッドで応答を受け取る。
        Task<string> timeoutResponse = Task.Run(async () =>
        {
            try
            {
                return await reader.ReadLineAsync(readTimeout.Token).ConfigureAwait(false);
            }
            finally
            {
                responseReceived.Set();
            }
        });
        Application.Model.Entity.State.VisibilityNotified += WaitForTimeout;
        try
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
            string line = await timeoutResponse;
            Check(responseArrivedWhileHandling && line != null,
                "実行中タイムアウトの応答を処理完了前に受信できない");
            response = JsonSerializer.Deserialize<IpcEnvelope>(line, IpcJsonOptions.Default);
            result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
            Check(response.CorrelationId == request.EventId && result != null && !result.Ok
                && result.ErrorCode == IpcErrorCode.MainThreadTimeout
                && result.Message.Contains("outcome is unknown"),
                "実行開始後のタイムアウト応答が不正");
        }
        finally
        {
            Application.Model.Entity.State.VisibilityNotified -= WaitForTimeout;
            if (!timeoutResponse.IsCompleted)
            {
                readTimeout.Cancel();
                try
                {
                    await timeoutResponse;
                }
                catch (OperationCanceledException) when (readTimeout.IsCancellationRequested)
                {
                }
            }
        }

        request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.ReadModelSet,
            "Test",
            new ModelSetIdsPayload { EntityIds = new List<Guid> { entityId } });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, timeout.Token);
        readResult = response.Payload.Deserialize<ReadModelSetResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && readResult != null && readResult.Ok
            && readResult.ModelSet.Entities.Single().Visibility == "Visible",
            "結果不明の更新後にReadModelSetで実際の状態を確認できない");

        await CheckVisibilityThroughIpc(reader, writer, timeout.Token);

        var property = Application.Model.Property.Selection;
        property.Set(firstId);
        await ExpectProperty(reader, timeout.Token, firstId);
        property.Add(firstId);
        property.Add(secondId);
        await ExpectProperty(reader, timeout.Token, firstId, secondId);
        property.Remove(firstId);
        await ExpectProperty(reader, timeout.Token, secondId);
        property.Toggle(secondId);
        await ExpectProperty(reader, timeout.Token);

        property.Add(new[] { firstId, secondId });
        await ExpectProperty(reader, timeout.Token, firstId, secondId);
        Application.Model.ModelSet.Remove(Array.Empty<Guid>(), new[] { firstId });
        await ExpectProperty(reader, timeout.Token, secondId);
        Application.Model.Entity.Selection.Set(entityId);
        await ExpectProperty(reader, timeout.Token);
        IpcEnvelope entityNotification = await ReadNotification(reader, timeout.Token);
        Check(entityNotification.EventType == IpcEventType.FromViewer.ModelEntitySelected,
            "Entity切替時のEntity通知が失われた");
        var entityPayload = entityNotification.Payload.Deserialize<ModelEntitySelectedPayload>(IpcJsonOptions.Default);
        Check(entityPayload != null && entityPayload.EntityIds.SequenceEqual(new[] { entityId }),
            "Entity切替時のEntity一覧が不正");

        Application.Model.Property.Selection.Set(secondId);
        entityNotification = await ReadNotification(reader, timeout.Token);
        Check(entityNotification.EventType == IpcEventType.FromViewer.ModelEntitySelected,
            "Property切替時のEntity解除通知が失われた");
        entityPayload = entityNotification.Payload.Deserialize<ModelEntitySelectedPayload>(IpcJsonOptions.Default);
        Check(entityPayload != null && entityPayload.EntityIds.Count == 0, "Entity解除通知が空ではない");
        await ExpectProperty(reader, timeout.Token, secondId);
        property.Clear();
        await ExpectProperty(reader, timeout.Token);

        Application.Ipc.StopPipeServer();
        Application.Ipc.StartPipeServer(pipeName);
        using var reconnectedClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await reconnectedClient.ConnectAsync(timeout.Token);
        using var reconnectedReader = new StreamReader(reconnectedClient, Encoding.UTF8, false, 1024, leaveOpen: true);
        using var reconnectedWriter = new StreamWriter(reconnectedClient, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        };
        await reconnectedWriter.WriteLineAsync("{");
        response = await ReadNotification(reconnectedReader, timeout.Token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(result != null && !result.Ok && result.ErrorCode == IpcErrorCode.InvalidJson,
            "接続中に再起動したサーバーから応答を受信できない");

        Application.Ipc.StopPipeServer();
        Application.Model.ModelSet.Clear();
    }

    private static async Task CheckVisibilityThroughIpc(
        StreamReader reader,
        StreamWriter writer,
        CancellationToken token)
    {
        Guid entityId = Guid.NewGuid();
        Guid propertyId = Guid.NewGuid();
        IpcEnvelope request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.AddModelSet,
            "Test",
            new ModelSetPayload
            {
                Entities = new List<ModelEntityDto> { new ModelEntityDto { Id = entityId, Visibility = "99" } },
                Properties = new List<ModelPropertyDto>
                {
                    new ModelPropertyDto { Id = propertyId, ParentId = entityId, Visibility = "99" }
                }
            });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        IpcEnvelope response = await ReadNotification(reader, token);
        var result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && result != null && result.Ok,
            "初期Visibilityの未定義値に対する現行IPC応答が不正");

        request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.ReadModelSet,
            "Test",
            new ModelSetIdsPayload
            {
                EntityIds = new List<Guid> { entityId },
                PropertyIds = new List<Guid> { propertyId }
            });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        var read = response.Payload.Deserialize<ReadModelSetResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && read != null && read.Ok
            && read.ModelSet.Entities.Single().Visibility == "99"
            && read.ModelSet.Properties.Single().Visibility == "99",
            "初期Visibilityの未定義値がIPC読み出し時に保持されない");

        request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.ModifyModelSet,
            "Test",
            new ModelSetModificationPayload
            {
                Entities = new List<ModelEntityModificationDto>
                {
                    new ModelEntityModificationDto { Id = entityId, Visibility = "99" }
                }
            });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && result != null && !result.Ok
            && result.ErrorCode == IpcErrorCode.InvalidPayload,
            "部分更新の不正VisibilityがIPCで拒否されない");

        request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.RemoveModelSet,
            "Test",
            new ModelSetIdsPayload { EntityIds = new List<Guid> { entityId } });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && result != null && result.Ok,
            "Visibility検証用EntityをIPCで削除できない");
    }

    private static async Task ExpectProperty(StreamReader reader, CancellationToken token, params Guid[] expected)
    {
        IpcEnvelope envelope = await ReadNotification(reader, token);
        Check(envelope.EventType == IpcEventType.FromViewer.ModelPropertySelected, "Property選択イベント名が不正");
        Check(envelope.Source == "Viewer" && envelope.CorrelationId == null, "通知エンベロープが不正");
        Check(envelope.Payload.TryGetProperty("propertyIds", out JsonElement ids) && ids.ValueKind == JsonValueKind.Array,
            "propertyIds配列が存在しない");
        var payload = envelope.Payload.Deserialize<ModelPropertySelectedPayload>(IpcJsonOptions.Default);
        Check(payload != null && payload.PropertyIds.SequenceEqual(expected.OrderBy(id => id)), "Property選択集合が不正");
    }

    private static async Task<IpcEnvelope> ReadNotification(StreamReader reader, CancellationToken token)
    {
        string line = await reader.ReadLineAsync(token);
        Check(line != null, "通知を受信する前に接続が切断された");
        IpcEnvelope envelope = JsonSerializer.Deserialize<IpcEnvelope>(line, IpcJsonOptions.Default);
        Check(envelope != null, "通知エンベロープが空");
        return envelope;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
