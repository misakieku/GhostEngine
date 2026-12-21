using Ghost.Core;
using Ghost.Engine.Components;
using Ghost.Entities;
using Ghost.Graphics;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Ghost.Graphics.Services;
using Misaki.HighPerformance.LowLevel;
using Misaki.HighPerformance.Mathematics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Ghost.Engine.Streaming;

internal sealed class LoadedPrefabData
{
    public PrefabContentHeader Header;
    public Identifier<IComponent>[] ComponentTypes = Array.Empty<Identifier<IComponent>>();
    public LoadedPrefabEntity[] Entities = Array.Empty<LoadedPrefabEntity>();
    public PrefabMeshMaterialFixup[] MeshMaterialFixups = Array.Empty<PrefabMeshMaterialFixup>();
    public int[] MaterialDependencyIndices = Array.Empty<int>();
}

internal struct LoadedPrefabEntity
{
    public PrefabEntityHeader Header;
    public Identifier<IComponent>[] ComponentIDs;
    public byte[][] ComponentData;
}

internal unsafe class PrefabAssetEntry : AssetEntry, ILoadableAssetEntry
{
    private LoadedPrefabData? _prefabData;

    internal LoadedPrefabData? PrefabData => _prefabData;
    internal bool IsReadyWithData => State == AssetState.Ready && _prefabData != null;
    internal new ResourceManager ResourceManager => base.ResourceManager;

    public PrefabAssetEntry(AssetManager manager, IResourceDatabase resourceDatabase, ResourceManager resourceManager, Guid assetId, Guid[] dependencies, string assetName)
        : base(manager, resourceDatabase, resourceManager, assetId, AssetType.EntityPrefab, dependencies, assetName)
    {
    }

    public override void ReadAssetData(Span<byte> dst)
    {
        throw new NotSupportedException("Use PrefabUtility.Instantiate to instantiate an EntityPrefab.");
    }

    public override void ReadAssetData<T>(ref T dst)
    {
        if (typeof(T) == typeof(IAssetEntry) || typeof(T) == typeof(PrefabAssetEntry))
        {
            dst = (T)(object)this;
            return;
        }

        throw new NotSupportedException("Use PrefabUtility.Instantiate to instantiate an EntityPrefab.");
    }

    protected override void OnReleaseResource()
    {
        Volatile.Write(ref _prefabData, null);
    }

    internal override Result ReplaceFrom(AssetEntry stagingEntry, scoped in RenderContext context, ICommandBuffer? commandBuffer)
    {
        var staging = (PrefabAssetEntry)stagingEntry;
        Volatile.Write(ref _prefabData, staging._prefabData);
        staging._prefabData = null;
        return Result.Success();
    }

    public Result OnLoadContent([Owner] ref AssetPayload payload)
    {
        try
        {
            if (payload.Size < sizeof(PrefabContentHeader))
            {
                return Result.Failure("Prefab payload is too small to contain a header.");
            }

            var header = payload.Read<PrefabContentHeader>(0);
            if (header.magic != PrefabContentHeader.MAGIC)
            {
                return Result.Failure($"Unexpected prefab header magic: 0x{header.magic:X8}.");
            }

            if (header.version != PrefabContentHeader.VERSION)
            {
                return Result.Failure($"Unsupported prefab header version {header.version}.");
            }

            var loadedData = new LoadedPrefabData
            {
                Header = header,
                ComponentTypes = new Identifier<IComponent>[header.componentTypeCount],
                Entities = new LoadedPrefabEntity[header.entityCount],
                MeshMaterialFixups = new PrefabMeshMaterialFixup[header.meshMaterialFixupCount]
            };
            var componentTypeNames = new string[header.componentTypeCount];

            var curOffset = header.componentTypesOffset;
            for (var i = 0; i < header.componentTypeCount; i++)
            {
                var len = payload.Read<ushort>(curOffset);
                curOffset += sizeof(ushort);

                var strSpan = payload.Slice(curOffset, len);
                var typeName = Encoding.UTF8.GetString(strSpan);
                curOffset += len;

                componentTypeNames[i] = typeName;
                var compId = ResolveComponentId(typeName);
                loadedData.ComponentTypes[i] = compId;
            }

            curOffset = header.entitiesOffset;
            for (var i = 0; i < header.entityCount; i++)
            {
                var eHeader = payload.Read<PrefabEntityHeader>(curOffset);
                curOffset += sizeof(PrefabEntityHeader);

                var entity = new LoadedPrefabEntity
                {
                    Header = eHeader,
                    ComponentIDs = new Identifier<IComponent>[eHeader.componentCount],
                    ComponentData = new byte[eHeader.componentCount][]
                };

                for (var c = 0; c < eHeader.componentCount; c++)
                {
                    var cHeader = payload.Read<PrefabComponentHeader>(curOffset);
                    curOffset += sizeof(PrefabComponentHeader);

                    entity.ComponentIDs[c] = loadedData.ComponentTypes[cHeader.componentTypeIndex];
                    var encodedData = payload.Slice(curOffset, cHeader.dataSize);
                    curOffset += cHeader.dataSize;

                    var decodeResult = DecodeComponentData(componentTypeNames[cHeader.componentTypeIndex], encodedData, out var decodedBytes);
                    if (decodeResult.IsFailure)
                    {
                        return decodeResult;
                    }

                    entity.ComponentData[c] = decodedBytes;
                }

                loadedData.Entities[i] = entity;
            }

            for (var i = 0; i < header.meshMaterialFixupCount; i++)
            {
                var fixupOffset = header.meshMaterialFixupsOffset + i * sizeof(PrefabMeshMaterialFixup);
                loadedData.MeshMaterialFixups[i] = payload.Read<PrefabMeshMaterialFixup>(fixupOffset);
            }

            if (header.materialDependencyIndexCount > 0)
            {
                loadedData.MaterialDependencyIndices = new int[header.materialDependencyIndexCount];
                payload.Slice(header.materialDependencyIndicesOffset, header.materialDependencyIndexCount * sizeof(int)).CopyTo(MemoryMarshal.AsBytes(loadedData.MaterialDependencyIndices.AsSpan()));
            }

            _prefabData = loadedData;
            return Result.Success();
        }
        finally
        {
            payload.Dispose();
        }
    }

