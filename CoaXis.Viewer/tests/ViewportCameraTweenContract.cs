using System;
using System.Threading.Tasks;
using Godot;

/// <summary>カメラ操作とTweenの競合を検証する。</summary>
public partial class ViewportCameraTweenContract : Node
{
    /// <summary>カメラTweenの契約を検証する。</summary>
    public async void Run()
    {
        var camera = Application.Viewport.Camera;
        var settings = Application.Settings.Current.Camera;
        float duration = settings.TweenDuration;
        Vector3 position = camera.Position;
        Quaternion rotation = camera.Rotation;
        float distance = camera.Distance;
        float size = camera.Size;
        float fov = camera.Fov;
        try
        {
            settings.TweenDuration = 0.8f;
            await CheckImmediateOverrides(camera);
            await CheckTweenReplacement(camera);
            await CheckDistanceTweenReplacement(camera);
            GD.Print("Viewport camera tween contract passed.");
            GetTree().Quit(0);
        }
        catch (Exception exception)
        {
            GD.PushError(exception.ToString());
            GetTree().Quit(1);
        }
        finally
        {
            camera.MovePositionTo(position);
            camera.MoveRotationTo(rotation);
            camera.SetDistance(distance);
            camera.SetSizeTo(size);
            camera.SetFov(fov);
            settings.TweenDuration = duration;
        }
    }

    private async Task CheckImmediateOverrides(ViewportCameraHub camera)
    {
        camera.MovePositionTo(Vector3.Zero);
        camera.MoveRotationTo(Quaternion.Identity);
        camera.SetDistance(5f);
        camera.SetSizeTo(1f);
        camera.SetFov(35f);
        camera.MovePositionTo(new Vector3(10f, 0f, 0f), true);
        camera.MoveRotationTo(new Quaternion(Vector3.Up, 1f), true);
        camera.SetDistance(10f, true);
        camera.SetSizeTo(10f, true);
        camera.SetFov(70f, true);
        await Wait(0.1);

        var expectedPosition = new Vector3(-2f, 3f, 4f);
        var expectedRotation = new Quaternion(Vector3.Right, 0.5f);
        camera.MovePositionTo(expectedPosition);
        camera.MoveRotationTo(expectedRotation);
        camera.SetDistance(3f);
        camera.SetSizeTo(2f);
        camera.SetFov(45f);
        await Wait(0.9);

        Check(camera.Position.IsEqualApprox(expectedPosition), "即時移動後に古い位置Tweenが上書きした");
        Check(camera.Rotation.IsEqualApprox(expectedRotation), "即時回転後に古い回転Tweenが上書きした");
        Check(Mathf.IsEqualApprox(camera.Distance, 3f), "即時変更後に古い距離Tweenが上書きした");
        Check(Mathf.IsEqualApprox(camera.Size, 2f), "即時変更後に古いサイズTweenが上書きした");
        Check(Mathf.IsEqualApprox(camera.Fov, 45f), "即時変更後に古い視野角Tweenが上書きした");
    }

    private async Task CheckTweenReplacement(ViewportCameraHub camera)
    {
        camera.MovePositionTo(Vector3.Zero);
        camera.MoveRotationTo(Quaternion.Identity);
        camera.SetDistance(5f);
        camera.SetSizeTo(1f);
        camera.SetFov(35f);
        camera.MovePositionTo(new Vector3(10f, 0f, 0f), true);
        camera.MoveRotationTo(new Quaternion(Vector3.Up, 1f), true);
        camera.SetDistance(9f, true);
        camera.SetSizeTo(10f, true);
        camera.SetFov(70f, true);
        await Wait(0.1);
        float start = camera.Position.X;
        float startAngle = camera.Rotation.AngleTo(Quaternion.Identity);
        float startSize = camera.Size;
        float startFov = camera.Fov;
        Check(start > 0f && start < 10f, "置換前の位置Tweenが実行中ではない");

        bool oldPositionObserved = false;
        bool oldRotationObserved = false;
        bool oldSizeObserved = false;
        bool oldFovObserved = false;
        void OnPositionNotified()
        {
            oldPositionObserved |= camera.Position.X > start + 0.0001f;
        }
        void OnRotationNotified()
        {
            oldRotationObserved |= camera.Rotation.AngleTo(Quaternion.Identity) > startAngle + 0.0001f;
        }
        void OnSizeNotified()
        {
            oldSizeObserved |= camera.Size > startSize + 0.0001f;
        }
        void OnFovNotified()
        {
            oldFovObserved |= camera.Fov > startFov + 0.0001f;
        }

        camera.PositionNotified += OnPositionNotified;
        camera.RotationNotified += OnRotationNotified;
        camera.SizeNotified += OnSizeNotified;
        camera.FovNotified += OnFovNotified;
        try
        {
            camera.MovePositionTo(new Vector3(-10f, 0f, 0f), true);
            camera.MoveRotationTo(Quaternion.Identity, true);
            camera.SetSizeTo(0.5f, true);
            camera.SetFov(20f, true);
            await Wait(0.9);
        }
        finally
        {
            camera.PositionNotified -= OnPositionNotified;
            camera.RotationNotified -= OnRotationNotified;
            camera.SizeNotified -= OnSizeNotified;
            camera.FovNotified -= OnFovNotified;
        }

        Check(!oldPositionObserved, "新しいTweenの開始後に古い位置Tweenが通知された");
        Check(!oldRotationObserved, "新しいTweenの開始後に古い回転Tweenが通知された");
        Check(!oldSizeObserved, "新しいTweenの開始後に古いサイズTweenが通知された");
        Check(!oldFovObserved, "新しいTweenの開始後に古い視野角Tweenが通知された");
        Check(camera.Position.IsEqualApprox(new Vector3(-10f, 0f, 0f)), "新しい位置Tweenの目標に到達しない");
        Check(camera.Rotation.IsEqualApprox(Quaternion.Identity), "新しい回転Tweenの目標に到達しない");
        Check(Mathf.IsEqualApprox(camera.Size, 0.5f), "新しいサイズTweenの目標に到達しない");
        Check(Mathf.IsEqualApprox(camera.Fov, 20f), "新しい視野角Tweenの目標に到達しない");
        Check(Mathf.IsEqualApprox(camera.Distance, 9f), "位置Tweenの置換で距離Tweenが中断された");
    }

    private async Task CheckDistanceTweenReplacement(ViewportCameraHub camera)
    {
        camera.SetDistance(5f);
        camera.SetDistance(10f, true);
        await Wait(0.1);
        float start = camera.Distance;
        Check(start > 5f && start < 10f, "置換前の距離Tweenが実行中ではない");
        bool oldDistanceObserved = false;
        void OnDistanceNotified()
        {
            oldDistanceObserved |= camera.Distance > start + 0.0001f;
        }

        camera.DistanceNotified += OnDistanceNotified;
        try
        {
            camera.SetDistance(3f, true);
            await Wait(0.9);
        }
        finally
        {
            camera.DistanceNotified -= OnDistanceNotified;
        }

        Check(!oldDistanceObserved, "新しいTweenの開始後に古い距離Tweenが通知された");
        Check(Mathf.IsEqualApprox(camera.Distance, 3f), "新しい距離Tweenの目標に到達しない");
    }

    private async Task Wait(double seconds)
    {
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
