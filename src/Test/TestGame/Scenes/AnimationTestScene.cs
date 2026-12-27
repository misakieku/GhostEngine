using Ghost.Core;
using Ghost.Core.Animation;
using Ghost.Core.Graphics;
using Ghost.Engine;
using Ghost.Engine.Animation;
using Ghost.Engine.Audio;
using Ghost.Engine.Components;
using Ghost.Engine.Input;
using Ghost.Engine.Physics;
using Ghost.Engine.ShaderProperties;
using Ghost.Engine.Streaming;
using Ghost.Engine.Systems;
using Ghost.Engine.Utilities;
using Ghost.Engine.Volumes;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Ghost.Graphics.RHI;
using Misaki.HighPerformance.LowLevel.Buffer;
using Misaki.HighPerformance.LowLevel.Collections;
using Misaki.HighPerformance.Mathematics;
using SDL;
using System.Runtime.CompilerServices;

namespace TestGame.Scenes;

/// <summary>
/// Interactive Phase 3 animation runtime showcase demonstrating:
/// code-first IAnimController, BlendSpace1D, C2-continuous Inertialization,
/// Upper-Body Action Slot + BoneMask + MeshSpaceBlend, Additive Recoil Slot,
/// BoneAttachment props/lights, RootMotionDelta locomotion, and double-buffered AnimationNotifyEvents.
/// </summary>
internal sealed class AnimationTestScene : ITestScene
{
    private static readonly AnimParam<float> s_paramStance = AnimParam.Float("DemoStance");
    private static readonly AnimParam<int> s_paramMode = AnimParam.Int("DemoMode");
    private static readonly AnimParam<bool> s_paramUseInertialization = AnimParam.Bool("UseInertialization");

    private static readonly ulong s_notifyWavePeak = AnimationNameHash.Hash("WavePeak");
    private static readonly ulong s_notifyWaveWindow = AnimationNameHash.Hash("WaveWindow");
    private static readonly ulong s_notifyMarchStepL = AnimationNameHash.Hash("MarchStepL");
    private static readonly ulong s_notifyMarchStepR = AnimationNameHash.Hash("MarchStepR");

    private IAssetEntry? _dwarfPrefab;
    private IAssetEntry? _runClipAsset;
    private IAssetEntry? _cubePrefab;
    private IAssetEntry? _skyAsset;
    private IAssetEntry? _footstepAsset;

    private Entity _cameraEntity;
    private Entity _heroDwarf;
    private Entity _marchDwarf;
    private Entity _headBeaconCube;
    private Entity _headBeaconLight;

    private Handle<AnimationClip> _idleClip;
    private Handle<AnimationClip> _runClip;
    private Handle<AnimationClip> _heroicClip;
    private Handle<AnimationClip> _crouchClip;
    private Handle<AnimationClip> _waveClip;
    private Handle<AnimationClip> _recoilClip;
    private Handle<AnimationClip> _marchClip;
    private Handle<BoneMask> _upperBodyMask;
    private Handle<BlendSpace1D> _stanceBlendSpace;
    private Handle<IAnimController> _heroControllerHandle;
    private Handle<AudioClip> _footstepClip;

    private AnimationAssetStore? _assets;
    private AnimationService? _animService;
    private DemoRuntimeState _runtimeState = new();

    public int EntityCapacity => 128;
    public PhysicsConfig? PhysicsConfig => Ghost.Engine.Physics.PhysicsConfig.Default;

    private sealed class DemoRuntimeState
    {
        public bool initialized;
        public bool useInertialization = true;
        public bool footIkEnabled = true;
        public bool lookAtEnabled = true;
        public int stanceMode; // 0 = Idle, 1 = Run, 2 = Heroic, 3 = Crouch, 4 = Manual BlendSpace
        public float stanceBlend;
        public float beaconFlashTimer;
        public float marchDirection = 1.0f;
        public Action? initializeRuntimeAssets;
        public Entity heroDwarf;
        public Entity marchDwarf;
        public Entity headBeaconCube;
        public Entity headBeaconLight;
        public Handle<AudioClip> footstepClip;
    }

    private sealed class HeroDemoController : IAnimController
    {
        private readonly Handle<BlendSpace1D> _stanceBlendSpace;
        private readonly Handle<AnimationClip> _idleClip;
        private readonly Handle<AnimationClip> _runClip;
        private readonly Handle<AnimationClip> _heroicClip;
        private readonly Handle<AnimationClip> _crouchClip;

        private int _lastMode = -1;
        private float _blendPhase;
        private float _clipTime;

        public HeroDemoController(Handle<BlendSpace1D> stanceBlendSpace, Handle<AnimationClip> idleClip, Handle<AnimationClip> runClip, Handle<AnimationClip> heroicClip, Handle<AnimationClip> crouchClip)
        {
            _stanceBlendSpace = stanceBlendSpace;
            _idleClip = idleClip;
            _runClip = runClip;
            _heroicClip = heroicClip;
            _crouchClip = crouchClip;
        }

        public void Evaluate(ref AnimEvalContext ctx)
        {
            var mode = ctx.GetParam(s_paramMode, 0);
            var useInert = ctx.GetParam(s_paramUseInertialization, true);

            if (_lastMode >= 0 && mode != _lastMode)
            {
                if (useInert)
                {
                    ctx.RequestInertialization(0.35f);
                }
                _clipTime = 0.0f;
            }
            _lastMode = mode;

            if (mode == 4)
            {
                var stance = ctx.GetParam(s_paramStance, 0.0f);
                ctx.EvaluateBlendSpace1D(_stanceBlendSpace, stance, ref _blendPhase, emitNotifies: true);
                LockPelvisHorizontal(ref ctx);
                return;
            }

            var prevTime = _clipTime;
            _clipTime += ctx.DeltaTime;

            var targetClip = mode switch
            {
                1 => _runClip.IsValid ? _runClip : _heroicClip,
                2 => _heroicClip,
                3 => _crouchClip,
                _ => _idleClip,
            };

            ctx.EvaluateClip(targetClip, _clipTime, emitNotifies: true, prevTime: prevTime, looping: true);
            if (mode == 1)
            {
                LockPelvisHorizontal(ref ctx);
            }
        }

