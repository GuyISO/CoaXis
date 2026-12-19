using Godot;

/// <summary>テスト起動時に既定のIPCサーバーを自動起動させない。</summary>
public partial class TestIpcIsolation : RefCounted
{
    private bool _originalAutoStart;
    private bool _configured;

    /// <summary>設定読込後かつIPC初期化前に自動起動を無効化する。</summary>
    public bool DisableAutomaticServer()
    {
        if (Application.Settings == null || Application.Ipc == null || Application.Ipc.IsNodeReady())
        {
            return false;
        }

        _originalAutoStart = Application.Settings.Current.Ipc.StartPipeServerOnReady;
        Application.Settings.Current.Ipc.StartPipeServerOnReady = false;
        _configured = true;
        return true;
    }

    /// <summary>IPCサーバーが未起動であることを確認し、元の設定値を復元する。</summary>
    public bool RestoreSetting()
    {
        if (!_configured || Application.Settings.Current.Ipc.StartPipeServerOnReady
            || Application.Ipc.IsPipeServerRunning)
        {
            return false;
        }

        Application.Settings.Current.Ipc.StartPipeServerOnReady = _originalAutoStart;
        return true;
    }
}
