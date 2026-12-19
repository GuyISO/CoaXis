using CoaXis.Protocol.Viewer;
using Godot;
using System;
using System.Text.RegularExpressions;

/// <summary>
/// モデル属性DTOをModelPropertyへ変換する
/// </summary>
public static partial class ModelPropertyMapper
{
    #region Methods

    /// <summary>
    /// DTOをModelPropertyへ変換する
    /// </summary>
    /// <param name="dto">変換元のモデル属性DTO</param>
    /// <returns>変換済みのModelProperty</returns>
    /// <exception cref="ArgumentNullException">dtoがnullの場合</exception>
    /// <exception cref="ArgumentException">アイコンID、パーティクルの種類または色が不正な場合</exception>
    public static ModelProperty Map(ModelPropertyDto dto)
    {
        if (dto == null)
        {
            throw new ArgumentNullException(nameof(dto));
        }

        if (dto.IconId == null || (!string.IsNullOrEmpty(dto.IconId) && !ModelIconId.IsValid(dto.IconId)))
        {
            throw new ArgumentException(
                $"ModelProperty '{dto.Id}' has an invalid IconId '{dto.IconId}'.",
                nameof(dto));
        }

        string particleTextureId = dto.ParticleTextureId?.Trim();
        if (particleTextureId == null || (particleTextureId.Length > 0 && !ModelParticleTextureId.IsValid(particleTextureId)))
        {
            throw new ArgumentException(
                $"ModelProperty '{dto.Id}' has an invalid ParticleTextureId '{dto.ParticleTextureId}'.",
                nameof(dto));
        }

        ModelParticleEmitterType particleEmitterType = ParseParticleEmitterType(dto);
        ModelParticleBehaviorType particleBehaviorType = ParseParticleBehaviorType(dto);
        if ((particleEmitterType == ModelParticleEmitterType.None)
            != (particleBehaviorType == ModelParticleBehaviorType.None))
        {
            throw new ArgumentException(
                $"ModelProperty '{dto.Id}' must specify both ParticleEmitterType and ParticleBehaviorType, or set both to None.",
                nameof(dto));
        }

        Guid resolvedParentId = dto.ParentId ?? Guid.Empty;
        return new ModelProperty(
            dto.Id,
            resolvedParentId,
            dto.PropertyType,
            dto.ValueType,
            dto.Value,
            ModelVisibilityResolver.Parse(dto.Visibility),
            dto.IconId,
            particleEmitterType,
            particleBehaviorType,
            ParseParticleColor(dto),
            particleTextureId);
    }

    /// <summary>
    /// 部分更新DTOを検証し、更新内容へ変換する
    /// </summary>
    /// <param name="dto">変換元の部分更新DTO</param>
    /// <returns>検証済みの更新内容</returns>
    /// <exception cref="ArgumentNullException">dtoがnullの場合</exception>
    /// <exception cref="ArgumentException">ID、アイコンID、表示設定、パーティクル色またはパーティクル設定が不正な場合</exception>
    public static ModelPropertyModification MapModification(ModelPropertyModificationDto dto)
    {
        if (dto == null)
        {
            throw new ArgumentNullException(nameof(dto));
        }

        if (dto.Id == Guid.Empty)
        {
            throw new ArgumentException("ModelPropertyModificationDto.Id must not be empty.", nameof(dto));
        }

        if (dto.IconId != null && (!string.IsNullOrEmpty(dto.IconId) && !ModelIconId.IsValid(dto.IconId)))
        {
            throw new ArgumentException(
                $"ModelProperty '{dto.Id}' has an invalid IconId '{dto.IconId}'.",
                nameof(dto));
        }

        ModelParticleEmitterType? emitter = null;
        if (dto.ParticleEmitterType != null)
        {
            if (!TryParseEnumName(dto.ParticleEmitterType, out ModelParticleEmitterType parsedEmitter))
            {
                throw new ArgumentException($"Invalid ParticleEmitterType '{dto.ParticleEmitterType}'.", nameof(dto));
            }
            emitter = parsedEmitter;
        }

        ModelParticleBehaviorType? behavior = null;
        if (dto.ParticleBehaviorType != null)
        {
            if (!TryParseEnumName(dto.ParticleBehaviorType, out ModelParticleBehaviorType parsedBehavior))
            {
                throw new ArgumentException($"Invalid ParticleBehaviorType '{dto.ParticleBehaviorType}'.", nameof(dto));
            }
            behavior = parsedBehavior;
        }

        string textureId = dto.ParticleTextureId?.Trim();
        if (textureId != null && textureId.Length > 0 && !ModelParticleTextureId.IsValid(textureId))
        {
            throw new ArgumentException($"Invalid ParticleTextureId '{dto.ParticleTextureId}'.", nameof(dto));
        }

        bool resetParticleColor = dto.ParticleColor != null && string.IsNullOrWhiteSpace(dto.ParticleColor);
        return new ModelPropertyModification
        {
            Id = dto.Id,
            PropertyType = dto.PropertyType,
            ValueType = dto.ValueType,
            Value = dto.Value,
            Visibility = dto.Visibility == null ? null : ModelVisibilityResolver.ParseStrict(dto.Visibility),
            IconId = dto.IconId,
            ResetParticleColor = resetParticleColor,
            ParticleColor = dto.ParticleColor == null || resetParticleColor
                ? null
                : ParseParticleColorText(dto.Id, dto.ParticleColor),
            ParticleEmitterType = emitter,
            ParticleBehaviorType = behavior,
            ParticleTextureId = textureId
        };
    }