        private static void LockPelvisHorizontal(ref AnimEvalContext ctx)
        {
            var pelvis = ctx.Skeleton.pelvisBoneIndex;
            if ((uint)pelvis < (uint)ctx.OutputPose.BoneCount)
            {
                var p = ctx.OutputPose.Translations[pelvis];
                var refP = ctx.Skeleton.refTranslations[pelvis];
                ctx.OutputPose.Translations[pelvis] = new float3(refP.x, p.y, refP.z);
            }
        }
    }

    private sealed class AnimationDemoSystem : SystemBase
    {
        private readonly DemoRuntimeState _state;
        private AnimationService? _animService;
        private AudioService? _audioService;

        public AnimationDemoSystem(DemoRuntimeState state)
        {
            _state = state;
        }

        protected override void OnInitialize(scoped in SystemAPI systemAPI)
        {
            if (systemAPI.World.HasService<AnimationService>())
            {
                _animService = systemAPI.World.GetService<AnimationService>();
            }
            if (systemAPI.World.HasService<AudioService>())
            {
                _audioService = systemAPI.World.GetService<AudioService>();
            }
        }

        protected override void OnUpdate(scoped in SystemUpdateAPI systemAPI)
        {
            if (!_state.initialized)
            {
                _state.initializeRuntimeAssets?.Invoke();
                return;
            }

            if (_animService == null)
            {
                return;
            }

            var em = systemAPI.World.EntityManager;
            var dt = systemAPI.Time.DeltaTime;

            // Consume double-buffered AnimationNotifyEvents emitted on worker threads for this world.
            var events = _animService.GetNotifyEvents(systemAPI.World);
            for (var i = 0; i < events.Length; i++)
            {
                ref readonly var ev = ref events[i];
                if (ev.phase == AnimNotifyPhase.Tick)
                {
                    continue;
                }

                var label = ev.nameHash == s_notifyWavePeak ? "WavePeak"
                    : ev.nameHash == s_notifyWaveWindow ? "WaveWindow"
                    : ev.nameHash == s_notifyMarchStepL ? "MarchStepL"
                    : ev.nameHash == s_notifyMarchStepR ? "MarchStepR"
                    : $"0x{ev.nameHash:X16}";

                Logger.Info($"[AnimDemo] Notify '{label}' ({ev.phase}) entity={ev.entity} t={ev.clipTime:F2}s payload={ev.userData}");

                if (ev.entity == _state.heroDwarf && (ev.phase == AnimNotifyPhase.Instant || ev.phase == AnimNotifyPhase.Begin))
                {
                    _state.beaconFlashTimer = 0.35f;
                }

                if ((ev.nameHash == s_notifyMarchStepL || ev.nameHash == s_notifyMarchStepR) && ev.phase == AnimNotifyPhase.Instant && _audioService != null && _state.footstepClip.IsValid)
                {
                    var stepPos = em.Exists(ev.entity) && em.HasComponent<LocalToWorld>(ev.entity)
                        ? em.GetComponent<LocalToWorld>(ev.entity).matrix.c3.xyz
                        : float3.zero;
                    var pitch = ev.nameHash == s_notifyMarchStepL ? 0.96f : 1.04f;
                    _audioService.PlayOneShotAt(_state.footstepClip, stepPos, volume: 0.9f, minDistance: 1.0f, maxDistance: 25.0f, bus: AudioBus.SFX, pitch: pitch);
                }
            }

            // Pulse head beacon light & cube scale when a notify fires on the hero dwarf.
            if (_state.beaconFlashTimer > 0.0f)
            {
                _state.beaconFlashTimer = Math.Max(0.0f, _state.beaconFlashTimer - dt);
            }

            var pulse = _state.beaconFlashTimer > 0.0f ? (1.0f + (_state.beaconFlashTimer / 0.35f) * 1.4f) : 1.0f;
            if (_state.headBeaconCube.IsValid && em.Exists(_state.headBeaconCube) && em.HasComponent<BoneAttachment>(_state.headBeaconCube))
            {
                ref var att = ref em.GetComponent<BoneAttachment>(_state.headBeaconCube);
                att.localScale = new float3(0.09f * pulse);
            }
            if (_state.headBeaconLight.IsValid && em.Exists(_state.headBeaconLight) && em.HasComponent<PunctualLight>(_state.headBeaconLight))
            {
                ref var light = ref em.GetComponent<PunctualLight>(_state.headBeaconLight);
                light.intensity = _state.beaconFlashTimer > 0.0f ? 65000.0f : 6000.0f;
                light.color = _state.beaconFlashTimer > 0.0f ? new float3(1.0f, 0.35f, 0.15f) : new float3(0.25f, 0.75f, 1.0f);
            }

            // Apply RootMotionDelta extracted from the marching dwarf to its ECS LocalTransform.
            if (_state.marchDwarf.IsValid && em.Exists(_state.marchDwarf) && em.HasComponent<RootMotionDelta>(_state.marchDwarf) && em.HasComponent<LocalTransform>(_state.marchDwarf))
            {
                ref readonly var rm = ref em.GetComponent<RootMotionDelta>(_state.marchDwarf);
                if (rm.valid != 0)
                {
                    ref var lt = ref em.GetComponent<LocalTransform>(_state.marchDwarf);
                    var worldDelta = math.mul(lt.rotation, rm.deltaPosition);
                    lt.position += worldDelta;
                    lt.rotation = math.normalize(math.mul(lt.rotation, rm.deltaRotation));

                    // Patrol gently along Z between [-3.5, +3.5] so the root-motion runner stays in camera view.
                    if (lt.position.z < -3.5f && _state.marchDirection > 0.0f)
                    {
                        _state.marchDirection = -1.0f;
                        lt.rotation = quaternion.AxisAngle(new float3(0, 1, 0), math.radians(180.0f));
                    }
                    else if (lt.position.z > 3.5f && _state.marchDirection < 0.0f)
                    {
                        _state.marchDirection = 1.0f;
                        lt.rotation = quaternion.identity;
                    }
                }
            }
        }
    }

