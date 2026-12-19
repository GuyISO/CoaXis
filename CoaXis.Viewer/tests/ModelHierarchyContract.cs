using System;
using CoaXis.Protocol.Viewer;
using Godot;

/// <summary>モデル階層の検証と集合操作の契約を検証する。</summary>
public partial class ModelHierarchyContract : Node
{
    /// <summary>モデル階層の契約を検証する。</summary>
    public bool Run()
    {
        try
        {
            RunChecks();
            return true;
        }
        catch (Exception exception)
        {
            GD.PushError(exception.ToString());
            return false;
        }
        finally
        {
            Application.Model.ModelSet.Clear();
        }
    }

    private static void RunChecks()
    {
        Guid parentId = Guid.NewGuid();
        Guid childId = Guid.NewGuid();
        Guid propertyId = Guid.NewGuid();
        Guid childPropertyId = Guid.NewGuid();
        var entities = new[]
        {
            new ModelEntityDto { Id = childId, ParentId = parentId },
            new ModelEntityDto { Id = parentId }
        };
        var properties = new[]
        {
            new ModelPropertyDto { Id = childPropertyId, ParentId = propertyId },
            new ModelPropertyDto { Id = propertyId, ParentId = childId }
        };

        Application.Model.ModelSet.Replace(ModelFactory.CreateModelSet(entities, properties));
        Check(Application.Model.Entity.Registry.Get(childId).Parent.Id == parentId,
            "子Entityが親Entityに接続されない");
        Check(Application.Model.Property.Registry.Get(childPropertyId).ParentProperty.Id == propertyId,
            "子Propertyが親Propertyに接続されない");

        Guid newEntityId = Guid.NewGuid();
        ExpectInvalid(() => Application.Model.ModelSet.Add(
            new[] { new ModelEntityDto { Id = newEntityId, ParentId = parentId } },
            new[] { new ModelPropertyDto { Id = Guid.NewGuid(), ParentId = Guid.NewGuid() } }));
        Check(Application.Model.Entity.Registry.Get(newEntityId) == null,
            "不正なPropertyを含む追加がEntityを変更した");
        Check(Application.Model.Entity.Registry.Get(childId) != null
            && Application.Model.Property.Registry.Get(childPropertyId) != null,
            "不正な追加が既存の階層を変更した");

        ExpectInvalid(() => Application.Model.ModelSet.Modify(
            new[] { new ModelEntityModificationDto { Id = parentId, Visibility = "Visible" } },
            new[] { new ModelPropertyModificationDto { Id = propertyId, Visibility = "99" } }));
        Check(Application.Model.Entity.Registry.Get(parentId).Visibility == ModelVisibility.Inherit
            && Application.Model.Property.Registry.Get(propertyId).Visibility == ModelVisibility.Inherit,
            "不正なProperty更新がモデルの表示状態を変更した");

        ExpectInvalid(() => ModelFactory.CreateModelSet(
            new[] { new ModelEntityDto { Id = Guid.NewGuid(), ParentId = Guid.NewGuid() } },
            Array.Empty<ModelPropertyDto>()));
        ExpectInvalid(() => ModelFactory.CreateModelSet(
            new[]
            {
                new ModelEntityDto { Id = parentId, ParentId = childId },
                new ModelEntityDto { Id = childId, ParentId = parentId }
            },
            Array.Empty<ModelPropertyDto>()));
        ExpectInvalid(() => ModelFactory.CreateModelSet(
            new[] { new ModelEntityDto { Id = parentId } },
            new[] { new ModelPropertyDto { Id = parentId, ParentId = parentId } }));
        ExpectInvalid(() => ModelFactory.CreateModelSet(
            new[] { new ModelEntityDto { Id = parentId } },
            new[] { new ModelPropertyDto { Id = propertyId } }));
        ExpectInvalid(() => ModelFactory.CreateModelSet(
            new[] { new ModelEntityDto { Id = parentId } },
            new[]
            {
                new ModelPropertyDto { Id = propertyId, ParentId = childPropertyId },
                new ModelPropertyDto { Id = childPropertyId, ParentId = propertyId }
            }));

        CheckAdditions(parentId, childId, propertyId, childPropertyId);
        CheckReadAndRemoveIds(parentId, childId, propertyId, childPropertyId);
        CheckVisibilityRoundTrip();
        CheckParticleColorMapping();
        CheckEditableModifications(parentId, childId, propertyId);

        Application.Model.ModelSet.Remove(new[] { parentId }, Array.Empty<Guid>());
        Check(Application.Model.Entity.Registry.Get(parentId) == null
            && Application.Model.Entity.Registry.Get(childId) == null
            && Application.Model.Property.Registry.Get(propertyId) == null
            && Application.Model.Property.Registry.Get(childPropertyId) == null,
            "Entity削除が子孫EntityとPropertyへ連鎖しない");

        var entity = ModelEntityMapper.Map(new ModelEntityDto { ScenePath = "res://missing.scn" });
        ExpectInvalidTransition(entity.BeginLoading);
        entity.InitializeForRegistration();
        entity.MarkRegistered();
        ExpectInvalidTransition(entity.MarkLoaded);
        entity.BeginLoading();
        entity.MarkLoadFailed();
        entity.ResetLoadState();
        entity.BeginLoading();
        entity.MarkLoaded();
        entity.MarkDisposed();
        Check(entity.Status == ModelStatus.Disposed, "再ロード後にEntityが破棄状態へ遷移しない");
        ExpectInvalidTransition(entity.BeginLoading);
    }

