using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Core.Graphics;
using Ghost.Core.Utilities;
using Ghost.MeshOptimizer;
using Ghost.Ufbx;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Ghost.AssetForge.Core.Bakers;

[AssetBaker(Extensions = [".fbx", ".obj"], SettingsType = typeof(MeshBakeSettings), SettingsVersion = MeshBakeSettings.VERSION)]
public unsafe partial class MeshBaker : IAssetBaker
{
    public bool CompressOutput => false;

    private sealed class SerializedEntityRecord
    {
        public int parentIndex;
        public int firstChildIndex;
        public int nextSiblingIndex;
        public readonly List<(int typeIndex, byte[] data)> components = new();
    }

    public Task BakeAssetAsync(string src, Stream dst, IBakeSettings settings, AssetBakerContext ctx, CancellationToken cancellationToken)
    {
        ctx.OutputAssetType = AssetType.EntityPrefab;
        if (settings is not MeshBakeSettings meshSettings)
        {
            throw new ArgumentException("Invalid settings type. Expected MeshBakeSettings.", nameof(settings));
        }

        var parseResult = MeshProcessor.ParseModelScene(src, meshSettings, AllocationHandle.Persistent);
        if (parseResult.IsFailure)
        {
            throw new InvalidOperationException($"Failed to parse model '{src}': {parseResult.Message}");
        }

        using var modelScene = parseResult.Value;
        var assetId = ctx.AssetId != Guid.Empty ? ctx.AssetId : Guid.NewGuid();

        var meshDependencies = new int[modelScene.Meshes.Count];
        var dependencies = new List<Guid>();
        var usedSubPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < modelScene.Meshes.Count; i++)
        {
            var mesh = modelScene.Meshes[i];
            cancellationToken.ThrowIfCancellationRequested();

            using var meshletDataPtr = MeshProcessor.BuildMeshlets(
                mesh.vertices.AsReadOnly(),
                mesh.indices.AsReadOnly(),
                mesh.materialParts.AsReadOnly(),
                meshSettings,
                AllocationHandle.Persistent,
                mesh.skinWeights.IsCreated ? mesh.skinWeights.AsReadOnly() : default,
                mesh.meshFlags);

            var pMeshletData = meshletDataPtr.Get();
            MeshProcessor.BuildClusterLodHierarchy(pMeshletData, AllocationHandle.Persistent);
            if ((mesh.meshFlags & MeshFlags.Skinned) != 0 && modelScene.Skeleton != null)
            {
                MeshProcessor.BuildSkinnedBoneInfluences(pMeshletData, modelScene.Skeleton.BoneCount, AllocationHandle.Persistent);
                mesh.meshFlags = pMeshletData->meshFlags;
            }

            var baseSubPath = SanitizeAssetFileName(mesh.Name, $"Mesh_{i}");
            var subPath = MakeUniqueSubPath(baseSubPath, usedSubPaths);
            using var subStream = ctx.AddSubAsset(subPath, AssetType.Mesh);
            WriteMeshContent(subStream, mesh, pMeshletData, meshSettings);

            var meshSubGuid = GuidUtility.DeriveSubAssetGuid(assetId, subPath);
            meshDependencies[i] = GetDependencyIndex(dependencies, meshSubGuid, ctx);
        }

        // Bake Skeleton and AnimationClip sub-assets when present
        var skeletonGuid = Guid.Empty;
        var skeletonDepIndex = -1;
        var defaultClipDepIndex = -1;
        if (modelScene.Skeleton != null)
        {
            if (meshSettings.ExternalSkeletonGuid != Guid.Empty)
            {
                skeletonGuid = meshSettings.ExternalSkeletonGuid;
                skeletonDepIndex = GetDependencyIndex(dependencies, skeletonGuid, ctx);
            }
            else
            {
                const string SKEL_SUB_PATH = "Skeleton";
                usedSubPaths.Add(SKEL_SUB_PATH);
                using var skelStream = ctx.AddSubAsset(SKEL_SUB_PATH, AssetType.Skeleton);
                var skelToWrite = meshSettings.Sockets is { Count: > 0 }
                    ? new ParsedSkeleton(
                        modelScene.Skeleton.BoneNodes, modelScene.Skeleton.ParentIndices, modelScene.Skeleton.BoneNames,
                        modelScene.Skeleton.NameHashes, modelScene.Skeleton.RefTranslations, modelScene.Skeleton.RefRotations,
                        modelScene.Skeleton.RefScales, modelScene.Skeleton.InverseBindMatrices, modelScene.Skeleton.RetargetModes,
                        modelScene.Skeleton.BoneLocalBounds, BuildMergedSockets(modelScene.Skeleton, meshSettings.Sockets),
                        modelScene.Skeleton.NodeToBoneIndex, modelScene.Skeleton.PelvisBoneIndex, modelScene.Skeleton.PelvisRestHeight)
                    : modelScene.Skeleton;
                WriteSkeletonContent(skelStream, skelToWrite);
                skeletonGuid = GuidUtility.DeriveSubAssetGuid(assetId, SKEL_SUB_PATH);
                skeletonDepIndex = GetDependencyIndex(dependencies, skeletonGuid, ctx);
            }

            if (meshSettings.BakeAnimations)
            {
                ParsedSkeleton? retargetTargetSkeleton = null;
                RetargetProfile? retargetProfile = null;
                var hasRetargetRequest = meshSettings.ExternalSkeletonGuid != Guid.Empty &&
                    (!string.IsNullOrWhiteSpace(meshSettings.RetargetProfilePath) || meshSettings.RetargetProfileGuid != Guid.Empty);
                if (hasRetargetRequest)
                {
                    retargetProfile = TryLoadRetargetProfile(meshSettings, ctx);
                    retargetTargetSkeleton = TryLoadExternalTargetSkeleton(meshSettings.ExternalSkeletonGuid, ctx);
                    if (retargetTargetSkeleton == null)
                    {
                        Logger.Warning($"MeshBaker: RetargetProfile specified for '{src}' but external target skeleton {meshSettings.ExternalSkeletonGuid} could not be resolved; baking clips on source skeleton.");
                    }
                }

                var effectiveSkeleton = retargetTargetSkeleton ?? modelScene.Skeleton;
                var bestClipScore = -1L;
                for (var c = 0; c < modelScene.AnimationClips.Count; c++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var clip = modelScene.AnimationClips[c];
                    if (retargetTargetSkeleton != null)
                    {
                        clip = AnimationRetargeter.RetargetClip(modelScene.Skeleton, clip, retargetTargetSkeleton, retargetProfile);
                    }
                    if (meshSettings.ClipSettings is { Count: > 0 })
                    {
                        ApplyClipImportSettings(clip, effectiveSkeleton, meshSettings.ClipSettings);
                    }
                    if (meshSettings.ClipNotifies is { Count: > 0 })
                    {
                        clip.Notifies = BuildMergedClipNotifies(clip, meshSettings.ClipNotifies);
                        for (var n = 0; n < clip.Notifies.Length; n++)
                        {
                            if (clip.Notifies[n].assetGuid != Guid.Empty)
                            {
                                ctx.AddAssetDependency(clip.Notifies[n].assetGuid);
                            }
                        }
                    }
                    var safeClipName = SanitizeAssetFileName(clip.Name, c.ToString());
                    var clipSubPath = MakeUniqueSubPath($"Anim_{safeClipName}", usedSubPaths);
                    using var clipStream = ctx.AddSubAsset(clipSubPath, AssetType.AnimationClip);
                    WriteAnimationClipContent(clipStream, clip, skeletonGuid);
                    var clipGuid = GuidUtility.DeriveSubAssetGuid(assetId, clipSubPath);
                    var clipDepIdx = GetDependencyIndex(dependencies, clipGuid, ctx);
                    var score = (long)clip.TrackHeaders.Length * 1000000L + clip.FrameData.Length;
                    if (score > bestClipScore)
                    {
                        bestClipScore = score;
                        defaultClipDepIndex = clipDepIdx;
                    }
                }
            }
        }