    public void Setup(EngineCore engine, World world)
    {
        _assets = engine.AssetManager.AnimationAssets;
        _animService = world.GetService<AnimationService>();
        var em = world.EntityManager;

        _cameraEntity = em.CreateEntity(
            new Camera
            {
                swapChainIndex = 0,
                depthTarget = Handle<GPUTexture>.Invalid,
                nearClipPlane = 0.01f,
                farClipPlane = 1000.0f,
                focalLength = 24.0f,
                sensorSize = new float2(36.0f, 24.0f),
                iso = 100.0f,
                shutterSpeed = 1.0f / 125.0f,
                aperture = 8.0f,
                gateFit = GateFit.Vertical,
                renderingLayerMask = RenderingLayerMask.All,
            },
            new LocalToWorld
            {
                matrix = float4x4.TRS(new float3(-0.8f, 1.55f, -5.2f), quaternion.EulerXYZ(math.radians(new float3(7.0f, 0.0f, 0.0f))), float3.one)
            },
            FirstPersonCamera.Default,
            new InputReceiver(InputProfileDatabase.FIRST_PERSON_CAMERA_PROFILE_ID, true),
            default(ActionState),
            AudioListener.Default);

        _cubePrefab = engine.AssetManager.ResolveAsset("Meshes/cube");
        _dwarfPrefab = engine.AssetManager.ResolveAsset("Meshes/Dwarf Idle");
        _runClipAsset = engine.AssetManager.ResolveAsset("Meshes/Sword And Shield Run#Anim_mixamo.com");
        if (_runClipAsset != null)
        {
            _runClipAsset.ReadAssetData(ref _runClip);
        }

        if (engine.AssetManager.TryResolveAsset("Audio/384901__ali_6868__knight-left-footstep-forestgrass-5-with-chainmail", out _footstepAsset))
        {
            _footstepAsset.ReadAssetData(ref _footstepClip);
        }
        else
        {
            Logger.Warning("[AnimDemo] Footstep audio asset not found in manifest. Publish Ghost.AssetForge.CLI and rebuild TestGame to bake it.");
        }

        // Studio floor with static physics collider (top surface at y = 0) for Foot IK raycasts.
        var floor = PrefabUtility.Instantiate(world, _cubePrefab, new float3(0.0f, -0.25f, 0.0f), quaternion.identity, new float3(16.0f, 0.25f, 16.0f)).GetValueOrThrow();
        em.AddComponent(floor, PhysicsCollider.Box(float3.one, layer: PhysicsLayer.Static));
        em.AddComponent(floor, default(StaticTransform));

        // Raised step block directly under Hero Dwarf's right foot (top surface at y = 0.20, spanning x in [-0.06, +0.46]) so Foot IK plants cleanly on uneven terrain!
        var stepBlock = PrefabUtility.Instantiate(world, _cubePrefab, new float3(0.20f, 0.10f, -0.02f), quaternion.identity, new float3(0.26f, 0.10f, 0.42f)).GetValueOrThrow();
        em.AddComponent(stepBlock, PhysicsCollider.Box(float3.one, layer: PhysicsLayer.Static));
        em.AddComponent(stepBlock, default(StaticTransform));

        // Center Hero Dwarf: driven by code-first IAnimController + BlendSpace1D + Inertialization + Action Slots + Foot IK + Camera LookAt.
        _heroDwarf = PrefabUtility.Instantiate(world, _dwarfPrefab, new float3(0.4f, 0.0f, 0.0f), quaternion.identity, float3.one).GetValueOrThrow();
        em.AddComponent(_heroDwarf, AnimFootIK.Create("mixamorig:LeftFoot", "mixamorig:RightFoot", footHeightOffset: 0.0f, maxPelvisDrop: 0.40f, maxStepUp: 0.40f, layerMask: PhysicsLayer.MaskOf(PhysicsLayer.Static)));
        var lookAt = AnimLookAt.Create("mixamorig:Head", "mixamorig:Neck", "mixamorig:Spine2", maxYawDeg: 70.0f, maxPitchDeg: 35.0f, smoothSpeed: 8.0f);
        lookAt.targetEntity = _cameraEntity;
        em.AddComponent(_heroDwarf, lookAt);

        // Left Marching Dwarf: driven by real Mixamo Root Motion Run clip + RootMotionDelta + URO Significance.
        _marchDwarf = PrefabUtility.Instantiate(world, _dwarfPrefab, new float3(-2.1f, 0.0f, 1.6f), quaternion.identity, float3.one).GetValueOrThrow();
        em.AddComponent(_marchDwarf, RootMotionDelta.Identity);
        em.AddComponent(_marchDwarf, AnimSignificance.Default);

        // Attach a handheld staff prop to Hero Dwarf's right hand via BoneAttachment.
        var staffEntity = PrefabUtility.Instantiate(world, _cubePrefab, float3.zero, quaternion.identity, new float3(0.045f, 0.55f, 0.045f)).GetValueOrThrow();
        em.AddComponent(staffEntity, BoneAttachment.Create(_heroDwarf, "mixamorig:RightHand", new float3(0.0f, 0.28f, 0.05f), quaternion.AxisAngle(new float3(1, 0, 0), math.radians(15.0f)), new float3(0.045f, 0.55f, 0.045f)));

        // Attach a notify-reactive beacon cube + point light above Hero Dwarf's head via BoneAttachment.
        _headBeaconCube = PrefabUtility.Instantiate(world, _cubePrefab, float3.zero, quaternion.identity, new float3(0.09f)).GetValueOrThrow();
        em.AddComponent(_headBeaconCube, BoneAttachment.Create(_heroDwarf, "mixamorig:Head", new float3(0.0f, 0.55f, 0.0f), quaternion.identity, new float3(0.09f)));

        _headBeaconLight = em.CreateEntity(
            LocalTransform.Identity,
            default(LocalToWorld),
            BoneAttachment.Create(_heroDwarf, "mixamorig:Head", new float3(0.0f, 0.72f, -0.2f)),
            new PunctualLight
            {
                type = PunctualLightType.Point,
                unit = PunctualLightUnit.Lumen,
                color = new float3(0.25f, 0.75f, 1.0f),
                shadowResolution = 256,
                intensity = 6000.0f,
                range = 6.0f,
                innerSpotAngle = math.radians(15.0f),
                outerSpotAngle = math.radians(40.0f),
                nearPlane = 0.1f,
                normalBias = 0.5f,
                depthBias = 0.5f,
                shadowLodErrorScale = 1.0f,
                fadeDistance = 1000.0f,
                shadowFadeDistance = 1000.0f,
                sourceRadius = 0.05f,
                lightingDimmer = 1.0f,
                diffuseDimmer = 1.0f,
                specularDimmer = 1.0f,
                shadowDimmer = 0.0f,
                renderingLayerMask = RenderingLayerMask.All,
            });

        // Attach a small torch cube to Marching Dwarf's left hand.
        var torchEntity = PrefabUtility.Instantiate(world, _cubePrefab, float3.zero, quaternion.identity, new float3(0.05f, 0.30f, 0.05f)).GetValueOrThrow();
        em.AddComponent(torchEntity, BoneAttachment.Create(_marchDwarf, "mixamorig:LeftHand", new float3(0.0f, 0.18f, 0.04f), quaternion.identity, new float3(0.05f, 0.30f, 0.05f)));

        // Lighting & skybox.
        em.CreateEntity(
            DirectionalLight.Default with
            {
                color = new float3(1.0f, 0.96f, 0.88f),
                sunDiskAngularDiameter = math.radians(0.53f),
                intensity = 100_000.0f,
                shadowResolution = 2048,
                lightingDimmer = 1.0f,
                shadowDimmer = 1.0f,
                diffuseDimmer = 1.0f,
                specularDimmer = 1.0f,
                normalBias = 0.75f,
                depthBias = 0.75f,
                shadowLodErrorScale = 3.0f,
                contactShadow = true,
                renderingLayerMask = RenderingLayerMask.All,
            },
            new LocalToWorld
            {
                matrix = float4x4.TRS(new float3(0.0f, 50.0f, 0.0f), quaternion.EulerXYZ(math.radians(new float3(45.0f, 215.0f, 0.0f))), float3.one)
            });

        _skyAsset = engine.AssetManager.ResolveAsset("Textures/resting_place_4k");
        var skyboxHandle = default(Handle<GPUTexture>);
        _skyAsset.ReadAssetData(ref skyboxHandle);

        var volumeData = new RenderVolumeDataContainer(64);
        volumeData.Set(new EnvironmentSettings { skyType = SkyType.HDRI });
        volumeData.Set(new HDRISettings { intensity = 2500.0f, tint = float3.one, texture = skyboxHandle });
        volumeData.Set(new ExposureSettings { mode = ExposureMode.AutomaticHistogram, fixedExposure = 12.0f });
        volumeData.Set(new ShadowSettings { shadowMode = ShadowMode.ShadowMap, maxDistance = 50.0f });
        volumeData.Set(new RayTracingSettings { cullMode = RayTracingCullMode.ExtendedFrustum, solidAngleThreshold = math.radians(4.0f), rayBias = 0.02f, distanceRayBias = 0.05f });
        volumeData.Set(new VolumetricFogSettings { enabled = false });

        em.CreateEntity(new RenderVolume { renderingLayerMask = RenderingLayerMask.All, isGlobal = true, weight = 1.0f, priority = 1 }, volumeData);

        ConfigureFloorMaterial(engine);

        _runtimeState.heroDwarf = _heroDwarf;
        _runtimeState.marchDwarf = _marchDwarf;
        _runtimeState.headBeaconCube = _headBeaconCube;
        _runtimeState.headBeaconLight = _headBeaconLight;
        _runtimeState.footstepClip = _footstepClip;
        _runtimeState.initializeRuntimeAssets = () => TryInitializeDemoClipsAndController(world);

        world.SystemManager.GetSystem<SimulationSystemGroup>().AddSystem(new AnimationDemoSystem(_runtimeState));

        // Attempt immediate init if skeleton asset is already synchronously loaded.
        TryInitializeDemoClipsAndController(world);

        LogControls();
    }