    private static Result DecodeComponentData(string typeName, ReadOnlySpan<byte> encodedData, out byte[] decodedBytes)
    {
        decodedBytes = Array.Empty<byte>();
        var reader = new PrefabFieldReader(encodedData);

        switch (typeName)
        {
            case PrefabComponentTypeNames.LOCAL_TRANSFORM:
            {
                var value = LocalTransform.Identity;
                while (reader.TryReadNext(out var fieldId, out var fieldBytes))
                {
                    switch ((PrefabLocalTransformField)fieldId)
                    {
                        case PrefabLocalTransformField.Position:
                            if (!TryReadField(fieldBytes, out value.position)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float3), fieldBytes.Length);
                            break;
                        case PrefabLocalTransformField.Rotation:
                            if (!TryReadField(fieldBytes, out value.rotation)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(quaternion), fieldBytes.Length);
                            break;
                        case PrefabLocalTransformField.Scale:
                            if (!TryReadField(fieldBytes, out value.scale)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float3), fieldBytes.Length);
                            break;
                    }
                }
                decodedBytes = StructToBytes(in value);
                return Result.Success();
            }
            case PrefabComponentTypeNames.LOCAL_TO_WORLD:
            {
                var value = new LocalToWorld { matrix = float4x4.identity };
                while (reader.TryReadNext(out var fieldId, out var fieldBytes))
                {
                    switch ((PrefabLocalToWorldField)fieldId)
                    {
                        case PrefabLocalToWorldField.Matrix:
                            if (!TryReadField(fieldBytes, out value.matrix)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float4x4), fieldBytes.Length);
                            break;
                    }
                }
                decodedBytes = StructToBytes(in value);
                return Result.Success();
            }
            case PrefabComponentTypeNames.HIERARCHY:
            {
                var value = Hierarchy.Root;
                decodedBytes = StructToBytes(in value);
                return Result.Success();
            }
            case PrefabComponentTypeNames.MESH_INSTANCE:
            {
                var value = new MeshInstance
                {
                    mesh = Handle<Mesh>.Invalid,
                    materialPalette = Identifier<MaterialPalette>.Invalid,
                    renderingLayerMask = new RenderingLayerMask(1u),
                    shadowCastingMode = ShadowCastingMode.On
                };
                while (reader.TryReadNext(out var fieldId, out var fieldBytes))
                {
                    switch ((PrefabMeshInstanceField)fieldId)
                    {
                        case PrefabMeshInstanceField.RenderingLayerMask:
                            if (!TryReadField<uint>(fieldBytes, out var mask)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(uint), fieldBytes.Length);
                            value.renderingLayerMask = new RenderingLayerMask(mask);
                            break;
                        case PrefabMeshInstanceField.ShadowCastingMode:
                            if (!TryReadField<uint>(fieldBytes, out var mode)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(uint), fieldBytes.Length);
                            value.shadowCastingMode = (ShadowCastingMode)mode;
                            break;
                    }
                }
                decodedBytes = StructToBytes(in value);
                return Result.Success();
            }
            case PrefabComponentTypeNames.DIRECTIONAL_LIGHT:
            {
                var value = DirectionalLight.Default;
                while (reader.TryReadNext(out var fieldId, out var fieldBytes))
                {
                    switch ((PrefabDirectionalLightField)fieldId)
                    {
                        case PrefabDirectionalLightField.Color:
                            if (!TryReadField(fieldBytes, out value.color)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float3), fieldBytes.Length);
                            break;
                        case PrefabDirectionalLightField.Intensity:
                            if (!TryReadField(fieldBytes, out value.intensity)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float), fieldBytes.Length);
                            break;
                        case PrefabDirectionalLightField.ShadowResolution:
                            if (!TryReadField(fieldBytes, out value.shadowResolution)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(uint), fieldBytes.Length);
                            break;
                        case PrefabDirectionalLightField.SunDiskAngularDiameter:
                            if (!TryReadField(fieldBytes, out value.sunDiskAngularDiameter)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float), fieldBytes.Length);
                            break;
                    }
                }
                decodedBytes = StructToBytes(in value);
                return Result.Success();
            }
            case PrefabComponentTypeNames.PUNCTUAL_LIGHT:
            {
                var value = PunctualLight.Default;
                while (reader.TryReadNext(out var fieldId, out var fieldBytes))
                {
                    switch ((PrefabPunctualLightField)fieldId)
                    {
                        case PrefabPunctualLightField.Type:
                            if (!TryReadField<byte>(fieldBytes, out var lightType)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(byte), fieldBytes.Length);
                            value.type = (PunctualLightType)lightType;
                            break;
                        case PrefabPunctualLightField.Color:
                            if (!TryReadField(fieldBytes, out value.color)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float3), fieldBytes.Length);
                            break;
                        case PrefabPunctualLightField.Intensity:
                            if (!TryReadField(fieldBytes, out value.intensity)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float), fieldBytes.Length);
                            break;
                        case PrefabPunctualLightField.Range:
                            if (!TryReadField(fieldBytes, out value.range)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float), fieldBytes.Length);
                            break;
                        case PrefabPunctualLightField.InnerSpotAngle:
                            if (!TryReadField(fieldBytes, out value.innerSpotAngle)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float), fieldBytes.Length);
                            break;
                        case PrefabPunctualLightField.OuterSpotAngle:
                            if (!TryReadField(fieldBytes, out value.outerSpotAngle)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float), fieldBytes.Length);
                            break;
                        case PrefabPunctualLightField.ShadowResolution:
                            if (!TryReadField(fieldBytes, out value.shadowResolution)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(uint), fieldBytes.Length);
                            break;
                    }
                }
                decodedBytes = StructToBytes(in value);
                return Result.Success();
            }
            case PrefabComponentTypeNames.CAMERA:
            {
                var value = Camera.Default;
                while (reader.TryReadNext(out var fieldId, out var fieldBytes))
                {
                    switch ((PrefabCameraField)fieldId)
                    {
                        case PrefabCameraField.NearClipPlane:
                            if (!TryReadField(fieldBytes, out value.nearClipPlane)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float), fieldBytes.Length);
                            break;
                        case PrefabCameraField.FarClipPlane:
                            if (!TryReadField(fieldBytes, out value.farClipPlane)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float), fieldBytes.Length);
                            break;
                        case PrefabCameraField.FocalLength:
                            if (!TryReadField(fieldBytes, out value.focalLength)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float), fieldBytes.Length);
                            break;
                        case PrefabCameraField.SensorSize:
                            if (!TryReadField(fieldBytes, out value.sensorSize)) return InvalidFieldSizeResult(typeName, fieldId, sizeof(float2), fieldBytes.Length);
                            break;
                    }
                }
                decodedBytes = StructToBytes(in value);
                return Result.Success();
            }
            default:
                return Result.Failure($"Unsupported prefab component type '{typeName}'.");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadField<T>(ReadOnlySpan<byte> bytes, out T value) where T : unmanaged
    {
        if (bytes.Length != sizeof(T))
        {
            value = default;
            return false;
        }

        value = MemoryMarshal.Read<T>(bytes);
        return true;
    }

    private static Result InvalidFieldSizeResult(string typeName, ushort fieldId, int expected, int actual)
    {
        return Result.Failure($"Prefab component '{typeName}' field {fieldId} has size {actual}, expected {expected}.");
    }

    private static byte[] StructToBytes<T>(scoped in T value) where T : unmanaged
    {
        var bytes = new byte[sizeof(T)];
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in value), 1)).CopyTo(bytes);
        return bytes;
    }

    private static Identifier<IComponent> ResolveComponentId(string fullName)
    {
        var id = ComponentRegistry.GetComponentIDByName(fullName);
        if (id.IsInvalid)
        {
            Logger.Error($"Failed to resolve component ID for '{fullName}'. Make sure the component is registered in ComponentRegistry.");
        }

        return id;
    }
}