        // Build node hierarchy and entities
        var componentTypes = new List<string>();
        var entities = new List<SerializedEntityRecord>();
        var meshMaterialFixups = new List<PrefabMeshMaterialFixup>();
        var materialDependencyIndices = new List<int>();
        var materialState = new MaterialResolutionState(src, modelScene.Scene, meshSettings, ctx);

        BuildPrefabEntities(modelScene, assetId, meshSettings, ctx, meshDependencies, skeletonDepIndex, defaultClipDepIndex, dependencies, componentTypes, entities, meshMaterialFixups, materialDependencyIndices, materialState);
        ExtractRemainingEmbeddedTextures(materialState);

        // Write EntityPrefab to primary dst
        WritePrefabContent(dst, componentTypes, entities, meshMaterialFixups, materialDependencyIndices);

        return Task.CompletedTask;
    }

    private static string MakeUniqueSubPath(string basePath, HashSet<string> usedSubPaths)
    {
        if (usedSubPaths.Add(basePath))
        {
            return basePath;
        }

        for (var suffix = 1; ; suffix++)
        {
            var candidate = $"{basePath}_{suffix}";
            if (usedSubPaths.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private static int GetDependencyIndex(List<Guid> dependencies, Guid assetGuid, AssetBakerContext ctx)
    {
        for (var i = 0; i < dependencies.Count; i++)
        {
            if (dependencies[i] == assetGuid)
            {
                return i;
            }
        }
        var idx = dependencies.Count;
        dependencies.Add(assetGuid);
        ctx.AddAssetDependency(assetGuid);
        return idx;
    }

    private static int GetComponentTypeIndex(List<string> componentTypes, string typeName)
    {
        for (var i = 0; i < componentTypes.Count; i++)
        {
            if (componentTypes[i] == typeName)
            {
                return i;
            }
        }
        var idx = componentTypes.Count;
        componentTypes.Add(typeName);
        return idx;
    }

    private static void BuildPrefabEntities(ParsedModelScene modelScene, Guid assetId, MeshBakeSettings meshSettings, AssetBakerContext ctx, int[] meshDependencies, int skeletonDepIndex, int defaultClipDepIndex, List<Guid> dependencies, List<string> componentTypes, List<SerializedEntityRecord> entities, List<PrefabMeshMaterialFixup> meshMaterialFixups, List<int> materialDependencyIndices, MaterialResolutionState materialState)
    {
        var localTransformType = GetComponentTypeIndex(componentTypes, PrefabComponentTypeNames.LOCAL_TRANSFORM);
        var localToWorldType = GetComponentTypeIndex(componentTypes, PrefabComponentTypeNames.LOCAL_TO_WORLD);
        var meshInstanceType = GetComponentTypeIndex(componentTypes, PrefabComponentTypeNames.MESH_INSTANCE);
        var dirLightType = GetComponentTypeIndex(componentTypes, PrefabComponentTypeNames.DIRECTIONAL_LIGHT);
        var punctualLightType = GetComponentTypeIndex(componentTypes, PrefabComponentTypeNames.PUNCTUAL_LIGHT);
        var cameraType = GetComponentTypeIndex(componentTypes, PrefabComponentTypeNames.CAMERA);
        var animatorType = skeletonDepIndex >= 0 ? GetComponentTypeIndex(componentTypes, PrefabComponentTypeNames.ANIMATOR) : -1;
        var skinnedMeshType = skeletonDepIndex >= 0 ? GetComponentTypeIndex(componentTypes, PrefabComponentTypeNames.SKINNED_MESH) : -1;

        var scene = modelScene.Scene;
        var rootNode = scene != null ? scene->root_node : null;

        // When a skeleton is present, omit pure bone-only nodes from the prefab hierarchy so characters don't spawn dozens of unused bone entities.
        HashSet<IntPtr>? keepNodes = null;
        if (rootNode != null && modelScene.Skeleton != null)
        {
            keepNodes = new HashSet<IntPtr> { (IntPtr)rootNode };
            for (var n = 0u; n < scene->nodes.count; n++)
            {
                var node = scene->nodes.data[n];
                var mIdx = -1;
                var hasMesh = node->mesh != null && modelScene.MeshPointerToIndex.TryGetValue((IntPtr)node->mesh, out mIdx);
                var isSkinnedMeshNode = hasMesh && (modelScene.Meshes[mIdx].meshFlags & MeshFlags.Skinned) != 0;

                if (isSkinnedMeshNode)
                {
                    keepNodes.Add((IntPtr)node);
                }
                else if (hasMesh || node->light != null || node->camera != null)
                {
                    var cur = node;
                    while (cur != null)
                    {
                        if (!keepNodes.Add((IntPtr)cur))
                        {
                            break;
                        }
                        cur = cur->parent;
                    }
                }
            }
        }

        var nodeOrder = new List<IntPtr>();
        var nodeToIndex = new Dictionary<IntPtr, int>();

        if (rootNode != null)
        {
            var queue = new Queue<IntPtr>();
            queue.Enqueue((IntPtr)rootNode);
            nodeToIndex[(IntPtr)rootNode] = 0;
            nodeOrder.Add((IntPtr)rootNode);

            while (queue.Count > 0)
            {
                var cur = (ufbx_node*)queue.Dequeue();
                for (var c = 0u; c < cur->children.count; c++)
                {
                    var child = cur->children.data[c];
                    var childPtr = (IntPtr)child;
                    if (!nodeToIndex.ContainsKey(childPtr))
                    {
                        if (keepNodes == null || keepNodes.Contains(childPtr))
                        {
                            nodeToIndex[childPtr] = nodeOrder.Count;
                            nodeOrder.Add(childPtr);
                        }
                        queue.Enqueue(childPtr);
                    }
                }
            }
        }

        var referencedMeshes = new HashSet<int>();
        var fieldWriter = new PrefabFieldWriter();

        for (var i = 0; i < nodeOrder.Count; i++)
        {
            var node = (ufbx_node*)nodeOrder[i];
            var meshIdx = -1;
            var hasMesh = node->mesh != null && modelScene.MeshPointerToIndex.TryGetValue((IntPtr)node->mesh, out meshIdx);
            var isSkinnedMesh = hasMesh && (modelScene.Meshes[meshIdx].meshFlags & MeshFlags.Skinned) != 0;

            var record = new SerializedEntityRecord
            {
                firstChildIndex = -1,
                nextSiblingIndex = -1,
            };

            if (node == rootNode)
            {
                record.parentIndex = -1;
            }
            else if (isSkinnedMesh)
            {
                // Skinned vertices are transformed by skinMatrix directly into scene-root space, so parent directly to root with identity transform.
                record.parentIndex = 0;
            }
            else if (node->parent != null && nodeToIndex.TryGetValue((IntPtr)node->parent, out var pIdx))
            {
                record.parentIndex = pIdx;
            }
            else
            {
                record.parentIndex = 0;
            }

            var t = node->local_transform.translation;
            var r = node->local_transform.rotation;
            var s = node->local_transform.scale;

            var useIdentity = (i == 0) || isSkinnedMesh;
            var position = useIdentity ? float3.zero : new float3(t.x, t.y, t.z);
            var rotation = useIdentity ? quaternion.identity : new quaternion(r.x, r.y, r.z, r.w);
            var scale = useIdentity ? new float3(1.0f) : new float3(s.x, s.y, s.z);
            var ltwMatrix = useIdentity ? float4x4.identity : ComputeTRS(position, rotation, scale);

            record.components.Add((localTransformType, WriteLocalTransform(fieldWriter, position, rotation, scale)));
            record.components.Add((localToWorldType, WriteLocalToWorld(fieldWriter, ltwMatrix)));

            if (i == 0 && animatorType >= 0)
            {
                record.components.Add((animatorType, WriteAnimatorComponent(fieldWriter, skeletonDepIndex, defaultClipDepIndex)));
            }

            if (hasMesh)
            {
                referencedMeshes.Add(meshIdx);
                AddMeshComponents(node->mesh, i, meshIdx, assetId, meshSettings, ctx, meshDependencies, dependencies, materialState, meshInstanceType, record, meshMaterialFixups, materialDependencyIndices, fieldWriter);
                if (isSkinnedMesh && skinnedMeshType >= 0)
                {
                    record.components.Add((skinnedMeshType, WriteSkinnedMeshComponent(fieldWriter, 0)));
                }
            }

            if (node->light != null)
            {
                AddLightComponent(node->light, dirLightType, punctualLightType, record, fieldWriter);
            }

            if (node->camera != null)
            {
                AddCameraComponent(node->camera, cameraType, record, fieldWriter);
            }

            entities.Add(record);
        }

        // Attach any unreferenced meshes as child entities of root entity 0
        for (var m = 0; m < modelScene.Meshes.Count; m++)
        {
            if (referencedMeshes.Contains(m))
            {
                continue;
            }

            var childIndex = entities.Count;
            var childRecord = new SerializedEntityRecord
            {
                parentIndex = 0,
                firstChildIndex = -1,
                nextSiblingIndex = -1
            };

            childRecord.components.Add((localTransformType, WriteLocalTransform(fieldWriter, float3.zero, quaternion.identity, new float3(1.0f))));
            childRecord.components.Add((localToWorldType, WriteLocalToWorld(fieldWriter, float4x4.identity)));

            var pMesh = scene != null && scene->meshes.count > (uint)m ? scene->meshes.data[m] : null;
            if (pMesh != null)
            {
                AddMeshComponents(pMesh, childIndex, m, assetId, meshSettings, ctx, meshDependencies, dependencies, materialState, meshInstanceType, childRecord, meshMaterialFixups, materialDependencyIndices, fieldWriter);
                if ((modelScene.Meshes[m].meshFlags & MeshFlags.Skinned) != 0 && skinnedMeshType >= 0)
                {
                    childRecord.components.Add((skinnedMeshType, WriteSkinnedMeshComponent(fieldWriter, 0)));
                }
            }

            entities.Add(childRecord);
        }

        // Rebuild firstChild / nextSibling links from parentIndex for a consistent hierarchy
        var lastChildByParent = new int[entities.Count];
        Array.Fill(lastChildByParent, -1);
        for (var i = 0; i < entities.Count; i++)
        {
            entities[i].firstChildIndex = -1;
            entities[i].nextSiblingIndex = -1;
        }

        for (var i = 0; i < entities.Count; i++)
        {
            var parentIdx = entities[i].parentIndex;
            if (parentIdx < 0 || parentIdx >= entities.Count)
            {
                continue;
            }

            if (lastChildByParent[parentIdx] < 0)
            {
                entities[parentIdx].firstChildIndex = i;
            }
            else
            {
                entities[lastChildByParent[parentIdx]].nextSiblingIndex = i;
            }
            lastChildByParent[parentIdx] = i;
        }
    }

    private static byte[] WriteAnimatorComponent(PrefabFieldWriter fieldWriter, int skeletonDepIndex, int clipDepIndex)
    {
        fieldWriter.Reset();
        var speed = 1.0f;
        var flags = 2u; // AnimatorFlags.Loop
        fieldWriter.Write((ushort)PrefabAnimatorField.SkeletonDependencyIndex, in skeletonDepIndex);
        if (clipDepIndex >= 0)
        {
            fieldWriter.Write((ushort)PrefabAnimatorField.ClipDependencyIndex, in clipDepIndex);
        }
        fieldWriter.Write((ushort)PrefabAnimatorField.Speed, in speed);
        fieldWriter.Write((ushort)PrefabAnimatorField.Flags, in flags);
        return fieldWriter.ToArray();
    }

    private static byte[] WriteSkinnedMeshComponent(PrefabFieldWriter fieldWriter, int animatorEntityIndex)
    {
        fieldWriter.Reset();
        fieldWriter.Write((ushort)PrefabSkinnedMeshField.AnimatorEntityIndex, in animatorEntityIndex);
        return fieldWriter.ToArray();
    }

    private static void AddMeshComponents(ufbx_mesh* pMesh, int entityIndex, int meshIdx, Guid assetId, MeshBakeSettings meshSettings, AssetBakerContext ctx, int[] meshDependencies, List<Guid> dependencies, MaterialResolutionState materialState, int meshInstanceType, SerializedEntityRecord record, List<PrefabMeshMaterialFixup> meshMaterialFixups, List<int> materialDependencyIndices, PrefabFieldWriter fieldWriter)
    {
        var matCount = pMesh->materials.count > 0 ? (int)pMesh->materials.count : 1;
        var matStartDepIndex = materialDependencyIndices.Count;

        for (var m = 0; m < matCount; m++)
        {
            var pMat = pMesh->materials.count > (uint)m ? pMesh->materials.data[m] : null;
            var matName = pMat != null ? pMat->name.ToString() : $"Material_{m}";
            if (string.IsNullOrWhiteSpace(matName))
            {
                matName = $"Material_{m}";
            }

            Guid matGuid;
            if (meshSettings.MaterialSlotRemap.TryGetValue(matName, out var remapped) && remapped != Guid.Empty)
            {
                matGuid = remapped;
            }
            else
            {
                matGuid = ResolveOrBakeMaterial(pMat, matName, assetId, materialState);
            }

            materialDependencyIndices.Add(GetDependencyIndex(dependencies, matGuid, ctx));
        }

        meshMaterialFixups.Add(new PrefabMeshMaterialFixup
        {
            entityIndex = entityIndex,
            meshDependencyIndex = meshDependencies[meshIdx],
            materialCount = matCount,
            materialDependencyStartIndex = matStartDepIndex
        });

        fieldWriter.Reset();
        var renderingLayerMask = 1u;
        var shadowCastingMode = 0u; // ShadowCastingMode.On
        fieldWriter.Write((ushort)PrefabMeshInstanceField.RenderingLayerMask, in renderingLayerMask);
        fieldWriter.Write((ushort)PrefabMeshInstanceField.ShadowCastingMode, in shadowCastingMode);
        record.components.Add((meshInstanceType, fieldWriter.ToArray()));
    }

    private static void AddLightComponent(ufbx_light* light, int dirLightType, int punctualLightType, SerializedEntityRecord record, PrefabFieldWriter fieldWriter)
    {
        var color = new float3(light->color.x, light->color.y, light->color.z);
        var intensity = light->intensity;

        if (light->type == ufbx_light_type.UFBX_LIGHT_DIRECTIONAL)
        {
            fieldWriter.Reset();
            fieldWriter.Write((ushort)PrefabDirectionalLightField.Color, in color);
            fieldWriter.Write((ushort)PrefabDirectionalLightField.Intensity, in intensity);
            record.components.Add((dirLightType, fieldWriter.ToArray()));
        }
        else if (light->type == ufbx_light_type.UFBX_LIGHT_SPOT)
        {
            var type = (byte)1;
            var range = 10.0f;
            var innerAngle = math.radians(light->inner_angle);
            var outerAngle = math.radians(light->outer_angle);
            fieldWriter.Reset();
            fieldWriter.Write((ushort)PrefabPunctualLightField.Type, in type);
            fieldWriter.Write((ushort)PrefabPunctualLightField.Color, in color);
            fieldWriter.Write((ushort)PrefabPunctualLightField.Intensity, in intensity);
            fieldWriter.Write((ushort)PrefabPunctualLightField.Range, in range);
            fieldWriter.Write((ushort)PrefabPunctualLightField.InnerSpotAngle, in innerAngle);
            fieldWriter.Write((ushort)PrefabPunctualLightField.OuterSpotAngle, in outerAngle);
            record.components.Add((punctualLightType, fieldWriter.ToArray()));
        }
        else
        {
            var type = (byte)0;
            var range = 10.0f;
            fieldWriter.Reset();
            fieldWriter.Write((ushort)PrefabPunctualLightField.Type, in type);
            fieldWriter.Write((ushort)PrefabPunctualLightField.Color, in color);
            fieldWriter.Write((ushort)PrefabPunctualLightField.Intensity, in intensity);
            fieldWriter.Write((ushort)PrefabPunctualLightField.Range, in range);
            record.components.Add((punctualLightType, fieldWriter.ToArray()));
        }
    }

    private static void AddCameraComponent(ufbx_camera* camera, int cameraType, SerializedEntityRecord record, PrefabFieldWriter fieldWriter)
    {
        fieldWriter.Reset();
        if (camera->near_plane > 0.0f)
        {
            var nearClip = camera->near_plane;
            fieldWriter.Write((ushort)PrefabCameraField.NearClipPlane, in nearClip);
        }
        if (camera->far_plane > 0.0f)
        {
            var farClip = camera->far_plane;
            fieldWriter.Write((ushort)PrefabCameraField.FarClipPlane, in farClip);
        }
        if (camera->focal_length_mm > 0.0f)
        {
            var focalLength = camera->focal_length_mm;
            fieldWriter.Write((ushort)PrefabCameraField.FocalLength, in focalLength);
        }
        if (camera->film_size_inch.x > 0.0f && camera->film_size_inch.y > 0.0f)
        {
            var sensorSize = new float2(camera->film_size_inch.x * 25.4f, camera->film_size_inch.y * 25.4f);
            fieldWriter.Write((ushort)PrefabCameraField.SensorSize, in sensorSize);
        }
        record.components.Add((cameraType, fieldWriter.ToArray()));
    }

    private static byte[] WriteLocalTransform(PrefabFieldWriter fieldWriter, float3 position, quaternion rotation, float3 scale)
    {
        fieldWriter.Reset();
        if (!position.Equals(float3.zero))
        {
            fieldWriter.Write((ushort)PrefabLocalTransformField.Position, in position);
        }
        if (!rotation.Equals(quaternion.identity))
        {
            fieldWriter.Write((ushort)PrefabLocalTransformField.Rotation, in rotation);
        }
        if (!scale.Equals(new float3(1.0f)))
        {
            fieldWriter.Write((ushort)PrefabLocalTransformField.Scale, in scale);
        }
        return fieldWriter.ToArray();
    }

    private static byte[] WriteLocalToWorld(PrefabFieldWriter fieldWriter, float4x4 matrix)
    {
        fieldWriter.Reset();
        if (!matrix.Equals(float4x4.identity))
        {
            fieldWriter.Write((ushort)PrefabLocalToWorldField.Matrix, in matrix);
        }
        return fieldWriter.ToArray();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float4x4 ComputeTRS(float3 position, quaternion rotation, float3 scale)
    {
        var r = new float3x3(rotation);
        return new float4x4(
            r[0][0] * scale.x, r[1][0] * scale.y, r[2][0] * scale.z, position.x,
            r[0][1] * scale.x, r[1][1] * scale.y, r[2][1] * scale.z, position.y,
            r[0][2] * scale.x, r[1][2] * scale.y, r[2][2] * scale.z, position.z,
            0.0f, 0.0f, 0.0f, 1.0f);
    }

    private static void WritePrefabContent(Stream dst, List<string> componentTypes, List<SerializedEntityRecord> entities, List<PrefabMeshMaterialFixup> meshMaterialFixups, List<int> materialDependencyIndices)
    {
        var assetStartOffset = dst.Position;
        var header = new PrefabContentHeader
        {
            magic = PrefabContentHeader.MAGIC,
            version = PrefabContentHeader.VERSION,
            entityCount = entities.Count,
            materialDependencyIndexCount = materialDependencyIndices.Count,
            componentTypeCount = componentTypes.Count,
            meshMaterialFixupCount = meshMaterialFixups.Count
        };

        var headerPlaceholder = new byte[Marshal.SizeOf<PrefabContentHeader>()];
        dst.Write(headerPlaceholder);

        header.componentTypesOffset = dst.Position - assetStartOffset;
        for (var i = 0; i < componentTypes.Count; i++)
        {
            var utf8 = Encoding.UTF8.GetBytes(componentTypes[i]);
            var len = (ushort)utf8.Length;
            dst.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref len, 1)));
            dst.Write(utf8);
        }

        header.entitiesOffset = dst.Position - assetStartOffset;
        for (var i = 0; i < entities.Count; i++)
        {
            var e = entities[i];
            var eHeader = new PrefabEntityHeader
            {
                parentIndex = e.parentIndex,
                firstChildIndex = e.firstChildIndex,
                nextSiblingIndex = e.nextSiblingIndex,
                componentCount = e.components.Count
            };
            dst.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref eHeader, 1)));

            for (var c = 0; c < e.components.Count; c++)
            {
                var comp = e.components[c];
                var cHeader = new PrefabComponentHeader
                {
                    componentTypeIndex = comp.typeIndex,
                    dataSize = comp.data.Length
                };
                dst.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref cHeader, 1)));
                dst.Write(comp.data);
            }
        }

        header.meshMaterialFixupsOffset = dst.Position - assetStartOffset;
        if (meshMaterialFixups.Count > 0)
        {
            dst.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(meshMaterialFixups)));
        }

        header.materialDependencyIndicesOffset = dst.Position - assetStartOffset;
        if (materialDependencyIndices.Count > 0)
        {
            dst.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(materialDependencyIndices)));
        }

        var endPos = dst.Position;
        dst.Position = assetStartOffset;
        dst.Write(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref header, 1)));
        dst.Position = endPos;
    }

    private static long WriteCompressedBytes(Stream stream, ReadOnlySpan<byte> src, PageCompressionMethod method, int quality, ref byte[] scratch, out PageCompressionMethod actualMethod)
    {
        if (method == PageCompressionMethod.Zstd && src.Length > 0)
        {
            var maxLen = (int)ZstandardEncoder.GetMaxCompressedLength(src.Length);
            if (scratch.Length < maxLen)
            {
                scratch = new byte[maxLen];
            }

            if (ZstandardEncoder.TryCompress(src, scratch, out var written, quality, ZstandardCompressionOptions.DefaultWindowLog2) && written < src.Length)
            {
                actualMethod = PageCompressionMethod.Zstd;
                stream.Write(scratch.AsSpan(0, written));
                return written;
            }
        }

        actualMethod = PageCompressionMethod.None;
        if (!src.IsEmpty)
        {
            stream.Write(src);
        }
        return src.Length;
    }

    private static void WriteMeshContent(Stream stream, ParsedMesh mesh, MeshletMeshData* meshletData, MeshBakeSettings settings)
    {
        var assetStartOffset = stream.Position;

        // Bundle meshlets, quantized positions, attributes, and 18-bit micro-triangles into 128KB pages
        using var packedPages = PagePacker.PackPages(meshletData, mesh.boundingBox, settings.PositionQuantizationBits, AllocationHandle.Persistent);

        var pageDirectory = packedPages.pageDirectory;
        var pageBuffers = packedPages.pageBuffers;
        var reorderedMeshlets = packedPages.reorderedMeshlets;

        var compression = settings.PageCompression;
        var quality = Math.Clamp(settings.PageCompressionQuality, ZstandardCompressionOptions.MinQuality, ZstandardCompressionOptions.MaxQuality);
        var scratch = new byte[(int)ZstandardEncoder.GetMaxCompressedLength(MeshletPageConstants.PAGE_SIZE)];

        var header = new MeshContentHeader
        {
            magic = MeshContentHeader.MAGIC,
            version = MeshContentHeader.VERSION,
            meshletCount = reorderedMeshlets.Count,
            meshletGroupCount = meshletData->groups.Count,
            meshletHierarchyNodeCount = meshletData->hierarchyNodes.Count,
            materialSlotCount = meshletData->materialSlotCount,
            lodLevelCount = meshletData->lodLevelCount,
            pageCount = pageDirectory.Count,
            rootPageCount = pageDirectory.Count > 0 && pageDirectory[0].isRootPage != 0 ? 1 : 0,
            rootMeshletCount = pageDirectory.Count > 0 && pageDirectory[0].isRootPage != 0 ? pageDirectory[0].meshletCount : 0,
            boundsMin = mesh.boundingBox.Min,
            boundsMax = mesh.boundingBox.Max,
            boundingSphereCenter = (mesh.boundingBox.Min + mesh.boundingBox.Max) * 0.5f,
            boundingSphereRadius = Misaki.HighPerformance.Mathematics.math.length(mesh.boundingBox.Max - (mesh.boundingBox.Min + mesh.boundingBox.Max) * 0.5f),
            metadataCompression = compression,
            meshFlags = mesh.meshFlags,
            positionQuantStep = packedPages.positionQuantStep,
        };

        // Write header placeholder
        stream.Write(header);

        // Hierarchy DAG nodes
        var hierarchyBytes = MemoryMarshal.AsBytes(meshletData->hierarchyNodes.AsSpan());
        header.hierarchyOffset = stream.Position - assetStartOffset;
        header.hierarchyUncompressedSize = hierarchyBytes.Length;
        header.hierarchySize = WriteCompressedBytes(stream, hierarchyBytes, compression, quality, ref scratch, out var hierarchyMethod);
        if (hierarchyMethod == PageCompressionMethod.Zstd)
        {
            header.metadataCompressionMask |= MeshContentHeader.METADATA_MASK_HIERARCHY;
        }

        // Meshlet Groups
        var groupBytes = MemoryMarshal.AsBytes(meshletData->groups.AsSpan());
        header.groupOffset = stream.Position - assetStartOffset;
        header.groupUncompressedSize = groupBytes.Length;
        header.groupSize = WriteCompressedBytes(stream, groupBytes, compression, quality, ref scratch, out var groupMethod);
        if (groupMethod == PageCompressionMethod.Zstd)
        {
            header.metadataCompressionMask |= MeshContentHeader.METADATA_MASK_GROUP;
        }

        // Optional per-hierarchy-node bone influences for skinned limb-level BVH culling
        if (meshletData->hierarchyNodeBones.IsCreated && meshletData->hierarchyNodeBones.Count > 0)
        {
            var hierarchyBonesBytes = MemoryMarshal.AsBytes(meshletData->hierarchyNodeBones.AsSpan());
            header.hierarchyBonesOffset = stream.Position - assetStartOffset;
            header.hierarchyBonesUncompressedSize = hierarchyBonesBytes.Length;
            header.hierarchyBonesSize = WriteCompressedBytes(stream, hierarchyBonesBytes, compression, quality, ref scratch, out var hierarchyBonesMethod);
            if (hierarchyBonesMethod == PageCompressionMethod.Zstd)
            {
                header.metadataCompressionMask |= MeshContentHeader.METADATA_MASK_HIERARCHY_BONES;
            }
        }
        else
        {
            header.hierarchyBonesOffset = 0;
            header.hierarchyBonesUncompressedSize = 0;
            header.hierarchyBonesSize = 0;
        }

        // Page Directory Table placeholder
        var pageDirStartPos = stream.Position;
        header.pageDirectoryOffset = stream.Position - assetStartOffset;
        stream.Write(pageDirectory.AsSpan());
        header.pageDirectorySize = stream.Position - assetStartOffset - header.pageDirectoryOffset;

        // Root Page 0
        if (pageBuffers.Length > 0 && pageDirectory[0].isRootPage != 0)
        {
            ref var p0 = ref pageDirectory[0];
            p0.fileOffset = (ulong)(stream.Position - assetStartOffset);
            p0.uncompressedSize = (uint)pageBuffers[0].Length;
            p0.compressedSize = (uint)WriteCompressedBytes(stream, pageBuffers[0], compression, quality, ref scratch, out p0.compressionMethod);

            header.rootPageOffset = (long)p0.fileOffset;
            header.rootPageSize = p0.compressedSize;
        }

        // Bulk Pages 1..N
        if (pageBuffers.Length > 1)
        {
            header.bulkPagesOffset = stream.Position - assetStartOffset;
            for (var p = 1; p < pageBuffers.Length; p++)
            {
                ref var dirEntry = ref pageDirectory[p];
                dirEntry.fileOffset = (ulong)(stream.Position - assetStartOffset);
                dirEntry.uncompressedSize = (uint)pageBuffers[p].Length;
                dirEntry.compressedSize = (uint)WriteCompressedBytes(stream, pageBuffers[p], compression, quality, ref scratch, out dirEntry.compressionMethod);
            }
            header.bulkPagesSize = stream.Position - assetStartOffset - header.bulkPagesOffset;
        }

        // Material Parts
        header.materialPartOffset = stream.Position - assetStartOffset;
        WriteMaterialParts(stream, mesh.materialParts.AsSpan());
        header.materialPartSize = stream.Position - assetStartOffset - header.materialPartOffset;

        // Ray Tracing Proxy Geometry
        using var proxyMesh = BuildRayTracingProxy(mesh, settings, AllocationHandle.Persistent);
        header.rayTracingProxyOffset = stream.Position - assetStartOffset;
        header.rayTracingProxyVertexCount = proxyMesh.positions.Count;
        header.rayTracingProxyIndexCount = proxyMesh.indices.Count;
        var proxyPosBytes = MemoryMarshal.AsBytes(proxyMesh.positions.AsSpan());
        var proxyIdxBytes = MemoryMarshal.AsBytes(proxyMesh.indices.AsSpan());
        var proxyUvBytes = MemoryMarshal.AsBytes(proxyMesh.packedUvs.AsSpan());
        var proxySlotBytes = MemoryMarshal.AsBytes(proxyMesh.materialSlots.AsSpan());
        var proxySlotPaddedLen = (proxySlotBytes.Length + 3) & ~3;
        var proxySkinBytes = proxyMesh.packedSkinWeights.IsCreated ? proxyMesh.packedSkinWeights.AsSpan() : ReadOnlySpan<byte>.Empty;
        var proxyUncompressedBytes = proxyPosBytes.Length + proxyIdxBytes.Length + proxyUvBytes.Length + proxySlotPaddedLen + proxySkinBytes.Length;
        header.rayTracingProxyUncompressedSize = proxyUncompressedBytes;

        if (proxyUvBytes.Length > 0)
        {
            header.rayTracingProxyFlags |= MeshContentHeader.RT_PROXY_FLAG_HAS_UV0;
        }

        if (proxySlotBytes.Length > 0)
        {
            header.rayTracingProxyFlags |= MeshContentHeader.RT_PROXY_FLAG_HAS_MATERIAL_SLOTS;
        }

        if (proxySkinBytes.Length > 0)
        {
            header.rayTracingProxyFlags |= MeshContentHeader.RT_PROXY_FLAG_HAS_SKIN_WEIGHTS;
        }

        if (proxyUncompressedBytes > 0)
        {
            var combinedProxy = new byte[proxyUncompressedBytes];
            var writeOffset = 0;
            proxyPosBytes.CopyTo(combinedProxy.AsSpan(writeOffset));
            writeOffset += proxyPosBytes.Length;
            proxyIdxBytes.CopyTo(combinedProxy.AsSpan(writeOffset));
            writeOffset += proxyIdxBytes.Length;
            if (proxyUvBytes.Length > 0)
            {
                proxyUvBytes.CopyTo(combinedProxy.AsSpan(writeOffset));
                writeOffset += proxyUvBytes.Length;
            }
            if (proxySlotBytes.Length > 0)
            {
                proxySlotBytes.CopyTo(combinedProxy.AsSpan(writeOffset));
                writeOffset += proxySlotPaddedLen;
            }
            if (proxySkinBytes.Length > 0)
            {
                proxySkinBytes.CopyTo(combinedProxy.AsSpan(writeOffset));
            }

            header.rayTracingProxySize = WriteCompressedBytes(stream, combinedProxy, compression, quality, ref scratch, out var proxyMethod);
            if (proxyMethod == PageCompressionMethod.Zstd)
            {
                header.metadataCompressionMask |= MeshContentHeader.METADATA_MASK_RAYTRACING_PROXY;
            }
        }

        var endOfAsset = stream.Position;

        // Backpatch Page Directory with real file offsets and compressed sizes
        stream.Position = pageDirStartPos;
        stream.Write(pageDirectory.AsSpan());

        // Backpatch Header with all real offsets and sizes
        stream.Position = assetStartOffset;
        stream.Write(header);
        stream.Position = endOfAsset;
        stream.Flush();
    }

    internal struct RayTracingProxyMesh : IDisposable
    {
        public UnsafeList<float3> positions;
        public UnsafeList<uint> indices;
        public UnsafeList<uint> packedUvs;
        public UnsafeList<byte> materialSlots;
        public UnsafeList<byte> packedSkinWeights;

        public void Dispose()
        {
            positions.Dispose();
            indices.Dispose();
            packedUvs.Dispose();
            materialSlots.Dispose();
            if (packedSkinWeights.IsCreated)
            {
                packedSkinWeights.Dispose();
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WritePackedSkinWeight(byte* dst, in SkinVertexWeights sw, bool use16BitBones)
    {
        var packedWeights = (uint)sw.weight0 | ((uint)sw.weight1 << 8) | ((uint)sw.weight2 << 16) | ((uint)sw.weight3 << 24);
        if (use16BitBones)
        {
            var b01 = (uint)sw.bone0 | ((uint)sw.bone1 << 16);
            var b23 = (uint)sw.bone2 | ((uint)sw.bone3 << 16);
            Unsafe.WriteUnaligned(dst, b01);
            Unsafe.WriteUnaligned(dst + 4, b23);
            Unsafe.WriteUnaligned(dst + 8, packedWeights);
        }
        else
        {
            var b0123 = (uint)(sw.bone0 & 0xFFu) | ((uint)(sw.bone1 & 0xFFu) << 8) | ((uint)(sw.bone2 & 0xFFu) << 16) | ((uint)(sw.bone3 & 0xFFu) << 24);
            Unsafe.WriteUnaligned(dst, b0123);
            Unsafe.WriteUnaligned(dst + 4, packedWeights);
        }
    }

    private static uint PackHalf2(float2 uv)
    {
        var hx = BitConverter.HalfToUInt16Bits((Half)uv.x);
        var hy = BitConverter.HalfToUInt16Bits((Half)uv.y);
        return hx | ((uint)hy << 16);
    }

    private static RayTracingProxyMesh BuildFallbackProxy(ParsedMesh mesh, Vertex* pVertices, AllocationHandle allocationHandle)
    {
        var triCount = mesh.indices.Count / 3;
        var hasMultiMaterial = mesh.materialParts.Count > 1;
        var isSkinned = (mesh.meshFlags & MeshFlags.Skinned) != 0 && mesh.skinWeights.IsCreated && mesh.skinWeights.Count == mesh.vertices.Count;
        var use16BitBones = (mesh.meshFlags & MeshFlags.Skin16BitBones) != 0;
        var skinStride = use16BitBones ? SkinVertexWeights.PACKED_16BIT_BYTES : SkinVertexWeights.PACKED_8BIT_BYTES;

        var fallbackProxy = new RayTracingProxyMesh
        {
            positions = new UnsafeList<float3>(mesh.vertices.Count, allocationHandle),
            indices = new UnsafeList<uint>(mesh.indices.Count, allocationHandle),
            packedUvs = new UnsafeList<uint>(mesh.vertices.Count, allocationHandle),
            materialSlots = hasMultiMaterial ? new UnsafeList<byte>(triCount, allocationHandle) : default,
            packedSkinWeights = isSkinned ? new UnsafeList<byte>(mesh.vertices.Count * skinStride, allocationHandle) : default
        };

        if (isSkinned)
        {
            fallbackProxy.packedSkinWeights.UnsafeSetCount(mesh.vertices.Count * skinStride);
        }
        var pSkinDst = isSkinned ? (byte*)fallbackProxy.packedSkinWeights.GetUnsafePtr() : null;
        var pSkinSrc = isSkinned ? (SkinVertexWeights*)mesh.skinWeights.GetUnsafePtr() : null;

        for (var i = 0; i < mesh.vertices.Count; i++)
        {
            fallbackProxy.positions.Add(pVertices[i].position);
            fallbackProxy.packedUvs.Add(PackHalf2(pVertices[i].uv));
            if (isSkinned)
            {
                WritePackedSkinWeight(pSkinDst + i * skinStride, in pSkinSrc[i], use16BitBones);
            }
        }

        fallbackProxy.indices.AddRange(mesh.indices.AsSpan());

        if (hasMultiMaterial)
        {
            fallbackProxy.materialSlots.UnsafeSetCount(triCount);
            fallbackProxy.materialSlots.AsSpan().Clear();

            for (var p = 0; p < mesh.materialParts.Count; p++)
            {
                var part = mesh.materialParts[p];
                var slot = (byte)Math.Clamp(part.materialIndex, 0, 255);
                var startTri = Math.Max(0, part.indexStart / 3);
                var endTri = Math.Min(triCount, (part.indexStart + part.indexCount) / 3);
                for (var t = startTri; t < endTri; t++)
                {
                    fallbackProxy.materialSlots[t] = slot;
                }
            }
        }

        return fallbackProxy;
    }

    private static nuint SimplifyIndexSlice(uint* pDst, uint* pSrc, int indexCount, Vertex* pVertices, int vertexCount, float percent, float fallbackRelativeError, bool forceLockBorder)
    {
        var triCount = indexCount / 3;
        if (triCount < 64)
        {
            Buffer.MemoryCopy(pSrc, pDst, (long)indexCount * sizeof(uint), (long)indexCount * sizeof(uint));
            return (nuint)indexCount;
        }

        nuint targetIndexCount;
        float targetError;
        if (percent > 0.0f)
        {
            targetIndexCount = (nuint)Math.Max(3, ((int)(indexCount * percent) / 3) * 3);
            targetError = 1.0f;
        }
        else
        {
            targetIndexCount = (nuint)Math.Max(3, ((int)(indexCount * 0.1f) / 3) * 3);
            targetError = Math.Max(1e-4f, fallbackRelativeError);
        }

        var resultError = 0.0f;
        var options = (forceLockBorder || percent <= 0.0f) ? SimplifyOptions.LockBorder : SimplifyOptions.None;
        var outCount = MeshOptApi.Simplify(pDst, pSrc, (nuint)indexCount, (float*)&pVertices->position, (nuint)vertexCount, (nuint)sizeof(Vertex), targetIndexCount, targetError, options, &resultError);
        if (outCount == 0 || outCount > (nuint)indexCount)
        {
            Buffer.MemoryCopy(pSrc, pDst, (long)indexCount * sizeof(uint), (long)indexCount * sizeof(uint));
            return (nuint)indexCount;
        }

        return outCount;
    }

    private static RayTracingProxyMesh BuildRayTracingProxy(ParsedMesh mesh, MeshBakeSettings settings, AllocationHandle allocationHandle)
    {
        var pVertices = (Vertex*)mesh.vertices.GetUnsafePtr();
        var triCount = mesh.indices.Count / 3;
        var percent = Math.Clamp(settings.FallbackPercentage, 0.0f, 1.0f);

        if (percent >= 1.0f || triCount <= 1000)
        {
            return BuildFallbackProxy(mesh, pVertices, allocationHandle);
        }

        var hasMultiMaterial = mesh.materialParts.Count > 1;
        using var destIndices = new UnsafeArray<uint>(mesh.indices.Count, allocationHandle);
        var pSrcIndices = (uint*)mesh.indices.GetUnsafePtr();
        var pDstIndices = (uint*)destIndices.GetUnsafePtr();
        nuint totalIndexCount = 0;
        var materialSlots = hasMultiMaterial ? new UnsafeList<byte>(triCount, allocationHandle) : default;

        if (hasMultiMaterial)
        {
            // Simplify each material part independently with LockBorder to prevent cracks across slot seams and preserve exact per-triangle slot mapping.
            for (var p = 0; p < mesh.materialParts.Count; p++)
            {
                var part = mesh.materialParts[p];
                if (part.indexCount < 3 || part.indexStart < 0 || part.indexStart + part.indexCount > mesh.indices.Count)
                {
                    continue;
                }

                var outCount = SimplifyIndexSlice(pDstIndices + totalIndexCount, pSrcIndices + part.indexStart, part.indexCount, pVertices, mesh.vertices.Count, percent, settings.FallbackRelativeError, forceLockBorder: true);
                var outTris = (int)(outCount / 3);
                var slot = (byte)Math.Clamp(part.materialIndex, 0, 255);
                var prevTriCount = materialSlots.Count;
                materialSlots.UnsafeSetCount(prevTriCount + outTris);
                materialSlots.AsSpan().Slice(prevTriCount, outTris).Fill(slot);

                MeshOptApi.OptimizeVertexCache(pDstIndices + totalIndexCount, pDstIndices + totalIndexCount, outCount, (nuint)mesh.vertices.Count);
                totalIndexCount += outCount;
            }

            if (totalIndexCount == 0)
            {
                materialSlots.Dispose();
                return BuildFallbackProxy(mesh, pVertices, allocationHandle);
            }
        }
        else
        {
            totalIndexCount = SimplifyIndexSlice(pDstIndices, pSrcIndices, mesh.indices.Count, pVertices, mesh.vertices.Count, percent, settings.FallbackRelativeError, forceLockBorder: false);
            if (totalIndexCount == 0 || totalIndexCount > (nuint)mesh.indices.Count)
            {
                return BuildFallbackProxy(mesh, pVertices, allocationHandle);
            }
        }

        using var remap = new UnsafeArray<uint>(mesh.vertices.Count, allocationHandle);
        var numUniqueVertices = (uint)MeshOptApi.GenerateVertexRemap(
            (uint*)remap.GetUnsafePtr(),
            pDstIndices,
            totalIndexCount,
            pVertices,
            (nuint)mesh.vertices.Count,
            (nuint)sizeof(Vertex));

        var isSkinned = (mesh.meshFlags & MeshFlags.Skinned) != 0 && mesh.skinWeights.IsCreated && mesh.skinWeights.Count == mesh.vertices.Count;
        var use16BitBones = (mesh.meshFlags & MeshFlags.Skin16BitBones) != 0;
        var skinStride = use16BitBones ? SkinVertexWeights.PACKED_16BIT_BYTES : SkinVertexWeights.PACKED_8BIT_BYTES;

        var proxy = new RayTracingProxyMesh
        {
            positions = new UnsafeList<float3>((int)numUniqueVertices, allocationHandle),
            indices = new UnsafeList<uint>((int)totalIndexCount, allocationHandle),
            packedUvs = new UnsafeList<uint>((int)numUniqueVertices, allocationHandle),
            materialSlots = materialSlots,
            packedSkinWeights = isSkinned ? new UnsafeList<byte>((int)numUniqueVertices * skinStride, allocationHandle) : default
        };
        proxy.positions.UnsafeSetCount((int)numUniqueVertices);
        proxy.indices.UnsafeSetCount((int)totalIndexCount);
        proxy.packedUvs.UnsafeSetCount((int)numUniqueVertices);
        if (isSkinned)
        {
            proxy.packedSkinWeights.UnsafeSetCount((int)numUniqueVertices * skinStride);
        }

        var pSkinDst = isSkinned ? (byte*)proxy.packedSkinWeights.GetUnsafePtr() : null;
        var pSkinSrc = isSkinned ? (SkinVertexWeights*)mesh.skinWeights.GetUnsafePtr() : null;

        for (var i = 0; i < mesh.vertices.Count; i++)
        {
            var newIdx = remap[i];
            if (newIdx != ~0u && newIdx < numUniqueVertices)
            {
                proxy.positions[(int)newIdx] = pVertices[i].position;
                proxy.packedUvs[(int)newIdx] = PackHalf2(pVertices[i].uv);
                if (isSkinned)
                {
                    WritePackedSkinWeight(pSkinDst + (int)newIdx * skinStride, in pSkinSrc[i], use16BitBones);
                }
            }
        }

        MeshOptApi.RemapIndexBuffer((uint*)proxy.indices.GetUnsafePtr(), pDstIndices, totalIndexCount, (uint*)remap.GetUnsafePtr());

        if (!hasMultiMaterial)
        {
            MeshOptApi.OptimizeVertexCache((uint*)proxy.indices.GetUnsafePtr(), (uint*)proxy.indices.GetUnsafePtr(), totalIndexCount, numUniqueVertices);
        }

        return proxy;
    }

    private static void WriteMaterialParts(Stream stream, ReadOnlySpan<MaterialPartInfo> parts)
    {
        if (parts.IsEmpty)
        {
            return;
        }

        var buffer = parts.Length <= 64
            ? stackalloc MeshContentMaterialPart[parts.Length]
            : new MeshContentMaterialPart[parts.Length];

        for (var i = 0; i < parts.Length; i++)
        {
            buffer[i] = new MeshContentMaterialPart
            {
                materialIndex = parts[i].materialIndex,
                indexStart = parts[i].indexStart,
                indexCount = parts[i].indexCount,
                vertexStart = parts[i].vertexStart,
                vertexCount = parts[i].vertexCount,
            };
        }

        stream.Write(MemoryMarshal.AsBytes(buffer));
    }
}
