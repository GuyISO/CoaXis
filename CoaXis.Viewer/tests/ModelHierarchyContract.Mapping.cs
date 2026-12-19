using System;
using CoaXis.Protocol.Viewer;

public partial class ModelHierarchyContract
{
    private static void CheckVisibilityRoundTrip()
    {
        Guid entityId = Guid.NewGuid();
        Guid propertyId = Guid.NewGuid();
        foreach (string invalid in new[] { null, "", " ", "99", "0", "unknown", "Inherit, Visible" })
        {
            ExpectInvalid(() => Application.Model.ModelSet.Add(
                new[] { new ModelEntityDto { Id = entityId, Visibility = invalid } },
                Array.Empty<ModelPropertyDto>()));
            ExpectInvalid(() => Application.Model.ModelSet.Add(
                new[] { new ModelEntityDto { Id = entityId } },
                new[] { new ModelPropertyDto { Id = propertyId, ParentId = entityId, Visibility = invalid } }));
            Check(Application.Model.Entity.Registry.Get(entityId) == null
                && Application.Model.Property.Registry.Get(propertyId) == null,
                "不正な初期Visibilityを含む追加がモデルを変更した");
        }

        Application.Model.ModelSet.Add(
            new[] { new ModelEntityDto { Id = entityId } },
            new[] { new ModelPropertyDto { Id = propertyId, ParentId = entityId } });
        try
        {
            ModelSetPayload read = Application.Model.ModelSet.Read(new[] { entityId }, new[] { propertyId });
            Check(read.Entities[0].Visibility == "Inherit" && read.Properties[0].Visibility == "Inherit",
                "省略された初期VisibilityがInheritにならない");
            ExpectInvalid(() => Application.Model.ModelSet.Modify(
                new[] { new ModelEntityModificationDto { Id = entityId, Visibility = "99" } },
                Array.Empty<ModelPropertyModificationDto>()));
            ExpectInvalid(() => Application.Model.ModelSet.Modify(
                Array.Empty<ModelEntityModificationDto>(),
                new[] { new ModelPropertyModificationDto { Id = propertyId, Visibility = "99" } }));
            ExpectInvalid(() => Application.Model.ModelSet.Modify(
                new[] { new ModelEntityModificationDto { Id = entityId, Visibility = "Inherit, Visible" } },
                Array.Empty<ModelPropertyModificationDto>()));
            Application.Model.ModelSet.Modify(
                new[] { new ModelEntityModificationDto { Id = entityId, Visibility = null } },
                new[] { new ModelPropertyModificationDto { Id = propertyId, Visibility = null } });
            Check(Application.Model.Entity.Registry.Get(entityId).Visibility == ModelVisibility.Inherit
                && Application.Model.Property.Registry.Get(propertyId).Visibility == ModelVisibility.Inherit,
                "部分更新のnullが既存のVisibilityを変更した");
            Application.Model.ModelSet.Modify(
                new[] { new ModelEntityModificationDto { Id = entityId, Visibility = " visible " } },
                new[] { new ModelPropertyModificationDto { Id = propertyId, Visibility = "invisible" } });
            read = Application.Model.ModelSet.Read(new[] { entityId }, new[] { propertyId });
            Check(read.Entities[0].Visibility == "Visible" && read.Properties[0].Visibility == "Invisible",
                "有効なVisibilityを正規化して更新できない");
        }
        finally
        {
            Application.Model.ModelSet.Remove(new[] { entityId }, Array.Empty<Guid>());
        }
    }

    private static void CheckParticleColorMapping()
    {
        Guid propertyId = Guid.NewGuid();
        foreach ((string text, string expected) in new[]
        {
            ("", ""),
            ("  ", ""),
            (" #a1B2c3 ", "#A1B2C3")
        })
        {
            ModelProperty property = ModelPropertyMapper.Map(
                new ModelPropertyDto { Id = propertyId, ParticleColor = text });
            ModelPropertyModification modification = ModelPropertyMapper.MapModification(
                new ModelPropertyModificationDto { Id = propertyId, ParticleColor = text });
            string modifiedColor = modification.ParticleColor.HasValue
                ? "#" + modification.ParticleColor.Value.ToHtml(false).ToUpperInvariant()
                : "";
            bool resetColor = string.IsNullOrWhiteSpace(text);
            Check(ModelPropertyMapper.ToDto(property).ParticleColor == expected
                && modification.ResetParticleColor == resetColor
                && modification.ParticleColor.HasValue == !resetColor
                && modifiedColor == expected,
                "初期値と部分更新のパーティクル色の変換が一致しない");
        }

        ModelPropertyModification unchanged = ModelPropertyMapper.MapModification(
            new ModelPropertyModificationDto { Id = propertyId, ParticleColor = null });
        Check(!unchanged.ResetParticleColor && !unchanged.ParticleColor.HasValue,
            "部分更新のnullがパーティクル色を変更した");
        ExpectParticleColorInvalid(
            () => ModelPropertyMapper.Map(new ModelPropertyDto { Id = propertyId, ParticleColor = null }),
            "dto", $"ModelProperty '{propertyId}' has a null ParticleColor.");

        foreach (string invalid in new[] { "#abc", " red ", "#12345678", "#12zz00" })
        {
            string message = $"ModelProperty '{propertyId}' has an invalid ParticleColor '{invalid}'; expected '#RRGGBB'.";
            ExpectParticleColorInvalid(
                () => ModelPropertyMapper.Map(new ModelPropertyDto { Id = propertyId, ParticleColor = invalid }),
                "dto", message);
            ExpectParticleColorInvalid(
                () => ModelPropertyMapper.MapModification(
                    new ModelPropertyModificationDto { Id = propertyId, ParticleColor = invalid }),
                "colorText", message);
        }
    }

    private static void ExpectParticleColorInvalid(Action action, string parameterName, string message)
    {
        try
        {
            action();
        }
        catch (ArgumentException exception)
        {
            Check(exception.ParamName == parameterName && exception.Message.StartsWith(message, StringComparison.Ordinal),
                "パーティクル色の入力エラーが変化した");
            return;
        }

        throw new InvalidOperationException("不正なパーティクル色が受理された");
    }
}
