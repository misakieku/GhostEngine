using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Core.Graphics;
using Ghost.Editor.Core.Services;
using Ghost.Engine.Animation;
using Ghost.Engine.Audio;
using Ghost.Engine.Physics;
using Ghost.Engine.RenderPipeline;
using Ghost.Engine.Streaming;
using Ghost.Studio.Controls;
using Ghost.Studio.Services;
using Misaki.HighPerformance.Mathematics;
using System.Text.Json;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Dialogs;

/// <summary>
/// Modern Arc-styled Project Settings window with sidebar navigation, search filtering,
/// custom <see cref="IRenderPipelineSettings"/> selector, and reflection-generated pages for
/// render pipeline, streaming, physics, audio, and animation configs.
/// </summary>
public static class ProjectSettingsWindow
{
    private const string DEFAULT_PROFILE_LABEL = "Default (Generated)";

    private enum SettingsPageId
    {
        General,
        Window,
        Pipeline,
        Streaming,
        Physics,
        Audio,
        Animation,
        Runtime,
    }

    private sealed class ReflectedPageState
    {
        public required SettingsPageId PageId { get; init; }
        public required Type TargetType { get; init; }
        public required object Defaults { get; init; }
        public required object Draft { get; set; }
    }

    private sealed class NavEntry
    {
        public required SettingsPageId Id { get; init; }
        public required Border Root { get; init; }
        public required Border ActiveBar { get; init; }
        public required TextBlock Label { get; init; }
        public TextBlock? Badge { get; init; }
    }

    public static async Task<Project?> ShowAsync(Window owner, Project project, IReadOnlyList<string>? availableLaunchProfiles = null, IReadOnlyList<Type>? availablePipelineSettingsTypes = null)
    {
        var tcs = new TaskCompletionSource<Project?>();
        var engineSettings = GhostEngineSettings.Load();

        var windowDraft = project.Window ?? new ProjectWindowSettings();
        var graphicsDraft = project.Graphics ?? new ProjectGraphicsSettings();
        var runtimeDraft = project.Runtime ?? new ProjectRuntimeSettings();

        // Clone project settings map so overrides for unloaded custom types are preserved untouched on Save.
        var savedSettingsCopy = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.Ordinal);
        if (project.Settings != null)
        {
            foreach (var kvp in project.Settings)
            {
                savedSettingsCopy[kvp.Key] = new Dictionary<string, JsonElement>(kvp.Value, StringComparer.Ordinal);
            }
        }

        // Build list of available IRenderPipelineSettings types.
        var pipelineTypes = new List<Type>();
        if (availablePipelineSettingsTypes != null)
        {
            for (var i = 0; i < availablePipelineSettingsTypes.Count; i++)
            {
                var pt = availablePipelineSettingsTypes[i];
                if (!pipelineTypes.Contains(pt))
                {
                    pipelineTypes.Add(pt);
                }
            }
        }

        if (!pipelineTypes.Contains(typeof(GhostRenderPipelineSettings)))
        {
            pipelineTypes.Insert(0, typeof(GhostRenderPipelineSettings));
        }

        var defaultPipelineType = typeof(GhostRenderPipelineSettings);
        var selectedPipelineType = defaultPipelineType;
        if (!string.IsNullOrWhiteSpace(graphicsDraft.RenderPipelineSettingsType))
        {
            for (var i = 0; i < pipelineTypes.Count; i++)
            {
                if (string.Equals(pipelineTypes[i].FullName, graphicsDraft.RenderPipelineSettingsType, StringComparison.Ordinal))
                {
                    selectedPipelineType = pipelineTypes[i];
                    break;
                }
            }
        }

        // Per-type drafts for custom pipeline switching without losing unsaved edits.
        var pipelineDrafts = new Dictionary<Type, (object Defaults, object Draft)>();
        (object Defaults, object Draft) GetOrCreatePipelineDraft(Type type)
        {
            if (!pipelineDrafts.TryGetValue(type, out var pair))
            {
                var defs = SettingsReflectionUtility.CreateDefaultInstance(type);
                var draft = SettingsReflectionUtility.CreateDefaultInstance(type);
                SettingsReflectionUtility.ApplyOverrides(draft, SettingsReflectionUtility.GetOverrides(savedSettingsCopy, type));
                pair = (defs, draft);
                pipelineDrafts[type] = pair;
            }

            return pair;
        }

        var initialPipelinePair = GetOrCreatePipelineDraft(selectedPipelineType);

        var reflectedPages = new Dictionary<SettingsPageId, ReflectedPageState>
        {
            [SettingsPageId.Pipeline] = new ReflectedPageState
            {
                PageId = SettingsPageId.Pipeline,
                TargetType = selectedPipelineType,
                Defaults = initialPipelinePair.Defaults,
                Draft = initialPipelinePair.Draft,
            },
            [SettingsPageId.Streaming] = CreateReflectedState(SettingsPageId.Streaming, typeof(StreamingSettings), savedSettingsCopy),
            [SettingsPageId.Physics] = CreateReflectedState(SettingsPageId.Physics, typeof(PhysicsConfig), savedSettingsCopy),
            [SettingsPageId.Audio] = CreateReflectedState(SettingsPageId.Audio, typeof(AudioConfig), savedSettingsCopy),
            [SettingsPageId.Animation] = CreateReflectedState(SettingsPageId.Animation, typeof(AnimationConfig), savedSettingsCopy),
        };

        var launchProfileValue = project.LaunchProfileType ?? string.Empty;
        var defaultSceneValue = project.DefaultScene ?? string.Empty;
        var audioBackendValue = string.Equals(project.AudioBackend, "Fmod", StringComparison.OrdinalIgnoreCase) ? "Fmod" : "Miniaudio";
        var textureCompressorValue = string.Equals(project.TextureCompressor, TextureCompressorLoader.BACKEND_NVTT, StringComparison.OrdinalIgnoreCase)
            ? TextureCompressorLoader.BACKEND_NVTT
            : TextureCompressorLoader.BACKEND_BCN_ENCODER;

        var frameBufferCount = Math.Clamp(graphicsDraft.FrameBufferCount, 2u, 4u);
        var windowTitle = windowDraft.Title ?? string.Empty;
        var windowWidth = Math.Max(64, windowDraft.Width);
        var windowHeight = Math.Max(64, windowDraft.Height);
        var workerThreads = Math.Clamp(runtimeDraft.WorkerThreadCount, 0, 256);
        var worldCapacity = Math.Clamp(runtimeDraft.InitialWorldCapacity, 64, 1_000_000);

