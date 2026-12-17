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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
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
        await CheckRequests(reader, writer, entityId, firstId, timeout.Token);
        await CheckSceneModifications(entityId, timeout.Token);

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
        using (var reconnectedWriter = new StreamWriter(reconnectedClient, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n"
        })
        {
            await reconnectedWriter.WriteLineAsync("{");
            IpcEnvelope response = await ReadNotification(reconnectedReader, timeout.Token);
            var result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
            Check(result != null && !result.Ok && result.ErrorCode == IpcErrorCode.InvalidJson,
                "接続中に再起動したサーバーから応答を受信できない");
        }

        await CheckDisconnectDuringWrite(reconnectedClient, entityId, timeout.Token);
        await CheckQueueLimits(pipeName, entityId, timeout.Token);

        Application.Ipc.StopPipeServer();
        Application.Model.ModelSet.Clear();
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task CheckSceneModifications(Guid entityId, CancellationToken token)
    {
        ModelEntity entity = Application.Model.Entity.Registry.Get(entityId);
        void SetScene(string path) => Application.Model.ModelSet.Modify(
            new[] { new ModelEntityModificationDto { Id = entityId, ScenePath = path } },
            Array.Empty<ModelPropertyModificationDto>());

        SetScene(ViewerConstants.PointScenePath);
        while (entity.Status == ModelStatus.Loading || entity.Status == ModelStatus.Registered)
        {
            token.ThrowIfCancellationRequested();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        Check(entity.Status == ModelStatus.Loaded && entity.Node.SceneRoot != null
            && entity.Node.SceneRoot.Name == "Point", "Scene差し替えのロードに失敗した");
        Node3D point = entity.Node.SceneRoot;
        SetScene(ViewerConstants.PointScenePath);
        Check(ReferenceEquals(point, entity.Node.SceneRoot), "同一パスの指定でSceneが再生成された");

        bool cancelledDuringLoading = false;
        void CancelOnLoading(string changedId)
        {
            if (changedId == entityId.ToString() && entity.Status == ModelStatus.Loading)
            {
                cancelledDuringLoading = true;
                SetScene("");
            }
        }
        Application.Model.Entity.State.StatusNotified += CancelOnLoading;
        try
        {
            SetScene(ViewerConstants.VectorScenePath);
        }
        finally
        {
            Application.Model.Entity.State.StatusNotified -= CancelOnLoading;
        }
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Check(cancelledDuringLoading && entity.ScenePath == "" && entity.Status == ModelStatus.Loaded
            && entity.Node.SceneRoot == null, "ロード中のScene削除が取り消されるか古いSceneが反映された");

        SetScene(ViewerConstants.VectorScenePath);
        while (entity.Status == ModelStatus.Loading || entity.Status == ModelStatus.Registered)
        {
            token.ThrowIfCancellationRequested();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        Check(entity.Status == ModelStatus.Loaded && entity.Node.SceneRoot != null
            && entity.Node.SceneRoot.Name == "Vector", "取消し後の別Sceneロードに失敗した");

        const string missingPath = "res://missing-scene-for-contract-test.scn";
        SetScene(missingPath);
        Check(entity.Status == ModelStatus.LoadFailed && entity.Node.SceneRoot == null,
            "存在しないSceneへの差し替え失敗時に旧Sceneが残った");
        SetScene(missingPath);
        Check(entity.Status == ModelStatus.LoadFailed, "失敗済みの同一パスを再指定してロードが再実行された");
        SetScene("");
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
