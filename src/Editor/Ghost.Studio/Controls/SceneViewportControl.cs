using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using Ghost.AssetForge.Core.Models;
using Ghost.Core;
using Ghost.Editor.Core.Commands;
using Ghost.Editor.Core.Gizmos;
using Ghost.Editor.Core.Rendering;
using Ghost.Editor.Core.Selection;
using Ghost.Editor.Core.Serialization;
using Ghost.Editor.Core.Sync;
using Ghost.Engine.Components;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Utilities;
using Ghost.Entities;
using Ghost.Graphics.Core;
using Ghost.Studio.Host;
using Ghost.Studio.Rendering;
using Misaki.HighPerformance.Mathematics;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;

namespace Ghost.Studio.Controls;

/// <summary>
/// Avalonia viewport control hosting a <see cref="CompositionSurfaceVisual"/> backed by
/// <see cref="SharedSceneViewportTarget"/> with native Avalonia overlays, RenderGraph gizmos,
/// analytic transform manipulation, interactive ViewCube, and drag-drop authoring support.
/// </summary>
public sealed class SceneViewportControl : Panel
{
    private const double HUD_UPDATE_INTERVAL_SECONDS = 0.25;
    private const float PICK_CLICK_THRESHOLD_DIP_SQ = 16.0f;
    private const float SNAP_ANIMATION_DURATION_SECONDS = 0.16f;

    private static readonly DataFormat<string> s_projectAssetAppFormat = DataFormat.CreateStringApplicationFormat("Ghost.ProjectAssetPath");
    private static readonly DataFormat<string> s_projectAssetInProcessFormat = DataFormat.CreateInProcessFormat<string>("Ghost.ProjectAssetPath");

    private static readonly GizmoThemeColors s_gizmoTokens = new GizmoThemeColors(
        accent: GizmoThemeColors.FromRgba(0x2F, 0x6F, 0xC8),
        accentHovered: GizmoThemeColors.FromRgba(0x3F, 0x82, 0xDF),
        borderSubtle: GizmoThemeColors.FromRgba(0x3E, 0x3E, 0x3E),
        headerBar: GizmoThemeColors.FromRgba(0x22, 0x22, 0x22),
        semanticWarning: GizmoThemeColors.FromRgba(0xE6, 0xB8, 0x3A),
        textPrimary: GizmoThemeColors.FromRgba(0xE4, 0xE4, 0xE4));

    private readonly Control _surfaceHost;
    private readonly GizmoIconOverlayLayer _iconOverlayLayer;
    private readonly Border _toolbarBorder;
    private readonly ToggleButton _moveButton;
    private readonly ToggleButton _rotateButton;
    private readonly ToggleButton _scaleButton;
    private readonly ToggleButton _spaceButton;
    private readonly ToggleButton _snapButton;
    private readonly ToggleButton _gridButton;
    private readonly ToggleButton _gizmosButton;
    private readonly Button _moreButton;
    private readonly StackPanel _flyoutPanel;
    private readonly ViewCubeControl _viewCube;
    private readonly TextBlock _hudTextBlock;
    private readonly Border _hudBorder;

    private readonly RenderGraphGizmoCanvas _gizmoCanvas = new RenderGraphGizmoCanvas();
    private readonly TransformGizmoController _gizmoController = new TransformGizmoController();
    private readonly List<GizmoIconOverlay> _iconSnapshotBuffer = new List<GizmoIconOverlay>(64);
    private readonly object _iconSnapshotLock = new object();

    private readonly HashSet<Key> _heldKeys = new HashSet<Key>();
    private readonly Stopwatch _fpsStopwatch = Stopwatch.StartNew();

    private CompositionDrawingSurface? _surface;
    private CompositionSurfaceVisual? _surfaceVisual;
    private TopLevel? _topLevel;
    private EditorEngineHost? _host;

    private bool _interopInitialized;
    private bool _animationLoopActive;
    private bool _isLeftDown;
    private bool _isRightDown;
    private bool _isMiddleDown;
    private bool _isAltDown;
    private bool _isShiftDown;
    private bool _isCtrlDown;
    private bool _frameSelectedPressed;
    private bool _hasLastPointerPos;
    private bool _pendingPickOnRelease;
    private bool _isToolbarPointerOver;
    private bool _isCategoryFlyoutOpen;
    private bool _syncingToolbar;
    private bool _isRenderingPaused;
    private float _cachedRenderScaling = 1.0f;
    private Point _lastPointerPos;
    private Point _leftPressOrigin;
    private Vector2 _accumulatedPointerDelta;
    private float _accumulatedWheelDelta;

    private bool _snapActive;
    private float _snapStartYaw;
    private float _snapStartPitch;
    private float _snapDeltaYaw;
    private float _snapTargetPitch;
    private float _snapElapsed;
    private double _lastFrameSeconds;

    private int _hudFrameCounter;
    private double _hudLastSampleSeconds;
    private double _currentFps;

    /// <summary>
    /// Fires once when <see cref="Compositor.TryGetCompositionGpuInterop"/> completes, providing the compositor's adapter LUID.
    /// </summary>
    public event Action<ulong?>? InteropReady;

    /// <summary>
    /// Fires on the UI thread when a frame is presented to the compositor surface, passing the cumulative presented count.
    /// </summary>
    public event Action<int>? FramePresented;

    /// <summary>
    /// Fires on the UI thread after each animation frame tick so docked editor panels can synchronize revision deltas.
    /// </summary>
    public event Action? FrameTicked;

    /// <summary>
    /// Optional callback invoked when a <c>.gscene</c> asset is dropped onto the viewport for additive loading.
    /// </summary>
    public Action<string>? OpenSceneAdditiveRequested { get; set; }

    /// <summary>
    /// Gets the shared D3D12/Avalonia viewport target owned by this control.
    /// </summary>
    public SharedSceneViewportTarget ViewportTarget { get; } = new SharedSceneViewportTarget(frameBufferCount: 3);

    /// <summary>
    /// Gets or sets whether viewport rendering is paused (for example while Play Mode is running) to yield GPU and CPU resources.
    /// </summary>
    public bool IsRenderingPaused
    {
        get => _isRenderingPaused;
        set
        {
            if (_isRenderingPaused == value)
            {
                return;
            }

            _isRenderingPaused = value;
            if (_isRenderingPaused)
            {
                _hudTextBlock.Text = "PLAYING (Paused)";
            }
            else if (_animationLoopActive && _host != null)
            {
                _lastFrameSeconds = _fpsStopwatch.Elapsed.TotalSeconds;
                _hudLastSampleSeconds = 0.0;
                RequestNextAnimationFrame();
            }
        }
    }

