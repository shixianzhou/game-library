using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GameLibrary.Controls;
using GameLibrary.Models;
using GameLibrary.Services;

namespace GameLibrary;

public partial class MainWindow : Window
{
    private readonly LibraryStore _store = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private readonly DispatcherTimer _accentTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Dictionary<Process, PlaySession> _playSessions = new();
    private readonly Dictionary<Process, Guid> _serverSessions = new();
    private readonly object _playSessionGate = new();

    private sealed record PlaySession(Guid GameId, DateTime StartedAt);

    private enum AppTab { Games, Favorites, Stats }

    /// <summary>统计记录的保留上限，避免长期游玩后配置无限膨胀。</summary>
    private const int MaxPlayRecords = 2000;

    private LibraryData _data = new();
    private GameEntry? _featured;
    private List<GameEntry> _orderedGames = new();
    private Color _accent = ColorExtractor.DefaultAccent;
    private string? _accentPendingPath;
    private bool _loaded;
    private bool _closing;
    private AppTab _currentTab = AppTab.Games;
    private bool _showFavorites => _currentTab == AppTab.Favorites;
    private bool _autoMinimizedForPlay;
    private WindowState _stateBeforeAutoMinimize = WindowState.Normal;

    private string? _loadWarning;
    private double _windowedWidth;
    private double _windowedHeight;
    private double _windowedLeft;
    private double _windowedTop;
    private WindowState _lastWindowState = WindowState.Normal;
    private bool _fullscreen;
    private double _restoreLeft, _restoreTop, _restoreWidth, _restoreHeight;
    private bool _applyingWindowedSize;

    /// <summary>背景模糊图代号：异步算完后只应用最新一次。</summary>
    private int _backdropVersion;
    private string? _backdropPath;
    /// <summary>当前背景对应的来源键（封面路径或预设封面的 gameId），避免同一来源重复渲染。</summary>
    private string? _backdropSourceKey;

    /// <summary>页面左右留白，随窗口宽度等比缩放。</summary>
    private double _pagePadding = -1;

    /// <summary>当前搜索词（已 Trim），为空表示不过滤。</summary>
    private string _searchText = string.Empty;

    /// <summary>卡片网格 / 列表两种浏览方式。</summary>
    private bool _listView;

    private enum SortMode { Recent, Name, Added }

    private enum FilterMode { All, Installed, Favorites }

    private SortMode _sortMode = SortMode.Recent;
    private FilterMode _filterMode = FilterMode.All;

    public MainWindow()
    {
        InitializeComponent();
        UpdateSearchChrome();
        UpdateFilterMenu();
        _toastTimer.Tick += OnToastTick;
        _accentTimer.Tick += OnAccentTimerTick;
        SizeChanged += OnWindowSizeChanged;
        LocationChanged += OnWindowLocationChanged;
        Activated += (_, _) => UpdateFullscreenTopmost();
        Deactivated += (_, _) => UpdateFullscreenTopmost();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => SetTaskbarVisible(true);

        var work = SystemParameters.WorkArea;
        var comfortableWidth = Math.Min(1380, Math.Max(MinWidth, work.Width - 40));
        Width = comfortableWidth;
        var preferredHeight = Math.Min(960, Math.Max(MinHeight, work.Height - 6));
        Height = preferredHeight;

        _data = _store.Load(out _loadWarning);
        if (_data.Window.Width >= MinWidth && _data.Window.Height >= MinHeight)
        {
            // 记住用户上次调的窗口尺寸：只要放得进当前工作区就直接用，
            // 不再抬回“舒适尺寸”，只做防止跑出屏幕的上限收敛。
            var maxWidth = Math.Max(MinWidth, work.Width - 20);
            var maxHeight = Math.Max(MinHeight, work.Height - 20);
            Width = Math.Clamp(_data.Window.Width, MinWidth, maxWidth);
            Height = Math.Clamp(_data.Window.Height, MinHeight, maxHeight);
        }
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _windowedWidth = Width;
        _windowedHeight = Height;
    }

