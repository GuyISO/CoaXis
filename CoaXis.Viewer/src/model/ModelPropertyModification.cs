using Godot;
using System;
using CoaXis.Protocol.Viewer;

/// <summary>
/// 検証済みのModelProperty部分更新。null の項目は変更しない。
/// </summary>
public sealed class ModelPropertyModification
{
    /// <summary>変更対象のProperty識別子</summary>
    public Guid Id { get; init; }

    /// <summary>新しいProperty種別</summary>
    public string PropertyType { get; init; }

    /// <summary>新しい値の型</summary>
    public string ValueType { get; init; }

    /// <summary>新しい値</summary>
    public string Value { get; init; }

    /// <summary>新しい表示設定</summary>
    public ModelVisibility? Visibility { get; init; }

    /// <summary>新しいアイコンID</summary>
    public string IconId { get; init; }

    /// <summary>パーティクル色を既定色へ戻す場合はtrue。</summary>
    public bool ResetParticleColor { get; init; }

    /// <summary>nullは変更なし。値がある場合はその色を設定する。</summary>
    public Color? ParticleColor { get; init; }

    /// <summary>新しいパーティクル発生源。</summary>
    public ModelParticleEmitterType? ParticleEmitterType { get; init; }

    /// <summary>新しいパーティクル挙動。</summary>
    public ModelParticleBehaviorType? ParticleBehaviorType { get; init; }

    /// <summary>新しいパーティクルテクスチャID。nullは変更なし。</summary>
    public string ParticleTextureId { get; init; }
}