    private static void CheckEditableModifications(Guid parentId, Guid childId, Guid propertyId)
    {
        ModelEntity parent = Application.Model.Entity.Registry.Get(parentId);
        ModelEntity child = Application.Model.Entity.Registry.Get(childId);
        ModelProperty property = Application.Model.Property.Registry.Get(propertyId);
        string originalParentName = parent.Name;
        string originalParentType = parent.Type;
        string originalPropertyType = property.PropertyType;
        Vector3 originalPosition = parent.Position;
        Vector3 originalChildPosition = child.Position;
        parent.SetScenePath("res://old.scn");
        var oldScene = new Node();
        parent.Node.AttachScene(oldScene);

        ExpectInvalid(() => Application.Model.ModelSet.Modify(
            new[] { new ModelEntityModificationDto { Id = parentId, Name = "Invalid update", IconId = "invalid" } },
            new[] { new ModelPropertyModificationDto { Id = propertyId, PropertyType = "Invalid update", IconId = "invalid" } }));
        Check(parent.Name == originalParentName && parent.Type == originalParentType
            && property.PropertyType == originalPropertyType,
            "不正なアイコンIDによりEntityまたはPropertyのメタデータが変更された");

        ExpectInvalid(() => Application.Model.ModelSet.Modify(
            new[]
            {
                new ModelEntityModificationDto { Id = parentId, ScenePath = "", Position = new[] { 10f, 20f, 30f } },
                new ModelEntityModificationDto { Id = childId, Position = new[] { 40f, 50f, 60f } }
            },
            new[] { new ModelPropertyModificationDto { Id = propertyId, ParticleEmitterType = "Point" } }));
        Check(parent.ScenePath == "res://old.scn" && parent.Position == originalPosition && child.Position == originalChildPosition
            && oldScene.GetParent() == parent.Node,
            "不正なパーティクル設定によりSceneまたは位置が変更された");

        Application.Model.ModelSet.Modify(
            new[]
            {
                new ModelEntityModificationDto
                {
                    Id = parentId, Type = "Assembly", Name = "Updated parent", IconId = ModelIconId.Product,
                    ScenePath = "", Position = new[] { 10f, 20f, 30f }
                },
                new ModelEntityModificationDto
                {
                    Id = childId, Type = "Part", Name = "Updated child", IconId = ModelIconId.Component,
                    Position = new[] { 40f, 50f, 60f }
                }
            },
            new[] { new ModelPropertyModificationDto
            {
                Id = propertyId, PropertyType = "Material", ValueType = "string", IconId = ModelIconId.Point,
                ParticleColor = "#123456", ParticleEmitterType = "Point",
                ParticleBehaviorType = "Sparkle", ParticleTextureId = "Star"
            } });
        ModelSetPayload read = Application.Model.ModelSet.Read(new[] { parentId, childId }, new[] { propertyId });
        Check(parent.ScenePath == "" && oldScene.GetParent() == null && parent.Node.SceneRoot == null
            && ReferenceEquals(child.Parent, parent) && ReferenceEquals(child.Node.GetParent(), parent.Node)
            && ReferenceEquals(Application.Model.Property.Registry.Get(propertyId), property)
            && parent.Type == "Assembly" && parent.Name == "Updated parent" && parent.IconId == ModelIconId.Product
            && child.Type == "Part" && child.Name == "Updated child" && child.IconId == ModelIconId.Component
            && property.PropertyType == "Material" && property.ValueType == "string" && property.IconId == ModelIconId.Point
            && read.Entities[0].Type == "Assembly" && read.Entities[0].Name == "Updated parent"
            && read.Entities[0].IconId == ModelIconId.Product
            && read.Entities[1].Type == "Part" && read.Entities[1].Name == "Updated child"
            && read.Entities[1].IconId == ModelIconId.Component
            && read.Properties[0].PropertyType == "Material" && read.Properties[0].ValueType == "string"
            && read.Properties[0].IconId == ModelIconId.Point
            && read.Properties[0].ParticleColor == "#123456"
            && Math.Abs(read.Entities[0].Position[0] - 10f) < 0.001f && read.Entities[0].ScenePath == ""
            && Math.Abs(read.Entities[1].Position[0] - 40f) < 0.001f
            && read.Properties[0].ParticleEmitterType == "Point"
            && read.Properties[0].ParticleBehaviorType == "Sparkle"
            && read.Properties[0].ParticleTextureId == "Star",
            "Scene削除または一括変更の読み出しが不正");

        Application.Model.ModelSet.Modify(
            Array.Empty<ModelEntityModificationDto>(),
            new[] { new ModelPropertyModificationDto { Id = propertyId, ParticleTextureId = "" } });
        Check(!property.IsParticleEnabled && property.ParticleNode == null
            && property.ParticleColor.HasValue
            && ModelPropertyMapper.ToDto(property).ParticleColor == "#123456",
            "空テクスチャによるパーティクル無効化が反映されない");

        Application.Model.ModelSet.Modify(
            Array.Empty<ModelEntityModificationDto>(),
            new[] { new ModelPropertyModificationDto { Id = propertyId, ParticleColor = "" } });
        Check(!property.ParticleColor.HasValue,
            "空文字によるパーティクル色のリセットが反映されない");
    }

