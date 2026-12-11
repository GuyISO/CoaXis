using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

/// <summary>Viewportのレイと形状によるピックを検証する。</summary>
public partial class ViewportPickContract : Node
{
    /// <summary>分離した物理空間でピックの契約を検証する。</summary>
    public async void Run()
    {
        try
        {
            await RunChecks();
            GD.Print("Viewport pick contract passed.");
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
        Check(DisplayServer.GetName() == "headless", "このテストはマウス位置を操作するためヘッドレス実行が必要");
        var container = new SubViewportContainer { Size = new Vector2(800, 600) };
        var viewport = new ViewportInteractionHandler
        {
            Size = new Vector2I(800, 600),
            OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always
        };
        AddChild(container);
        container.AddChild(viewport);
        try
        {
            var camera = new Camera3D { Position = new Vector3(0, 0, 5), Current = true };
            viewport.AddChild(camera);
            var body = new StaticBody3D { CollisionLayer = 1 };
            var box = new BoxShape3D();
            body.AddChild(new CollisionShape3D { Shape = box });
            viewport.AddChild(body);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);

            var center = new Vector2(400, 300);
            PickResult hit = PickUtility.PickByRay(camera, center, 1);
            Check(hit.HasHit && hit.Rid == body.GetRid(), "レイが対象にヒットしない");
            Check(!PickUtility.PickByRay(camera, center, 2).HasHit, "レイが衝突マスク外の対象にヒットした");
            Check(!PickUtility.PickByRay(camera, center, 1, new List<Rid> { body.GetRid() }).HasHit,
                "レイが除外対象にヒットした");

            var shape = new SphereShape3D { Radius = 2 };
            try
            {
                PickResult[] hits = PickUtility.PickByShape(camera, shape, 1);
                Check(hits.Length == 1 && hits[0].Rid == body.GetRid(), "形状ピックが対象を取得しない");
                Check(PickUtility.PickByShape(camera, shape, 2).Length == 0,
                    "形状ピックが衝突マスク外の対象を取得した");
                Check(PickUtility.PickByShape(camera, shape, 1, new List<Rid> { body.GetRid() }).Length == 0,
                    "形状ピックが除外対象を取得した");
            }
            finally
            {
                shape.Dispose();
            }

            viewport.SetProcess(false);
            foreach ((Vector2 start, Vector2 end, bool near) in new[]
            {
                (new Vector2(300, 200), new Vector2(500, 400), false),
                (new Vector2(500, 400), new Vector2(300, 200), false),
                (new Vector2(300, 400), new Vector2(500, 200), false),
                (new Vector2(500, 200), new Vector2(300, 400), false),
                (new Vector2(300, 300), new Vector2(500, 300), false),
                (new Vector2(400, 200), new Vector2(400, 400), false),
                (new Vector2(300, 200), new Vector2(500, 400), true)
            })
            {
                if (near)
                {
                    camera.Position = new Vector3(0, 0, 0.08f);
                    box.Size = Vector3.One * 0.02f;
                    await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                    await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                }

                PickResult[] rectangleHits = null;
                void OnResults(PickResult[] results) => rectangleHits = results;
                Application.Model.Entity.Pick.ResultsNotified += OnResults;
                try
                {
                    using var press = new InputEventMouseButton
                    {
                        ButtonIndex = MouseButton.Left,
                        Pressed = true,
                        Position = start
                    };
                    viewport._UnhandledInput(press);
                    viewport.WarpMouse(end);
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    viewport._Process(0);
                    using var release = new InputEventMouseButton
                    {
                        ButtonIndex = MouseButton.Left,
                        Pressed = false,
                        Position = end
                    };
                    viewport._UnhandledInput(release);
                    Check(rectangleHits != null && rectangleHits.Length == 1
                        && rectangleHits[0].Rid == body.GetRid(),
                        $"矩形選択が対象を取得しない: {start} -> {end}");
                }
                finally
                {
                    Application.Model.Entity.Pick.ResultsNotified -= OnResults;
                    Application.Viewport.Interaction.SetMode(ViewportInteractionMode.None);
                }
            }
        }
        finally
        {
            container.Free();
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
