namespace CoaXis.Protocol.Viewer;

/// <summary>
/// IPCプロトコルのバージョン情報と互換性判定
/// </summary>
public static class IpcProtocolVersion
{
    /// <summary>
    /// 現行のIPCプロトコルバージョン
    /// </summary>
    public const string Current = "1.0.0";

    /// <summary>
    /// 指定されたバージョンが現行プロトコルと完全に一致するか判定する
    /// </summary>
    /// <param name="version">要求側が指定したプロトコルバージョン</param>
    /// <returns>完全に一致する場合は true</returns>
    public static bool IsCompatible(string version)
    {
        return string.Equals(Current, version, System.StringComparison.Ordinal);
    }
}