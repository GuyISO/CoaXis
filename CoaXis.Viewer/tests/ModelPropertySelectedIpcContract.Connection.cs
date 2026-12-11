using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CoaXis.Protocol.Viewer;
using Godot;

public partial class ModelPropertySelectedIpcContract
{
    private async Task CheckQueueLimits(string pipeName, Guid entityId, CancellationToken token)
    {
        int overflowWarnings = 0;
        void OnLogged(int level, string message)
        {
            if (message.Contains("outgoing queue limit exceeded"))
            {
                overflowWarnings++;
            }
        }

        Application.Log.Logged += OnLogged;
        try
        {
            while (Application.Ipc.IsClientConnected)
            {
                token.ThrowIfCancellationRequested();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }

            using (var slowClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await slowClient.ConnectAsync(token);
                while (!Application.Ipc.IsClientConnected)
                {
                    token.ThrowIfCancellationRequested();
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }

                for (int i = 0; i < 10000; i++)
                {
                    Application.Model.Entity.Manipulate(entityId);
                }

                while (overflowWarnings < 1 || Application.Ipc.IsClientConnected)
                {
                    token.ThrowIfCancellationRequested();
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }
                Check(Application.Ipc.IsPipeServerRunning, "送信件数超過でサーバーまで停止した");
            }

            Guid largeId = Guid.NewGuid();
            Application.Model.ModelSet.Add(
                new[] { new ModelEntityDto { Id = largeId, Name = new string('x', 16 * 1024 * 1024) } },
                Array.Empty<ModelPropertyDto>());
            try
            {
                using var largeClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                await largeClient.ConnectAsync(token);
                using var largeReader = new StreamReader(largeClient, Encoding.UTF8, false, 1024, leaveOpen: true);
                using (var largeWriter = new StreamWriter(largeClient, new UTF8Encoding(false), 1024, leaveOpen: true)
                {
                    AutoFlush = true,
                    NewLine = "\n"
                })
                {
                    IpcEnvelope request = IpcEnvelopeBuilder.Create(
                        IpcEventType.ToViewer.ReadModelSet,
                        "Test",
                        new ModelSetIdsPayload { EntityIds = new List<Guid> { largeId } });
                    await largeWriter.WriteLineAsync(JsonSerializer.Serialize(request, IpcJsonOptions.Default));
                }

                string response = await largeReader.ReadLineAsync(token);
                Check(response == null, "バイト上限を超える応答が送信された");
                while (overflowWarnings < 2)
                {
                    token.ThrowIfCancellationRequested();
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }
            }
            finally
            {
                Application.Model.ModelSet.Remove(new[] { largeId }, Array.Empty<Guid>());
            }

            using var finalClient = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await finalClient.ConnectAsync(token);
            using var finalReader = new StreamReader(finalClient, Encoding.UTF8, false, 1024, leaveOpen: true);
            using var finalWriter = new StreamWriter(finalClient, new UTF8Encoding(false), 1024, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n"
            };
            await finalWriter.WriteLineAsync("{");
            IpcEnvelope result = await ReadNotification(finalReader, token);
            Check(result.Payload.Deserialize<IpcResultPayload>(IpcJsonOptions.Default)?.ErrorCode == IpcErrorCode.InvalidJson,
                "送信上限による切断後に再接続できない");
        }
        finally
        {
            Application.Log.Logged -= OnLogged;
        }
    }

    private async Task CheckDisconnectDuringWrite(NamedPipeClientStream client, Guid entityId, CancellationToken token)
    {
        int mainThreadId = System.Environment.CurrentManagedThreadId;
        int? warningThreadId = null;
        void OnLogged(int level, string message)
        {
            if (message.Contains("client disconnected during message write"))
            {
                warningThreadId = System.Environment.CurrentManagedThreadId;
            }
        }

        Application.Log.Logged += OnLogged;
        try
        {
            while (!Application.Ipc.IsClientConnected)
            {
                token.ThrowIfCancellationRequested();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }

            for (int i = 0; i < 3000; i++)
            {
                Application.Model.Entity.Manipulate(entityId);
            }

            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            client.Dispose();
            while (warningThreadId == null)
            {
                token.ThrowIfCancellationRequested();
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }

            Check(warningThreadId == mainThreadId, "送信中の切断警告がメインスレッド以外から発行された");
        }
        finally
        {
            Application.Log.Logged -= OnLogged;
        }
    }
}