    /// <summary>
    /// Gets the shared per-frame viewport input state consumed by editor camera, gizmos, and picking systems.
    /// </summary>
    public EditorViewportInputState InputState { get; } = new EditorViewportInputState();

    /// <summary>
    /// Gets a summary string describing the active GPU interop mode and adapter status.
    /// </summary>
    public string InteropStatusSummary { get; private set; } = "Interop: Pending";

    /// <summary>
    /// Initializes a new <see cref="SceneViewportControl"/> with its composition surface host layer, icon overlay,
    /// floating gizmo toolbar, ViewCube, status HUD, and drag-drop target.
    /// </summary>
    public SceneViewportControl()
    {
        Focusable = true;
        ClipToBounds = true;
        Background = Brushes.Transparent;

        _surfaceHost = new Border
        {
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        _iconOverlayLayer = new GizmoIconOverlayLayer
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
        };

        _moveButton = CreateToolbarToggle("Move", "Translate (W)");
        _rotateButton = CreateToolbarToggle("Rotate", "Rotate (E)");
        _scaleButton = CreateToolbarToggle("Scale", "Scale (R)");
        _spaceButton = CreateToolbarToggle("World", "Toggle World / Local Space (X)");
        _snapButton = CreateToolbarToggle("Snap", "Toggle Transform Snapping");
        _gridButton = CreateToolbarToggle("Grid", "Toggle Viewport Grid (G)");
        _gizmosButton = CreateToolbarToggle("Gizmos", "Toggle Scene Gizmos");

        _flyoutPanel = new StackPanel
        {
            Spacing = 4,
            MinWidth = 150,
        };

        var flyout = new Flyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Content = _flyoutPanel,
        };
        flyout.Opening += HandleCategoryFlyoutOpening;
        flyout.Opened += HandleCategoryFlyoutOpened;
        flyout.Closed += HandleCategoryFlyoutClosed;

        _moreButton = new Button
        {
            Content = "▾",
            FontSize = 11,
            Padding = new Thickness(7, 3),
            MinHeight = 24,
            MinWidth = 24,
            CornerRadius = new CornerRadius(4),
            Flyout = flyout,
        };
        ToolTip.SetTip(_moreButton, "Gizmo Categories & Picking Options");

        var separator = new Border
        {
            Width = 1,
            Height = 16,
            Margin = new Thickness(2, 0),
            Background = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var toolbarStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
        };
        toolbarStack.Children.Add(_moveButton);
        toolbarStack.Children.Add(_rotateButton);
        toolbarStack.Children.Add(_scaleButton);
        toolbarStack.Children.Add(separator);
        toolbarStack.Children.Add(_spaceButton);
        toolbarStack.Children.Add(_snapButton);
        toolbarStack.Children.Add(_gridButton);
        toolbarStack.Children.Add(_gizmosButton);
        toolbarStack.Children.Add(_moreButton);

