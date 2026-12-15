using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Misaki.HighPerformance.Mathematics;

namespace Ghost.Editor.Core.Menus;

/// <summary>
/// Engine-specific entity creation presets discovered via <see cref="EditorMenuItemAttribute"/> reflection.
/// </summary>
public static class EngineEntityMenuActions
{
    [EditorMenuItem("Hierarchy", "Create/Camera", Priority = 11, Icon = "\uE722")]
    [EditorMenuItem("Entity", "Create/Camera", Priority = 11, Icon = "\uE722")]
    public static void CreateCamera(MenuContext ctx)
    {
        var cmd = new CreateEntityCommand("Camera", ctx.TargetEntity?.Id, new Type[] { typeof(LocalTransform), typeof(LocalToWorld), typeof(Camera) }, ctx.Bridge, ctx.Selection);
        ctx.History.Execute(cmd);
    }

    [EditorMenuItem("Hierarchy", "Create/Mesh", Priority = 12, Icon = "\uE7C3")]
    [EditorMenuItem("Entity", "Create/Mesh", Priority = 12, Icon = "\uE7C3")]
    public static void CreateMesh(MenuContext ctx)
    {
        var cmd = new CreateEntityCommand("Mesh", ctx.TargetEntity?.Id, new Type[] { typeof(LocalTransform), typeof(LocalToWorld), typeof(MeshInstance) }, ctx.Bridge, ctx.Selection);
        ctx.History.Execute(cmd);
    }

    [EditorMenuItem("Hierarchy", "Create/Light/Directional Light", Priority = 13, Icon = "\uE706")]
    [EditorMenuItem("Entity", "Create/Light/Directional Light", Priority = 13, Icon = "\uE706")]
    public static void CreateDirectionalLight(MenuContext ctx)
    {
        var cmd = new CreateEntityCommand("Directional Light", ctx.TargetEntity?.Id, new Type[] { typeof(LocalTransform), typeof(LocalToWorld), typeof(DirectionalLight) }, ctx.Bridge, ctx.Selection);
        ctx.History.Execute(cmd);
    }

    [EditorMenuItem("Hierarchy", "Create/Light/Point Light", Priority = 14, Icon = "\uEA80")]
    [EditorMenuItem("Entity", "Create/Light/Point Light", Priority = 14, Icon = "\uEA80")]
    public static void CreatePointLight(MenuContext ctx)
    {
        CreateLightEntity(ctx, "Point Light", PunctualLight.CreatePoint(new float3(1f, 1f, 1f), 5.0f, 10.0f));
    }

    [EditorMenuItem("Hierarchy", "Create/Light/Spot Light", Priority = 15, Icon = "\uEA80")]
    [EditorMenuItem("Entity", "Create/Light/Spot Light", Priority = 15, Icon = "\uEA80")]
    public static void CreateSpotLight(MenuContext ctx)
    {
        CreateLightEntity(ctx, "Spot Light", PunctualLight.CreateSpot(new float3(1f, 1f, 1f), 8.0f, 15.0f, 0.35f, 0.7f));
    }

    [EditorMenuItem("Hierarchy", "Create/Light/Area Light", Priority = 16, Icon = "\uEA80")]
    [EditorMenuItem("Entity", "Create/Light/Area Light", Priority = 16, Icon = "\uEA80")]
    public static void CreateAreaLight(MenuContext ctx)
    {
        CreateLightEntity(ctx, "Area Light", PunctualLight.CreateRectangle(new float3(1f, 1f, 1f), 500.0f, 10.0f, 2.0f, 1.0f));
    }

    [EditorMenuItem("Hierarchy", "Create/Light/Tube Light", Priority = 17, Icon = "\uEA80")]
    [EditorMenuItem("Entity", "Create/Light/Tube Light", Priority = 17, Icon = "\uEA80")]
    public static void CreateTubeLight(MenuContext ctx)
    {
        CreateLightEntity(ctx, "Tube Light", PunctualLight.CreateTube(new float3(1f, 1f, 1f), 500.0f, 10.0f, 2.0f));
    }

    [EditorMenuItem("Hierarchy", "Create/Volume/Global Volume", Priority = 18, Icon = "\uEBD2")]
    [EditorMenuItem("Entity", "Create/Volume/Global Volume", Priority = 18, Icon = "\uEBD2")]
    public static void CreateGlobalVolume(MenuContext ctx)
    {
        var entity = new EntityNode(ctx.Bridge.AllocateEntityId(), "Global Volume", new List<ComponentNode>(), ctx.TargetEntity?.Id);
        var comps = new List<ComponentNode>(2);
        comps.Add(ComponentNodeFactory.CreateComponentNode(typeof(RenderVolume), entity, RenderVolume.DefaultGlobal, ctx.Bridge));
        comps.Add(ComponentNodeFactory.CreateVolumeComponentNode(entity, default, ctx.Bridge));
        entity.Components = comps;
        ctx.History.Execute(new CreateEntityCommand(entity, ctx.Bridge, ctx.Selection));
    }

    private static void CreateLightEntity(MenuContext ctx, string name, PunctualLight light)
    {
        var entity = new EntityNode(ctx.Bridge.AllocateEntityId(), name, new List<ComponentNode>(), ctx.TargetEntity?.Id);
        var comps = new List<ComponentNode>(3);
        comps.Add(ComponentNodeFactory.CreateComponentNode(typeof(LocalTransform), entity, LocalTransform.Identity, ctx.Bridge));
        comps.Add(ComponentNodeFactory.CreateComponentNode(typeof(LocalToWorld), entity, new LocalToWorld { matrix = LocalTransform.Identity.ToMatrix() }, ctx.Bridge));
        comps.Add(ComponentNodeFactory.CreateComponentNode(typeof(PunctualLight), entity, light, ctx.Bridge));
        entity.Components = comps;
        ctx.History.Execute(new CreateEntityCommand(entity, ctx.Bridge, ctx.Selection));
    }
}
