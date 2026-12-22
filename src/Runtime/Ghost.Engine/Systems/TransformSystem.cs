using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Engine.Utilities;
using Ghost.Entities;

namespace Ghost.Engine.Systems;

public class TransformSystem : SystemBase
{
    private Identifier<EntityQuery> _standaloneQueryID;
    private Identifier<EntityQuery> _hierarchyQueryID;

    protected override void OnInitialize(scoped in SystemAPI systemAPI)
    {
        _standaloneQueryID = QueryBuilder.New()
            .WithAll<LocalTransform, LocalToWorld>()
            .WithAbsent<Hierarchy>()
            .Build(systemAPI.World);

        _hierarchyQueryID = QueryBuilder.New()
            .WithAll<LocalTransform, LocalToWorld, Hierarchy>()
            .Build(systemAPI.World);
    }

    protected override bool ShouldUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        ref var q1 = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_standaloneQueryID);
        if (q1.HasMatchingEntity())
        {
            return true;
        }

        ref var q2 = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_hierarchyQueryID);
        return q2.HasMatchingEntity();
    }

    protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
    {
        var em = systemAPI.World.EntityManager;
        var isFirstRun = LastSystemVersion == uint.MaxValue - 1;

        ref var standaloneQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_standaloneQueryID);
        foreach (var chunk in standaloneQuery.GetChunkIterator())
        {
            if (!isFirstRun && !chunk.HasChanged<LocalTransform>(LastSystemVersion) && !chunk.HasStructuralChanged(LastSystemVersion))
            {
                continue;
            }

            var locals = chunk.GetComponentData<LocalTransform>();
            var ltws = chunk.GetComponentDataRW<LocalToWorld>();
            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ltws[i].matrix = locals[i].ToMatrix();
            }
        }

        ref var hierarchyQuery = ref systemAPI.World.ComponentManager.GetEntityQueryReference(_hierarchyQueryID);
        var anyHierarchyChanged = isFirstRun;
        if (!anyHierarchyChanged)
        {
            foreach (var chunk in hierarchyQuery.GetChunkIterator())
            {
                if (chunk.HasChanged<LocalTransform>(LastSystemVersion) || chunk.HasChanged<Hierarchy>(LastSystemVersion) || chunk.HasStructuralChanged(LastSystemVersion))
                {
                    anyHierarchyChanged = true;
                    break;
                }
            }
        }

        if (!anyHierarchyChanged)
        {
            return;
        }

        foreach (var chunk in hierarchyQuery.GetChunkIterator())
        {
            var locals = chunk.GetComponentData<LocalTransform>();
            var hierarchies = chunk.GetComponentData<Hierarchy>();
            var entities = chunk.GetEntities();

            for (var i = 0; i < chunk.EntityCount; i++)
            {
                ref readonly var hierarchy = ref hierarchies[i];
                if (hierarchy.parent != Entity.Invalid)
                {
                    continue;
                }

                var entity = entities[i];
                var worldMatrix = locals[i].ToMatrix();
                em.GetComponent<LocalToWorld>(entity).matrix = worldMatrix;
                em.MarkChanged<LocalToWorld>(entity);

                if (hierarchy.firstChild != Entity.Invalid)
                {
                    TransformUtility.UpdateChildTransforms(em, hierarchy.firstChild, in worldMatrix, 0);
                }
            }
        }
    }
}
