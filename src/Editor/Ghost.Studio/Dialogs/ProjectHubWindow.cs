using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Ghost.AssetForge.Core.Models;
using Ghost.AssetForge.Core.Services;
using Ghost.Studio.Services;
using System.Diagnostics;
using TKCode.Arc;
using TKCode.Arc.DesignTokens;

namespace Ghost.Studio.Dialogs;

/// <summary>
/// Standalone Arc launcher hub displayed before opening the main Studio workspace when no project is supplied.
/// Lists recent projects, supports creating/opening projects, configuring machine-wide SDK paths, and shows inline loading feedback.
/// </summary>
public sealed class ProjectHubWindow : ArcWindow
{
    private enum HubTab
    {
        Projects,
        Settings,
    }

    private readonly ProjectService _projectService;
    private readonly GhostEngineSettings _engineSettings;
    private readonly StackPanel _mainContent = new() { Spacing = 0 };
    private readonly Border _loadingOverlay;
    private readonly TextBlock _loadingTitle;
    private readonly TextBlock _loadingStatus;
    private readonly Border _projectsNavRoot;
    private readonly Border _settingsNavRoot;
    private readonly TextBlock _projectsNavLabel;
    private readonly TextBlock _settingsNavLabel;
    private readonly TextBlock _fmodDotLabel;
    private readonly TextBlock _nvttDotLabel;

    private HubTab _activeTab = HubTab.Projects;
    private string _searchQuery = string.Empty;
    private bool _isOpening;

    /// <summary>
    /// Raised once a project has been opened or created and the Studio should transition to <see cref="MainWindow"/>.
    /// </summary>
    public event Action<string>? ProjectReady;

