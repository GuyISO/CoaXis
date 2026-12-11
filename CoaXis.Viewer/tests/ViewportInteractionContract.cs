using System;
using Godot;

/// <summary>Viewport入力のモード遷移とキャンセルを検証する。</summary>
public partial class ViewportInteractionContract : Node
{
    /// <summary>Viewport入力の契約を検証する。</summary>
    public bool Run()
    {
        var viewport = new ViewportInteractionHandler { Size = new Vector2I(800, 600) };
        try
        {
            AddChild(viewport);
            var interaction = Application.Viewport.Interaction;
            Vector2 center = new(400, 300);
            Check(interaction.ArcballRadius > 0, "アークボール半径が設定されない");

            Send(viewport, MouseButton.Left, true, center);
            Check(interaction.Mode == ViewportInteractionMode.PickRect
                && interaction.PickRectStart == center && interaction.PickRectEnd == center,
                "矩形選択が開始されない");
            Send(viewport, MouseButton.Left, false, center, canceled: true);
            Check(interaction.Mode == ViewportInteractionMode.None, "矩形選択がキャンセルされない");

            Send(viewport, MouseButton.Middle, true, center);
            Check(interaction.Mode == ViewportInteractionMode.CameraPan, "パン操作が開始されない");
            Send(viewport, MouseButton.Left, true, center);
            Check(interaction.Mode == ViewportInteractionMode.CameraOrbit, "中心でオービット操作に切り替わらない");
            Send(viewport, MouseButton.Left, false, center);
            Check(interaction.Mode == ViewportInteractionMode.CameraZoom, "ボタン解放でズーム操作に切り替わらない");
            Send(viewport, MouseButton.Middle, false, center, canceled: true);
            Check(interaction.Mode == ViewportInteractionMode.None, "カメラ操作がキャンセルされない");

            Send(viewport, MouseButton.Middle, true, center);
            Send(viewport, MouseButton.Right, true, Vector2.Zero);
            Check(interaction.Mode == ViewportInteractionMode.CameraRoll, "外周でロール操作に切り替わらない");
            Send(viewport, MouseButton.Middle, false, center, canceled: true);
            Check(interaction.Mode == ViewportInteractionMode.None, "ロール操作がキャンセルされない");
            return true;
        }
        catch (Exception exception)
        {
            GD.PushError(exception.ToString());
            return false;
        }
        finally
        {
            Application.Viewport.Interaction.SetMode(ViewportInteractionMode.None);
            viewport.Free();
        }
    }

    private static void Send(
        ViewportInteractionHandler viewport,
        MouseButton button,
        bool pressed,
        Vector2 position,
        bool canceled = false)
    {
        using var input = new InputEventMouseButton
        {
            ButtonIndex = button,
            Pressed = pressed,
            Position = position,
            Canceled = canceled
        };
        viewport._UnhandledInput(input);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
