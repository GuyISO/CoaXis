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
