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

        CheckVisibilityRoundTrip();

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

    private static void CheckVisibilityRoundTrip()
    {
        Guid entityId = Guid.NewGuid();
        Guid propertyId = Guid.NewGuid();
        var entity = new ModelEntityDto { Id = entityId, Visibility = "99" };
        var property = new ModelPropertyDto { Id = propertyId, ParentId = entityId, Visibility = "99" };

        Application.Model.ModelSet.Add(new[] { entity }, new[] { property });
        try
        {
            ModelSetPayload read = Application.Model.ModelSet.Read(new[] { entityId }, new[] { propertyId });
            Check(read.Entities[0].Visibility == "99" && read.Properties[0].Visibility == "99",
                "初期Visibilityの未定義値が読み出し時に保持されない");
            ExpectInvalid(() => Application.Model.ModelSet.Modify(
                new[] { new ModelEntityModificationDto { Id = entityId, Visibility = "99" } },
                Array.Empty<ModelPropertyModificationDto>()));
            ExpectInvalid(() => Application.Model.ModelSet.Modify(
                Array.Empty<ModelEntityModificationDto>(),
                new[] { new ModelPropertyModificationDto { Id = propertyId, Visibility = "99" } }));
        }
        finally
        {
            Application.Model.ModelSet.Remove(new[] { entityId }, Array.Empty<Guid>());
        }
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