    private void TryInitializeDemoClipsAndController(World world)
    {
        if (_runtimeState.initialized || _assets == null || _animService == null)
        {
            return;
        }

        var em = world.EntityManager;
        if (!_heroDwarf.IsValid || !em.Exists(_heroDwarf) || !em.HasComponent<Animator>(_heroDwarf))
        {
            return;
        }

        ref readonly var heroAnim = ref em.GetComponent<Animator>(_heroDwarf);
        var skelRef = _assets.GetSkeletonReference(heroAnim.skeleton);
        if (skelRef.IsFailure || !skelRef.Value.IsCreated)
        {
            return;
        }

        // Wait until the real Mixamo root-motion run clip finishes streaming if present.
        if (_runClipAsset != null && !_runClipAsset.IsLoadingComplete())
        {
            return;
        }

        ref readonly var skeleton = ref skelRef.Value;
        _idleClip = heroAnim.clip;
        var hasRealRunClip = _runClip.IsValid && _assets.GetClipReference(_runClip) is { IsSuccess: true } rr && rr.Value.IsCreated;

        // Raw Mixamo FBX clips contain no baked notifies; attach left/right footstep notifies for the demo.
        if (hasRealRunClip)
        {
            var runClipRef = _assets.GetClipReference(_runClip);
            if (runClipRef.IsSuccess && runClipRef.Value.notifyCount == 0 && !runClipRef.Value.notifies.IsCreated && runClipRef.Value.duration > 0.0f)
            {
                ref var runClip = ref runClipRef.Value;
                var notifyArr = new UnsafeArray<AnimationNotifyDef>(2, AllocationHandle.Persistent);
                notifyArr[0] = new AnimationNotifyDef { time = runClip.duration * 0.15f, duration = 0.0f, eventId = s_notifyMarchStepL, payload = 0u };
                notifyArr[1] = new AnimationNotifyDef { time = runClip.duration * 0.65f, duration = 0.0f, eventId = s_notifyMarchStepR, payload = 1u };
                runClip.notifies = notifyArr;
                runClip.notifyCount = 2;
            }
        }

        // Build procedural clips targeting the Dwarf's Mixamo skeleton for stance/action/additive slots.
        var heroic = BuildHeroicStanceClip(in skeleton);
        var crouch = BuildPowerCrouchClip(in skeleton);
        var wave = BuildUpperBodyWaveClip(in skeleton);
        var recoil = BuildAdditiveRecoilClip(in skeleton);
        var march = BuildRootMotionMarchClip(in skeleton);

        _heroicClip = _assets.RegisterClip(ref heroic);
        _crouchClip = _assets.RegisterClip(ref crouch);
        _waveClip = _assets.RegisterClip(ref wave);
        _recoilClip = _assets.RegisterClip(ref recoil);
        _marchClip = _assets.RegisterClip(ref march);

        _upperBodyMask = _animService.CreateBoneMaskFromBranch(heroAnim.skeleton, "mixamorig:Spine1", weight: 1.0f);

        Span<BlendSpaceSample1D> stanceSamples = stackalloc BlendSpaceSample1D[2];
        stanceSamples[0] = new BlendSpaceSample1D(0.0f, _idleClip);
        stanceSamples[1] = new BlendSpaceSample1D(1.0f, hasRealRunClip ? _runClip : _heroicClip);
        _stanceBlendSpace = _animService.CreateBlendSpace1D(stanceSamples);

        var controller = new HeroDemoController(_stanceBlendSpace, _idleClip, hasRealRunClip ? _runClip : Handle<AnimationClip>.Invalid, _heroicClip, _crouchClip);
        _heroControllerHandle = _animService.RegisterController(controller);

        _animService.SetController(world, _heroDwarf, _heroControllerHandle);
        _animService.SetParam(world, _heroDwarf, s_paramMode, 0);
        _animService.SetParam(world, _heroDwarf, s_paramStance, 0.0f);
        _animService.SetParam(world, _heroDwarf, s_paramUseInertialization, true);

        // Configure Left Dwarf to sprint with the real Mixamo root-motion clip (fallback to procedural march).
        if (_marchDwarf.IsValid && em.Exists(_marchDwarf) && em.HasComponent<Animator>(_marchDwarf))
        {
            ref var marchAnim = ref em.GetComponent<Animator>(_marchDwarf);
            marchAnim.clip = hasRealRunClip ? _runClip : _marchClip;
            marchAnim.time = 0.0f;
            marchAnim.speed = 1.0f;
            marchAnim.flags = AnimatorFlags.Loop | AnimatorFlags.ApplyRootMotion;
        }

        _runtimeState.initialized = true;
        Logger.Info($"[AnimDemo] Runtime initialized (Real 'Sword And Shield Run' clip: {(hasRealRunClip ? "LOADED" : "fallback")}).");
    }