    /// <summary>
    /// ModelPropertyを外部向けDTOへ変換する
    /// </summary>
    /// <param name="property">変換元のモデル属性</param>
    /// <returns>モデル属性DTO</returns>
    /// <exception cref="ArgumentNullException">propertyがnullの場合</exception>
    public static ModelPropertyDto ToDto(ModelProperty property)
    {
        if (property == null)
        {
            throw new ArgumentNullException(nameof(property));
        }

        return new ModelPropertyDto
        {
            Id = property.Id,
            ParentId = property.ParentId == Guid.Empty ? null : property.ParentId,
            PropertyType = property.PropertyType,
            ValueType = property.ValueType,
            Value = property.Value,
            Visibility = property.Visibility.ToString(),
            IconId = property.IconId,
            ParticleEmitterType = property.ParticleEmitterType.ToString(),
            ParticleBehaviorType = property.ParticleBehaviorType.ToString(),
            ParticleTextureId = property.ParticleTextureId,
            ParticleColor = property.ParticleColor.HasValue ? "#" + property.ParticleColor.Value.ToHtml(false).ToUpperInvariant() : string.Empty
        };
    }

    #endregion

    #region Helpers

    /// <summary>
    /// パーティクルの色文字列を解析する、空の場合は null（既定色）を返す
    /// </summary>
    private static Color? ParseParticleColorText(Guid propertyId, string colorText)
    {
        if (TryParseParticleColor(colorText, out Color? color))
        {
            return color;
        }

        throw new ArgumentException(
            $"ModelProperty '{propertyId}' has an invalid ParticleColor '{colorText}'; expected '#RRGGBB'.",
            nameof(colorText));
    }

    /// <summary>
    /// パーティクル発生源名を列挙値へ変換する
    /// </summary>
    private static ModelParticleEmitterType ParseParticleEmitterType(ModelPropertyDto dto)
    {
        if (!TryParseEnumName(dto.ParticleEmitterType, out ModelParticleEmitterType emitterType))
        {
            throw new ArgumentException(
                $"ModelProperty '{dto.Id}' has an invalid ParticleEmitterType '{dto.ParticleEmitterType}'; expected None, Point, Box, Sphere or Surface.",
                nameof(dto));
        }

        return emitterType;
    }

    /// <summary>
    /// パーティクル挙動名を列挙値へ変換する
    /// </summary>
    private static ModelParticleBehaviorType ParseParticleBehaviorType(ModelPropertyDto dto)
    {
        if (!TryParseEnumName(dto.ParticleBehaviorType, out ModelParticleBehaviorType behaviorType))
        {
            throw new ArgumentException(
                $"ModelProperty '{dto.Id}' has an invalid ParticleBehaviorType '{dto.ParticleBehaviorType}'; expected None, Disperse, Sparkle or Emerge.",
                nameof(dto));
        }

        return behaviorType;
    }

    /// <summary>
    /// enumの定義名として有効な文字列を大文字小文字を区別せず列挙値に変換する
    /// </summary>
    private static bool TryParseEnumName<TEnum>(string value, out TEnum parsed)
        where TEnum : struct, Enum
    {
        string name = value?.Trim();
        if (Enum.TryParse(name, ignoreCase: true, out parsed)
            && Enum.IsDefined(parsed)
            && string.Equals(Enum.GetName(parsed), name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        parsed = default;
        return false;
    }

    /// <summary>
    /// パーティクルの色文字列を解析する、空の場合は null（既定色）を返す
    /// </summary>
    private static Color? ParseParticleColor(ModelPropertyDto dto)
    {
        if (dto.ParticleColor == null)
        {
            throw new ArgumentException($"ModelProperty '{dto.Id}' has a null ParticleColor.", nameof(dto));
        }

        if (TryParseParticleColor(dto.ParticleColor, out Color? color))
        {
            return color;
        }

        throw new ArgumentException(
            $"ModelProperty '{dto.Id}' has an invalid ParticleColor '{dto.ParticleColor}'; expected '#RRGGBB'.",
            nameof(dto));
    }

    /// <summary>
    /// パーティクル色文字列を既定色またはRGB色へ変換する。
    /// </summary>
    private static bool TryParseParticleColor(string colorText, out Color? color)
    {
        string text = colorText.Trim();
        if (text.Length == 0)
        {
            color = null;
            return true;
        }

        if (HexColorPattern().IsMatch(text))
        {
            color = Color.FromHtml(text);
            return true;
        }

        color = null;
        return false;
    }

    /// <summary>
    /// パーティクル色の形式（#RRGGBB）に一致する正規表現を取得する
    /// </summary>
    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColorPattern();

    #endregion
}
