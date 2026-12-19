using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CoaXis.Protocol.Viewer;
using Godot;

public partial class ModelPropertySelectedIpcContract
{
    private async Task CheckRequests(
        StreamReader reader,
        StreamWriter writer,
        Guid entityId,
        Guid firstId,
        CancellationToken token)
    {
        await writer.WriteLineAsync("{");
        IpcEnvelope response = await ReadNotification(reader, token);
        Check(response.EventType == IpcEventType.Common.Result && response.CorrelationId == null,
            "不正JSONの応答エンベロープが不正");
        var result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(result != null && !result.Ok && result.ErrorCode == IpcErrorCode.InvalidJson,
            "不正JSONが拒否されない");

        IpcEnvelope verify = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.VerifyProtocol, "Test", new IpcEmptyPayload());
        await writer.WriteLineAsync(JsonSerializer.Serialize(verify, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == verify.EventId && response.Version == IpcProtocolVersion.Current
            && result != null && result.Ok && result.Request == IpcEventType.ToViewer.VerifyProtocol,
            "プロトコル確認の応答が不正");

        Vector3 originalPosition = Application.Model.Entity.Registry.Get(entityId).Position;
        IpcEnvelope invalidUpdate = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.ModifyModelSet,
            "Test",
            new ModelSetModificationPayload
            {
                Entities = new List<ModelEntityModificationDto>
                {
                    new ModelEntityModificationDto { Id = entityId, Position = new[] { 10f, 20f, 30f } }
                }
            });
        foreach (string version in new[] { "1.0.1", "1.1.0", "999.0.0", "", null })
        {
            invalidUpdate.Version = version;
            await writer.WriteLineAsync(JsonSerializer.Serialize(invalidUpdate, IpcJsonOptions.Default));
            response = await ReadNotification(reader, token);
            result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
            Check(response.CorrelationId == invalidUpdate.EventId && result != null && !result.Ok
                && result.ErrorCode == IpcErrorCode.VersionMismatch
                && Application.Model.Entity.Registry.Get(entityId).Position == originalPosition,
                "不一致または欠落したバージョンの更新が実行された");
        }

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
        response = await ReadNotification(reader, token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.EventType == IpcEventType.Common.Result && response.CorrelationId == request.EventId
            && result != null && !result.Ok && result.ErrorCode == IpcErrorCode.VersionMismatch,
            "非互換バージョンの応答が不正");

        request.Version = IpcProtocolVersion.Current;
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        var readResult = response.Payload.Deserialize<ReadModelSetResultPayload>(IpcJsonOptions.Default);
        Check(response.EventType == IpcEventType.Common.Result && response.CorrelationId == request.EventId
            && readResult != null && readResult.Ok && readResult.ModelSet != null
            && readResult.ModelSet.Entities.Single().Id == entityId
            && readResult.ModelSet.Properties.Single().Id == firstId,
            "ReadModelSetの応答が不正");

        request = IpcEnvelopeBuilder.Create(IpcEventType.ToViewer.ReadEditableModelFields, "Test", new IpcEmptyPayload());
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        var fieldsResult = response.Payload.Deserialize<ReadEditableModelFieldsResultPayload>(IpcJsonOptions.Default);
        Check(response.EventType == IpcEventType.Common.Result && response.CorrelationId == request.EventId
            && fieldsResult != null && fieldsResult.Ok && fieldsResult.Fields.Count == 18
            && fieldsResult.Fields.Any(field => field.Target == "entity" && field.Name == "scenePath")
            && fieldsResult.Fields.Any(field => field.Target == "entity" && field.Name == "name")
            && fieldsResult.Fields.Any(field => field.Target == "property" && field.Name == "valueType")
            && fieldsResult.Fields.Any(field => field.Target == "property" && field.Name == "particleEmitterType"),
            "編集可能項目一覧のIPC応答が不正");
        var expectedFields = typeof(ModelEntityModificationDto).GetProperties()
            .Where(property => property.Name != "Id")
            .Select(property => "entity:" + JsonNamingPolicy.CamelCase.ConvertName(property.Name))
            .Concat(typeof(ModelPropertyModificationDto).GetProperties()
                .Where(property => property.Name != "Id")
                .Select(property => "property:" + JsonNamingPolicy.CamelCase.ConvertName(property.Name)))
            .ToHashSet();
        Check(fieldsResult.Fields.Select(field => field.Target + ":" + field.Name).ToHashSet().SetEquals(expectedFields)
            && fieldsResult.Fields.All(field => !string.IsNullOrEmpty(field.Type) && !string.IsNullOrEmpty(field.Description))
            && !string.IsNullOrEmpty(fieldsResult.NullBehavior), "編集可能項目一覧とDTOの項目が一致しない");

