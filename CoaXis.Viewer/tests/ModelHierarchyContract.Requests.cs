using System;
using System.Collections.Generic;
using CoaXis.Protocol.Viewer;

public partial class ModelHierarchyContract
{
    private static void CheckReadAndRemoveIds(Guid parentId, Guid childId, Guid propertyId, Guid childPropertyId)
    {
        ModelSetHub modelSet = Application.Model.ModelSet;
        var empty = Array.Empty<Guid>();
        Guid missingEntityId = Guid.NewGuid();
        Guid missingPropertyId = Guid.NewGuid();
        Action<Guid[], Guid[]>[] operations =
        {
            (entityIds, propertyIds) => modelSet.Read(entityIds, propertyIds),
            (entityIds, propertyIds) => modelSet.Remove(entityIds, propertyIds)
        };
        foreach (Action<Guid[], Guid[]> operation in operations)
        {
            ExpectIdError(() => operation(null, empty), typeof(ArgumentNullException), "entityIds", null);
            ExpectIdError(() => operation(new[] { parentId }, null), typeof(ArgumentNullException), "propertyIds", null);
            ExpectIdError(() => operation(empty, empty), typeof(ArgumentException), "entityIds",
                "At least one entity id or property id is required.");
            ExpectIdError(() => operation(new[] { Guid.Empty }, empty), typeof(ArgumentException), "entityIds",
                "Ids must not contain an empty identifier.");
            ExpectIdError(() => operation(empty, new[] { Guid.Empty }), typeof(ArgumentException), "propertyIds",
                "Ids must not contain an empty identifier.");
            ExpectIdError(() => operation(new[] { missingEntityId }, null), typeof(KeyNotFoundException), null,
                $"Model target '{missingEntityId}' was not found.");
            ExpectIdError(() => operation(new[] { parentId }, new[] { missingPropertyId }), typeof(KeyNotFoundException), null,
                $"Model target '{missingPropertyId}' was not found.");
            Check(Application.Model.Entity.Registry.Get(parentId) != null
                && Application.Model.Property.Registry.Get(propertyId) != null,
                "不正なIDを含む要求が既存のモデルを変更した");
        }

        ModelSetPayload read = modelSet.Read(
            new[] { childId, parentId, childId },
            new[] { childPropertyId, propertyId, childPropertyId });
        Check(read.Entities.Count == 2 && read.Entities[0].Id == childId && read.Entities[1].Id == parentId
            && read.Properties.Count == 2 && read.Properties[0].Id == childPropertyId && read.Properties[1].Id == propertyId,
            "ReadのID重複除去または入力順が変化した");

        Guid entityId = Guid.NewGuid();
        Guid firstPropertyId = Guid.NewGuid();
        Guid secondPropertyId = Guid.NewGuid();
        modelSet.Add(
            new[] { new ModelEntityDto { Id = entityId } },
            new[]
            {
                new ModelPropertyDto { Id = firstPropertyId, ParentId = entityId },
                new ModelPropertyDto { Id = secondPropertyId, ParentId = firstPropertyId }
            });
        (int entityCount, int propertyCount) = modelSet.Remove(
            new[] { entityId, entityId },
            new[] { secondPropertyId, secondPropertyId });
        Check(entityCount == 1 && propertyCount == 1
            && Application.Model.Entity.Registry.Get(entityId) == null
            && Application.Model.Property.Registry.Get(firstPropertyId) == null
            && Application.Model.Property.Registry.Get(secondPropertyId) == null,
            "重複IDを含むEntity・Property同時削除の件数または連鎖削除が変化した");
    }

    private static void ExpectIdError(Action action, Type exceptionType, string parameterName, string message)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Check(exception.GetType() == exceptionType
                && (parameterName == null || (exception as ArgumentException)?.ParamName == parameterName)
                && (message == null || exception.Message.StartsWith(message, StringComparison.Ordinal)),
                "ID検証の例外または検証順が変化した");
            return;
        }

        throw new InvalidOperationException("不正なIDを含む要求が受理された");
    }
}