        var dialog = new ArcWindow
        {
            Title = $"Project Settings — {project.Name}",
            Width = 880,
            Height = 620,
            MinWidth = 700,
            MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = true,
            UnavailableCaptionButtons = UnavailableCaptionButtonMode.Hide,
        };
        ArcTokens.Bind(dialog, Window.BackgroundProperty, ArcDesignTokenKind.Background);

        var currentPage = SettingsPageId.Pipeline;
        var searchQuery = string.Empty;
        var navEntries = new List<NavEntry>();
        var groupExpanded = new Dictionary<string, bool>(StringComparer.Ordinal);

        var contentHost = new StackPanel { Spacing = 0 };
        var contentScroll = new ScrollViewer
        {
            Content = contentHost,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        var footerOverrideSummary = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(footerOverrideSummary, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var pageTitleText = new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold };
        var pageSubtitleText = new TextBlock { FontSize = 11.5 };
        ArcTokens.Bind(pageSubtitleText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var resetPageBtn = new ArcButton
        {
            Content = CreateIconButtonContent(ArcIcons.RotateCcw, "Reset to Defaults"),
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
        };

        int GetOverrideCount(SettingsPageId id)
        {
            if (id == SettingsPageId.Pipeline)
            {
                var pair = GetOrCreatePipelineDraft(selectedPipelineType);
                return SettingsReflectionUtility.ComputeOverrides(pair.Draft, pair.Defaults).Count;
            }

            if (reflectedPages.TryGetValue(id, out var st))
            {
                return SettingsReflectionUtility.ComputeOverrides(st.Draft, st.Defaults).Count;
            }

            return 0;
        }

        void UpdateBadgesAndFooter()
        {
            var total = 0;
            for (var i = 0; i < navEntries.Count; i++)
            {
                var entry = navEntries[i];
                if (entry.Badge == null)
                {
                    continue;
                }

                var count = GetOverrideCount(entry.Id);
                total += count;
                entry.Badge.Text = count > 0 ? count.ToString() : string.Empty;
                entry.Badge.IsVisible = count > 0;
            }

            footerOverrideSummary.Text = total == 0
                ? "Using engine defaults for all settings."
                : $"{total} non-default override(s) will be saved to {Path.GetFileName(project.ProjectFilePath)}.";
        }

        void UpdateNavSelection()
        {
            for (var i = 0; i < navEntries.Count; i++)
            {
                var entry = navEntries[i];
                var selected = entry.Id == currentPage;
                entry.ActiveBar.IsVisible = selected;
                entry.Label.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
                if (selected)
                {
                    entry.Root.Bind(Border.BackgroundProperty, dialog.GetResourceObservable("StudioSelectionBrush"));
                    ArcTokens.Bind(entry.Label, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
                }
                else
                {
                    entry.Root.Background = Brushes.Transparent;
                    ArcTokens.Bind(entry.Label, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
                }
            }
        }

        bool MatchesFilter(string label, string? tooltip, string? group)
        {
            if (string.IsNullOrWhiteSpace(searchQuery))
            {
                return true;
            }

            return label.Contains(searchQuery, StringComparison.OrdinalIgnoreCase)
                || (tooltip != null && tooltip.Contains(searchQuery, StringComparison.OrdinalIgnoreCase))
                || (group != null && group.Contains(searchQuery, StringComparison.OrdinalIgnoreCase));
        }

        void RenderCurrentPage()
        {
            contentHost.Children.Clear();
            UpdateNavSelection();
            UpdateBadgesAndFooter();

            switch (currentPage)
            {
                case SettingsPageId.General:
                    pageTitleText.Text = "General";
                    pageSubtitleText.Text = "Startup profile, default scene, audio backend, and offline texture compressor.";
                    resetPageBtn.IsVisible = false;
                    BuildGeneralPage();
                    break;

                case SettingsPageId.Window:
                    pageTitleText.Text = "Window & Display";
                    pageSubtitleText.Text = "Standalone game window title, resolution, and swapchain buffer count.";
                    resetPageBtn.IsVisible = false;
                    BuildWindowPage();
                    break;

                case SettingsPageId.Pipeline:
                    pageTitleText.Text = "Render Pipeline";
                    pageSubtitleText.Text = $"Active: {selectedPipelineType.Name} (discovered from loaded IRenderPipelineSettings types).";
                    resetPageBtn.IsVisible = true;
                    BuildPipelineSelectorSection();
                    var pipePair = GetOrCreatePipelineDraft(selectedPipelineType);
                    BuildReflectionPage(pipePair.Draft, pipePair.Defaults, $"pipeline_{selectedPipelineType.Name}");
                    break;

                case SettingsPageId.Streaming:
                    pageTitleText.Text = "Asset Streaming";
                    pageSubtitleText.Text = "Reflected from StreamingSettings.";
                    resetPageBtn.IsVisible = true;
                    BuildReflectionPage(reflectedPages[SettingsPageId.Streaming].Draft, reflectedPages[SettingsPageId.Streaming].Defaults, "streaming");
                    break;

                case SettingsPageId.Physics:
                    pageTitleText.Text = "Physics";
                    pageSubtitleText.Text = "Reflected from PhysicsConfig.";
                    resetPageBtn.IsVisible = true;
                    BuildReflectionPage(reflectedPages[SettingsPageId.Physics].Draft, reflectedPages[SettingsPageId.Physics].Defaults, "physics");
                    break;

                case SettingsPageId.Audio:
                    pageTitleText.Text = "Audio";
                    pageSubtitleText.Text = "Reflected from AudioConfig.";
                    resetPageBtn.IsVisible = true;
                    BuildReflectionPage(reflectedPages[SettingsPageId.Audio].Draft, reflectedPages[SettingsPageId.Audio].Defaults, "audio");
                    break;

                case SettingsPageId.Animation:
                    pageTitleText.Text = "Animation";
                    pageSubtitleText.Text = "Reflected from AnimationConfig.";
                    resetPageBtn.IsVisible = true;
                    BuildReflectionPage(reflectedPages[SettingsPageId.Animation].Draft, reflectedPages[SettingsPageId.Animation].Defaults, "animation");
                    break;

                case SettingsPageId.Runtime:
                    pageTitleText.Text = "Runtime";
                    pageSubtitleText.Text = "Job scheduler threading, initial ECS capacity, and project metadata.";
                    resetPageBtn.IsVisible = false;
                    BuildRuntimePage();
                    break;
            }
        }

        resetPageBtn.Click += (_, _) =>
        {
            if (currentPage == SettingsPageId.Pipeline)
            {
                pipelineDrafts[selectedPipelineType] = (SettingsReflectionUtility.CreateDefaultInstance(selectedPipelineType), SettingsReflectionUtility.CreateDefaultInstance(selectedPipelineType));
            }
            else if (reflectedPages.TryGetValue(currentPage, out var st))
            {
                st.Draft = SettingsReflectionUtility.CreateDefaultInstance(st.TargetType);
            }

            RenderCurrentPage();
        };

        void BuildPipelineSelectorSection()
        {
            var labels = new List<string>(pipelineTypes.Count);
            var labelToType = new Dictionary<string, Type>(StringComparer.Ordinal);
            for (var i = 0; i < pipelineTypes.Count; i++)
            {
                var t = pipelineTypes[i];
                var display = t == typeof(GhostRenderPipelineSettings)
                    ? "GhostRenderPipelineSettings (Built-in)"
                    : $"{t.Name} ({t.Namespace})";
                labels.Add(display);
                labelToType[display] = t;
            }

            var currentLabel = selectedPipelineType == typeof(GhostRenderPipelineSettings)
                ? "GhostRenderPipelineSettings (Built-in)"
                : $"{selectedPipelineType.Name} ({selectedPipelineType.Namespace})";

            var selector = CreateArcSelect(labels, currentLabel, picked =>
            {
                if (labelToType.TryGetValue(picked, out var nextType) && nextType != selectedPipelineType)
                {
                    selectedPipelineType = nextType;
                    RenderCurrentPage();
                }
            });

            var row = CreateSettingRow("Active Pipeline Settings", "Select which IRenderPipelineSettings implementation drives rendering. Custom types in your Runtime/Editor assemblies appear automatically.", selector, selectedPipelineType != defaultPipelineType,
                selectedPipelineType != defaultPipelineType ? () =>
                {
                    selectedPipelineType = defaultPipelineType;
                    RenderCurrentPage();
                }
                : null);

            AddSection("Pipeline Selection", ArcIcons.Layers, new List<Control> { row }, "pipeline_selection");
        }

        void BuildGeneralPage()
        {
            var rows = new List<Control>();

            if (MatchesFilter("Launch Profile", "Select the IEngineLaunchProfile entry point used when launching Play Mode.", "Startup"))
            {
                var profileOptions = new List<string> { DEFAULT_PROFILE_LABEL };
                if (availableLaunchProfiles != null)
                {
                    for (var i = 0; i < availableLaunchProfiles.Count; i++)
                    {
                        if (!profileOptions.Contains(availableLaunchProfiles[i], StringComparer.Ordinal))
                        {
                            profileOptions.Add(availableLaunchProfiles[i]);
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(launchProfileValue) && !profileOptions.Contains(launchProfileValue, StringComparer.Ordinal))
                {
                    profileOptions.Add(launchProfileValue);
                }

                var select = CreateArcSelect(profileOptions, string.IsNullOrWhiteSpace(launchProfileValue) ? DEFAULT_PROFILE_LABEL : launchProfileValue, val =>
                {
                    launchProfileValue = val == DEFAULT_PROFILE_LABEL ? string.Empty : val;
                });
                rows.Add(CreateSettingRow("Launch Profile", "IEngineLaunchProfile used by generated player host. Use Default (Generated) to drive startup from these settings.", select, isModified: false, onReset: null));
            }

            if (MatchesFilter("Default Scene", "Initial scene loaded on startup.", "Startup"))
            {
                var input = new Input { IsLabelVisible = false, Text = defaultSceneValue, Placeholder = "Scenes/Main.gscene", Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Stretch };
                input.TextChanged += (_, _) => defaultSceneValue = input.Text?.Trim() ?? string.Empty;
                rows.Add(CreateSettingRow("Default Scene", "Relative scene path loaded automatically when the player starts.", input, isModified: false, onReset: null));
            }

            if (rows.Count > 0)
            {
                AddSection("Startup", ArcIcons.Play, rows, "general_startup");
            }

            var backendRows = new List<Control>();
            var fmodRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(16, 4, 16, 8) };
            var fmodStatus = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var fmodLocateBtn = new ArcButton { Content = "Locate SDK...", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
            Grid.SetColumn(fmodStatus, 0);
            Grid.SetColumn(fmodLocateBtn, 1);
            fmodRow.Children.Add(fmodStatus);
            fmodRow.Children.Add(fmodLocateBtn);

            var nvttRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(16, 4, 16, 8) };
            var nvttStatus = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var nvttLocateBtn = new ArcButton { Content = "Locate SDK...", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
            Grid.SetColumn(nvttStatus, 0);
            Grid.SetColumn(nvttLocateBtn, 1);
            nvttRow.Children.Add(nvttStatus);
            nvttRow.Children.Add(nvttLocateBtn);

            void RefreshSdkRows()
            {
                var isFmod = string.Equals(audioBackendValue, "Fmod", StringComparison.OrdinalIgnoreCase);
                var fmodDir = engineSettings.ResolveFmodSdkPath();
                fmodRow.IsVisible = isFmod;
                fmodStatus.Text = !string.IsNullOrEmpty(fmodDir)
                    ? $"FMOD SDK found: {fmodDir}"
                    : "FMOD SDK not configured. Select your FMOD Engine API Windows folder.";
                ArcTokens.Bind(fmodStatus, TextBlock.ForegroundProperty, !string.IsNullOrEmpty(fmodDir) ? ArcDesignTokenKind.Success : ArcDesignTokenKind.Warning);

                var isNvtt = string.Equals(textureCompressorValue, TextureCompressorLoader.BACKEND_NVTT, StringComparison.OrdinalIgnoreCase);
                var nvttDir = engineSettings.ResolveNvttSdkPath();
                nvttRow.IsVisible = isNvtt;
                nvttStatus.Text = !string.IsNullOrEmpty(nvttDir)
                    ? $"NVTT3 SDK found: {nvttDir}"
                    : "NVTT3 SDK not configured. Select your NVIDIA Texture Tools 3 folder.";
                ArcTokens.Bind(nvttStatus, TextBlock.ForegroundProperty, !string.IsNullOrEmpty(nvttDir) ? ArcDesignTokenKind.Success : ArcDesignTokenKind.Warning);
            }

            fmodLocateBtn.Click += async (_, _) =>
            {
                var picked = await StudioDialogs.ShowPickFolderDialogAsync(dialog, "Select FMOD Engine API Windows Folder", engineSettings.FmodSdkPath);
                if (!string.IsNullOrWhiteSpace(picked))
                {
                    engineSettings.FmodSdkPath = picked;
                    engineSettings.Save();
                    RefreshSdkRows();
                }
            };

            nvttLocateBtn.Click += async (_, _) =>
            {
                var picked = await StudioDialogs.ShowPickFolderDialogAsync(dialog, "Select NVIDIA Texture Tools 3 Folder", engineSettings.NvttSdkPath);
                if (!string.IsNullOrWhiteSpace(picked))
                {
                    engineSettings.NvttSdkPath = picked;
                    engineSettings.Save();
                    RefreshSdkRows();
                }
            };

            if (MatchesFilter("Audio Backend", "Miniaudio FMOD game build audio", "Backends"))
            {
                var audioSelect = CreateArcSelect(new[] { "Miniaudio", "Fmod" }, audioBackendValue, val =>
                {
                    audioBackendValue = val;
                    RefreshSdkRows();
                });
                backendRows.Add(CreateSettingRow("Audio Backend", "Audio engine used when building the game (FMOD requires a local FMOD SDK).", audioSelect, isModified: false, onReset: null));
                backendRows.Add(fmodRow);
            }

            if (MatchesFilter("Texture Compressor", "BCnEncoder NVTT offline bake", "Backends"))
            {
                var compSelect = CreateArcSelect(new[] { TextureCompressorLoader.BACKEND_BCN_ENCODER, TextureCompressorLoader.BACKEND_NVTT }, textureCompressorValue, val =>
                {
                    textureCompressorValue = val;
                    RefreshSdkRows();
                });
                backendRows.Add(CreateSettingRow("Texture Compressor", "Offline texture compression backend (NVTT3 requires a local NVIDIA Texture Tools 3 SDK).", compSelect, isModified: false, onReset: null));
                backendRows.Add(nvttRow);
            }

            RefreshSdkRows();
            if (backendRows.Count > 0)
            {
                AddSection("Backends", ArcIcons.Package, backendRows, "general_backends");
            }

            AddEmptySearchHintIfNeeded();
        }

        void BuildWindowPage()
        {
            var rows = new List<Control>();
            if (MatchesFilter("Window Title", "Standalone window title bar text.", "Display"))
            {
                var titleInput = new Input { IsLabelVisible = false, Text = windowTitle, Placeholder = project.Name, Size = ControlSize.Small, HorizontalAlignment = HorizontalAlignment.Stretch };
                titleInput.TextChanged += (_, _) => windowTitle = titleInput.Text?.Trim() ?? string.Empty;
                rows.Add(CreateSettingRow("Window Title", "Title shown on the standalone player window (defaults to project name).", titleInput, isModified: false, onReset: null));
            }

            if (MatchesFilter("Width", "Initial client width in pixels.", "Display"))
            {
                var scrub = CreateNumericScrub(windowWidth, 64, 16384, isInteger: true, defaultVal: 1280, val => windowWidth = (int)Math.Round(val));
                rows.Add(CreateSettingRow("Width", "Initial window width in pixels.", scrub, isModified: false, onReset: null));
            }

            if (MatchesFilter("Height", "Initial client height in pixels.", "Display"))
            {
                var scrub = CreateNumericScrub(windowHeight, 64, 16384, isInteger: true, defaultVal: 720, val => windowHeight = (int)Math.Round(val));
                rows.Add(CreateSettingRow("Height", "Initial window height in pixels.", scrub, isModified: false, onReset: null));
            }

            if (MatchesFilter("Frame Buffer Count", "Swapchain back buffer count (2 = double, 3 = triple).", "Display"))
            {
                var slider = StudioInspectorWidgets.CreateBoundedSliderControl(frameBufferCount, 2, 4, isInteger: true, isDelayed: false, resetValue: 2,
                    applyLive: val => frameBufferCount = (uint)Math.Clamp(Math.Round(val), 2, 4),
                    commitChange: (_, end) => frameBufferCount = (uint)Math.Clamp(Math.Round(end), 2, 4));
                rows.Add(CreateSettingRow("Frame Buffer Count", "Number of swapchain frames in flight (2 to 4).", slider, isModified: false, onReset: null));
            }

            if (rows.Count > 0)
            {
                AddSection("Display", ArcIcons.Monitor, rows, "window_display");
            }

            AddEmptySearchHintIfNeeded();
        }

        void BuildRuntimePage()
        {
            var rows = new List<Control>();
            if (MatchesFilter("Worker Thread Count", "0 = Auto (ProcessorCount - 2).", "Threading & Memory"))
            {
                var scrub = CreateNumericScrub(workerThreads, 0, 256, isInteger: true, defaultVal: 0, val => workerThreads = (int)Math.Round(val));
                rows.Add(CreateSettingRow("Worker Thread Count", "Number of job scheduler worker threads (0 = auto).", scrub, isModified: false, onReset: null));
            }

            if (MatchesFilter("Initial World Capacity", "Initial ECS entity slot capacity.", "Threading & Memory"))
            {
                var scrub = CreateNumericScrub(worldCapacity, 64, 1_000_000, isInteger: true, defaultVal: 1024, val => worldCapacity = (int)Math.Round(val));
                rows.Add(CreateSettingRow("Initial World Capacity", "Initial entity capacity allocated when creating the game world.", scrub, isModified: false, onReset: null));
            }

            if (rows.Count > 0)
            {
                AddSection("Threading & Memory", ArcIcons.Cpu, rows, "runtime_threading");
            }

            var infoRows = new List<Control>();
            if (MatchesFilter("Engine Version", project.EngineVersion, "Project Info"))
            {
                infoRows.Add(CreateReadOnlyInfoRow("Engine Version", project.EngineVersion));
            }

            if (MatchesFilter("Project File", project.ProjectFilePath, "Project Info"))
            {
                infoRows.Add(CreateReadOnlyInfoRow("Project File", string.IsNullOrWhiteSpace(project.ProjectFilePath) ? "(unsaved)" : project.ProjectFilePath));
            }

            if (!string.IsNullOrWhiteSpace(project.RuntimeCsprojPath) && MatchesFilter("Runtime Project", project.RuntimeCsprojPath, "Project Info"))
            {
                infoRows.Add(CreateReadOnlyInfoRow("Runtime Project", project.RuntimeCsprojPath));
            }

            if (!string.IsNullOrWhiteSpace(project.EditorCsprojPath) && MatchesFilter("Editor Project", project.EditorCsprojPath, "Project Info"))
            {
                infoRows.Add(CreateReadOnlyInfoRow("Editor Project", project.EditorCsprojPath));
            }

            if (infoRows.Count > 0)
            {
                AddSection("Project Info", ArcIcons.Info, infoRows, "runtime_info");
            }

            AddEmptySearchHintIfNeeded();
        }

        void BuildReflectionPage(object target, object defaults, string keyPrefix)
        {
            var members = SettingsReflectionUtility.GetEditableMembers(target.GetType());
            var groups = new List<(string Name, List<SettingsMember> Members)>();
            var groupMap = new Dictionary<string, List<SettingsMember>>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < members.Count; i++)
            {
                var member = members[i];
                var meta = InspectorPropertyMetadata.FromMember(member.Info, member.MemberType);
                var groupName = string.IsNullOrWhiteSpace(meta.GroupName) ? "General" : meta.GroupName;
                var displayLabel = string.IsNullOrWhiteSpace(meta.DisplayName) ? StudioInspectorWidgets.HumanizeIdentifier(member.Name) : meta.DisplayName;

                if (!MatchesFilter(displayLabel, meta.Tooltip, groupName))
                {
                    continue;
                }

                if (!groupMap.TryGetValue(groupName, out var list))
                {
                    list = new List<SettingsMember>();
                    groupMap[groupName] = list;
                    groups.Add((groupName, list));
                }

                list.Add(member);
            }

            for (var g = 0; g < groups.Count; g++)
            {
                var (groupName, groupMembers) = groups[g];
                var rows = new List<Control>(groupMembers.Count);

                for (var i = 0; i < groupMembers.Count; i++)
                {
                    var member = groupMembers[i];
                    var meta = InspectorPropertyMetadata.FromMember(member.Info, member.MemberType);
                    var displayLabel = string.IsNullOrWhiteSpace(meta.DisplayName) ? StudioInspectorWidgets.HumanizeIdentifier(member.Name) : meta.DisplayName;
                    var curVal = member.GetValue(target);
                    var defVal = member.GetValue(defaults);
                    var isModified = !SettingsReflectionUtility.AreValuesEqual(curVal, defVal);

                    Action onReset = () =>
                    {
                        member.SetValue(target, defVal);
                        RenderCurrentPage();
                    };

                    var editor = CreateReflectedEditor(target, member, meta, curVal, defVal, UpdateBadgesAndFooter);
                    rows.Add(CreateSettingRow(displayLabel, meta.Tooltip, editor, isModified, isModified ? onReset : null));
                }

                AddSection(groupName, GetGroupIcon(groupName), rows, $"{keyPrefix}_{groupName}");
            }

            AddEmptySearchHintIfNeeded();
        }

        Control CreateReflectedEditor(object target, SettingsMember member, InspectorPropertyMetadata meta, object? currentValue, object? defaultValue, Action onChanged)
        {
            var t = member.MemberType;

            void SetAndNotify(object? newVal)
            {
                try
                {
                    member.SetValue(target, newVal);
                    onChanged();
                }
                catch
                {
                }
            }

            if (t == typeof(bool))
            {
                var sw = new Switch
                {
                    IsChecked = currentValue is bool b && b,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                sw.IsCheckedChanged += (_, _) =>
                {
                    SetAndNotify(sw.IsChecked == true);
                    RenderCurrentPage();
                };
                return sw;
            }

            if (t.IsEnum)
            {
                var names = Enum.GetNames(t);
                var currentName = currentValue?.ToString() ?? (names.Length > 0 ? names[0] : string.Empty);
                return CreateArcSelect(names, currentName, picked =>
                {
                    if (Enum.TryParse(t, picked, out var parsed))
                    {
                        SetAndNotify(parsed);
                        RenderCurrentPage();
                    }
                });
            }

            if (t == typeof(string))
            {
                var input = new Input
                {
                    IsLabelVisible = false,
                    Text = currentValue as string ?? string.Empty,
                    Size = ControlSize.Small,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                input.TextChanged += (_, _) => SetAndNotify(input.Text ?? string.Empty);
                return input;
            }

            if (t == typeof(float2))
            {
                var v = currentValue is float2 f2 ? f2 : default;
                var values = new[] { v.x, v.y };
                return StudioInspectorWidgets.CreateVectorOrColorRow(values, new[] { "X", "Y" }, isColor: false, hasAlpha: false, arr => SetAndNotify(new float2(arr[0], arr[1])));
            }

            if (t == typeof(float3))
            {
                var v = currentValue is float3 f3 ? f3 : default;
                var values = new[] { v.x, v.y, v.z };
                return StudioInspectorWidgets.CreateVectorOrColorRow(values, new[] { "X", "Y", "Z" }, isColor: false, hasAlpha: false, arr => SetAndNotify(new float3(arr[0], arr[1], arr[2])));
            }

            if (t == typeof(float4))
            {
                var v = currentValue is float4 f4 ? f4 : default;
                var values = new[] { v.x, v.y, v.z, v.w };
                return StudioInspectorWidgets.CreateVectorOrColorRow(values, new[] { "X", "Y", "Z", "W" }, isColor: false, hasAlpha: true, arr => SetAndNotify(new float4(arr[0], arr[1], arr[2], arr[3])));
            }

            if (t == typeof(Color32))
            {
                var c = currentValue is Color32 c32 ? c32 : default;
                var values = new float[] { c.r, c.g, c.b, c.a };
                return StudioInspectorWidgets.CreateVectorOrColorRow(values, new[] { "R", "G", "B", "A" }, isColor: true, hasAlpha: true,
                    arr => SetAndNotify(new Color32((byte)Math.Clamp(MathF.Round(arr[0]), 0, 255), (byte)Math.Clamp(MathF.Round(arr[1]), 0, 255), (byte)Math.Clamp(MathF.Round(arr[2]), 0, 255), (byte)Math.Clamp(MathF.Round(arr[3]), 0, 255))),
                    isHdr: false, showAlphaChannel: meta.ShowAlpha, isByteColor: true);
            }

            if (t == typeof(Color128))
            {
                var c = currentValue is Color128 c128 ? c128 : new Color128(1, 1, 1, 1);
                var values = new[] { c.r, c.g, c.b, c.a };
                return StudioInspectorWidgets.CreateVectorOrColorRow(values, new[] { "R", "G", "B", "A" }, isColor: true, hasAlpha: true,
                    arr => SetAndNotify(new Color128(arr[0], arr[1], arr[2], arr[3])),
                    isHdr: meta.IsHdr, showAlphaChannel: meta.ShowAlpha, isByteColor: false);
            }

            var isInteger = t == typeof(int) || t == typeof(uint) || t == typeof(long) || t == typeof(ulong);
            var min = meta.Min ?? (t == typeof(uint) || t == typeof(ulong) ? 0.0 : double.NegativeInfinity);
            var max = meta.Max ?? double.PositiveInfinity;
            var curDouble = ConvertToDouble(currentValue);
            var defDouble = ConvertToDouble(defaultValue);

            object ConvertBack(double v)
            {
                if (t == typeof(int)) return (int)Math.Clamp(Math.Round(v), int.MinValue, int.MaxValue);
                if (t == typeof(uint)) return (uint)Math.Clamp(Math.Round(v), 0, uint.MaxValue);
                if (t == typeof(long)) return (long)Math.Clamp(Math.Round(v), long.MinValue, long.MaxValue);
                if (t == typeof(ulong)) return (ulong)Math.Clamp(Math.Round(v), 0, ulong.MaxValue);
                if (t == typeof(float)) return (float)v;
                return v;
            }

            if (meta.HasSlider && double.IsFinite(min) && double.IsFinite(max) && max > min)
            {
                return StudioInspectorWidgets.CreateBoundedSliderControl(curDouble, min, max, isInteger, isDelayed: false, resetValue: defDouble,
                    applyLive: val => SetAndNotify(ConvertBack(val)),
                    commitChange: (_, end) =>
                    {
                        SetAndNotify(ConvertBack(end));
                        RenderCurrentPage();
                    });
            }

            return CreateNumericScrub(curDouble, min, max, isInteger, defDouble, val => SetAndNotify(ConvertBack(val)), onCommit: () => RenderCurrentPage());
        }

        void AddSection(string title, Geometry icon, List<Control> rows, string key)
        {
            var body = new StackPanel { Spacing = 2, Margin = new Thickness(0, 6, 0, 10) };
            for (var i = 0; i < rows.Count; i++)
            {
                body.Children.Add(rows[i]);
            }

            var expanded = !string.IsNullOrWhiteSpace(searchQuery) || !groupExpanded.TryGetValue(key, out var stored) || stored;
            var section = StudioInspectorWidgets.CreateFlatCollapsibleSection(title, body, icon, ArcDesignTokenKind.TextSecondary, expanded, next =>
            {
                groupExpanded[key] = next;
            });
            contentHost.Children.Add(section);
        }

        void AddEmptySearchHintIfNeeded()
        {
            if (contentHost.Children.Count > 0)
            {
                return;
            }

            var empty = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(24, 60, 24, 24),
            };
            var icon = new ArcGlyph { Data = ArcIcons.Search, Size = 22, HorizontalAlignment = HorizontalAlignment.Center };
            ArcTokens.Bind(icon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            var msg = new TextBlock { Text = $"No settings match \"{searchQuery}\".", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
            ArcTokens.Bind(msg, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            empty.Children.Add(icon);
            empty.Children.Add(msg);
            contentHost.Children.Add(empty);
        }

        NavEntry AddNavItem(SettingsPageId id, string title, Geometry icon, bool hasBadge)
        {
            var activeBar = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(0, 5, 0, 5),
                HorizontalAlignment = HorizontalAlignment.Left,
                IsVisible = false,
            };
            ArcTokens.Bind(activeBar, Border.BackgroundProperty, ArcDesignTokenKind.Accent);

            var glyph = new ArcGlyph { Data = icon, Size = 14, VerticalAlignment = VerticalAlignment.Center };
            ArcTokens.Bind(glyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

            var label = new TextBlock { Text = title, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            ArcTokens.Bind(label, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

            TextBlock? badge = null;
            var inner = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8, Margin = new Thickness(10, 0, 10, 0) };
            Grid.SetColumn(glyph, 0);
            Grid.SetColumn(label, 1);
            inner.Children.Add(glyph);
            inner.Children.Add(label);

            if (hasBadge)
            {
                badge = new TextBlock { FontSize = 10.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
                ArcTokens.Bind(badge, TextBlock.ForegroundProperty, ArcDesignTokenKind.Accent);
                Grid.SetColumn(badge, 2);
                inner.Children.Add(badge);
            }

            var rowGrid = new Grid();
            rowGrid.Children.Add(activeBar);
            rowGrid.Children.Add(inner);

            var root = new Border
            {
                Height = 30,
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(8, 1),
                Cursor = new Cursor(StandardCursorType.Hand),
                Background = Brushes.Transparent,
                Child = rowGrid,
            };

            root.PointerEntered += (_, _) =>
            {
                if (currentPage != id)
                {
                    ArcTokens.Bind(root, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
                }
            };
            root.PointerExited += (_, _) =>
            {
                if (currentPage != id)
                {
                    root.Background = Brushes.Transparent;
                }
            };
            root.PointerPressed += (_, e) =>
            {
                currentPage = id;
                RenderCurrentPage();
                e.Handled = true;
            };

            var entry = new NavEntry { Id = id, Root = root, ActiveBar = activeBar, Label = label, Badge = badge };
            navEntries.Add(entry);
            return entry;
        }

        // Left Sidebar
        var sidebarEyebrow = new TextBlock { Text = "PROJECT SETTINGS", FontSize = 10, FontWeight = FontWeight.SemiBold, LetterSpacing = 0.7 };
        ArcTokens.Bind(sidebarEyebrow, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        var sidebarProjName = new TextBlock { Text = project.Name, FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };

        var searchField = new SearchField
        {
            Placeholder = "Search settings...",
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 6, 0, 2),
        };
        searchField.TextChanged += (_, _) =>
        {
            searchQuery = searchField.Text?.Trim() ?? string.Empty;
            RenderCurrentPage();
        };

        var sidebarTop = new StackPanel { Spacing = 2, Margin = new Thickness(12, 14, 12, 8) };
        sidebarTop.Children.Add(sidebarEyebrow);
        sidebarTop.Children.Add(sidebarProjName);
        sidebarTop.Children.Add(searchField);

        var navList = new StackPanel { Spacing = 1 };
        navList.Children.Add(AddNavItem(SettingsPageId.General, "General", ArcIcons.Settings, hasBadge: false).Root);
        navList.Children.Add(AddNavItem(SettingsPageId.Window, "Window & Display", ArcIcons.Monitor, hasBadge: false).Root);
        navList.Children.Add(AddNavItem(SettingsPageId.Pipeline, "Render Pipeline", ArcIcons.Sparkles, hasBadge: true).Root);
        navList.Children.Add(AddNavItem(SettingsPageId.Streaming, "Asset Streaming", ArcIcons.Database, hasBadge: true).Root);
        navList.Children.Add(AddNavItem(SettingsPageId.Physics, "Physics", ArcIcons.Box, hasBadge: true).Root);
        navList.Children.Add(AddNavItem(SettingsPageId.Audio, "Audio", ArcIcons.Volume2, hasBadge: true).Root);
        navList.Children.Add(AddNavItem(SettingsPageId.Animation, "Animation", ArcIcons.Layers, hasBadge: true).Root);
        navList.Children.Add(AddNavItem(SettingsPageId.Runtime, "Runtime", ArcIcons.Cpu, hasBadge: false).Root);

        var sidebarStack = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(sidebarTop, global::Avalonia.Controls.Dock.Top);
        sidebarStack.Children.Add(sidebarTop);
        sidebarStack.Children.Add(navList);

        var sidebarBorder = new Border
        {
            Width = 216,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = sidebarStack,
        };
        ArcTokens.Bind(sidebarBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(sidebarBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        // Right Page Header
        var headerTextStack = new StackPanel { Spacing = 2 };
        headerTextStack.Children.Add(pageTitleText);
        headerTextStack.Children.Add(pageSubtitleText);

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Margin = new Thickness(18, 12, 16, 12) };
        Grid.SetColumn(headerTextStack, 0);
        Grid.SetColumn(resetPageBtn, 1);
        headerGrid.Children.Add(headerTextStack);
        headerGrid.Children.Add(resetPageBtn);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerGrid };
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        var rightPane = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(headerBorder, global::Avalonia.Controls.Dock.Top);
        rightPane.Children.Add(headerBorder);
        rightPane.Children.Add(contentScroll);
        ArcTokens.Bind(rightPane, Panel.BackgroundProperty, ArcDesignTokenKind.Surface);

        // Bottom Footer
        var saveBtn = new ArcButton { Content = "Save", Variant = ButtonVariant.Primary, Size = ControlSize.Small, IsDefault = true, MinWidth = 76 };
        saveBtn.Click += (_, _) =>
        {
            foreach (var kvp in pipelineDrafts)
            {
                var overrides = SettingsReflectionUtility.ComputeOverrides(kvp.Value.Draft, kvp.Value.Defaults);
                SettingsReflectionUtility.SetOverrides(savedSettingsCopy, kvp.Key, overrides);
            }

            foreach (var kvp in reflectedPages)
            {
                if (kvp.Key == SettingsPageId.Pipeline)
                {
                    continue;
                }

                var overrides = SettingsReflectionUtility.ComputeOverrides(kvp.Value.Draft, kvp.Value.Defaults);
                SettingsReflectionUtility.SetOverrides(savedSettingsCopy, kvp.Value.TargetType, overrides);
            }

            var updated = project with
            {
                LaunchProfileType = launchProfileValue,
                DefaultScene = defaultSceneValue,
                AudioBackend = audioBackendValue,
                TextureCompressor = textureCompressorValue,
                Window = new ProjectWindowSettings
                {
                    Title = windowTitle,
                    Width = Math.Clamp(windowWidth, 64, 16384),
                    Height = Math.Clamp(windowHeight, 64, 16384),
                },
                Graphics = new ProjectGraphicsSettings
                {
                    FrameBufferCount = Math.Clamp(frameBufferCount, 2u, 4u),
                    RenderPipelineSettingsType = selectedPipelineType == defaultPipelineType ? string.Empty : (selectedPipelineType.FullName ?? string.Empty),
                },
                Runtime = new ProjectRuntimeSettings
                {
                    WorkerThreadCount = Math.Clamp(workerThreads, 0, 256),
                    InitialWorldCapacity = Math.Clamp(worldCapacity, 64, 1_000_000),
                },
                Settings = savedSettingsCopy,
            };

            tcs.TrySetResult(updated);
            dialog.Close();
        };

        var cancelBtn = new ArcButton { Content = "Cancel", Variant = ButtonVariant.Ghost, Size = ControlSize.Small, IsCancel = true, MinWidth = 72 };
        cancelBtn.Click += (_, _) =>
        {
            tcs.TrySetResult(null);
            dialog.Close();
        };

        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        footerButtons.Children.Add(cancelBtn);
        footerButtons.Children.Add(saveBtn);

        var footerInfo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var infoIcon = new ArcGlyph { Data = ArcIcons.Info, Size = 13, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(infoIcon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        footerInfo.Children.Add(infoIcon);
        footerInfo.Children.Add(footerOverrideSummary);

        var footerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Margin = new Thickness(16, 10) };
        Grid.SetColumn(footerInfo, 0);
        Grid.SetColumn(footerButtons, 1);
        footerGrid.Children.Add(footerInfo);
        footerGrid.Children.Add(footerButtons);

        var footerBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = footerGrid };
        ArcTokens.Bind(footerBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(footerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        // Root Layout
        var bodyGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(sidebarBorder, 0);
        Grid.SetColumn(rightPane, 1);
        bodyGrid.Children.Add(sidebarBorder);
        bodyGrid.Children.Add(rightPane);

        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(footerBorder, global::Avalonia.Controls.Dock.Bottom);
        root.Children.Add(footerBorder);
        root.Children.Add(bodyGrid);

        dialog.Content = root;
        dialog.Closed += (_, _) => tcs.TrySetResult(null);

        RenderCurrentPage();
        await dialog.ShowDialog(owner);
        return await tcs.Task;
    }

    private static ReflectedPageState CreateReflectedState(SettingsPageId pageId, Type targetType, Dictionary<string, Dictionary<string, JsonElement>> settingsMap)
    {
        var defaults = SettingsReflectionUtility.CreateDefaultInstance(targetType);
        var draft = SettingsReflectionUtility.CreateDefaultInstance(targetType);
        SettingsReflectionUtility.ApplyOverrides(draft, SettingsReflectionUtility.GetOverrides(settingsMap, targetType));
        return new ReflectedPageState { PageId = pageId, TargetType = targetType, Defaults = defaults, Draft = draft };
    }

    private static Control CreateSettingRow(string label, string? tooltip, Control editor, bool isModified, Action? onReset)
    {
        var labelStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

        if (isModified)
        {
            var dot = new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5), VerticalAlignment = VerticalAlignment.Center };
            ArcTokens.Bind(dot, Border.BackgroundProperty, ArcDesignTokenKind.Accent);
            labelStack.Children.Add(dot);
        }

        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = isModified ? FontWeight.SemiBold : FontWeight.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(labelText, TextBlock.ForegroundProperty, isModified ? ArcDesignTokenKind.Foreground : ArcDesignTokenKind.TextSecondary);
        labelStack.Children.Add(labelText);

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("220,*,24"),
            ColumnSpacing = 12,
            MinHeight = 30,
        };
        Grid.SetColumn(labelStack, 0);
        Grid.SetColumn(editor, 1);
        rowGrid.Children.Add(labelStack);
        rowGrid.Children.Add(editor);

        if (isModified && onReset != null)
        {
            var resetIcon = new ArcGlyph { Data = ArcIcons.RotateCcw, Size = 11 };
            ArcTokens.Bind(resetIcon, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);
            var resetBtn = new ArcButton
            {
                Content = resetIcon,
                Variant = ButtonVariant.Ghost,
                Size = ControlSize.Small,
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(resetBtn, "Reset to default");
            resetBtn.Click += (_, _) => onReset();
            Grid.SetColumn(resetBtn, 2);
            rowGrid.Children.Add(resetBtn);
        }

        var rowBorder = new Border
        {
            Padding = new Thickness(16, 3, 12, 3),
            Background = Brushes.Transparent,
            Child = rowGrid,
        };
        if (!string.IsNullOrWhiteSpace(tooltip))
        {
            ToolTip.SetTip(rowBorder, tooltip);
        }

        rowBorder.PointerEntered += (_, _) => ArcTokens.Bind(rowBorder, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
        rowBorder.PointerExited += (_, _) => rowBorder.Background = Brushes.Transparent;
        return rowBorder;
    }

    private static Control CreateReadOnlyInfoRow(string label, string value)
    {
        var labelText = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(labelText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var valueText = new TextBlock
        {
            Text = value,
            FontSize = 11.5,
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(valueText, value);
        ArcTokens.Bind(valueText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*"), ColumnSpacing = 12, MinHeight = 26 };
        Grid.SetColumn(labelText, 0);
        Grid.SetColumn(valueText, 1);
        rowGrid.Children.Add(labelText);
        rowGrid.Children.Add(valueText);

        return new Border { Padding = new Thickness(16, 3, 16, 3), Child = rowGrid };
    }

    private static Control CreateArcSelect(IReadOnlyList<string> items, string selectedItem, Action<string> onSelected)
    {
        var select = new Select
        {
            Size = ControlSize.Small,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = items,
            SelectedItem = selectedItem,
        };
        select.SelectionChanged += (_, _) =>
        {
            if (select.SelectedItem is string s)
            {
                onSelected(s);
            }
        };
        return select;
    }

    private static Control CreateNumericScrub(double initial, double min, double max, bool isInteger, double defaultVal, Action<double> onChanged, Action? onCommit = null)
    {
        var scrub = new ScrubInput
        {
            Size = ControlSize.Small,
            Minimum = min,
            Maximum = max,
            Step = isInteger ? 1.0 : 0.05,
            FineStep = isInteger ? 1.0 : 0.005,
            CoarseStep = isInteger ? 10.0 : 0.5,
            Precision = isInteger ? 0 : 3,
            PixelsPerStep = isInteger ? 4 : 2,
            Value = Math.Clamp(initial, min, max),
            ResetValue = defaultVal,
            Label = StudioInspectorWidgets.CreateAxisHandleContent(null, null),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        scrub.ValueChanged += (_, e) =>
        {
            if (e.ChangeSource == ScrubInputChangeSource.Programmatic)
            {
                return;
            }

            onChanged(Math.Clamp(isInteger ? Math.Round(e.NewValue) : e.NewValue, min, max));
        };
        if (onCommit != null)
        {
            scrub.ValueCommitted += (_, e) =>
            {
                onChanged(Math.Clamp(isInteger ? Math.Round(e.NewValue) : e.NewValue, min, max));
                onCommit();
            };
        }

        return scrub;
    }

    private static Control CreateIconButtonContent(Geometry icon, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new ArcGlyph { Data = icon, Size = 12, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = text, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private static Geometry GetGroupIcon(string groupName)
    {
        if (groupName.Contains("Ray", StringComparison.OrdinalIgnoreCase)) return ArcIcons.Sparkles;
        if (groupName.Contains("Shadow", StringComparison.OrdinalIgnoreCase)) return ArcIcons.Sun;
        if (groupName.Contains("Geometry", StringComparison.OrdinalIgnoreCase)) return ArcIcons.Box;
        if (groupName.Contains("Texture", StringComparison.OrdinalIgnoreCase)) return ArcIcons.Image;
        if (groupName.Contains("Cache", StringComparison.OrdinalIgnoreCase)) return ArcIcons.Cpu;
        if (groupName.Contains("Fog", StringComparison.OrdinalIgnoreCase)) return ArcIcons.Layers;
        if (groupName.Contains("Transparency", StringComparison.OrdinalIgnoreCase)) return ArcIcons.Eye;
        return ArcIcons.SlidersHorizontal;
    }

    private static double ConvertToDouble(object? value)
    {
        if (value == null) return 0.0;
        return Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
    }
}