        request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.ModifyModelSet,
            "Test",
            new ModelSetModificationPayload
            {
                Entities = new List<ModelEntityModificationDto>
                {
                    new ModelEntityModificationDto
                    {
                        Id = entityId, Type = "Assembly", Name = "IPC updated", IconId = ModelIconId.Product,
                        ScenePath = ViewerConstants.PointScenePath, Position = new[] { 10f, 20f, 30f }
                    }
                },
                Properties = new List<ModelPropertyModificationDto>
                {
                    new ModelPropertyModificationDto
                    {
                        Id = firstId, PropertyType = "Mass", ValueType = "double", IconId = ModelIconId.Point,
                        ParticleEmitterType = "Point", ParticleBehaviorType = "Sparkle", ParticleTextureId = "Star"
                    }
                }
            });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && result != null && result.Ok
            && Application.Model.Entity.Registry.Get(entityId).ScenePath == ViewerConstants.PointScenePath
            && Application.Model.Entity.Registry.Get(entityId).Type == "Assembly"
            && Application.Model.Entity.Registry.Get(entityId).Name == "IPC updated"
            && Application.Model.Entity.Registry.Get(entityId).IconId == ModelIconId.Product
            && Application.Model.Property.Registry.Get(firstId).PropertyType == "Mass"
            && Application.Model.Property.Registry.Get(firstId).ValueType == "double"
            && Application.Model.Property.Registry.Get(firstId).IconId == ModelIconId.Point
            && Application.Model.Property.Registry.Get(firstId).ParticleTextureId == "Star",
            "EntityとPropertyの一括変更がIPCで反映されない");

        request = IpcEnvelopeBuilder.Create(IpcEventType.ToViewer.ClearModelSet, "Test", new IpcEmptyPayload());
        Application.Ipc.SetProcess(false);
        try
        {
            await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
            response = await ReadNotification(reader, token);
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
        using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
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
        response = await ReadNotification(reader, token);
        readResult = response.Payload.Deserialize<ReadModelSetResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && readResult != null && readResult.Ok
            && readResult.ModelSet.Entities.Single().Visibility == "Visible",
            "結果不明の更新後にReadModelSetで実際の状態を確認できない");

        await CheckVisibilityThroughIpc(reader, writer, entityId, token);
    }

    private static async Task CheckVisibilityThroughIpc(
        StreamReader reader,
        StreamWriter writer,
        Guid existingEntityId,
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
        Check(response.CorrelationId == request.EventId && result != null && !result.Ok
            && result.ErrorCode == IpcErrorCode.InvalidPayload,
            "初期Visibilityの未定義値がIPCで拒否されない");
        Check(Application.Model.Entity.Registry.Get(entityId) == null
            && Application.Model.Property.Registry.Get(propertyId) == null,
            "不正な初期Visibilityを含む追加がモデルを変更した");

        request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.ReplaceModelSet,
            "Test",
            new ModelSetPayload
            {
                Entities = new List<ModelEntityDto> { new ModelEntityDto { Id = entityId, Visibility = "99" } }
            });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && result != null && !result.Ok
            && result.ErrorCode == IpcErrorCode.InvalidPayload
            && Application.Model.Entity.Registry.Get(existingEntityId) != null,
            "不正な初期Visibilityを含む置換が既存モデルを変更した");

        request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.AddModelSet,
            "Test",
            new ModelSetPayload
            {
                Entities = new List<ModelEntityDto> { new ModelEntityDto { Id = entityId } },
                Properties = new List<ModelPropertyDto>
                {
                    new ModelPropertyDto { Id = propertyId, ParentId = entityId, Visibility = "" }
                }
            });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && result != null && !result.Ok
            && result.ErrorCode == IpcErrorCode.InvalidPayload
            && Application.Model.Entity.Registry.Get(entityId) == null,
            "不正なPropertyの初期VisibilityがIPCで拒否されない");

        request = IpcEnvelopeBuilder.Create(
            IpcEventType.ToViewer.AddModelSet,
            "Test",
            new ModelSetPayload
            {
                Entities = new List<ModelEntityDto> { new ModelEntityDto { Id = entityId } },
                Properties = new List<ModelPropertyDto>
                {
                    new ModelPropertyDto { Id = propertyId, ParentId = entityId }
                }
            });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && result != null && result.Ok,
            "既定VisibilityのモデルをIPCで追加できない");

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
            && read.ModelSet.Entities.Single().Visibility == "Inherit"
            && read.ModelSet.Properties.Single().Visibility == "Inherit",
            "既定VisibilityがIPC読み出し時に保持されない");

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
            IpcEventType.ToViewer.ModifyModelSet,
            "Test",
            new ModelSetModificationPayload
            {
                Entities = new List<ModelEntityModificationDto>
                {
                    new ModelEntityModificationDto { Id = entityId, Visibility = null }
                }
            });
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
        response = await ReadNotification(reader, token);
        result = response.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default);
        Check(response.CorrelationId == request.EventId && result != null && result.Ok
            && Application.Model.Entity.Registry.Get(entityId).Visibility == ModelVisibility.Inherit,
            "部分更新のnullが変更なしとして扱われない");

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
}