    public IReadOnlyList<GameEntry> CurrentGames => _data.Games;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource?)PresentationSource.FromVisual(this);
        source?.AddHook(WindowProc);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;

        // 记下首次显示时的窗口化基准（位置 + 尺寸），供进入假全屏 / 系统 Snap 后精确还原。
        _windowedLeft = Left;
        _windowedTop = Top;
        if (ActualWidth >= MinWidth) _windowedWidth = ActualWidth;
        if (ActualHeight >= MinHeight) _windowedHeight = ActualHeight;

        FrostedPanel.ClipContent(DetailContentRoot, 15);

        if (_data.Window.Maximized) Dispatcher.BeginInvoke(new Action(EnterFullscreen), DispatcherPriority.Loaded);
        _lastWindowState = WindowState;
        UpdateMaximizeGlyph();
        UpdatePagePadding();
        RefreshAll();
        ApplyBackgroundSettings(applyAccentNow: true);

        if (!string.IsNullOrWhiteSpace(_loadWarning))
            ShowToast(_loadWarning, true);
    }

    // =====================================================================
    // 数据刷新
    // =====================================================================

    private void RefreshAll()
    {
        _featured = ResolveFeatured();
        RefreshCards();
        RefreshDetail();
        // 数据变更（增删/编辑/导入/收藏）可能改变固定目标或其封面，统一重算背景；
        // 来源没变时会被 sourceKey 去重挡掉，无额外开销。
        UpdateBackdrop();
    }

    private GameEntry? ResolveFeatured()
    {
        if (_featured != null)
        {
            var current = _data.Games.FirstOrDefault(g => g.Id == _featured.Id);
            if (current != null) return current;
        }

        // 启动后默认选中游戏列表里的第一张卡片（按最近启动，其次添加时间）。
        return _data.Games
            .OrderByDescending(g => g.LastPlayedAt ?? DateTimeOffset.MinValue)
            .ThenBy(g => g.AddedAt)
            .FirstOrDefault();
    }

    private static List<FrameworkElement> BuildTagPills(GameEntry game)
    {
        var pills = new List<FrameworkElement>();
        foreach (var tag in game.Tags)
        {
            var text = new TextBlock
            {
                Text = tag.Text,
                FontSize = 10.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xCD, 0xBE)),
            };

            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF)),
                BorderBrush = tag.IsHighlight
                    ? (Application.Current.TryFindResource("AppAccentBrush") as Brush
                       ?? new SolidColorBrush(Color.FromRgb(0x80, 0xA9, 0x4E)))
                    : new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
                Child = text,
            };

            pills.Add(border);
        }
        return pills;
    }

    /// <summary>当前被固定为背景的游戏 Id（不存在或未固定时为 null）。</summary>
    private Guid? PinnedBackdropId => _data.Settings.Background.PinnedBackdropGameId;

    private void RefreshCards()
    {
        // 固定目标若已不在库中，清除固定，避免图钉角标和背景停留在失效游戏上。
        var pinnedId = PinnedBackdropId;
        if (pinnedId.HasValue && _data.Games.All(g => g.Id != pinnedId.Value))
            _data.Settings.Background.PinnedBackdropGameId = null;

        var canPin = _data.Settings.Background.BlurredBackdrop;
        var pinId = PinnedBackdropId;
        GamesPanel.Children.Clear();
        ListPanel.Children.Clear();
        var searching = _searchText.Length > 0;
        var baseGames = _showFavorites
            ? _data.Games.Where(g => g.Favorite).ToList()
            : _data.Games;

        var filtered = baseGames.Where(g => !searching || MatchesSearch(g, _searchText));
        filtered = _filterMode switch
        {
            FilterMode.Installed => filtered.Where(g => LaunchReadiness.TryCheck(g, out _)),
            FilterMode.Favorites => filtered.Where(g => g.Favorite),
            _ => filtered,
        };

        var ordered = (_sortMode switch
        {
            SortMode.Name => filtered
                .OrderBy(g => g.Name, StringComparer.CurrentCulture),
            SortMode.Added => filtered
                .OrderByDescending(g => g.AddedAt),
            _ => filtered
                .OrderByDescending(g => g.LastPlayedAt ?? DateTimeOffset.MinValue)
                .ThenByDescending(g => g.AddedAt),
        }).ToList();
        _orderedGames = ordered;

        // 过滤后选中的游戏可能已不在列表里：自动改选第一张，避免右侧详情显示看不见的游戏。
        var selectionChanged = false;
        if (ordered.Count == 0)
        {
            if (_featured != null)
            {
                _featured = null;
                selectionChanged = true;
            }
        }
        else if (_featured == null || ordered.All(g => g.Id != _featured.Id))
        {
            _featured = ordered[0];
            selectionChanged = true;
        }

        foreach (var game in ordered)
        {
            var selected = _featured != null && _featured.Id == game.Id;
            var pinned = pinId.HasValue && pinId.Value == game.Id;
            if (_listView)
            {
                var row = new GameListRow
                {
                    Game = game, IsSelected = selected, IsFavorite = game.Favorite,
                    IsPinned = pinned, CanPinBackdrop = canPin,
                    Margin = new Thickness(0, 0, 0, 8),
                };
                WireRow(row);
                ListPanel.Children.Add(row);
            }
            else
            {
                var card = new GameCard
                {
                    Game = game, IsSelected = selected, IsFavorite = game.Favorite,
                    IsPinned = pinned, CanPinBackdrop = canPin,
                };
                WireCard(card);
                GamesPanel.Children.Add(card);
            }
        }

        var hasGames = ordered.Count > 0;
        GamesScroll.Visibility = hasGames && !_listView ? Visibility.Visible : Visibility.Collapsed;
        ListScroll.Visibility = hasGames && _listView ? Visibility.Visible : Visibility.Collapsed;
        EmptyPanel.Visibility = hasGames ? Visibility.Collapsed : Visibility.Visible;
        if (!hasGames)
        {
            var noMatch = searching && baseGames.Count > 0;
            if (noMatch)
            {
                EmptyIcon.Text = "\uE721";
                EmptyTitle.Text = "没有找到匹配的游戏";
                EmptyDesc.Text = $"没有与「{_searchText}」匹配的游戏，换个关键词试试。";
                EmptyAddButton.Visibility = Visibility.Collapsed;
            }
            else if (!searching && _filterMode != FilterMode.All)
            {
                EmptyIcon.Text = "\uE71C";
                EmptyTitle.Text = "没有符合筛选的游戏";
                EmptyDesc.Text = "换个筛选条件试试。";
                EmptyAddButton.Visibility = Visibility.Collapsed;
            }
            else if (_showFavorites)
            {
                EmptyIcon.Text = "\uE00B";
                EmptyTitle.Text = "收藏里还没有游戏";
                EmptyDesc.Text = "在右侧详情面板点爱心，把常玩的游戏收进收藏。";
                EmptyAddButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                EmptyIcon.Text = "\uE710";
                EmptyTitle.Text = "游戏库还是空的";
                EmptyDesc.Text = "先添加第一款游戏，之后所有启动都在一个地方。";
                EmptyAddButton.Visibility = Visibility.Visible;
            }
        }

        if (selectionChanged) RefreshDetail();
    }

    /// <summary>搜索匹配：只比对游戏名称和重点标签。</summary>
    private static bool MatchesSearch(GameEntry game, string query)
    {
        const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
        return game.Name.Contains(query, cmp) || game.Highlight.Contains(query, cmp);
    }

    private void SelectGame(GameEntry game)
    {
        _featured = game;
        foreach (var card in GamesPanel.Children.OfType<GameCard>())
        {
            card.IsSelected = card.Game?.Id == game.Id;
        }
        foreach (var row in ListPanel.Children.OfType<GameListRow>())
        {
            row.IsSelected = row.Game?.Id == game.Id;
        }
        RefreshDetail();
        ScheduleAccentRefresh();
        UpdateBackdrop();
    }

    /// <summary>方向键在网格/列表里移动选中项；焦点在顶栏 tab 上时左右键切换“游戏 / 收藏”。</summary>
    private bool TryHandleArrowKey(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return false;
        if (Keyboard.FocusedElement is TextBoxBase) return false;
        if (_orderedGames.Count == 0) return false;

        var index = _featured == null ? -1 : _orderedGames.FindIndex(g => g.Id == _featured.Id);
        var focus = Keyboard.FocusedElement as DependencyObject;

        if (e.Key is Key.Left or Key.Right && focus != null)
        {
            if (IsInside(focus, BrandTabs))
            {
                var delta = e.Key == Key.Right ? 1 : -1;
                var next = ((int)_currentTab + delta + 3) % 3;
                SetTab((AppTab)next);
                e.Handled = true;
                return true;
            }
        }

        var columns = _listView ? 1 : Math.Max(1, GamesPanel.LastColumnCount);
        var target = e.Key switch
        {
            Key.Left => index - 1,
            Key.Right => index + 1,
            Key.Up => index - columns,
            Key.Down => index + columns,
            _ => -2,
        };
        if (target == -2) return false;

        if (index < 0)
        {
            SelectGame(_orderedGames[0]);
            e.Handled = true;
            return true;
        }

        target = Math.Clamp(target, 0, _orderedGames.Count - 1);
        if (target != index) SelectGame(_orderedGames[target]);
        e.Handled = true;
        return true;
    }

    private static bool IsInside(DependencyObject element, DependencyObject ancestor)
    {
        for (DependencyObject? current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }
        return false;
    }

    private void ClearSelection()
    {
        if (_featured == null) return;
        _featured = null;
        foreach (var card in GamesPanel.Children.OfType<GameCard>()) card.IsSelected = false;
        foreach (var row in ListPanel.Children.OfType<GameListRow>()) row.IsSelected = false;
        RefreshDetail();
        UpdateBackdrop();
    }

    private void WireCard(GameCard card)
    {
        card.Selected += (_, args) => SelectGame(args.Game);
        card.LaunchRequested += (_, args) => LaunchGame(args.Game, false);
        card.LaunchServerRequested += (_, args) => LaunchGame(args.Game, true);
        card.EditRequested += (_, args) => EditGame(args.Game, this);
        card.DeleteRequested += (_, args) => DeleteGame(args.Game, this);
        card.OpenFolderRequested += (_, args) => OpenGameFolder(args.Game);
    }

    private void WireRow(GameListRow row)
    {
        row.Selected += (_, args) => SelectGame(args.Game);
        row.LaunchRequested += (_, args) => LaunchGame(args.Game, false);
        row.LaunchServerRequested += (_, args) => LaunchGame(args.Game, true);
        row.EditRequested += (_, args) => EditGame(args.Game, this);
        row.DeleteRequested += (_, args) => DeleteGame(args.Game, this);
        row.OpenFolderRequested += (_, args) => OpenGameFolder(args.Game);
    }

    /// <summary>
    /// 固定 / 取消固定某游戏的背景（入口：详情面板顶部图钉按钮）。
    /// 全局唯一：再固定别的游戏会自动改锁到新游戏。只影响背景，主色继续跟随当前选中游戏。
    /// </summary>
    private void TogglePinnedBackdrop(GameEntry game)
    {
        if (!_data.Settings.Background.BlurredBackdrop) return;

        var pinned = PinnedBackdropId;
        var nowPinned = pinned.HasValue && pinned.Value == game.Id;
        _data.Settings.Background.PinnedBackdropGameId = nowPinned ? null : game.Id;

        SaveLibrary();
        RefreshCards();
        RefreshDetail();
        UpdateBackdrop();
        ShowToast(nowPinned ? "已取消固定背景" : $"已固定「{game.Name}」的背景");
    }

    /// <summary>详情面板顶部图钉按钮：固定/取消当前游戏的背景。</summary>
    private void OnPinBackdropClick(object sender, RoutedEventArgs e)
    {
        if (_featured == null) return;
        if (!_data.Settings.Background.BlurredBackdrop)
        {
            ShowToast("请先开启「模糊封面背景」，再固定背景");
            return;
        }
        TogglePinnedBackdrop(_featured);
    }

    /// <summary>网格 / 列表视图切换。</summary>
    private void OnViewToggleClick(object sender, RoutedEventArgs e)
    {
        _listView = !_listView;
        ViewToggleGlyph.Text = _listView ? "\uE8FD" : "\uE8A9";
        ViewToggleButton.ToolTip = _listView ? "切换为网格视图" : "切换为列表视图";
        RefreshCards();
    }

    /// <summary>把选中的游戏填进右侧详情面板。</summary>
    private void RefreshDetail()
    {
        var game = _featured;
        var hasSelection = game != null;

        DetailContentPanel.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        DetailActionsPanel.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        DetailEmptyPanel.Visibility = hasSelection ? Visibility.Collapsed : Visibility.Visible;

        if (!hasSelection)
        {
            PinBackdropGlyph.Fill = Brushes.Transparent;
            PinBackdropGlyph.Stroke = (Brush)FindResource("MutedBrush");
            PinBackdropButton.IsEnabled = false;
            PinBackdropButton.ToolTip = "固定背景";
            DetailEmptyText.Text = _data.Games.Count == 0
                ? "游戏库还是空的，先添加一款游戏。"
                : _showFavorites && _data.Games.All(g => !g.Favorite)
                    ? "收藏里还没有游戏，点星标把游戏收进来。"
                    : "从左侧选择一款游戏。";
            return;
        }

        DetailArtwork.GameName = game!.Name;
        DetailArtwork.SeedText = game.Id.ToString();
        DetailArtwork.ImagePath = game.CoverPathResolved;

        DetailEyebrow.Text = game.LastPlayedAt.HasValue
            ? "最近游玩 · " + game.LastPlayedLabel
            : "游戏 · 尚未开始";
        DetailTitle.Text = game.Name;
        DetailTags.ItemsSource = BuildTagPills(game);
        DetailDescription.Text = game.DescriptionText;
        DetailLastStarted.Text = game.LastPlayedAt.HasValue ? game.LastPlayedLabel : "尚未启动";
        DetailPlayTime.Text = game.HasPlayTime ? game.PlayTimeDuration : "尚未开始";
        DetailPath.Text = string.IsNullOrWhiteSpace(game.PrimaryDirectory) ? "未设置" : game.PrimaryDirectory;
        DetailPath.ToolTip = game.PrimaryDirectory;

        DetailServerButton.Visibility = game.IsSeparated ? Visibility.Visible : Visibility.Collapsed;
        DetailFolderButton.IsEnabled = Directory.Exists(game.PrimaryDirectory);

        FavoriteHeart.Fill = game.Favorite ? (Brush)FindResource("AppAccentBrush") : Brushes.Transparent;
        FavoriteHeart.Stroke = game.Favorite
            ? (Brush)FindResource("AppAccentBrush")
            : (Brush)FindResource("MutedBrush");
        FavoriteButton.ToolTip = game.Favorite ? "取消收藏" : "收藏";

        // 固定按钮：已固定填实心主色、未固定空心灰（与收藏爱心同款切换）。
        // 关模糊时按钮仍可点击，由 OnPinBackdropClick 弹 Toast 说明原因（禁用态反而没有反馈）。
        var pinId = PinnedBackdropId;
        var isPinned = pinId.HasValue && pinId.Value == game.Id;
        PinBackdropGlyph.Fill = isPinned ? (Brush)FindResource("AppAccentBrush") : Brushes.Transparent;
        PinBackdropGlyph.Stroke = isPinned
            ? (Brush)FindResource("AppAccentBrush")
            : (Brush)FindResource("MutedBrush");
        PinBackdropButton.IsEnabled = true;
        PinBackdropButton.ToolTip = isPinned ? "取消固定背景" : "固定背景";
    }

    private void SetTab(AppTab tab)
    {
        _currentTab = tab;
        var favorites = tab == AppTab.Favorites;
        var stats = tab == AppTab.Stats;

        // 下划线始终占位（只切透明度），保证三个标签结构高度一致、文字基线对齐。
        TabGamesUnderline.Opacity = tab == AppTab.Games ? 1 : 0;
        TabFavoritesUnderline.Opacity = favorites ? 1 : 0;
        TabStatsUnderline.Opacity = stats ? 1 : 0;
        TabGamesText.Foreground = tab == AppTab.Games
            ? (Brush)FindResource("TextBrush") : (Brush)FindResource("MutedBrush");
        TabFavoritesText.Foreground = favorites
            ? (Brush)FindResource("TextBrush") : (Brush)FindResource("MutedBrush");
        TabStatsText.Foreground = stats
            ? (Brush)FindResource("TextBrush") : (Brush)FindResource("MutedBrush");
        TabGamesText.FontWeight = tab == AppTab.Games ? FontWeights.Bold : FontWeights.Normal;
        TabFavoritesText.FontWeight = favorites ? FontWeights.Bold : FontWeights.Normal;
        TabStatsText.FontWeight = stats ? FontWeights.Bold : FontWeights.Normal;

        StatsView.Visibility = stats ? Visibility.Visible : Visibility.Collapsed;
        if (stats)
        {
            // 统计页独占左侧内容区，隐藏搜索行与列表，避免底下卡片透过玻璃卡片显示。
            SearchRow.Visibility = Visibility.Collapsed;
            GamesScroll.Visibility = Visibility.Collapsed;
            ListScroll.Visibility = Visibility.Collapsed;
            EmptyPanel.Visibility = Visibility.Collapsed;
            FilterMenu.Visibility = Visibility.Collapsed;
            RefreshStats();
        }
        else
        {
            SearchRow.Visibility = Visibility.Visible;
            RefreshCards();
            RefreshDetail();
        }
    }

    /// <summary>统计页随会话结算与切页刷新。</summary>
    private void RefreshStats()
    {
        if (!_loaded) return;
        StatsView.Refresh(_data);
    }

    private void OnTabGamesClick(object sender, RoutedEventArgs e) => SetTab(AppTab.Games);
    private void OnTabFavoritesClick(object sender, RoutedEventArgs e) => SetTab(AppTab.Favorites);
    private void OnTabStatsClick(object sender, RoutedEventArgs e) => SetTab(AppTab.Stats);

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (_featured == null) return;
        var name = _featured.Name;
        _featured.Favorite = !_featured.Favorite;
        var favorited = _featured.Favorite;
        SaveLibrary();
        RefreshCards();
        RefreshDetail();
        ShowToast(favorited ? $"已收藏「{name}」" : $"已取消收藏「{name}」");
    }

    private void OnDetailCollapseClick(object sender, RoutedEventArgs e)
    {
        DetailColumn.Width = new GridLength(0);
        DetailPanel.Visibility = Visibility.Collapsed;
        DetailReopenButton.Visibility = Visibility.Visible;
    }

    private void OnDetailReopenClick(object sender, RoutedEventArgs e)
    {
        DetailColumn.Width = new GridLength(320);
        DetailPanel.Visibility = Visibility.Visible;
        DetailReopenButton.Visibility = Visibility.Collapsed;
    }

    private void OnFilterSortClick(object sender, RoutedEventArgs e)
    {
        UpdateFilterMenu();
        FilterMenu.Visibility = FilterMenu.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void OnSortRecentClick(object sender, RoutedEventArgs e) => SetSort(SortMode.Recent);

    private void OnSortNameClick(object sender, RoutedEventArgs e) => SetSort(SortMode.Name);

    private void OnSortAddedClick(object sender, RoutedEventArgs e) => SetSort(SortMode.Added);

    private void OnFilterAllClick(object sender, RoutedEventArgs e) => SetFilter(FilterMode.All);

    private void OnFilterInstalledClick(object sender, RoutedEventArgs e) => SetFilter(FilterMode.Installed);

    private void OnFilterFavClick(object sender, RoutedEventArgs e) => SetFilter(FilterMode.Favorites);

    private void SetSort(SortMode mode)
    {
        _sortMode = mode;
        FilterMenu.Visibility = Visibility.Collapsed;
        UpdateFilterMenu();
        RefreshCards();
    }

    private void SetFilter(FilterMode mode)
    {
        _filterMode = mode;
        FilterMenu.Visibility = Visibility.Collapsed;
        UpdateFilterMenu();
        RefreshCards();
    }

    private void UpdateFilterMenu()
    {
        SortRecentCheck.Visibility = _sortMode == SortMode.Recent ? Visibility.Visible : Visibility.Collapsed;
        SortNameCheck.Visibility = _sortMode == SortMode.Name ? Visibility.Visible : Visibility.Collapsed;
        SortAddedCheck.Visibility = _sortMode == SortMode.Added ? Visibility.Visible : Visibility.Collapsed;
        FilterAllCheck.Visibility = _filterMode == FilterMode.All ? Visibility.Visible : Visibility.Collapsed;
        FilterInstalledCheck.Visibility = _filterMode == FilterMode.Installed ? Visibility.Visible : Visibility.Collapsed;
        FilterFavCheck.Visibility = _filterMode == FilterMode.Favorites ? Visibility.Visible : Visibility.Collapsed;
    }

    // =====================================================================
    // 搜索
    // =====================================================================

    private void OnSearchGotFocus(object sender, RoutedEventArgs e) => SetSearchFocus(true);

    private void OnSearchLostFocus(object sender, RoutedEventArgs e) => SetSearchFocus(false);

    private void SetSearchFocus(bool focused)
    {
        if (SearchFrame == null) return;
        if (focused)
        {
            var accent = _accent;
            SearchFrame.BorderBrush = new SolidColorBrush(Color.FromArgb(0xD6, accent.R, accent.G, accent.B));
            SearchFrame.Effect = new DropShadowEffect
            {
                Color = accent,
                BlurRadius = 10,
                ShadowDepth = 0,
                Opacity = 0.55
            };
        }
        else
        {
            SearchFrame.BorderBrush = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
            SearchFrame.Effect = null;
        }
    }

    /// <summary>点击搜索框以外的地方时让搜索框失焦。</summary>
    private void OnRootPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SearchBox.IsKeyboardFocused && !SearchHost.IsMouseOver) Keyboard.ClearFocus();
        if (FilterMenu.Visibility == Visibility.Visible
            && !FilterMenu.IsMouseOver
            && !FilterSortButton.IsMouseOver)
        {
            FilterMenu.Visibility = Visibility.Collapsed;
        }
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        _searchText = SearchBox.Text.Trim();
        UpdateSearchChrome();
        if (!_loaded) return;
        RefreshCards();
        GamesScroll.ScrollToTop();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ClearSearch();
            e.Handled = true;
        }
    }

    private void OnSearchClearClick(object sender, RoutedEventArgs e) => ClearSearch();

    private void ClearSearch()
    {
        SearchBox.Text = string.Empty;
        Keyboard.ClearFocus();
    }

    private void UpdateSearchChrome()
    {
        var empty = SearchBox.Text.Length == 0;
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchClearButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    // =====================================================================
    // 启动 / 增删改
    // =====================================================================

    private void LaunchGame(GameEntry game, bool server)
    {
        if (IsGameRunning(game, server) && !ConfirmDuplicateLaunch(game, server)) return;

        var result = GameLauncher.Start(game, server);
        if (!result.Success)
        {
            // 启动失败多半是目录或启动程序失效：马上刷新这张卡片的“程序缺失”徽标。
            RefreshCardReadiness(game);
            AppDialog.ShowInfo(this, server ? "后台启动失败" : "游戏启动失败", result.Message);
            return;
        }

        game.LastPlayedAt = DateTimeOffset.Now;
        _featured = game;
        SaveLibrary();
        RefreshCards();
        RefreshDetail();
        ShowToast(result.Message);

        // 服务端是后台进程，启动后保持启动器可见；客户端启动成功即收起窗口。
        // A 方案：最小化不再以"进程是否仍存活"为前提——台改登录器这类引导器
        // 派生真进程后会秒退，旧逻辑据此判定"没盯上进程"就永不最小化。
        if (server)
        {
            TrackServerSession(game, result.Process);
        }
        else
        {
            TrackPlaySession(game, result.Process);
            MinimizeForPlay();
        }
    }

    /// <summary>同一个游戏（按客户端 / 服务端分别判断）已经有启动中的进程。</summary>
    private bool IsGameRunning(GameEntry game, bool server)
    {
        lock (_playSessionGate)
        {
            if (server) return _serverSessions.Values.Contains(game.Id);
            return _playSessions.Values.Any(session => session.GameId == game.Id);
        }
    }

    private bool ConfirmDuplicateLaunch(GameEntry game, bool server)
    {
        var message = server
            ? $"「{game.Name}」的服务端已经在运行了。\n\n再启动一次可能会争抢端口或配置，确定还要启动吗？"
            : $"「{game.Name}」已经在运行了。\n\n再启动一个实例可能会争抢存档、端口或配置，确定还要启动吗？";
        return AppDialog.Confirm(this, server ? "服务端已在运行" : "游戏已在运行", message, "仍然启动");
    }

    /// <summary>收起启动器：客户端启动成功后把窗口最小化，游戏退出（最后一个会话结束）时再还原。</summary>
    private void MinimizeForPlay()
    {
        if (_closing || !_loaded) return;
        if (WindowState == WindowState.Minimized) return;

        _stateBeforeAutoMinimize = WindowState;
        _autoMinimizedForPlay = true;
        WindowState = WindowState.Minimized;
    }

    /// <summary>游戏全部退出后，把之前自动收起的窗口还原到启动前的状态。</summary>
    private void RestoreAfterPlay()
    {
        if (!_autoMinimizedForPlay) return;
        _autoMinimizedForPlay = false;
        if (_closing) return;

        // 用户在游戏运行期间自己还原过窗口，就不必再抢一次焦点。
        if (WindowState != WindowState.Minimized) return;

        WindowState = _stateBeforeAutoMinimize == WindowState.Minimized
            ? WindowState.Normal
            : _stateBeforeAutoMinimize;
        Show();
        Activate();
    }

    /// <summary>只刷新某张卡片的可启动状态，不动整张列表。</summary>
    private void RefreshCardReadiness(GameEntry game)
    {
        foreach (var card in GamesPanel.Children.OfType<GameCard>())
        {
            if (card.Game?.Id == game.Id)
            {
                card.RefreshReadiness();
                return;
            }
        }
    }

    /// <summary>
    /// 挂钩客户端进程，游戏正常退出时把本次时长累加进游戏记录。
    /// 返回 false 表示没盯上进程（已经退出或拿不到句柄），此时不要收起窗口，否则没人来还原。
    /// </summary>
    private bool TrackPlaySession(GameEntry game, Process? process)
    {
        if (process == null) return false;
        lock (_playSessionGate)
        {
            _playSessions[process] = new PlaySession(game.Id, DateTime.Now);
        }

        try
        {
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => OnPlaySessionEnded(process);
        }
        catch
        {
            // 拿不到进程句柄时不统计时长，不影响启动本身。
            lock (_playSessionGate) _playSessions.Remove(process);
            TryDisposeProcess(process);
            return false;
        }

        // 启动器可能在挂钩前就退出了，补一次结算。
        try
        {
            if (process.HasExited)
            {
                OnPlaySessionEnded(process);
                return false;
            }
        }
        catch
        {
            // 忽略。
        }

        return true;
    }

    /// <summary>服务端只用于“是否已在运行”的判断，不参与时长统计。</summary>
    private void TrackServerSession(GameEntry game, Process? process)
    {
        if (process == null) return;
        lock (_playSessionGate)
        {
            _serverSessions[process] = game.Id;
        }

        try
        {
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => RemoveServerSession(process);
        }
        catch
        {
            lock (_playSessionGate) _serverSessions.Remove(process);
            TryDisposeProcess(process);
            return;
        }

        try
        {
            if (process.HasExited) RemoveServerSession(process);
        }
        catch
        {
            // 忽略。
        }
    }

    private void RemoveServerSession(Process process)
    {
        lock (_playSessionGate) _serverSessions.Remove(process);
        TryDisposeProcess(process);
    }

    private void OnPlaySessionEnded(Process process)
    {
        PlaySession? session;
        bool lastSession;
        lock (_playSessionGate)
        {
            if (!_playSessions.Remove(process, out session)) return;
            lastSession = _playSessions.Count == 0;
        }

        TryDisposeProcess(process);

        var elapsed = DateTime.Now - session.StartedAt;
        if (_closing) return;

        // 引导器型游戏（如台改登录器）派生真进程后自己秒退，Exited 几乎立刻触发。
        // 这种极短会话不代表"游戏玩完了"，不能用它把刚最小化的窗口还原回来（否则
        // 等于没最小化）。真正的游戏进程不在跟踪范围内，此时由用户手动还原窗口。
        var bootstrapExit = elapsed.TotalSeconds < 3;

        // Exited 在后台线程触发，回到 UI 线程再改数据和界面。
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                CommitPlayTime(session.GameId, elapsed, session.StartedAt);
                if (lastSession && !bootstrapExit) RestoreAfterPlay();
            }));
        }
        catch
        {
            // 窗口已经关闭时忽略，关闭前 SettlePlaySessions 已经结算过。
        }
    }

    private void CommitPlayTime(Guid gameId, TimeSpan elapsed, DateTime? startedAt = null)
    {
        if (_closing) return;
        var seconds = (long)Math.Round(elapsed.TotalSeconds);
        if (seconds <= 0) return;

        var game = _data.Games.FirstOrDefault(g => g.Id == gameId);
        if (game == null) return;

        game.PlayTimeSeconds += seconds;
        _data.PlayRecords.Add(new PlayRecord
        {
            GameId = gameId,
            StartedAt = startedAt ?? DateTime.Now - elapsed,
            Seconds = seconds,
        });
        TrimPlayRecords();
        SaveLibrary();
        RefreshCards();
        if (_featured?.Id == gameId) RefreshDetail();
        if (_currentTab == AppTab.Stats) RefreshStats();
    }

    /// <summary>只留最近若干条统计记录，防止长期使用后配置体积持续增长。</summary>
    private void TrimPlayRecords()
    {
        if (_data.PlayRecords.Count <= MaxPlayRecords) return;
        _data.PlayRecords = _data.PlayRecords
            .OrderByDescending(r => r.StartedAt)
            .Take(MaxPlayRecords)
            .ToList();
    }

    /// <summary>关闭程序时游戏还在运行：把进行中的会话结算掉再退出。</summary>
    private void SettlePlaySessions()
    {
        List<KeyValuePair<Process, PlaySession>> sessions;
        lock (_playSessionGate)
        {
            if (_playSessions.Count == 0) return;
            sessions = _playSessions.ToList();
            _playSessions.Clear();
        }

        var now = DateTime.Now;
        foreach (var kv in sessions)
        {
            var session = kv.Value;
            var seconds = (long)Math.Round((now - session.StartedAt).TotalSeconds);
            if (seconds > 0)
            {
                var game = _data.Games.FirstOrDefault(g => g.Id == session.GameId);
                if (game != null)
                {
                    game.PlayTimeSeconds += seconds;
                    _data.PlayRecords.Add(new PlayRecord
                    {
                        GameId = session.GameId,
                        StartedAt = session.StartedAt,
                        Seconds = seconds,
                    });
                }
            }
            TryDisposeProcess(kv.Key);
        }

        // 服务端会话同样持有 Process 句柄，关闭时一并释放。
        List<Process> serverProcesses;
        lock (_playSessionGate)
        {
            serverProcesses = _serverSessions.Keys.ToList();
            _serverSessions.Clear();
        }
        foreach (var p in serverProcesses) TryDisposeProcess(p);
    }

    /// <summary>
    /// 释放 Process 持有的原生进程句柄与事件等待句柄。
    /// EnableRaisingEvents=true 会注册内核等待对象，会话结束后不释放会随反复启动游戏累积。
    /// </summary>
    private static void TryDisposeProcess(Process process)
    {
        try { process.Dispose(); } catch { /* 进程已退出或句柄已释放时忽略 */ }
    }

    private void AddGame(Window? owner = null)
    {
        var dialog = new AddGameDialog(_store, null)
        {
            Owner = owner ?? this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        if (dialog.ShowDialog() != true || dialog.Result == null) return;

        _data.Games.Add(dialog.Result);
        SaveLibrary();
        // 正在搜索时新加的游戏可能不在结果里，清掉搜索让新卡片可见。
        if (_searchText.Length > 0 && !MatchesSearch(dialog.Result, _searchText))
        {
            SearchBox.Text = string.Empty;
        }
        RefreshAll();
        ShowToast($"已添加「{dialog.Result.Name}」");
    }

    private void EditGame(GameEntry game, Window? owner = null)
    {
        var index = _data.Games.FindIndex(g => g.Id == game.Id);
        if (index < 0) return;

        var dialog = new AddGameDialog(_store, game.Clone())
        {
            Owner = owner ?? this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        if (dialog.ShowDialog() != true || dialog.Result == null) return;

        var result = dialog.Result;
        result.Id = game.Id;
        result.AddedAt = game.AddedAt;
        result.LastPlayedAt = game.LastPlayedAt;
        result.PlayTimeSeconds = game.PlayTimeSeconds;
        result.Favorite = game.Favorite;
        _data.Games[index] = result;
        if (_featured?.Id == game.Id) _featured = result;
        SaveLibrary();
        RefreshAll();
        ShowToast($"已保存「{result.Name}」");
    }

    private void DeleteGame(GameEntry game, Window? owner = null)
    {
        var confirmed = AppDialog.Confirm(owner ?? this, "移除游戏",
            $"确定要从库中移除「{game.Name}」吗？\n\n只移除游戏库记录，不会删除游戏文件。",
            "移除", true);
        if (!confirmed) return;

        _data.Games.RemoveAll(g => g.Id == game.Id);
        _store.DeleteCover(game.CoverFile);
        if (_featured?.Id == game.Id) _featured = null;
        SaveLibrary();
        RefreshAll();
        ShowToast($"已移除「{game.Name}」");
    }

    private void OpenGameFolder(GameEntry game)
    {
        var path = game.PrimaryDirectory;
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            AppDialog.ShowInfo(this, "目录不存在",
                string.IsNullOrWhiteSpace(path)
                    ? "这款游戏还没有设置游戏目录。"
                    : $"找不到目录：\n{path}\n\n游戏可能被移动了，可以编辑游戏重新选择。");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppDialog.ShowInfo(this, "打开目录失败", ex.Message);
        }
    }

    private void OpenDataDirectory()
    {
        try
        {
            Directory.CreateDirectory(_store.DataDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_store.DataDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppDialog.ShowInfo(this, "打开数据目录失败", ex.Message);
        }
    }

    private void OpenSettings()
    {
        var dialog = new SettingsWindow(_data.Settings, _store, this)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        if (dialog.ShowDialog() == true && dialog.ResultSettings is { } settings)
        {
            _data.Settings = settings;
            SaveLibrary();
            ApplyBackgroundSettings(applyAccentNow: true);
            ShowToast("设置已保存");
        }
        RefreshAll();
    }

    public void AddGameFromSettings(Window owner) => AddGame(owner);
    public void EditGameFromSettings(Window owner, GameEntry game) => EditGame(game, owner);
    public void DeleteGameFromSettings(Window owner, GameEntry game) => DeleteGame(game, owner);
    public void OpenGameFolderFromSettings(GameEntry game) => OpenGameFolder(game);

    private void SaveLibrary()
    {
        try
        {
            _store.Save(_data);
        }
        catch (Exception ex)
        {
            ShowToast("保存失败：" + ex.Message, true);
        }
    }

    // =====================================================================
    // 背景与配色
    // =====================================================================

    private void ApplyBackgroundSettings(bool applyAccentNow)
    {
        // 弹窗磨砂玻璃跟随模糊封面背景：关闭模糊封面时弹窗也改用纯色底。
        FrostedPanel.GlassEnabled = _data.Settings.Background.BlurredBackdrop;
        // 辅色卡片底：磨砂态用半透明白叠出层次，纯色态用不透明辅色 #18181C。
        // App 资源字典里的 Brush 默认被冻结（只读），需整个替换；DynamicResource 引用会自动更新。
        Application.Current.Resources["CardSurfaceBrush"] = new SolidColorBrush(
            FrostedPanel.GlassEnabled
                ? Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF)
                : Color.FromRgb(0x18, 0x18, 0x1C));
        // 菜单底/悬浮/文字按模糊开关分状态联动：
        // 磨砂态用浅暖灰玻璃底 + 深字（背景 #EDD8D3C9、悬浮 #F5E6E1D6、文字 #1C1B19）——
        // 高不透明度压住封面避免透出，同时把纯白降为暖灰以降低白度；
        // 纯色态用深底 + 浅字（#101014 / #18181C / #F3F0E4），避免深底深字看不清。
        // 三类菜单共用，悬浮色不随封面主色变化。
        bool glass = FrostedPanel.GlassEnabled;
        Application.Current.Resources["MenuSurfaceBrush"] = new SolidColorBrush(
            glass ? Color.FromArgb(0xED, 0xD8, 0xD3, 0xC9) : Color.FromRgb(0x10, 0x10, 0x14));
        Application.Current.Resources["MenuHoverBrush"] = new SolidColorBrush(
            glass ? Color.FromArgb(0xF5, 0xE6, 0xE1, 0xD6) : Color.FromRgb(0x18, 0x18, 0x1C));
        Application.Current.Resources["MenuTextBrush"] = new SolidColorBrush(
            glass ? Color.FromRgb(0x1C, 0x1B, 0x19) : Color.FromRgb(0xF3, 0xF0, 0xE4));
        Application.Current.Resources["MenuSubTextBrush"] = new SolidColorBrush(
            glass ? Color.FromRgb(0x6B, 0x6B, 0x66) : Color.FromRgb(0xA6, 0xAA, 0x99));
        // 描边：磨砂态用比菜单底(#D8D3C9)略深的暖灰细边 #8A8271，浅底上能清楚勾出轮廓；
        // 纯色态保留白边 #59FFFFFF。
        Application.Current.Resources["MenuBorderBrush"] = new SolidColorBrush(
            glass ? Color.FromRgb(0x8A, 0x82, 0x71) : Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));
        UpdateBackdrop();
        if (applyAccentNow) ApplyAccentNow();
        else ScheduleAccentRefresh();
    }

    /// <summary>
    /// 生成背景模糊图并淡入替换。来源优先级：被固定的游戏 → 当前选中游戏；
    /// 有自定义封面用封面，没有则用该游戏的预设封面（离屏渲染后模糊）。
    /// </summary>
    private async void UpdateBackdrop()
    {
        var version = ++_backdropVersion;

        if (!_data.Settings.Background.BlurredBackdrop)
        {
            ClearBackdrop();
            return;
        }

        // 固定背景优先；固定目标失效（已删除）时 RefreshCards 会清除它，这里自然回落到 _featured。
        var pinnedId = PinnedBackdropId;
        var game = pinnedId.HasValue
            ? _data.Games.FirstOrDefault(g => g.Id == pinnedId.Value) ?? _featured
            : _featured;

        if (game == null)
        {
            ClearBackdrop();
            return;
        }

        var path = game.CoverPathResolved;
        var hasCover = !string.IsNullOrWhiteSpace(path);
        // 来源键同时区分「固定 / 非固定」和封面路径，避免固定到无封面游戏时键与选中态相同而跳过。
        var sourceKey = (pinnedId.HasValue ? "pinned:" : "featured:")
            + (hasCover ? path : "preset:" + game.Id);
        if (sourceKey == _backdropSourceKey) return;

        // 预设封面是矢量绘制，RenderTargetBitmap 必须在 UI 线程生成；先解码好再交给后台做纯像素模糊。
        BitmapSource? preset = null;
        if (!hasCover)
            preset = ArtworkView.RenderPresetBackdrop(game.Name, game.Id.ToString());

        var bitmap = preset != null
            ? await Task.Run(() => BackdropBlur.Create(preset))
            : await Task.Run(() => BackdropBlur.Create(path));
        if (bitmap == null || version != _backdropVersion) return;

        _backdropPath = path;
        _backdropSourceKey = sourceKey;
        CrossFadeBackdrop(bitmap);
    }

    private void CrossFadeBackdrop(ImageSource source)
    {
        // 双层交叉淡入：旧图留在下层，新图淡入完成后回收旧图。
        BackdropPrevImage.Source = BackdropImage.Source;
        BackdropPrevImage.Opacity = BackdropImage.Source == null ? 0 : 1;
        BackdropImage.Source = source;
        BackdropImage.Opacity = 0;

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        fade.Completed += (_, _) =>
        {
            BackdropImage.BeginAnimation(UIElement.OpacityProperty, null);
            BackdropImage.Opacity = 1;
            BackdropPrevImage.Source = null;
            BackdropPrevImage.Opacity = 0;
        };
        BackdropImage.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void ClearBackdrop()
    {
        _backdropPath = null;
        _backdropSourceKey = null;
        BackdropImage.BeginAnimation(UIElement.OpacityProperty, null);
        BackdropImage.Source = null;
        BackdropImage.Opacity = 0;
        BackdropPrevImage.Source = null;
        BackdropPrevImage.Opacity = 0;
    }

    /// <summary>切换游戏后延迟两秒取色，连续滚动时不会反复解码封面。</summary>
    private void ScheduleAccentRefresh()
    {
        _accentTimer.Stop();
        if (!_data.Settings.Background.DynamicColor)
        {
            ApplyAccent(ParseAccentColor(_data.Settings.Background.AccentColor));
            return;
        }

        _accentPendingPath = _featured?.CoverPathResolved;
        _accentTimer.Start();
    }

    private void OnAccentTimerTick(object? sender, EventArgs e)
    {
        _accentTimer.Stop();
        ApplyAccentNow();
    }

    private void ApplyAccentNow()
    {
        if (!_data.Settings.Background.DynamicColor)
        {
            ApplyAccent(ParseAccentColor(_data.Settings.Background.AccentColor));
            return;
        }

        var path = _featured?.CoverPathResolved ?? _accentPendingPath;
        ApplyAccent(path == null ? ColorExtractor.DefaultAccent : ColorExtractor.FromImage(path));
    }

    /// <summary>色板存的是 #RRGGBB；内容不合法时回退默认绿。</summary>
    private static Color ParseAccentColor(string? value)
    {
        if (value == null || value.Length != 7 || value[0] != '#') return ColorExtractor.DefaultAccent;
        try
        {
            return (Color)ColorConverter.ConvertFromString(value);
        }
        catch
        {
            return ColorExtractor.DefaultAccent;
        }
    }

    private void ApplyAccent(Color color)
    {
        _accent = color;

        // 高亮色同时派生几档底色，供主界面和设置窗口共用（都通过 DynamicResource 引用）。
        var accent = Frozen(color);
        var text = Frozen(Mix(color, Colors.White, 0.78));
        var soft = Frozen(Mix(Color.FromRgb(0x12, 0x15, 0x0C), color, 0.22));
        var hover = Frozen(Mix(Color.FromRgb(0x0F, 0x11, 0x0A), color, 0.14));
        var selected = Frozen(Mix(Color.FromRgb(0x0F, 0x11, 0x0A), color, 0.22));

        // 热力图 5 档：以主亮色为最亮档，向深色背景按不同比例混合派生。
        // 图例与格子均通过 DynamicResource 绑定，换主亮色时自动跟随。
        var heatBase = Color.FromRgb(0x0F, 0x11, 0x0A);
        var heat0 = Frozen(Mix(heatBase, color, 0.06));
        var heat1 = Frozen(Mix(heatBase, color, 0.24));
        var heat2 = Frozen(Mix(heatBase, color, 0.48));
        var heat3 = Frozen(Mix(heatBase, color, 0.73));
        var heat4 = accent;

        var app = Application.Current;
        if (app != null)
        {
            app.Resources["AppAccentBrush"] = accent;
            app.Resources["AppAccentBadgeBrush"] = Frozen(Color.FromArgb(0x26, color.R, color.G, color.B));
            app.Resources["AppAccentTextBrush"] = text;
            app.Resources["AppAccentSoftBrush"] = soft;
            app.Resources["AppAccentHoverBrush"] = hover;
            app.Resources["AppAccentSelectedBrush"] = selected;
            app.Resources["HeatmapBrush0"] = heat0;
            app.Resources["HeatmapBrush1"] = heat1;
            app.Resources["HeatmapBrush2"] = heat2;
            app.Resources["HeatmapBrush3"] = heat3;
            app.Resources["HeatmapBrush4"] = heat4;
        }
        else
        {
            Resources["AppAccentBrush"] = accent;
            Resources["AppAccentBadgeBrush"] = Frozen(Color.FromArgb(0x26, color.R, color.G, color.B));
            Resources["AppAccentTextBrush"] = text;
            Resources["AppAccentSoftBrush"] = soft;
            Resources["AppAccentHoverBrush"] = hover;
            Resources["AppAccentSelectedBrush"] = selected;
            Resources["HeatmapBrush0"] = heat0;
            Resources["HeatmapBrush1"] = heat1;
            Resources["HeatmapBrush2"] = heat2;
            Resources["HeatmapBrush3"] = heat3;
            Resources["HeatmapBrush4"] = heat4;
        }

        if (_featured?.Favorite == true)
            FavoriteHeart.Fill = (Brush)FindResource("AppAccentBrush");
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Color Mix(Color from, Color to, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(from.R + (to.R - from.R) * amount),
            (byte)Math.Round(from.G + (to.G - from.G) * amount),
            (byte)Math.Round(from.B + (to.B - from.B) * amount));
    }

    // =====================================================================
    // 窗口与交互
    // =====================================================================

    private void OnAddGameClick(object sender, RoutedEventArgs e) => AddGame();

    private void OnDetailLaunchClick(object sender, RoutedEventArgs e)
    {
        if (_featured != null) LaunchGame(_featured, false);
    }

    private void OnDetailServerClick(object sender, RoutedEventArgs e)
    {
        if (_featured != null) LaunchGame(_featured, true);
    }

    private void OnDetailFolderClick(object sender, RoutedEventArgs e)
    {
        if (_featured != null) OpenGameFolder(_featured);
    }

    private void OnDetailEditClick(object sender, RoutedEventArgs e)
    {
        if (_featured != null) EditGame(_featured);
    }

    private void OnMenuButtonClick(object sender, RoutedEventArgs e)
    {
        AppMenu.PlacementTarget = MenuButton;
        AppMenu.Placement = PlacementMode.Bottom;
        AppMenu.IsOpen = true;
    }

    private void OnMenuAddGame(object sender, RoutedEventArgs e) => AddGame();

    private void OnMenuImportConfig(object sender, RoutedEventArgs e) => ImportConfig();

    private void ImportConfig()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "导入配置",
            Filter = "游戏库配置 (library.json)|library.json|JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true) return;

        var imported = _store.TryReadConfig(dialog.FileName, out var error);
        if (imported == null)
        {
            AppDialog.ShowInfo(this, "导入失败", error ?? "无法读取这个文件。");
            return;
        }

        var importedCount = imported.Games.Count;
        if (importedCount == 0)
        {
            AppDialog.ShowInfo(this, "导入失败", "这个配置里没有游戏。");
            return;
        }

        var currentCount = _data.Games.Count;
        var confirmed = AppDialog.Confirm(this, "导入配置",
            $"将用「{Path.GetFileName(dialog.FileName)}」里的 {importedCount} 个游戏替换当前库" +
            (currentCount > 0 ? $"（现有 {currentCount} 个）" : "") + "。\n\n" +
            "当前配置会先备份到数据目录，封面也会一并复制过来。",
            "导入");
        if (!confirmed) return;

        try
        {
            var backup = _store.BackupConfig();
            var sourceCovers = Path.Combine(Path.GetDirectoryName(dialog.FileName) ?? "", "covers");
            var copiedCovers = _store.CopyCoversFrom(sourceCovers);

            // 导入的配置可能引用了不存在的封面：这类封面直接清掉，按普通条目导入，
            // 否则卡片会指向一个永远找不到的文件。
            foreach (var game in imported.Games)
            {
                if (string.IsNullOrWhiteSpace(game.CoverFile)) continue;
                var coverPath = Path.Combine(_store.CoversDirectory, Path.GetFileName(game.CoverFile));
                if (!File.Exists(coverPath)) game.CoverFile = "";
            }

            _store.Save(imported);
            _data = _store.Load(out var warning);
            if (!string.IsNullOrWhiteSpace(warning)) ShowToast(warning, true);

            _featured = null;
            RefreshAll();
            ApplyBackgroundSettings(applyAccentNow: true);
            ShowToast(copiedCovers > 0
                ? $"已导入 {importedCount} 个游戏，复制 {copiedCovers} 张封面"
                : $"已导入 {importedCount} 个游戏");
            if (!string.IsNullOrWhiteSpace(backup)) Debug.WriteLine("已备份原配置：" + backup);
        }
        catch (Exception ex)
        {
            AppDialog.ShowInfo(this, "导入失败", ex.Message);
        }
    }
    private void OnMenuSettings(object sender, RoutedEventArgs e) => OpenSettings();
    private void OnMenuOpenData(object sender, RoutedEventArgs e) => OpenDataDirectory();

    private void OnMenuAbout(object sender, RoutedEventArgs e)
    {
        AppDialog.ShowInfo(this, "关于游戏库",
            $"本地游戏库  {AppVersion.Display}\n\n" +
            "一个不需要联网的本地游戏收藏夹：添加游戏目录、记录封面与描述，客户端与服务端可以分开放置并分别启动。\n\n" +
            $"数据目录：\n{_store.DataDirectory}");
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        if (_fullscreen) ExitFullscreen();
        else EnterFullscreen();
    }

    private void EnterFullscreen()
    {
        if (!_loaded) return;
        if (!_fullscreen)
        {
            // 一律用「窗口化基准」作为还原目标，绝不读 Left/ActualWidth：
            // 若此刻是被 Windows Snap 成 Maximized，那些值已被改成整屏坐标/尺寸，
            // 存下来会导致退出后窗口尺寸完全变样。
            _restoreLeft = _windowedLeft;
            _restoreTop = _windowedTop;
            _restoreWidth = _windowedWidth >= MinWidth ? _windowedWidth : MinWidth;
            _restoreHeight = _windowedHeight >= MinHeight ? _windowedHeight : MinHeight;
        }

        // 若由系统最大化（Snap / Win+↑ / 双击标题栏）进入，先退回 Normal 再手动铺满，
        // 这样退出全屏时能精确回到窗口化基准，而不是系统的 RestoreBounds。
        if (WindowState == WindowState.Maximized)
        {
            _applyingWindowedSize = true;
            WindowState = WindowState.Normal;
            _applyingWindowedSize = false;
        }

        _fullscreen = true;
        if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
        Left = 0;
        Top = 0;
        Width = SystemParameters.PrimaryScreenWidth;
        Height = SystemParameters.PrimaryScreenHeight;
        Topmost = true;
        SetTaskbarVisible(false);
        UpdateMaximizeGlyph();
    }

    private void ExitFullscreen()
    {
        _fullscreen = false;
        Topmost = false;
        SetTaskbarVisible(true);
        Left = _restoreLeft;
        Top = _restoreTop;
        Width = _restoreWidth;
        Height = _restoreHeight;
        UpdateMaximizeGlyph();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnTopBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInteractiveElement(e.OriginalSource as DependencyObject)) return;
        if (e.ClickCount == 2)
        {
            OnMaximizeClick(sender, e);
            return;
        }

        // 全屏下顶部栏单击不做任何事：既不退出全屏也不拖动窗口，
        // 避免只是点一下就把全屏窗口还原并跳位。退出全屏走双击 / 右上角按钮 / ESC。
        if (_fullscreen) return;

        try
        {
            DragMove();
        }
        catch
        {
            // 拖动时窗口状态变化可能抛异常，忽略。
        }
    }

    private static bool IsInteractiveElement(DependencyObject? source)
    {
        var guard = 0;
        while (source != null && guard++ < 30)
        {
            if (source is ButtonBase or TextBoxBase or MenuItem) return true;
            source = source switch
            {
                Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(source),
                FrameworkContentElement content => content.Parent,
                _ => LogicalTreeHelper.GetParent(source),
            };
        }
        return false;
    }

    private void OnStateChanged(object sender, EventArgs e)
    {
        var previous = _lastWindowState;
        _lastWindowState = WindowState;

        // 把系统级最大化（拖到屏幕顶部 Snap / Win+↑ / 双击标题栏）统一接管成应用假全屏。
        // 否则 WindowState.Maximized 与 _fullscreen 两套状态会打架：按钮图标显示"最大化"
        // 实际却已最大化，再点一次进入假全屏时会把整屏尺寸当成还原尺寸，退出后尺寸错乱。
        if (_loaded && !_fullscreen && WindowState == WindowState.Maximized
            && previous != WindowState.Maximized)
        {
            EnterFullscreen();
            return;
        }

        if (WindowState == WindowState.Normal && previous == WindowState.Maximized && _loaded)
        {
            _applyingWindowedSize = true;
            Width = _windowedWidth;
            Height = _windowedHeight;
            _applyingWindowedSize = false;
        }

        UpdateMaximizeGlyph();
        UpdateFullscreenTopmost();
    }

    /// <summary>全屏时铺满整块屏幕并隐藏任务栏；退出全屏时恢复。</summary>
    private void UpdateFullscreenTopmost()
    {
        Topmost = _fullscreen && WindowState != WindowState.Minimized;
        SetTaskbarVisible(!_fullscreen || WindowState == WindowState.Minimized);
    }

    private static void SetTaskbarVisible(bool visible)
    {
        var tray = FindWindow("Shell_TrayWnd", null);
        if (tray != IntPtr.Zero) ShowWindow(tray, visible ? SwShow : SwHide);
    }

    /// <summary>列表留白按窗口宽度等比缩放，避免小窗口时两侧显得太空。</summary>
    private void UpdatePagePadding()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        if (width <= 0) return;

        var pad = Math.Clamp(Math.Round(width * 0.013), 10, 20);
        if (Math.Abs(pad - _pagePadding) < 0.5) return;
        _pagePadding = pad;

        BrandTabs.Margin = new Thickness(pad, 0, 0, 0);
        SearchRow.Margin = new Thickness(pad, 16, pad, 0);
        GamesScroll.Margin = new Thickness(pad, 14, pad, 0);
        ListScroll.Margin = new Thickness(pad, 14, pad, 0);
        EmptyPanel.Margin = new Thickness(pad, 14, pad, 22);
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdatePagePadding();
        if (_fullscreen || !_loaded || _applyingWindowedSize || WindowState != WindowState.Normal) return;
        _windowedWidth = ActualWidth;
        _windowedHeight = ActualHeight;
    }

    private void OnWindowLocationChanged(object? sender, EventArgs e)
    {
        // 只在正常窗口态记录位置。最大化 / 全屏时 Left/Top 是整屏坐标（甚至负数），
        // 记下来会把「还原位置」污染成屏幕左上角。
        if (_fullscreen || !_loaded || _applyingWindowedSize || WindowState != WindowState.Normal) return;
        _windowedLeft = Left;
        _windowedTop = Top;
    }

    private void UpdateMaximizeGlyph()
    {
        if (MaximizeGlyph == null) return;
        MaximizeGlyph.Text = _fullscreen ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = _fullscreen ? "还原" : "最大化";
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5)
        {
            if (_featured != null) LaunchGame(_featured, false);
            e.Handled = true;
        }
        else if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
        {
            AddGame();
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenSettings();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && FilterMenu.Visibility == Visibility.Visible)
        {
            FilterMenu.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && AppMenu.IsOpen)
        {
            AppMenu.IsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ClearSelection();
            e.Handled = true;
        }
        else if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None
                 && !AppMenu.IsOpen && FilterMenu.Visibility != Visibility.Visible)
        {
            // Tab 键在头部三个标签间循环切换（游戏 / 收藏 / 统计）。
            // 不依赖当前焦点位置：启动后或点击页面后焦点可能在别处，Tab 仍应切标签；
            // 切换后主动把焦点移回当前标签按钮，保证后续 Tab 行为一致、不被默认导航带偏。
            var next = ((int)_currentTab + 1) % 3;
            SetTab((AppTab)next);
            var activeButton = _currentTab switch
            {
                AppTab.Games => TabGamesButton,
                AppTab.Favorites => TabFavoritesButton,
                _ => TabStatsButton,
            };
            activeButton.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _featured != null
                 && Keyboard.FocusedElement is not Button && Keyboard.FocusedElement is not TextBoxBase)
        {
            LaunchGame(_featured, false);
            e.Handled = true;
        }
        else if (TryHandleArrowKey(e))
        {
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        SetTaskbarVisible(true);
        _toastTimer.Stop();
        _accentTimer.Stop();

        // 全屏时用退出全屏要还原的那份尺寸；普通状态下直接用实际尺寸，
        // 这样无论是拖动边框还是被系统改过尺寸，都能记下来。
        var bounds = _fullscreen
            ? new Rect(_restoreLeft, _restoreTop, _restoreWidth, _restoreHeight)
            : WindowState == WindowState.Maximized
                ? new Rect(_windowedLeft, _windowedTop, _windowedWidth, _windowedHeight)
                : new Rect(Left, Top, ActualWidth, ActualHeight);
        if (bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            _data.Window.Width = bounds.Width;
            _data.Window.Height = bounds.Height;
        }
        _data.Window.Maximized = _fullscreen;
        SettlePlaySessions();
        try { _store.Save(_data); } catch { }
    }

    private void ShowToast(string message, bool error = false)
    {
        ToastText.Text = message;
        ToastGlyph.Text = error ? "\uE783" : "\uE73E";
        ToastGlyph.Foreground = new SolidColorBrush(error
            ? Color.FromRgb(0xE0, 0x7E, 0x70)
            : _accent);

        if (Toast.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            Toast.RenderTransform = transform;
        }
        Toast.BeginAnimation(OpacityProperty, null);
        transform.BeginAnimation(TranslateTransform.YProperty, null);
        Toast.Opacity = 0;
        Toast.BeginAnimation(OpacityProperty,
            new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)));
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void OnToastTick(object? sender, EventArgs e)
    {
        _toastTimer.Stop();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
        fade.Completed += (_, _) => { };
        Toast.BeginAnimation(OpacityProperty, fade);
    }

    // =====================================================================
    // 最大化时铺满屏幕（隐藏任务栏），还原时恢复
    // =====================================================================

    private const int WmGetMinMaxInfo = 0x0024;
    private const int MonitorDefaultToNearest = 0x00000002;
    private const int SwHide = 0;
    private const int SwShow = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public RectStruct Monitor;
        public RectStruct Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectStruct
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int cmdShow);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo && WindowState == WindowState.Maximized)
        {
            ApplyWorkArea(hwnd, lParam);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ApplyWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return;

        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo)) return;

        var screen = monitorInfo.Monitor;
        var width = screen.Right - screen.Left;
        var height = screen.Bottom - screen.Top;
        if (width <= 0 || height <= 0) return;

        // 读回系统给的默认值再改，避免启动阶段拿不到显示器信息时写入全 0，把窗口压到最小尺寸。
        var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var dpi = VisualTreeHelper.GetDpi(this);
        // 最大化 = 铺满整个显示器（含任务栏区域），由 Windows 按全屏窗口自动隐藏任务栏。
        info.MaxPosition.X = 0;
        info.MaxPosition.Y = 0;
        info.MaxSize.X = width;
        info.MaxSize.Y = height;
        info.MinTrackSize.X = (int)(MinWidth * dpi.DpiScaleX);
        info.MinTrackSize.Y = (int)(MinHeight * dpi.DpiScaleY);
        Marshal.StructureToPtr(info, lParam, true);
    }
}