        _toolbarBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(212, 26, 26, 30)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(85, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 4),
            Margin = new Thickness(10),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Child = toolbarStack,
        };
        ConfigureToolbarStyles(_toolbarBorder);
        _toolbarBorder.PointerEntered += HandleToolbarPointerEntered;
        _toolbarBorder.PointerExited += HandleToolbarPointerExited;
        _toolbarBorder.PointerPressed += HandleToolbarPointerPressed;

        WireToolbarHandlers();
        SyncToolbarStates();

        _viewCube = new ViewCubeControl
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(10),
        };
        _viewCube.SnapOrientationRequested += HandleViewCubeSnapRequested;

        _hudTextBlock = new TextBlock
        {
            Text = "Initializing Scene Viewport...",
            Foreground = new SolidColorBrush(Color.FromArgb(230, 220, 220, 220)),
            FontFamily = new FontFamily("avares://Ghost.Studio/Resources/Fonts/JetBrainsMonoNerdFontMono-Regular.ttf#JetBrainsMono Nerd Font Mono, Consolas, Monospace"),
            FontSize = 12,
        };

        _hudBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(204, 24, 24, 28)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 6),
            Margin = new Thickness(10),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Child = _hudTextBlock,
        };

        Children.Add(_surfaceHost);
        Children.Add(_iconOverlayLayer);
        Children.Add(_toolbarBorder);
        Children.Add(_viewCube);
        Children.Add(_hudBorder);

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        ViewportTarget.FramePresented += HandleTargetFramePresented;
    }

    /// <summary>
    /// Attaches the <see cref="EditorEngineHost"/>, registers the RenderGraph gizmo collector callback,
    /// and starts the <see cref="TopLevel.RequestAnimationFrame"/> loop.
    /// </summary>
    public void AttachHost(EditorEngineHost host)
    {
        _host = host;
        InputState.CollectGizmosCallback = CollectGizmos;

        if (!_animationLoopActive)
        {
            _animationLoopActive = true;
            _lastFrameSeconds = _fpsStopwatch.Elapsed.TotalSeconds;
            _hudLastSampleSeconds = _lastFrameSeconds;
            _hudFrameCounter = 0;
            RequestNextAnimationFrame();
        }
    }

    /// <summary>
    /// Stops the animation frame loop, detaches the engine host, and disposes the composition drawing surface safely.
    /// </summary>
    public void DetachHost()
    {
        _animationLoopActive = false;

        if (_host != null && _gizmoController.IsDragging)
        {
            _gizmoController.CancelDrag(_host.EditorWorld.EntityManager);
        }

        InputState.CollectGizmosCallback = null;
        InputState.IsGizmoBlocking = false;
        _host = null;

        lock (_iconSnapshotLock)
        {
            _iconSnapshotBuffer.Clear();
        }

        _iconOverlayLayer.UpdateSnapshot(Array.Empty<GizmoIconOverlay>(), false, _cachedRenderScaling);
        ViewportTarget.FramePresented -= HandleTargetFramePresented;
    }

    /// <summary>
    /// Detaches and disposes the Avalonia <see cref="CompositionSurfaceVisual"/> and <see cref="CompositionDrawingSurface"/>
    /// after <see cref="SharedSceneViewportTarget.DisposeAsync"/> has completed.
    /// </summary>
    public void DisposeSurface()
    {
        if (_surfaceVisual != null)
        {
            _surfaceVisual.Surface = null;
        }

        ElementComposition.SetElementChildVisual(_surfaceHost, null);
        _surfaceVisual = null;

        if (_surface != null)
        {
            _surface.Dispose();
            _surface = null;
        }
    }

    /// <inheritdoc />
    protected override async void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel != null)
        {
            _topLevel.ScalingChanged += HandleScalingChanged;
            _cachedRenderScaling = (float)Math.Max(1.0, _topLevel.RenderScaling);
        }

        if (_interopInitialized)
        {
            UpdateSurfaceSize();
            return;
        }

        _interopInitialized = true;

        var elementVisual = ElementComposition.GetElementVisual(this);
        if (elementVisual == null)
        {
            InteropStatusSummary = "Interop: No ElementVisual";
            InteropReady?.Invoke(null);
            return;
        }

        var compositor = elementVisual.Compositor;
        var interop = await compositor.TryGetCompositionGpuInterop();

        _surface = compositor.CreateDrawingSurface();
        _surfaceVisual = compositor.CreateSurfaceVisual();
        _surfaceVisual.Surface = _surface;
        _surfaceVisual.Size = new global::Avalonia.Vector(Math.Max(1.0, Bounds.Width), Math.Max(1.0, Bounds.Height));
        ElementComposition.SetElementChildVisual(_surfaceHost, _surfaceVisual);

        ulong? luid = null;
        if (interop?.DeviceLuid is { Length: >= 8 } luidBytes)
        {
            luid = BitConverter.ToUInt64(luidBytes, 0);
        }

        ViewportTarget.AttachCompositor(compositor, _surface, interop);
        InteropStatusSummary = luid.HasValue
            ? $"{ViewportTarget.PresentationModeName} (LUID 0x{luid.Value:X16})"
            : $"{ViewportTarget.PresentationModeName} (LUID n/a)";

        UpdateSurfaceSize();
        InteropReady?.Invoke(luid);
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel != null)
        {
            _topLevel.ScalingChanged -= HandleScalingChanged;
            _topLevel = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        UpdateSurfaceSize(arranged);
        return arranged;
    }

    /// <inheritdoc />
    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        InputState.IsHovered = true;
    }

    /// <inheritdoc />
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!InputState.IsNavigating && !_gizmoController.IsDragging)
        {
            InputState.IsHovered = false;
        }

        _hasLastPointerPos = false;
    }

    /// <inheritdoc />
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        Focus();
        InputState.IsFocused = true;
        InputState.IsHovered = true;

        var point = e.GetCurrentPoint(this);
        var props = point.Properties;
        UpdateModifiers(e.KeyModifiers);
        SyncMouseButtons(props);

        _lastPointerPos = point.Position;
        _hasLastPointerPos = true;

        if (_isRightDown || _isMiddleDown || (_isLeftDown && _isAltDown))
        {
            _snapActive = false;
            _pendingPickOnRelease = false;
            e.Pointer.Capture(this);
            return;
        }

        if (props.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed)
        {
            if (!_isAltDown && !InputState.IsNavigating && !_isToolbarPointerOver && !_isCategoryFlyoutOpen && !_viewCube.IsPointerOver && _host != null && InputState.ShowGizmos)
            {
                if (TryBuildRayAtDip(point.Position, out var ray) && _gizmoController.TryBeginDrag(in ray, _host.EditorWorld.EntityManager, EditorSelection.Instance.ActiveEntity, InputState))
                {
                    _pendingPickOnRelease = false;
                    InputState.IsGizmoBlocking = true;
                    e.Pointer.Capture(this);
                    return;
                }
            }

            _leftPressOrigin = point.Position;
            _pendingPickOnRelease = !_isAltDown && !InputState.IsNavigating && !InputState.IsGizmoBlocking;
        }
    }

    /// <inheritdoc />
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var point = e.GetCurrentPoint(this);
        UpdateModifiers(e.KeyModifiers);
        SyncMouseButtons(point.Properties);

        if (_hasLastPointerPos)
        {
            var dx = (float)(point.Position.X - _lastPointerPos.X);
            var dy = (float)(point.Position.Y - _lastPointerPos.Y);
            _accumulatedPointerDelta += new Vector2(dx, dy);
        }

        _lastPointerPos = point.Position;
        _hasLastPointerPos = true;

        if (_pendingPickOnRelease)
        {
            var moveDx = (float)(point.Position.X - _leftPressOrigin.X);
            var moveDy = (float)(point.Position.Y - _leftPressOrigin.Y);
            if (moveDx * moveDx + moveDy * moveDy > PICK_CLICK_THRESHOLD_DIP_SQ)
            {
                _pendingPickOnRelease = false;
            }
        }

        if (_host == null)
        {
            return;
        }

        var em = _host.EditorWorld.EntityManager;
        if (_gizmoController.IsDragging)
        {
            if (TryBuildRayAtDip(point.Position, out var dragRay))
            {
                _gizmoController.UpdateDrag(in dragRay, em, InputState);
            }

            InputState.IsGizmoBlocking = true;
            return;
        }

        if (!InputState.IsNavigating && !_isRightDown && !_isMiddleDown && !_isAltDown && !_isToolbarPointerOver && !_isCategoryFlyoutOpen && !_viewCube.IsPointerOver)
        {
            if (InputState.ShowGizmos && TryBuildRayAtDip(point.Position, out var hoverRay))
            {
                _gizmoController.UpdateHover(in hoverRay, em, EditorSelection.Instance.ActiveEntity, InputState);
            }
        }
    }

    /// <inheritdoc />
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        var point = e.GetCurrentPoint(this);
        UpdateModifiers(e.KeyModifiers);
        SyncMouseButtons(point.Properties);

        if (point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased && _gizmoController.IsDragging)
        {
            if (_host != null)
            {
                _gizmoController.EndDrag(_host.EditorWorld.EntityManager);
            }

            InputState.IsGizmoBlocking = _gizmoController.IsHovering;
            _pendingPickOnRelease = false;

            if (e.Pointer.Captured == this && !_isRightDown && !_isMiddleDown)
            {
                e.Pointer.Capture(null);
            }

            return;
        }

        if (e.Pointer.Captured == this && !_isRightDown && !_isMiddleDown && !(_isLeftDown && _isAltDown))
        {
            e.Pointer.Capture(null);
        }

        if (point.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonReleased && _pendingPickOnRelease)
        {
            _pendingPickOnRelease = false;
            var dx = (float)(point.Position.X - _leftPressOrigin.X);
            var dy = (float)(point.Position.Y - _leftPressOrigin.Y);
            if (dx * dx + dy * dy <= PICK_CLICK_THRESHOLD_DIP_SQ && !_isAltDown && !InputState.IsNavigating && !InputState.IsGizmoBlocking)
            {
                var additive = _isCtrlDown || _isShiftDown;
                if (InputState.ShowGizmos && _host != null)
                {
                    var mousePx = new Vector2((float)(point.Position.X * _cachedRenderScaling), (float)(point.Position.Y * _cachedRenderScaling));
                    if (_gizmoCanvas.TryHitTestIcon(mousePx, out var hitIconEntity))
                    {
                        EditorPickingCoordinator.ApplyDirectEntitySelection(_host.EditorWorld.EntityManager, hitIconEntity, additive);
                        return;
                    }
                }

                QueuePickAtDipPosition(point.Position, additive);
            }
        }
    }

    /// <inheritdoc />
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        UpdateModifiers(e.KeyModifiers);
        _accumulatedWheelDelta += (float)e.Delta.Y;
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        UpdateModifiers(e.KeyModifiers);
        _heldKeys.Add(e.Key);

        if (e.Key == Key.Escape && _gizmoController.IsDragging && _host != null)
        {
            _gizmoController.CancelDrag(_host.EditorWorld.EntityManager);
            InputState.IsGizmoBlocking = false;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F)
        {
            _frameSelectedPressed = true;
        }

        if ((InputState.IsHovered || InputState.IsFocused) && !InputState.IsNavigating && !_isRightDown)
        {
            switch (e.Key)
            {
                case Key.W:
                    InputState.GizmoOperation = GizmoOperation.Translate;
                    SyncToolbarStates();
                    break;
                case Key.E:
                    InputState.GizmoOperation = GizmoOperation.Rotate;
                    SyncToolbarStates();
                    break;
                case Key.R:
                    InputState.GizmoOperation = GizmoOperation.Scale;
                    SyncToolbarStates();
                    break;
                case Key.X:
                    InputState.GizmoMode = InputState.GizmoMode == GizmoSpace.World ? GizmoSpace.Local : GizmoSpace.World;
                    SyncToolbarStates();
                    break;
                case Key.G:
                    InputState.ShowGrid = !InputState.ShowGrid;
                    SyncToolbarStates();
                    break;
            }
        }
    }

    /// <inheritdoc />
    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        UpdateModifiers(e.KeyModifiers);
        _heldKeys.Remove(e.Key);
    }

    /// <inheritdoc />
    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);

        if (_gizmoController.IsDragging && _host != null)
        {
            _gizmoController.EndDrag(_host.EditorWorld.EntityManager);
        }

        InputState.IsFocused = false;
        InputState.IsGizmoBlocking = false;
        _heldKeys.Clear();
        _isLeftDown = false;
        _isRightDown = false;
        _isMiddleDown = false;
        _isAltDown = false;
        _isShiftDown = false;
        _isCtrlDown = false;
        _pendingPickOnRelease = false;
    }

    private void CollectGizmos(GhostRenderPayload payload, EditorCamera editorCam, uint2 viewportSizePx)
    {
        if (_host == null || viewportSizePx.x == 0 || viewportSizePx.y == 0)
        {
            return;
        }

        BuildCameraMatrices(in editorCam, viewportSizePx.x, viewportSizePx.y, out var viewMtx, out var projMtx);
        _gizmoCanvas.BeginFrame(payload, in viewMtx, in projMtx, new float2(viewportSizePx.x, viewportSizePx.y), _cachedRenderScaling);

        if (InputState.ShowGizmos)
        {
            var em = _host.EditorWorld.EntityManager;
            var activeNode = EditorSelection.Instance.ActiveEntity;
            var selectedEntity = activeNode?.EcsEntity ?? Entity.Invalid;

            EditorGizmoRegistry.Default.DrawForEntities(em, EditorSyncBridge.Instance.Entities, InputState.IsGizmoCategoryVisible, selectedEntity, _gizmoCanvas, in s_gizmoTokens);
            _gizmoController.Draw(payload, em, activeNode, InputState, editorCam.localToWorld.c3.xyz, editorCam.localToWorld.c2.xyz);
        }

        lock (_iconSnapshotLock)
        {
            _iconSnapshotBuffer.Clear();
            if (InputState.ShowGizmos)
            {
                var overlays = _gizmoCanvas.IconOverlays;
                for (var i = 0; i < overlays.Count; i++)
                {
                    _iconSnapshotBuffer.Add(overlays[i]);
                }
            }
        }
    }

    private void HandleScalingChanged(object? sender, EventArgs e)
    {
        UpdateSurfaceSize();
    }

    private void HandleTargetFramePresented(int count)
    {
        FramePresented?.Invoke(count);
    }

    private void RequestNextAnimationFrame()
    {
        if (!_animationLoopActive || _isRenderingPaused)
        {
            return;
        }

        var topLevel = _topLevel ?? TopLevel.GetTopLevel(this);
        topLevel?.RequestAnimationFrame(OnAnimationFrame);
    }

    private void OnAnimationFrame(TimeSpan timestamp)
    {
        if (!_animationLoopActive || _host == null)
        {
            return;
        }

        if (_isRenderingPaused)
        {
            UpdateHudPausedIfDue();
            return;
        }

        var nowSeconds = _fpsStopwatch.Elapsed.TotalSeconds;
        var frameDt = (float)Math.Clamp(nowSeconds - _lastFrameSeconds, 0.0, 0.1);
        _lastFrameSeconds = nowSeconds;

        _cachedRenderScaling = (float)Math.Max(1.0, (_topLevel ?? TopLevel.GetTopLevel(this))?.RenderScaling ?? 1.0);
        AdvanceSnapOrientationAnimation(frameDt);

        InputState.IsFocused = IsFocused;
        InputState.IsGizmoBlocking = _gizmoController.IsDragging || _gizmoController.IsHovering || _isToolbarPointerOver || _isCategoryFlyoutOpen || _viewCube.IsPointerOver;
        InputState.ViewportMin = Vector2.Zero;
        InputState.ViewportSize = new Vector2((float)Math.Max(1.0, Bounds.Width), (float)Math.Max(1.0, Bounds.Height));
        InputState.InputFrame = new ViewportInputFrame
        {
            PointerDelta = _accumulatedPointerDelta,
            MouseWheel = _accumulatedWheelDelta,
            IsLeftDown = _isLeftDown,
            IsRightDown = _isRightDown,
            IsMiddleDown = _isMiddleDown,
            IsAltDown = _isAltDown,
            IsShiftDown = _isShiftDown,
            IsCtrlDown = _isCtrlDown,
            WantTextInput = false,
            MoveForward = _heldKeys.Contains(Key.W),
            MoveBackward = _heldKeys.Contains(Key.S),
            MoveLeft = _heldKeys.Contains(Key.A),
            MoveRight = _heldKeys.Contains(Key.D),
            MoveUp = _heldKeys.Contains(Key.E),
            MoveDown = _heldKeys.Contains(Key.Q),
            FrameSelectedPressed = _frameSelectedPressed,
        };

        _accumulatedPointerDelta = Vector2.Zero;
        _accumulatedWheelDelta = 0.0f;
        _frameSelectedPressed = false;

        var ticked = _host.TryTickFrame();
        if (ticked)
        {
            _hudFrameCounter++;
        }

        FrameTicked?.Invoke();

        lock (_iconSnapshotLock)
        {
            _iconOverlayLayer.UpdateSnapshot(_iconSnapshotBuffer, InputState.ShowGizmos, _cachedRenderScaling);
        }

        var em = _host.EditorWorld.EntityManager;
        ref var editorCam = ref em.GetOrCreateSingleton(EditorCamera.Default);
        _viewCube.SetCameraOrientation(editorCam.yaw, editorCam.pitch);

        SyncToolbarStates();
        UpdateHudIfDue();
        RequestNextAnimationFrame();
    }

    private void UpdateHudPausedIfDue()
    {
        var now = _fpsStopwatch.Elapsed.TotalSeconds;
        var elapsed = now - _hudLastSampleSeconds;
        if (elapsed < HUD_UPDATE_INTERVAL_SECONDS)
        {
            return;
        }

        _hudFrameCounter = 0;
        _hudLastSampleSeconds = now;
        _hudTextBlock.Text = "PLAYING (Paused)";
    }

    private void AdvanceSnapOrientationAnimation(float dt)
    {
        if (!_snapActive || _host == null)
        {
            return;
        }

        if (_isRightDown || _isMiddleDown || (_isLeftDown && _isAltDown))
        {
            _snapActive = false;
            return;
        }

        _snapElapsed += dt;
        var t = Math.Clamp(_snapElapsed / SNAP_ANIMATION_DURATION_SECONDS, 0.0f, 1.0f);
        var ease = 1.0f - (1.0f - t) * (1.0f - t);

        var em = _host.EditorWorld.EntityManager;
        ref var editorCam = ref em.GetOrCreateSingleton(EditorCamera.Default);

        editorCam.yaw = _snapStartYaw + _snapDeltaYaw * ease;
        editorCam.pitch = _snapStartPitch + (_snapTargetPitch - _snapStartPitch) * ease;

        var rotY = quaternion.AxisAngle(new float3(0.0f, 1.0f, 0.0f), editorCam.yaw);
        var rotX = quaternion.AxisAngle(new float3(1.0f, 0.0f, 0.0f), editorCam.pitch);
        var rotation = math.mul(rotY, rotX);
        var forward = math.mul(rotation, new float3(0.0f, 0.0f, 1.0f));

        editorCam.position = editorCam.focusTarget - forward * editorCam.orbitDistance;
        editorCam.localToWorld = MathUtility.TRS(editorCam.position, rotation, new float3(1.0f));

        if (t >= 1.0f)
        {
            _snapActive = false;
        }
    }

    private void HandleViewCubeSnapRequested(float targetYaw, float targetPitch)
    {
        if (_host == null)
        {
            return;
        }

        var em = _host.EditorWorld.EntityManager;
        ref var editorCam = ref em.GetOrCreateSingleton(EditorCamera.Default);

        _snapStartYaw = editorCam.yaw;
        _snapStartPitch = editorCam.pitch;
        _snapDeltaYaw = MathF.Atan2(MathF.Sin(targetYaw - _snapStartYaw), MathF.Cos(targetYaw - _snapStartYaw));
        _snapTargetPitch = targetPitch;
        _snapElapsed = 0.0f;
        _snapActive = true;
    }

    private void UpdateHudIfDue()
    {
        var now = _fpsStopwatch.Elapsed.TotalSeconds;
        var elapsed = now - _hudLastSampleSeconds;
        if (elapsed < HUD_UPDATE_INTERVAL_SECONDS)
        {
            return;
        }

        _currentFps = elapsed > 0.0 ? _hudFrameCounter / elapsed : 0.0;
        _hudFrameCounter = 0;
        _hudLastSampleSeconds = now;

        var frameIndex = _host?.FrameIndex ?? 0;
        var texSize = ViewportTarget.GetCurrentSize(frameIndex);
        var entityCount = EditorSyncBridge.Instance.EntityCount;
        var selectedName = EditorSelection.Instance.ActiveEntity?.Name ?? "None";

        var cameraSpeed = 0.0f;
        var em = _host?.EditorWorld.EntityManager;
        if (em != null)
        {
            ref var cam = ref em.GetOrCreateSingleton(EditorCamera.Default);
            cameraSpeed = cam.moveSpeed;
        }

        _hudTextBlock.Text = $"{texSize.x}x{texSize.y}  |  {_currentFps:0.0} FPS  |  Entities: {entityCount}  |  Speed: {cameraSpeed:0.0}  |  {ViewportTarget.PresentationModeName}  |  Sel: {selectedName}";
    }

    private void UpdateSurfaceSize()
    {
        UpdateSurfaceSize(Bounds.Size);
    }

    private void UpdateSurfaceSize(Size dipSize)
    {
        if (dipSize.Width <= 0.0 || dipSize.Height <= 0.0)
        {
            return;
        }

        if (_surfaceVisual != null)
        {
            _surfaceVisual.Size = new global::Avalonia.Vector(dipSize.Width, dipSize.Height);
        }

        var scaling = (_topLevel ?? TopLevel.GetTopLevel(this))?.RenderScaling ?? 1.0;
        _cachedRenderScaling = (float)Math.Max(1.0, scaling);
        var pixelW = (uint)Math.Max(64.0, Math.Round(dipSize.Width * scaling));
        var pixelH = (uint)Math.Max(64.0, Math.Round(dipSize.Height * scaling));
        ViewportTarget.RequestResize(pixelW, pixelH);
    }

    private bool TryBuildRayAtDip(Point dipPos, out GizmoRay ray)
    {
        if (_host == null)
        {
            ray = default;
            return false;
        }

        var texSize = ViewportTarget.GetCurrentSize(_host.FrameIndex);
        var widthPx = texSize.x > 0 ? texSize.x : (float)Math.Max(1.0, Bounds.Width * _cachedRenderScaling);
        var heightPx = texSize.y > 0 ? texSize.y : (float)Math.Max(1.0, Bounds.Height * _cachedRenderScaling);

        var localPx = new float2((float)(dipPos.X * _cachedRenderScaling), (float)(dipPos.Y * _cachedRenderScaling));
        var viewportSizePx = new float2(widthPx, heightPx);

        var em = _host.EditorWorld.EntityManager;
        ref var editorCam = ref em.GetOrCreateSingleton(EditorCamera.Default);
        ray = TransformGizmoController.ScreenPointToRay(localPx, viewportSizePx, in editorCam);
        return true;
    }

    private void QueuePickAtDipPosition(Point dipPos, bool additiveToggle)
    {
        if (_host == null)
        {
            return;
        }

        var texSize = ViewportTarget.GetCurrentSize(_host.FrameIndex);
        if (texSize.x == 0 || texSize.y == 0)
        {
            return;
        }

        var scaling = (_topLevel ?? TopLevel.GetTopLevel(this))?.RenderScaling ?? 1.0;
        var px = (uint)Math.Clamp((int)Math.Round(dipPos.X * scaling), 0, (int)texSize.x - 1);
        var py = (uint)Math.Clamp((int)Math.Round(dipPos.Y * scaling), 0, (int)texSize.y - 1);
        InputState.PickingCoordinator.QueueGpuPick(new uint2(px, py), InputState.AllowTranslucentPicking, additiveToggle);
    }

    private void UpdateModifiers(KeyModifiers modifiers)
    {
        _isAltDown = modifiers.HasFlag(KeyModifiers.Alt);
        _isShiftDown = modifiers.HasFlag(KeyModifiers.Shift);
        _isCtrlDown = modifiers.HasFlag(KeyModifiers.Control);
    }

    private void SyncMouseButtons(PointerPointProperties props)
    {
        _isLeftDown = props.IsLeftButtonPressed;
        _isRightDown = props.IsRightButtonPressed;
        _isMiddleDown = props.IsMiddleButtonPressed;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = TryGetDroppedAssetPath(e.DataTransfer, out _) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (_host == null || !TryGetDroppedAssetPath(e.DataTransfer, out var droppedPath))
        {
            return;
        }

        if (_host.AssetCatalog.TryGetBySourcePath(droppedPath, out var entry))
        {
            if (entry.AssetType == AssetType.EntityPrefab)
            {
                var dropPos = ComputeViewportDropPosition(e.GetPosition(this));
                var displayName = Path.GetFileNameWithoutExtension(entry.DisplayName);
                CommandHistory.Instance.Execute(new InstantiatePrefabCommand(entry.Guid, displayName, dropPos, quaternion.identity, float3.one, null));
                e.Handled = true;
                return;
            }

            if (entry.AssetType == AssetType.Scene)
            {
                OpenSceneAdditiveRequested?.Invoke(droppedPath);
                e.Handled = true;
                return;
            }
        }

        if (string.Equals(Path.GetExtension(droppedPath), SceneAssetDocument.EXTENSION, StringComparison.OrdinalIgnoreCase))
        {
            OpenSceneAdditiveRequested?.Invoke(droppedPath);
            e.Handled = true;
        }
    }

    private float3 ComputeViewportDropPosition(Point dipPos)
    {
        if (!TryBuildRayAtDip(dipPos, out var ray))
        {
            return float3.zero;
        }

        float3 hitPos;
        if (MathF.Abs(ray.Direction.y) > 1e-4f)
        {
            var t = -ray.Origin.y / ray.Direction.y;
            hitPos = t > 0.25f && t < 150.0f ? ray.Origin + ray.Direction * t : ray.Origin + ray.Direction * 6.0f;
        }
        else
        {
            hitPos = ray.Origin + ray.Direction * 6.0f;
        }

        if (InputState.SnapEnabled && InputState.TranslateSnap > 0.0f)
        {
            var snap = InputState.TranslateSnap;
            hitPos.x = MathF.Round(hitPos.x / snap) * snap;
            hitPos.y = MathF.Round(hitPos.y / snap) * snap;
            hitPos.z = MathF.Round(hitPos.z / snap) * snap;
        }

        return hitPos;
    }

    private static bool TryGetDroppedAssetPath(IDataTransfer dataTransfer, out string assetPath)
    {
        var path = dataTransfer.TryGetValue(s_projectAssetAppFormat) ?? dataTransfer.TryGetValue(s_projectAssetInProcessFormat);
        if (!string.IsNullOrWhiteSpace(path))
        {
            assetPath = path;
            return true;
        }

        assetPath = string.Empty;
        return false;
    }

    private void WireToolbarHandlers()
    {
        _moveButton.IsCheckedChanged += (_, _) =>
        {
            if (_syncingToolbar) { return; }
            InputState.GizmoOperation = GizmoOperation.Translate;
            SyncToolbarStates();
        };

        _rotateButton.IsCheckedChanged += (_, _) =>
        {
            if (_syncingToolbar) { return; }
            InputState.GizmoOperation = GizmoOperation.Rotate;
            SyncToolbarStates();
        };

        _scaleButton.IsCheckedChanged += (_, _) =>
        {
            if (_syncingToolbar) { return; }
            InputState.GizmoOperation = GizmoOperation.Scale;
            SyncToolbarStates();
        };

        _spaceButton.IsCheckedChanged += (_, _) =>
        {
            if (_syncingToolbar) { return; }
            InputState.GizmoMode = InputState.GizmoMode == GizmoSpace.World ? GizmoSpace.Local : GizmoSpace.World;
            SyncToolbarStates();
        };

        _snapButton.IsCheckedChanged += (_, _) =>
        {
            if (_syncingToolbar) { return; }
            InputState.SnapEnabled = _snapButton.IsChecked == true;
            SyncToolbarStates();
        };

        _gridButton.IsCheckedChanged += (_, _) =>
        {
            if (_syncingToolbar) { return; }
            InputState.ShowGrid = _gridButton.IsChecked == true;
            SyncToolbarStates();
        };

        _gizmosButton.IsCheckedChanged += (_, _) =>
        {
            if (_syncingToolbar) { return; }
            InputState.ShowGizmos = _gizmosButton.IsChecked == true;
            SyncToolbarStates();
        };
    }

    private void SyncToolbarStates()
    {
        _syncingToolbar = true;
        try
        {
            var isMove = InputState.GizmoOperation == GizmoOperation.Translate;
            var isRotate = InputState.GizmoOperation == GizmoOperation.Rotate;
            var isScale = InputState.GizmoOperation == GizmoOperation.Scale;
            var isLocal = InputState.GizmoMode == GizmoSpace.Local;

            if (_moveButton.IsChecked != isMove) { _moveButton.IsChecked = isMove; }
            if (_rotateButton.IsChecked != isRotate) { _rotateButton.IsChecked = isRotate; }
            if (_scaleButton.IsChecked != isScale) { _scaleButton.IsChecked = isScale; }

            var spaceLabel = isLocal ? "Local" : "World";
            if (!Equals(_spaceButton.Content, spaceLabel)) { _spaceButton.Content = spaceLabel; }
            if (_spaceButton.IsChecked != isLocal) { _spaceButton.IsChecked = isLocal; }

            if (_snapButton.IsChecked != InputState.SnapEnabled) { _snapButton.IsChecked = InputState.SnapEnabled; }
            if (_gridButton.IsChecked != InputState.ShowGrid) { _gridButton.IsChecked = InputState.ShowGrid; }
            if (_gizmosButton.IsChecked != InputState.ShowGizmos) { _gizmosButton.IsChecked = InputState.ShowGizmos; }
        }
        finally
        {
            _syncingToolbar = false;
        }
    }

    private void HandleCategoryFlyoutOpening(object? sender, EventArgs e)
    {
        _flyoutPanel.Children.Clear();

        var header = new TextBlock
        {
            Text = "Gizmo Categories",
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(180, 180, 185)),
            Margin = new Thickness(0, 0, 0, 2),
        };
        _flyoutPanel.Children.Add(header);

        var categories = EditorGizmoRegistry.Default.GetCategories();
        for (var i = 0; i < categories.Count; i++)
        {
            var category = categories[i];
            var cb = new CheckBox
            {
                Content = category,
                IsChecked = InputState.IsGizmoCategoryVisible(category),
                FontSize = 12,
                MinHeight = 22,
            };
            cb.IsCheckedChanged += (_, _) => InputState.SetGizmoCategoryVisible(category, cb.IsChecked == true);
            _flyoutPanel.Children.Add(cb);
        }

        _flyoutPanel.Children.Add(new Separator { Margin = new Thickness(0, 2) });

        var translucentCb = new CheckBox
        {
            Content = "Translucent Pick",
            IsChecked = InputState.AllowTranslucentPicking,
            FontSize = 12,
            MinHeight = 22,
        };
        translucentCb.IsCheckedChanged += (_, _) => InputState.AllowTranslucentPicking = translucentCb.IsChecked == true;
        _flyoutPanel.Children.Add(translucentCb);
    }

    private void HandleCategoryFlyoutOpened(object? sender, EventArgs e)
    {
        _isCategoryFlyoutOpen = true;
    }

    private void HandleCategoryFlyoutClosed(object? sender, EventArgs e)
    {
        _isCategoryFlyoutOpen = false;
    }

    private void HandleToolbarPointerEntered(object? sender, PointerEventArgs e)
    {
        _isToolbarPointerOver = true;
    }

    private void HandleToolbarPointerExited(object? sender, PointerEventArgs e)
    {
        _isToolbarPointerOver = false;
    }

    private void HandleToolbarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private static ToggleButton CreateToolbarToggle(string label, string tooltip)
    {
        var btn = new ToggleButton
        {
            Content = label,
            FontSize = 11.5,
            Padding = new Thickness(8, 3),
            MinHeight = 24,
            CornerRadius = new CornerRadius(4),
        };
        ToolTip.SetTip(btn, tooltip);
        return btn;
    }

    private static void ConfigureToolbarStyles(Border toolbar)
    {
        var normalBg = new SolidColorBrush(Color.FromArgb(180, 48, 48, 54));
        var hoverBg = new SolidColorBrush(Color.FromArgb(220, 68, 68, 76));
        var checkedBg = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xC8));
        var checkedHoverBg = new SolidColorBrush(Color.FromRgb(0x3F, 0x82, 0xDF));
        var normalFg = new SolidColorBrush(Color.FromRgb(0xD8, 0xD8, 0xD8));

        var toggleNormal = new Style(x => x.OfType<ToggleButton>());
        toggleNormal.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, normalBg));
        toggleNormal.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, normalFg));
        toggleNormal.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)));

        var toggleHover = new Style(x => x.OfType<ToggleButton>().Class(":pointerover").Template().OfType<ContentPresenter>());
        toggleHover.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, hoverBg));

        var toggleChecked = new Style(x => x.OfType<ToggleButton>().Class(":checked").Template().OfType<ContentPresenter>());
        toggleChecked.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, checkedBg));
        toggleChecked.Setters.Add(new Setter(ContentPresenter.ForegroundProperty, Brushes.White));

        var toggleCheckedHover = new Style(x => x.OfType<ToggleButton>().Class(":checked").Class(":pointerover").Template().OfType<ContentPresenter>());
        toggleCheckedHover.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, checkedHoverBg));

        var buttonNormal = new Style(x => x.OfType<Button>());
        buttonNormal.Setters.Add(new Setter(TemplatedControl.BackgroundProperty, normalBg));
        buttonNormal.Setters.Add(new Setter(TemplatedControl.ForegroundProperty, normalFg));
        buttonNormal.Setters.Add(new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)));

        var buttonHover = new Style(x => x.OfType<Button>().Class(":pointerover").Template().OfType<ContentPresenter>());
        buttonHover.Setters.Add(new Setter(ContentPresenter.BackgroundProperty, hoverBg));

        toolbar.Styles.Add(toggleNormal);
        toolbar.Styles.Add(toggleHover);
        toolbar.Styles.Add(toggleChecked);
        toolbar.Styles.Add(toggleCheckedHover);
        toolbar.Styles.Add(buttonNormal);
        toolbar.Styles.Add(buttonHover);
    }

    private static void BuildCameraMatrices(in EditorCamera editorCam, float width, float height, out float4x4 view, out float4x4 projection)
    {
        view = math.inverse(editorCam.localToWorld);

        var aspectScreen = width / MathF.Max(1.0f, height);
        var vfov = 2.0f * math.atan(editorCam.camera.sensorSize.y / (2.0f * editorCam.camera.focalLength));
        var hfov = 2.0f * math.atan(editorCam.camera.sensorSize.x / (2.0f * editorCam.camera.focalLength));
        var aspectSensor = editorCam.camera.sensorSize.x / editorCam.camera.sensorSize.y;

        var vfovFinal = editorCam.camera.gateFit switch
        {
            GateFit.Horizontal => 2.0f * math.atan(math.tan(hfov * 0.5f) / aspectScreen),
            GateFit.Fill => aspectSensor > aspectScreen ? vfov : 2.0f * math.atan(math.tan(hfov * 0.5f) / aspectScreen),
            GateFit.Overscan => aspectSensor > aspectScreen ? 2.0f * math.atan(math.tan(hfov * 0.5f) / aspectScreen) : vfov,
            _ => vfov,
        };

        var m11 = 1.0f / math.tan(vfovFinal * 0.5f);
        var m00 = m11 / aspectScreen;
        var near = MathF.Max(0.05f, editorCam.camera.nearClipPlane);
        var far = MathF.Max(near + 1.0f, editorCam.camera.farClipPlane);
        var m22 = far / (far - near);
        var m23 = -(far * near) / (far - near);

        projection = new float4x4(
            m00, 0.0f, 0.0f, 0.0f,
            0.0f, m11, 0.0f, 0.0f,
            0.0f, 0.0f, m22, m23,
            0.0f, 0.0f, 1.0f, 0.0f
        );
    }

    private sealed class GizmoIconOverlayLayer : Control
    {
        private static readonly FontFamily s_fallbackNerdFont = new FontFamily("avares://Ghost.Studio/Resources/Fonts/JetBrainsMonoNerdFontMono-Regular.ttf#JetBrainsMono NFM");
        private static readonly IBrush s_shadowBrush = new SolidColorBrush(Color.FromArgb(128, 0, 0, 0));

        private readonly List<GizmoIconOverlay> _icons = new List<GizmoIconOverlay>(64);
        private float _renderScaling = 1.0f;
        private Typeface? _iconTypeface;

        public void UpdateSnapshot(IReadOnlyList<GizmoIconOverlay> snapshot, bool showGizmos, float renderScaling)
        {
            var safeScaling = MathF.Max(1.0f, renderScaling);
            if (!showGizmos || snapshot.Count == 0)
            {
                if (_icons.Count > 0)
                {
                    _icons.Clear();
                    _renderScaling = safeScaling;
                    InvalidateVisual();
                }

                return;
            }

            _icons.Clear();
            for (var i = 0; i < snapshot.Count; i++)
            {
                _icons.Add(snapshot[i]);
            }

            _renderScaling = safeScaling;
            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);

            if (_icons.Count == 0)
            {
                return;
            }

            _iconTypeface ??= ResolveIconTypeface();
            var invScale = 1.0 / _renderScaling;

            for (var i = 0; i < _icons.Count; i++)
            {
                var icon = _icons[i];
                var center = new Point(icon.ScreenPosPx.X * invScale, icon.ScreenPosPx.Y * invScale);
                var radius = Math.Clamp(icon.RadiusPx * invScale, 8.0, 40.0);
                var diameter = radius * 2.0;
                var cornerRadius = radius * 0.45;

                var shadowRect = new Rect(center.X - radius - 1.0, center.Y - radius + 1.0, diameter + 2.0, diameter + 2.0);
                context.DrawRectangle(s_shadowBrush, null, shadowRect, cornerRadius, cornerRadius);

                var badgeRect = new Rect(center.X - radius, center.Y - radius, diameter, diameter);
                var bgBrush = new SolidColorBrush(UnpackColor(icon.BgColorRgba));
                var borderPen = new Pen(new SolidColorBrush(UnpackColor(icon.BorderColorRgba)), icon.IsSelected ? 2.0 : 1.2);
                context.DrawRectangle(bgBrush, borderPen, badgeRect, cornerRadius, cornerRadius);

                if (!string.IsNullOrEmpty(icon.Glyph))
                {
                    var iconBrush = new SolidColorBrush(UnpackColor(icon.IconColorRgba));
                    var fontSize = radius * 1.15;
                    var formatted = new FormattedText(icon.Glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _iconTypeface.Value, fontSize, iconBrush);
                    var textPos = new Point(center.X - formatted.Width * 0.5, center.Y - formatted.Height * 0.5);
                    context.DrawText(formatted, textPos);
                }
            }
        }

        private Typeface ResolveIconTypeface()
        {
            if ((TryGetResource("NerdIconFont", ActualThemeVariant, out var resource) || (Application.Current != null && Application.Current.TryGetResource("NerdIconFont", ActualThemeVariant, out resource))) && resource is FontFamily fontFamily)
            {
                return new Typeface(fontFamily);
            }

            return new Typeface(s_fallbackNerdFont);
        }

        private static Color UnpackColor(uint rgba)
        {
            var r = (byte)(rgba & 0xFFu);
            var g = (byte)((rgba >> 8) & 0xFFu);
            var b = (byte)((rgba >> 16) & 0xFFu);
            var a = (byte)((rgba >> 24) & 0xFFu);
            return Color.FromArgb(a, r, g, b);
        }
    }
}