    public void OnKeyDown(EngineCore engine, World world, SDL_Keycode key)
    {
        if (!_runtimeState.initialized || _animService == null)
        {
            return;
        }

        var em = world.EntityManager;

        switch (key)
        {
            case SDL_Keycode.SDLK_1:
                _runtimeState.stanceMode = 0;
                _animService.SetParam(world, _heroDwarf, s_paramMode, 0);
                Logger.Info($"[AnimDemo] Stance -> 1: Mixamo Idle (Inertialization={_runtimeState.useInertialization})");
                break;

            case SDL_Keycode.SDLK_2:
                _runtimeState.stanceMode = 1;
                _animService.SetParam(world, _heroDwarf, s_paramMode, 1);
                Logger.Info($"[AnimDemo] Stance -> 2: Mixamo Sword & Shield Run (Inertialization={_runtimeState.useInertialization})");
                break;

            case SDL_Keycode.SDLK_3:
                _runtimeState.stanceMode = 2;
                _animService.SetParam(world, _heroDwarf, s_paramMode, 2);
                Logger.Info($"[AnimDemo] Stance -> 3: Heroic Ready (Inertialization={_runtimeState.useInertialization})");
                break;

            case SDL_Keycode.SDLK_4:
                _runtimeState.stanceMode = 3;
                _animService.SetParam(world, _heroDwarf, s_paramMode, 3);
                Logger.Info($"[AnimDemo] Stance -> 4: Power Crouch (Inertialization={_runtimeState.useInertialization})");
                break;

            case SDL_Keycode.SDLK_Z:
                _runtimeState.stanceMode = 4;
                _runtimeState.stanceBlend = Math.Clamp(_runtimeState.stanceBlend - 0.1f, 0.0f, 1.0f);
                _animService.SetParam(world, _heroDwarf, s_paramMode, 4);
                _animService.SetParam(world, _heroDwarf, s_paramStance, _runtimeState.stanceBlend);
                Logger.Info($"[AnimDemo] BlendSpace1D (Idle <-> Run) = {_runtimeState.stanceBlend:F2}");
                break;

            case SDL_Keycode.SDLK_X:
                _runtimeState.stanceMode = 4;
                _runtimeState.stanceBlend = Math.Clamp(_runtimeState.stanceBlend + 0.1f, 0.0f, 1.0f);
                _animService.SetParam(world, _heroDwarf, s_paramMode, 4);
                _animService.SetParam(world, _heroDwarf, s_paramStance, _runtimeState.stanceBlend);
                Logger.Info($"[AnimDemo] BlendSpace1D (Idle <-> Run) = {_runtimeState.stanceBlend:F2}");
                break;

            case SDL_Keycode.SDLK_I:
                _runtimeState.useInertialization = !_runtimeState.useInertialization;
                _animService.SetParam(world, _heroDwarf, s_paramUseInertialization, _runtimeState.useInertialization);
                Logger.Info($"[AnimDemo] Inertialization = {(_runtimeState.useInertialization ? "ON (0.35s quintic)" : "OFF (hard cut)")}");
                break;

            case SDL_Keycode.SDLK_R:
                _animService.PlayAction(
                    world,
                    _heroDwarf,
                    _waveClip,
                    layer: AnimSlotLayer.UpperBody,
                    blendIn: 0.18f,
                    blendOut: 0.25f,
                    priority: 5,
                    mask: _upperBodyMask,
                    speed: 1.0f,
                    flags: AnimActionFlags.MeshSpaceBlend);
                Logger.Info("[AnimDemo] ActionSlot[UpperBody]: Wave (BoneMask=Spine1+, MeshSpaceBlend, Notifies enabled)");
                break;

            case SDL_Keycode.SDLK_T:
                _animService.PlayAction(
                    world,
                    _heroDwarf,
                    _recoilClip,
                    layer: AnimSlotLayer.Additive,
                    blendIn: 0.05f,
                    blendOut: 0.20f,
                    priority: 10,
                    mask: _upperBodyMask,
                    speed: 1.0f,
                    flags: AnimActionFlags.Additive);
                Logger.Info("[AnimDemo] ActionSlot[Additive]: Upper-body Recoil / Hit-React");
                break;

            case SDL_Keycode.SDLK_F:
                _runtimeState.footIkEnabled = !_runtimeState.footIkEnabled;
                if (_heroDwarf.IsValid && em.Exists(_heroDwarf) && em.HasComponent<AnimFootIK>(_heroDwarf))
                {
                    em.GetComponent<AnimFootIK>(_heroDwarf).weight = _runtimeState.footIkEnabled ? 1.0f : 0.0f;
                }
                Logger.Info($"[AnimDemo] Two-Bone Foot IK = {(_runtimeState.footIkEnabled ? "ON" : "OFF")}");
                break;

            case SDL_Keycode.SDLK_L:
                _runtimeState.lookAtEnabled = !_runtimeState.lookAtEnabled;
                if (_heroDwarf.IsValid && em.Exists(_heroDwarf) && em.HasComponent<AnimLookAt>(_heroDwarf))
                {
                    em.GetComponent<AnimLookAt>(_heroDwarf).weight = _runtimeState.lookAtEnabled ? 1.0f : 0.0f;
                }
                Logger.Info($"[AnimDemo] Multi-Bone Camera LookAt = {(_runtimeState.lookAtEnabled ? "ON" : "OFF")}");
                break;

            case SDL_Keycode.SDLK_SPACE:
            case SDL_Keycode.SDLK_P:
                TogglePause(em, _heroDwarf);
                TogglePause(em, _marchDwarf);
                break;

            case SDL_Keycode.SDLK_0:
                _runtimeState.stanceMode = 0;
                _runtimeState.stanceBlend = 0.0f;
                _runtimeState.marchDirection = 1.0f;
                _animService.SetParam(world, _heroDwarf, s_paramMode, 0);
                _animService.SetParam(world, _heroDwarf, s_paramStance, 0.0f);
                _animService.StopAction(world, _heroDwarf, AnimSlotLayer.UpperBody, 0.1f);
                _animService.StopAction(world, _heroDwarf, AnimSlotLayer.Additive, 0.1f);
                if (_marchDwarf.IsValid && em.Exists(_marchDwarf) && em.HasComponent<LocalTransform>(_marchDwarf))
                {
                    ref var lt = ref em.GetComponent<LocalTransform>(_marchDwarf);
                    lt.position = new float3(-2.1f, 0.0f, 1.6f);
                    lt.rotation = quaternion.identity;
                }
                Logger.Info("[AnimDemo] Reset scene state.");
                break;
        }
    }