    private static void CheckAdditions(Guid parentId, Guid childId, Guid propertyId, Guid childPropertyId)
    {
        var existingEntities = new[]
        {
            Application.Model.Entity.Registry.Get(parentId),
            Application.Model.Entity.Registry.Get(childId)
        };
        var existingProperties = new[]
        {
            Application.Model.Property.Registry.Get(propertyId),
            Application.Model.Property.Registry.Get(childPropertyId)
        };
        Guid newEntityId = Guid.NewGuid();
        Guid newChildEntityId = Guid.NewGuid();
        Guid newPropertyId = Guid.NewGuid();
        Guid newChildPropertyId = Guid.NewGuid();
        var entities = ModelFactory.CreateEntityAdditions(
            new[]
            {
                new ModelEntityDto { Id = newEntityId, ParentId = childId },
                new ModelEntityDto { Id = newChildEntityId, ParentId = newEntityId }
            },
            existingEntities);
        var properties = ModelFactory.CreatePropertyAdditions(
            new[]
            {
                new ModelPropertyDto { Id = newPropertyId, ParentId = childPropertyId },
                new ModelPropertyDto { Id = newChildPropertyId, ParentId = newPropertyId }
            },
            existingProperties);
        Check(entities.Count == 2 && entities[0].Id == newEntityId && entities[0].ParentId == childId
            && entities[1].Id == newChildEntityId && entities[1].ParentId == newEntityId,
            "既存Entityを親とする追加の検証に失敗した");
        Check(properties.Count == 2 && properties[0].Id == newPropertyId && properties[0].ParentId == childPropertyId
            && properties[1].Id == newChildPropertyId && properties[1].ParentId == newPropertyId,
            "既存Propertyを親とする追加の検証に失敗した");

        ExpectRegisteredId(
            () => ModelFactory.CreateEntityAdditions(
                new[] { new ModelEntityDto { Id = newEntityId }, new ModelEntityDto { Id = childId } },
                existingEntities),
            "ModelEntity", childId, "entityDtos");
        ExpectRegisteredId(
            () => ModelFactory.CreatePropertyAdditions(
                new[]
                {
                    new ModelPropertyDto { Id = newPropertyId, ParentId = propertyId },
                    new ModelPropertyDto { Id = childPropertyId, ParentId = propertyId }
                },
                existingProperties),
            "ModelProperty", childPropertyId, "propertyDtos");
    }

    private static void ExpectRegisteredId(Action action, string modelName, Guid id, string parameterName)
    {
        try
        {
            action();
        }
        catch (ArgumentException exception)
        {
            Check(exception.ParamName == parameterName
                && exception.Message.StartsWith($"{modelName} ID '{id}' is already registered.", StringComparison.Ordinal),
                "既存IDとの重複エラーが変化した");
            return;
        }

        throw new InvalidOperationException("既存IDとの重複が受理された");
    }

    private static void ExpectInvalid(Action action)
    {
        try
        {
            action();
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException("不正なモデル階層が受理された");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void ExpectInvalidTransition(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException)
        {
            return;
        }

        throw new InvalidOperationException("不正な状態遷移が受理された");
    }
}
