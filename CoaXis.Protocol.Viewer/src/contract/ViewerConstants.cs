using System;

namespace CoaXis.Protocol.Viewer;

/// <summary>
/// Viewerで使用する定数を定義するクラス。
/// </summary>
public static class ViewerConstants
{
    /// <summary>
    /// Point Entityで使用するシーンのリソースパス。
    /// </summary>
    public const string PointScenePath = "res://assets/scene/point.tscn";

    /// <summary>
    /// Vector Entityで使用するシーンのリソースパス。
    /// </summary>
    public const string VectorScenePath = "res://assets/scene/vector.tscn";

    /// <summary>
    /// Viewerが常に保持するルートEntityの識別子。
    /// </summary>
    public static readonly Guid RootModelEntityId = new("00000000-0000-0000-0000-000000000001");
}