    public ProjectHubWindow(ProjectService projectService)
    {
        _projectService = projectService;
        _engineSettings = GhostEngineSettings.Load();

        Title = "GhostEngine Studio — Project Hub";
        Width = 940;
        Height = 580;
        MinWidth = 760;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        CanResize = true;
        ArcTokens.Bind(this, BackgroundProperty, ArcDesignTokenKind.Background);

        // Sidebar
        var brandTitle = new TextBlock { Text = "GhostEngine", FontSize = 16, FontWeight = FontWeight.Bold };
        var brandSub = new TextBlock { Text = "STUDIO HUB  •  v0.1.0", FontSize = 10, FontWeight = FontWeight.SemiBold, LetterSpacing = 0.8 };
        ArcTokens.Bind(brandSub, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        var brandStack = new StackPanel { Spacing = 2, Margin = new Thickness(16, 18, 16, 14) };
        brandStack.Children.Add(brandTitle);
        brandStack.Children.Add(brandSub);

        (_projectsNavRoot, _projectsNavLabel) = CreateNavItem("Projects", ArcIcons.FolderOpen, () => SwitchTab(HubTab.Projects));
        (_settingsNavRoot, _settingsNavLabel) = CreateNavItem("Settings", ArcIcons.Settings, () => SwitchTab(HubTab.Settings));
        var navStack = new StackPanel { Spacing = 2 };
        navStack.Children.Add(_projectsNavRoot);
        navStack.Children.Add(_settingsNavRoot);

        _fmodDotLabel = new TextBlock { FontSize = 11 };
        _nvttDotLabel = new TextBlock { FontSize = 11 };
        var sdkHeader = new TextBlock { Text = "OPTIONAL SDKS", FontSize = 9.5, FontWeight = FontWeight.SemiBold, LetterSpacing = 0.7 };
        ArcTokens.Bind(sdkHeader, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        var sdkFooter = new StackPanel { Spacing = 4, Margin = new Thickness(16, 12, 16, 16) };
        sdkFooter.Children.Add(sdkHeader);
        sdkFooter.Children.Add(_fmodDotLabel);
        sdkFooter.Children.Add(_nvttDotLabel);

        var sidebarDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(brandStack, global::Avalonia.Controls.Dock.Top);
        DockPanel.SetDock(sdkFooter, global::Avalonia.Controls.Dock.Bottom);
        sidebarDock.Children.Add(brandStack);
        sidebarDock.Children.Add(sdkFooter);
        sidebarDock.Children.Add(navStack);

        var sidebar = new Border
        {
            Width = 216,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = sidebarDock,
        };
        ArcTokens.Bind(sidebar, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(sidebar, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        // Loading overlay
        _loadingTitle = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
        _loadingStatus = new TextBlock { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center };
        ArcTokens.Bind(_loadingStatus, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        var progressBar = new ProgressBar { IsIndeterminate = true, Width = 260, Height = 3, Margin = new Thickness(0, 8, 0, 0) };

        var loadingCard = new Border
        {
            Padding = new Thickness(32, 24),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel
            {
                Spacing = 6,
                Children = { _loadingTitle, _loadingStatus, progressBar },
            },
        };
        ArcTokens.Bind(loadingCard, Border.BackgroundProperty, ArcDesignTokenKind.Surface);
        ArcTokens.Bind(loadingCard, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        _loadingOverlay = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(170, 10, 10, 12)),
            IsVisible = false,
            Child = loadingCard,
        };

        var mainGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(sidebar, 0);
        Grid.SetColumn(_mainContent, 1);
        mainGrid.Children.Add(sidebar);
        mainGrid.Children.Add(_mainContent);
        ArcTokens.Bind(_mainContent, Panel.BackgroundProperty, ArcDesignTokenKind.Surface);

        var root = new Grid();
        root.Children.Add(mainGrid);
        root.Children.Add(_loadingOverlay);
        Content = root;

        RefreshSdkIndicators();
        SwitchTab(HubTab.Projects);
    }

    public void ShowLoadingState(string title, string status)
    {
        _loadingTitle.Text = title;
        _loadingStatus.Text = status;
        _loadingOverlay.IsVisible = true;
    }

    public void HideLoadingState()
    {
        _loadingOverlay.IsVisible = false;
        _isOpening = false;
    }

    private (Border Root, TextBlock Label) CreateNavItem(string text, Geometry icon, Action onClick)
    {
        var glyph = new ArcGlyph { Data = icon, Size = 14, VerticalAlignment = VerticalAlignment.Center };
        ArcTokens.Bind(glyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        var label = new TextBlock { Text = text, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Margin = new Thickness(12, 0) };
        row.Children.Add(glyph);
        row.Children.Add(label);

        var root = new Border
        {
            Height = 32,
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(10, 1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Background = Brushes.Transparent,
            Child = row,
        };
        root.PointerEntered += (_, _) =>
        {
            if ((text == "Projects" && _activeTab != HubTab.Projects) || (text == "Settings" && _activeTab != HubTab.Settings))
            {
                ArcTokens.Bind(root, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
            }
        };
        root.PointerExited += (_, _) => UpdateNavStyles();
        root.PointerPressed += (_, e) =>
        {
            onClick();
            e.Handled = true;
        };
        return (root, label);
    }

    private void SwitchTab(HubTab tab)
    {
        _activeTab = tab;
        UpdateNavStyles();
        _mainContent.Children.Clear();

        if (tab == HubTab.Projects)
        {
            BuildProjectsView();
        }
        else
        {
            BuildSettingsView();
        }
    }

    private void UpdateNavStyles()
    {
        void StyleNav(Border root, TextBlock label, bool active)
        {
            label.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
            if (active)
            {
                root.Bind(Border.BackgroundProperty, this.GetResourceObservable("StudioSelectionBrush"));
                ArcTokens.Bind(label, TextBlock.ForegroundProperty, ArcDesignTokenKind.Foreground);
            }
            else
            {
                root.Background = Brushes.Transparent;
                ArcTokens.Bind(label, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
            }
        }

        StyleNav(_projectsNavRoot, _projectsNavLabel, _activeTab == HubTab.Projects);
        StyleNav(_settingsNavRoot, _settingsNavLabel, _activeTab == HubTab.Settings);
    }

    private void RefreshSdkIndicators()
    {
        var fmodOk = !string.IsNullOrEmpty(_engineSettings.ResolveFmodSdkPath());
        var nvttOk = !string.IsNullOrEmpty(_engineSettings.ResolveNvttSdkPath());
        _fmodDotLabel.Text = fmodOk ? "● FMOD SDK Ready" : "○ FMOD SDK Not Set";
        _nvttDotLabel.Text = nvttOk ? "● NVTT3 SDK Ready" : "○ NVTT3 SDK Not Set";
        ArcTokens.Bind(_fmodDotLabel, TextBlock.ForegroundProperty, fmodOk ? ArcDesignTokenKind.Success : ArcDesignTokenKind.TextMuted);
        ArcTokens.Bind(_nvttDotLabel, TextBlock.ForegroundProperty, nvttOk ? ArcDesignTokenKind.Success : ArcDesignTokenKind.TextMuted);
    }

    private void BuildProjectsView()
    {
        var title = new TextBlock { Text = "Projects", FontSize = 20, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };

        var search = new SearchField { Placeholder = "Filter projects...", Size = ControlSize.Small, Width = 200 };
        search.Text = _searchQuery;

        var openBtn = new ArcButton
        {
            Content = CreateIconLabel(ArcIcons.FolderOpen, "Open..."),
            Variant = ButtonVariant.Secondary,
            Size = ControlSize.Small,
        };
        openBtn.Click += async (_, _) =>
        {
            if (_isOpening)
            {
                return;
            }

            var path = await StudioDialogs.ShowOpenProjectDialogAsync(this);
            if (!string.IsNullOrWhiteSpace(path))
            {
                OpenProjectFromHub(path);
            }
        };

        var newBtn = new ArcButton
        {
            Content = CreateIconLabel(ArcIcons.Plus, "New Project"),
            Variant = ButtonVariant.Primary,
            Size = ControlSize.Small,
        };
        newBtn.Click += async (_, _) =>
        {
            if (_isOpening)
            {
                return;
            }

            var result = await StudioDialogs.ShowCreateProjectDialogAsync(this);
            if (result is { } created)
            {
                var projectDir = Path.Combine(created.ParentDirectory, created.ProjectName);
                _isOpening = true;
                ShowLoadingState($"Creating {created.ProjectName}...", "Scaffolding project files and preparing Studio workspace...");
                await Task.Yield();
                try
                {
                    _projectService.CreateProject(projectDir, created.ProjectName);
                    if (_projectService.CurrentProject != null)
                    {
                        GhostEngineSettings.RecordRecentProject(_projectService.CurrentProject);
                        var target = !string.IsNullOrWhiteSpace(_projectService.CurrentProject.ProjectFilePath)
                            ? _projectService.CurrentProject.ProjectFilePath
                            : projectDir;
                        ProjectReady?.Invoke(target);
                    }
                }
                catch (Exception ex)
                {
                    HideLoadingState();
                    _mainContent.Children.Clear();
                    BuildProjectsView();
                    ShowErrorBanner($"Failed to create project: {ex.Message}");
                }
            }
        };

        var rightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        rightActions.Children.Add(search);
        rightActions.Children.Add(openBtn);
        rightActions.Children.Add(newBtn);

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Margin = new Thickness(24, 20, 24, 16) };
        Grid.SetColumn(title, 0);
        Grid.SetColumn(rightActions, 1);
        headerGrid.Children.Add(title);
        headerGrid.Children.Add(rightActions);

        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerGrid };
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        var listHost = new StackPanel { Spacing = 4, Margin = new Thickness(20, 12, 20, 20) };
        var scroll = new ScrollViewer
        {
            Content = listHost,
            Height = 490,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };

        void PopulateList()
        {
            listHost.Children.Clear();
            var recents = GhostEngineSettings.LoadRecentProjects();
            var shown = 0;

            for (var i = 0; i < recents.Count; i++)
            {
                var entry = recents[i];
                if (!string.IsNullOrWhiteSpace(_searchQuery)
                    && !entry.Name.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase)
                    && !entry.Path.Contains(_searchQuery, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                shown++;
                listHost.Children.Add(CreateProjectRow(entry, PopulateList));
            }

            if (shown == 0)
            {
                var empty = new StackPanel
                {
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(24, 110, 24, 24),
                };
                var glyph = new ArcGlyph { Data = ArcIcons.Layers, Size = 28, HorizontalAlignment = HorizontalAlignment.Center };
                ArcTokens.Bind(glyph, ArcGlyph.ForegroundProperty, ArcDesignTokenKind.TextMuted);
                var heading = new TextBlock
                {
                    Text = recents.Count == 0 ? "No Recent Projects" : "No Matching Projects",
                    FontSize = 14,
                    FontWeight = FontWeight.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                var hint = new TextBlock
                {
                    Text = recents.Count == 0
                        ? "Create a new GhostEngine project or open an existing .ghostproj file."
                        : $"No projects match \"{_searchQuery}\".",
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                ArcTokens.Bind(hint, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
                empty.Children.Add(glyph);
                empty.Children.Add(heading);
                empty.Children.Add(hint);
                listHost.Children.Add(empty);
            }
        }

        search.TextChanged += (_, _) =>
        {
            _searchQuery = search.Text?.Trim() ?? string.Empty;
            PopulateList();
        };

        PopulateList();
        _mainContent.Children.Add(headerBorder);
        _mainContent.Children.Add(scroll);
    }

    private Control CreateProjectRow(RecentProjectEntry entry, Action refresh)
    {
        var exists = File.Exists(entry.Path) || Directory.Exists(entry.Path);
        var monogram = string.IsNullOrWhiteSpace(entry.Name) ? "G" : entry.Name[..1].ToUpperInvariant();

        var avatar = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = monogram,
                FontSize = 15,
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        avatar.Bind(Border.BackgroundProperty, this.GetResourceObservable(exists ? "StudioSelectionBrush" : "StudioControlBrush"));

        var nameText = new TextBlock { Text = entry.Name, FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        if (!exists)
        {
            ArcTokens.Bind(nameText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);
        }

        var pathText = new TextBlock
        {
            Text = entry.Path,
            FontSize = 11,
            FontFamily = new FontFamily("JetBrainsMono NFM, Consolas, Monospace"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ArcTokens.Bind(pathText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextMuted);

        var nameLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        nameLine.Children.Add(nameText);

        if (!exists)
        {
            var missingBadge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "Missing", FontSize = 10, FontWeight = FontWeight.SemiBold },
            };
            ArcTokens.Bind(missingBadge, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
            ArcTokens.Bind((TextBlock)missingBadge.Child, TextBlock.ForegroundProperty, ArcDesignTokenKind.Warning);
            nameLine.Children.Add(missingBadge);
        }

        var infoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(nameLine);
        infoStack.Children.Add(pathText);

        var metaText = new TextBlock
        {
            Text = $"{entry.EngineVersion}  •  {FormatRelativeTime(entry.LastOpenedUtc)}",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ArcTokens.Bind(metaText, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);

        var revealBtn = new ArcButton
        {
            Content = new ArcGlyph { Data = ArcIcons.ExternalLink, Size = 12 },
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            IsVisible = exists,
        };
        ToolTip.SetTip(revealBtn, "Reveal in File Explorer");
        revealBtn.Click += (_, _) =>
        {
            var dir = File.Exists(entry.Path) ? Path.GetDirectoryName(entry.Path) : entry.Path;
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            }
        };

        var removeBtn = new ArcButton
        {
            Content = new ArcGlyph { Data = ArcIcons.X, Size = 12 },
            Variant = ButtonVariant.Ghost,
            Size = ControlSize.Small,
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
        };
        ToolTip.SetTip(removeBtn, "Remove from recent list");
        removeBtn.Click += (_, _) =>
        {
            GhostEngineSettings.RemoveRecentProject(entry.Path);
            refresh();
        };

        var rightRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        rightRow.Children.Add(metaText);
        rightRow.Children.Add(revealBtn);
        rightRow.Children.Add(removeBtn);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
        Grid.SetColumn(avatar, 0);
        Grid.SetColumn(infoStack, 1);
        Grid.SetColumn(rightRow, 2);
        grid.Children.Add(avatar);
        grid.Children.Add(infoStack);
        grid.Children.Add(rightRow);

        var card = new Border
        {
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Transparent,
            Background = Brushes.Transparent,
            Cursor = exists ? new Cursor(StandardCursorType.Hand) : new Cursor(StandardCursorType.Arrow),
            Child = grid,
        };

        card.PointerEntered += (_, _) =>
        {
            ArcTokens.Bind(card, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceRaised);
            ArcTokens.Bind(card, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);
        };
        card.PointerExited += (_, _) =>
        {
            card.Background = Brushes.Transparent;
            card.BorderBrush = Brushes.Transparent;
        };
        card.PointerPressed += (_, e) =>
        {
            if (exists && !_isOpening && e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
            {
                OpenProjectFromHub(entry.Path);
                e.Handled = true;
            }
        };

        return card;
    }

    private void BuildSettingsView()
    {
        var title = new TextBlock { Text = "Settings", FontSize = 20, FontWeight = FontWeight.SemiBold };
        var subtitle = new TextBlock { Text = "Machine-wide preferences stored in %LOCALAPPDATA%\\GhostEngine\\settings.json.", FontSize = 11.5 };
        ArcTokens.Bind(subtitle, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        var headerStack = new StackPanel { Spacing = 2, Margin = new Thickness(24, 20, 24, 16) };
        headerStack.Children.Add(title);
        headerStack.Children.Add(subtitle);
        var headerBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = headerStack };
        ArcTokens.Bind(headerBorder, Border.BorderBrushProperty, ArcDesignTokenKind.BorderSubtle);

        var body = new StackPanel { Spacing = 14, Margin = new Thickness(24, 20, 24, 20) };

        // Theme selector
        var themeSelect = new Select
        {
            Size = ControlSize.Small,
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left,
            ItemsSource = new[] { "System", "Light", "Dark" },
            SelectedItem = string.IsNullOrWhiteSpace(_engineSettings.ThemePreference) ? "System" : _engineSettings.ThemePreference,
        };
        themeSelect.SelectionChanged += (_, _) =>
        {
            if (themeSelect.SelectedItem is string pref)
            {
                _engineSettings.ThemePreference = pref;
                _engineSettings.Save();
                ApplyThemePreference(pref);
            }
        };
        body.Children.Add(CreateSettingsBlock("Appearance", "Choose Light, Dark, or follow the operating system theme.", themeSelect));

        // FMOD SDK
        body.Children.Add(CreateSdkBlock("FMOD Engine SDK", "Optional audio backend SDK folder (containing api/core/lib/x64/fmod.dll).", () => _engineSettings.ResolveFmodSdkPath(), () => _engineSettings.FmodSdkPath, picked =>
        {
            _engineSettings.FmodSdkPath = picked;
            _engineSettings.Save();
            RefreshSdkIndicators();
            SwitchTab(HubTab.Settings);
        }));

        // NVTT SDK
        body.Children.Add(CreateSdkBlock("NVIDIA Texture Tools 3 SDK", "Optional GPU texture compressor SDK folder (containing nvtt*.dll).", () => _engineSettings.ResolveNvttSdkPath(), () => _engineSettings.NvttSdkPath, picked =>
        {
            _engineSettings.NvttSdkPath = picked;
            _engineSettings.Save();
            RefreshSdkIndicators();
            SwitchTab(HubTab.Settings);
        }));

        _mainContent.Children.Add(headerBorder);
        _mainContent.Children.Add(body);
    }

    private Control CreateSettingsBlock(string title, string desc, Control editor)
    {
        var t = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold };
        var d = new TextBlock { Text = desc, FontSize = 11.5 };
        ArcTokens.Bind(d, TextBlock.ForegroundProperty, ArcDesignTokenKind.TextSecondary);
        return new StackPanel { Spacing = 6, Children = { t, d, editor } };
    }

    private Control CreateSdkBlock(string title, string desc, Func<string?> resolvePath, Func<string> getConfigured, Action<string> onPicked)
    {
        var resolved = resolvePath();
        var pathInput = new Input
        {
            IsLabelVisible = false,
            IsReadOnly = true,
            Text = resolved ?? string.Empty,
            Placeholder = "Not configured",
            Size = ControlSize.Small,
        };
        var browseBtn = new ArcButton { Content = "Locate...", Variant = ButtonVariant.Secondary, Size = ControlSize.Small };
        browseBtn.Click += async (_, _) =>
        {
            var picked = await StudioDialogs.ShowPickFolderDialogAsync(this, $"Select {title} Folder", getConfigured());
            if (!string.IsNullOrWhiteSpace(picked))
            {
                onPicked(picked);
            }
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(pathInput, 0);
        Grid.SetColumn(browseBtn, 1);
        row.Children.Add(pathInput);
        row.Children.Add(browseBtn);
        return CreateSettingsBlock(title, desc, row);
    }

    private async void OpenProjectFromHub(string path)
    {
        if (_isOpening)
        {
            return;
        }

        _isOpening = true;
        var projectName = Path.GetFileNameWithoutExtension(path);
        ShowLoadingState($"Opening {projectName}...", "Loading project configuration and preparing workspace...");
        await Task.Yield();
        try
        {
            _projectService.OpenProject(path);
            if (_projectService.CurrentProject != null)
            {
                GhostEngineSettings.RecordRecentProject(_projectService.CurrentProject);
            }

            ProjectReady?.Invoke(path);
        }
        catch (Exception ex)
        {
            HideLoadingState();
            ShowErrorBanner($"Failed to open project: {ex.Message}");
        }
    }

    private void ShowErrorBanner(string message)
    {
        var banner = new Border
        {
            Margin = new Thickness(24, 12, 24, 0),
            Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = new TextBlock { Text = message, FontSize = 12, TextWrapping = TextWrapping.Wrap },
        };
        ArcTokens.Bind(banner, Border.BackgroundProperty, ArcDesignTokenKind.SurfaceMuted);
        ArcTokens.Bind(banner, Border.BorderBrushProperty, ArcDesignTokenKind.Danger);
        ArcTokens.Bind((TextBlock)banner.Child, TextBlock.ForegroundProperty, ArcDesignTokenKind.Danger);
        _mainContent.Children.Insert(1, banner);
    }

    internal static void ApplyThemePreference(string? pref)
    {
        var appearance = pref?.ToLowerInvariant() switch
        {
            "dark" => ArcAppearance.Dark,
            "light" => ArcAppearance.Light,
            _ => ArcAppearance.System,
        };
        ArcTheme.Apply(t => t.Appearance(appearance));
        if (Application.Current != null)
        {
            Application.Current.RequestedThemeVariant = appearance switch
            {
                ArcAppearance.Dark => ThemeVariant.Dark,
                ArcAppearance.Light => ThemeVariant.Light,
                _ => ThemeVariant.Default,
            };
        }
    }

    private static Control CreateIconLabel(Geometry icon, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new ArcGlyph { Data = icon, Size = 13, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private static string FormatRelativeTime(DateTime utc)
    {
        if (utc == DateTime.MinValue)
        {
            return "—";
        }

        var delta = DateTime.UtcNow - utc;
        if (delta.TotalMinutes < 1) return "Just now";
        if (delta.TotalHours < 1) return $"{(int)delta.TotalMinutes}m ago";
        if (delta.TotalDays < 1) return $"{(int)delta.TotalHours}h ago";
        if (delta.TotalDays < 30) return $"{(int)delta.TotalDays}d ago";
        return utc.ToLocalTime().ToString("yyyy-MM-dd");
    }
}