    private static void TogglePause(EntityManager em, Entity entity)
    {
        if (entity.IsValid && em.Exists(entity) && em.HasComponent<Animator>(entity))
        {
            ref var anim = ref em.GetComponent<Animator>(entity);
            anim.flags ^= AnimatorFlags.Paused;
        }
    }

    private static void LogControls()
    {
        Logger.Info("=== GhostEngine Phase 3 & 4 Animation Demo Controls ===");
        Logger.Info("  [1 / 2 / 3 / 4] : Switch Hero (1: Mixamo Idle, 2: Mixamo S&S Run, 3: Heroic, 4: Crouch)");
        Logger.Info("  [I]             : Toggle Inertialization ON/OFF (compare quintic decay vs hard pop)");
        Logger.Info("  [Z / X]         : Scrub BlendSpace1D (Mixamo Idle <-> Sword & Shield Run)");
        Logger.Info("  [R]             : Play Upper-Body Wave ActionSlot (BoneMask + MeshSpaceBlend + Notifies)");
        Logger.Info("  [T]             : Play Additive Recoil ActionSlot (layers over Idle, Run, or Wave)");
        Logger.Info("  [F]             : Toggle Two-Bone Foot IK ON/OFF (step block under Hero's right foot)");
        Logger.Info("  [L]             : Toggle Multi-Bone Camera LookAt ON/OFF (Hero tracks camera)");
        Logger.Info("  [F2 / F3]       : Toggle RIS / RayTraced Shadows (live skinned RT BLAS refit!)");
        Logger.Info("  [Space / P]     : Pause / Resume animations   |   [0] : Reset");
    }

    private static void ConfigureFloorMaterial(EngineCore engine)
    {
        var mat = engine.AssetManager.ResolveAsset("Meshes/cube#Materials/Material_0");
        Task.Run(async () =>
        {
            while (!mat.IsLoadingComplete())
            {
                await Task.Delay(10);
            }
            if (mat.State != AssetState.Ready)
            {
                return;
            }
            var matHandle = default(Handle<Material>);
            mat.ReadAssetData(ref matHandle);
            engine.RenderEngine.ResourceManager.SetMaterialProperty(matHandle, new GhostStandardLitShaderProperties
            {
                baseColor = new float3(0.75f, 0.77f, 0.80f),
                roughness = 0.45f,
                metallic = 0.0f,
                opacity = 1.0f,
                surfaceType = (uint)MaterialSurfaceType.Opaque,
            });
            mat.Release();
        });
    }

    // Procedural clip builders targeting the Mixamo skeleton so Phase 3 features are visually clear with a single FBX asset.

