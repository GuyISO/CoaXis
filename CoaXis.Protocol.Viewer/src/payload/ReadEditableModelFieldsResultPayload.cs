using System.Collections.Generic;

namespace CoaXis.Protocol.Viewer;

/// <summary>編集可能なモデル項目の説明。</summary>
public sealed class EditableModelField
{
    /// <summary>対象種別（entityまたはproperty）。</summary>
    public string Target { get; init; } = string.Empty;

    /// <summary>JSONプロパティ名。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>JSON値の型。</summary>
    public string Type { get; init; } = string.Empty;

    /// <summary>値の制約と空文字の意味。</summary>
    public string Description { get; init; } = string.Empty;
}

/// <summary>編集可能なモデル項目一覧を含む成功応答。</summary>
public sealed class ReadEditableModelFieldsResultPayload : IpcResultPayload
{
    /// <summary>項目を省略またはnullにした場合の扱い。</summary>
    public string NullBehavior { get; init; } = "省略またはnullは変更しない。";

    /// <summary>編集可能な項目の一覧。</summary>
    public IReadOnlyList<EditableModelField> Fields { get; init; } = System.Array.Empty<EditableModelField>();
}