    private static AnimationClip BuildHeroicStanceClip(in Skeleton skel)
    {
        const int frames = 31;
        const float duration = 1.5f;
        return BuildProceduralClip(in skel, frames, duration, looping: true, hasRootMotion: false, notifies: null, (in Skeleton s, string boneName, int boneIdx, int f, float tNorm) =>
        {
            var breathe = MathF.Sin(tNorm * math.PI2);
            var refR = s.refRotations[boneIdx];

            quaternion? rot = boneName switch
            {
                "mixamorig:Spine" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-8.0f + breathe * 2.0f, 12.0f, 0.0f)))),
                "mixamorig:Spine2" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-6.0f + breathe * 2.5f, 10.0f, 0.0f)))),
                "mixamorig:Head" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(6.0f, -18.0f, 0.0f)))),
                "mixamorig:RightArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-20.0f, 0.0f, -35.0f + breathe * 4.0f)))),
                "mixamorig:RightForeArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(0.0f, -45.0f, 0.0f)))),
                "mixamorig:LeftArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(15.0f, 0.0f, 40.0f - breathe * 4.0f)))),
                "mixamorig:LeftForeArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(0.0f, 55.0f, 0.0f)))),
                _ => null,
            };
            return (null, rot);
        });
    }

    private static AnimationClip BuildPowerCrouchClip(in Skeleton skel)
    {
        const int frames = 31;
        const float duration = 1.2f;
        var hipRef = skel.refTranslations[0];
        var dropY = skel.pelvisRestHeight * 0.22f;

        return BuildProceduralClip(in skel, frames, duration, looping: true, hasRootMotion: false, notifies: null, (in Skeleton s, string boneName, int boneIdx, int f, float tNorm) =>
        {
            var bounce = MathF.Sin(tNorm * math.PI2);
            float3? pos = boneIdx == 0 ? hipRef + new float3(0.0f, -dropY + bounce * 0.04f, 0.0f) : null;
            var refR = s.refRotations[boneIdx];

            quaternion? rot = boneName switch
            {
                "mixamorig:Spine" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(26.0f + bounce * 3.0f, 0.0f, 0.0f)))),
                "mixamorig:Spine1" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(12.0f, 0.0f, 0.0f)))),
                "mixamorig:Head" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-28.0f, 0.0f, 0.0f)))),
                "mixamorig:LeftUpLeg" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-42.0f, 0.0f, -8.0f)))),
                "mixamorig:RightUpLeg" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-42.0f, 0.0f, 8.0f)))),
                "mixamorig:LeftLeg" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(72.0f, 0.0f, 0.0f)))),
                "mixamorig:RightLeg" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(72.0f, 0.0f, 0.0f)))),
                "mixamorig:LeftArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-35.0f, 0.0f, 25.0f)))),
                "mixamorig:RightArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-35.0f, 0.0f, -25.0f)))),
                _ => null,
            };
            return (pos, rot);
        });
    }

    private static AnimationClip BuildUpperBodyWaveClip(in Skeleton skel)
    {
        const int frames = 46;
        const float duration = 1.5f;
        var notifies = new[]
        {
            new AnimationNotifyDef { time = 0.25f, duration = 0.95f, eventId = s_notifyWaveWindow, payload = 1u },
            new AnimationNotifyDef { time = 0.45f, duration = 0.0f, eventId = s_notifyWavePeak, payload = 1u },
            new AnimationNotifyDef { time = 0.95f, duration = 0.0f, eventId = s_notifyWavePeak, payload = 2u },
        };

        return BuildProceduralClip(in skel, frames, duration, looping: false, hasRootMotion: false, notifies: notifies, (in Skeleton s, string boneName, int boneIdx, int f, float tNorm) =>
        {
            var waveSwing = MathF.Sin(tNorm * math.PI2 * 2.5f);
            var refR = s.refRotations[boneIdx];

            quaternion? rot = boneName switch
            {
                "mixamorig:Spine1" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-5.0f, -8.0f, 6.0f)))),
                "mixamorig:Head" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-6.0f, 10.0f, -8.0f + waveSwing * 5.0f)))),
                "mixamorig:RightShoulder" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(0.0f, 0.0f, -25.0f)))),
                "mixamorig:RightArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-15.0f, 0.0f, -110.0f + waveSwing * 14.0f)))),
                "mixamorig:RightForeArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(0.0f, 0.0f, -35.0f + waveSwing * 38.0f)))),
                _ => null,
            };
            return (null, rot);
        });
    }

    private static AnimationClip BuildAdditiveRecoilClip(in Skeleton skel)
    {
        const int frames = 21;
        const float duration = 0.45f;

        return BuildProceduralClip(in skel, frames, duration, looping: false, hasRootMotion: false, notifies: null, (in Skeleton s, string boneName, int boneIdx, int f, float tNorm) =>
        {
            // Fast snap backward, damped spring recovery (relative to bind pose -> additive delta!).
            var impulse = MathF.Sin(tNorm * MathF.PI) * MathF.Exp(-tNorm * 2.2f);
            var refR = s.refRotations[boneIdx];

            quaternion? rot = boneName switch
            {
                "mixamorig:Spine1" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-26.0f * impulse, 14.0f * impulse, 0.0f)))),
                "mixamorig:Spine2" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-22.0f * impulse, 12.0f * impulse, 0.0f)))),
                "mixamorig:Head" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-32.0f * impulse, -10.0f * impulse, 0.0f)))),
                "mixamorig:LeftArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(25.0f * impulse, 0.0f, 20.0f * impulse)))),
                "mixamorig:RightArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(25.0f * impulse, 0.0f, -20.0f * impulse)))),
                _ => null,
            };
            return (null, rot);
        });
    }

    private static AnimationClip BuildRootMotionMarchClip(in Skeleton skel)
    {
        const int frames = 37;
        const float duration = 1.2f;
        var hipRef = skel.refTranslations[0];
        var strideDistance = 1.35f;

        var notifies = new[]
        {
            new AnimationNotifyDef { time = 0.30f, duration = 0.0f, eventId = s_notifyMarchStepL, payload = 0u },
            new AnimationNotifyDef { time = 0.90f, duration = 0.0f, eventId = s_notifyMarchStepR, payload = 1u },
        };

        return BuildProceduralClip(in skel, frames, duration, looping: true, hasRootMotion: true, notifies: notifies, (in Skeleton s, string boneName, int boneIdx, int f, float tNorm) =>
        {
            var swing = MathF.Sin(tNorm * math.PI2);
            var bob = MathF.Abs(MathF.Sin(tNorm * math.PI2)) * 0.04f;
            // Dwarf faces -Z in bind pose, so forward root motion moves along -Z.
            float3? pos = boneIdx == 0 ? hipRef + new float3(0.0f, bob, -strideDistance * tNorm) : null;
            var refR = s.refRotations[boneIdx];

            quaternion? rot = boneName switch
            {
                "mixamorig:Spine" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(6.0f, swing * 8.0f, 0.0f)))),
                "mixamorig:LeftUpLeg" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(swing * 34.0f, 0.0f, 0.0f)))),
                "mixamorig:RightUpLeg" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-swing * 34.0f, 0.0f, 0.0f)))),
                "mixamorig:LeftLeg" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(MathF.Max(0.0f, -swing) * 45.0f, 0.0f, 0.0f)))),
                "mixamorig:RightLeg" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(MathF.Max(0.0f, swing) * 45.0f, 0.0f, 0.0f)))),
                "mixamorig:LeftArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(-swing * 30.0f, 0.0f, 65.0f)))),
                "mixamorig:RightArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(swing * 30.0f, 0.0f, -65.0f)))),
                "mixamorig:LeftForeArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(0.0f, 35.0f, 0.0f)))),
                "mixamorig:RightForeArm" => math.mul(refR, quaternion.EulerXYZ(math.radians(new float3(0.0f, -35.0f, 0.0f)))),
                _ => null,
            };
            return (pos, rot);
        });
    }

    private delegate (float3? pos, quaternion? rot) BoneSampleDelegate(in Skeleton skel, string boneName, int boneIdx, int frame, float tNorm);

    private static readonly string[] s_knownMixamoBones =
    {
        "mixamorig:Hips", "mixamorig:Spine", "mixamorig:Spine1", "mixamorig:Spine2", "mixamorig:Neck", "mixamorig:Head",
        "mixamorig:LeftShoulder", "mixamorig:RightShoulder", "mixamorig:LeftArm", "mixamorig:RightArm",
        "mixamorig:LeftForeArm", "mixamorig:RightForeArm", "mixamorig:LeftHand", "mixamorig:RightHand",
        "mixamorig:LeftUpLeg", "mixamorig:RightUpLeg", "mixamorig:LeftLeg", "mixamorig:RightLeg",
    };

    private static unsafe AnimationClip BuildProceduralClip(in Skeleton skel, int frameCount, float duration, bool looping, bool hasRootMotion, AnimationNotifyDef[]? notifies, BoneSampleDelegate sampler)
    {
        var trackList = new List<AnimationTrackHeader>();
        using var frameMs = new MemoryStream();

        for (var b = 0; b < s_knownMixamoBones.Length; b++)
        {
            var boneName = s_knownMixamoBones[b];
            var boneIdx = skel.FindBoneIndex(boneName);
            if (boneIdx < 0)
            {
                continue;
            }

            var (testPos, testRot) = sampler(in skel, boneName, boneIdx, 0, 0.0f);
            if (!testPos.HasValue && !testRot.HasValue)
            {
                continue;
            }

            var header = new AnimationTrackHeader
            {
                boneNameHash = AnimationNameHash.Hash(boneName),
                targetBoneIndex = boneIdx,
                flags = AnimationTrackFlags.None,
            };

            if (testPos.HasValue)
            {
                header.flags |= AnimationTrackFlags.TranslationSampled;
                header.translationOffset = (uint)frameMs.Position;
                for (var f = 0; f < frameCount; f++)
                {
                    var tNorm = frameCount > 1 ? (float)f / (frameCount - 1) : 0.0f;
                    var (p, _) = sampler(in skel, boneName, boneIdx, f, tNorm);
                    var val = p ?? skel.refTranslations[boneIdx];
                    var bytes = new ReadOnlySpan<byte>(&val, sizeof(float3));
                    frameMs.Write(bytes);
                }
            }

            if (testRot.HasValue)
            {
                header.flags |= AnimationTrackFlags.RotationSampled;
                header.rotationOffset = (uint)frameMs.Position;
                for (var f = 0; f < frameCount; f++)
                {
                    var tNorm = frameCount > 1 ? (float)f / (frameCount - 1) : 0.0f;
                    var (_, r) = sampler(in skel, boneName, boneIdx, f, tNorm);
                    var packed = PackedQuaternion48.Pack(r ?? skel.refRotations[boneIdx]);
                    var bytes = new ReadOnlySpan<byte>(&packed, sizeof(PackedQuaternion48));
                    frameMs.Write(bytes);
                }
            }

            trackList.Add(header);
        }

        var frameBytes = frameMs.ToArray();
        var tracksArr = new UnsafeArray<AnimationTrackHeader>(Math.Max(1, trackList.Count), AllocationHandle.Persistent);
        for (var i = 0; i < trackList.Count; i++)
        {
            tracksArr[i] = trackList[i];
        }

        var frameArr = frameBytes.Length > 0 ? new UnsafeArray<byte>(frameBytes.Length, AllocationHandle.Persistent) : default;
        if (frameBytes.Length > 0)
        {
            frameBytes.CopyTo(frameArr.AsSpan());
        }

        var notifyCount = notifies?.Length ?? 0;
        var notifyArr = notifyCount > 0 ? new UnsafeArray<AnimationNotifyDef>(notifyCount, AllocationHandle.Persistent) : default;
        if (notifyCount > 0 && notifies != null)
        {
            for (var i = 0; i < notifyCount; i++)
            {
                notifyArr[i] = notifies[i];
            }
        }

        var clipFlags = (looping ? AnimationClipFlags.Looping : AnimationClipFlags.None)
            | (hasRootMotion ? AnimationClipFlags.HasRootMotion : AnimationClipFlags.None);

        return new AnimationClip
        {
            tracks = tracksArr,
            constantData = default,
            frameData = frameArr,
            notifies = notifyArr,
            skeletonGuid = Guid.Empty,
            duration = duration,
            sampleRate = (frameCount - 1) / MathF.Max(duration, 1e-4f),
            frameCount = frameCount,
            trackCount = trackList.Count,
            notifyCount = notifyCount,
            flags = clipFlags,
            rootBoneIndex = 0,
            pelvisRestHeight = skel.pelvisRestHeight,
        };
    }

    public void Dispose()
    {
        if (_animService != null)
        {
            _animService.UnregisterController(_heroControllerHandle);
            _animService.ReleaseBlendSpace1D(_stanceBlendSpace);
            _animService.ReleaseBoneMask(_upperBodyMask);
        }

        if (_assets != null)
        {
            _assets.ReleaseClip(_heroicClip);
            _assets.ReleaseClip(_crouchClip);
            _assets.ReleaseClip(_waveClip);
            _assets.ReleaseClip(_recoilClip);
            _assets.ReleaseClip(_marchClip);
        }

        _dwarfPrefab?.Release();
        _runClipAsset?.Release();
        _cubePrefab?.Release();
        _skyAsset?.Release();
        _footstepAsset?.Release();
    }
}
