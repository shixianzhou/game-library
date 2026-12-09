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

    private LibraryData _data = new();
    private GameEntry? _featured;
    private Color _accent = ColorExtractor.DefaultAccent;
    private string? _accentPendingPath;
    private bool _loaded;
    private bool _closing;
    private bool _heroCollapsed;
    private bool _heroAnimating;

    /// <summary>滚动超过这个距离就把上方主视觉折叠起来。</summary>
    private const double HeroCollapseOffset = 24;
    private string? _loadWarning;
    private double _windowedWidth;
    private double _windowedHeight;
    private WindowState _lastWindowState = WindowState.Normal;
    private bool _applyingWindowedSize;

    /// <summary>是不是因为启动游戏自动收起了窗口；只有自己收起的才自动还原。</summary>
    private bool _autoMinimizedForPlay;
    private WindowState _stateBeforeAutoMinimize = WindowState.Normal;

    /// <summary>页面左右留白，随窗口宽度等比缩放。</summary>
    private double _pagePadding = -1;

    /// <summary>当前搜索词（已 Trim），为空表示不过滤。</summary>
    private string _searchText = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        UpdateSearchChrome();
        _toastTimer.Tick += OnToastTick;
        _accentTimer.Tick += OnAccentTimerTick;
        Hero.SizeChanged += OnHeroSizeChanged;
        SizeChanged += OnWindowSizeChanged;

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

        if (_data.Window.Maximized) WindowState = WindowState.Maximized;
        _lastWindowState = WindowState;
        AppVersionText.Text = AppVersion.Display;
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
        RefreshHero();
        RefreshCards();
        RefreshRail();
    }

    private GameEntry? ResolveFeatured()
    {
        if (_featured != null)
        {
            var current = _data.Games.FirstOrDefault(g => g.Id == _featured.Id);
            if (current != null) return current;
        }

        var recent = _data.Games
            .Where(g => g.LastPlayedAt.HasValue)
            .OrderByDescending(g => g.LastPlayedAt!.Value)
            .FirstOrDefault();
        return recent ?? _data.Games.OrderBy(g => g.AddedAt).FirstOrDefault();
    }

    private void RefreshHero()
    {
        var game = _featured;
        HeroGamePanel.Visibility = game == null ? Visibility.Collapsed : Visibility.Visible;
        HeroEmptyPanel.Visibility = game == null ? Visibility.Visible : Visibility.Collapsed;

        if (game == null)
        {
            HeroArtwork.GameName = "游戏库";
            HeroArtwork.SeedText = "library-default";
            HeroArtwork.ImagePath = null;
            HeroTags.ItemsSource = null;
            ScheduleAccentRefresh();
            return;
        }

        HeroArtwork.GameName = game.Name;
        HeroArtwork.SeedText = game.Id.ToString();
        HeroArtwork.ImagePath = game.CoverPathResolved;

        HeroTitle.Text = game.Name;
        HeroDescription.Text = game.DescriptionText;
        HeroTags.ItemsSource = BuildTagPills(game);
        var eyebrow = game.LastPlayedAt.HasValue
            ? "最近游玩 · " + game.LastPlayedLabel
            : "游戏库 · 尚未开始";
        if (game.HasPlayTime)
            eyebrow += " · 已玩" + game.PlayTimeDuration;
        HeroEyebrow.Text = eyebrow;
        HeroServerButton.Visibility = game.IsSeparated ? Visibility.Visible : Visibility.Collapsed;
        HeroFolderButton.IsEnabled = Directory.Exists(game.PrimaryDirectory);
        HeroFolderButton.ToolTip = string.IsNullOrWhiteSpace(game.PrimaryDirectory)
            ? "还没有设置游戏目录"
            : game.PrimaryDirectory;
        ScheduleAccentRefresh();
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
                FontWeight = tag.IsHighlight ? FontWeights.SemiBold : FontWeights.Normal,
            };

            var border = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(tag.IsHighlight ? 9 : 4),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 0),
                Child = text,
            };

            if (tag.IsHighlight)
            {
                border.SetResourceReference(Border.BackgroundProperty, "AppAccentSoftBrush");
                border.SetResourceReference(Border.BorderBrushProperty, "AppAccentBrush");
                text.SetResourceReference(TextBlock.ForegroundProperty, "AppAccentTextBrush");
            }
            else
            {
                border.Background = new SolidColorBrush(Color.FromRgb(0x1D, 0x1E, 0x18));
                border.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3B, 0x32));
                text.Foreground = new SolidColorBrush(Color.FromRgb(0xB9, 0xBC, 0xA9));
            }

            pills.Add(border);
        }
        return pills;
    }

    private void RefreshCards()
    {
        GamesPanel.Children.Clear();
        var searching = _searchText.Length > 0;
        var ordered = _data.Games
            .Where(g => !searching || MatchesSearch(g, _searchText))
            .OrderByDescending(g => g.Pinned)
            .ThenByDescending(g => g.PinOrder)
            .ThenBy(g => g.AddedAt)
            .ToList();
        foreach (var game in ordered)
        {
            var card = new GameCard { Game = game };
            card.LaunchRequested += (_, args) => LaunchGame(args.Game, false);
            card.LaunchServerRequested += (_, args) => LaunchGame(args.Game, true);
            card.EditRequested += (_, args) => EditGame(args.Game, this);
            card.DeleteRequested += (_, args) => DeleteGame(args.Game, this);
            card.OpenFolderRequested += (_, args) => OpenGameFolder(args.Game);
            card.PinRequested += (_, args) => TogglePin(args.Game);
            GamesPanel.Children.Add(card);
        }

        var hasGames = ordered.Count > 0;
        GamesScroll.Visibility = hasGames ? Visibility.Visible : Visibility.Collapsed;
        EmptyPanel.Visibility = hasGames ? Visibility.Collapsed : Visibility.Visible;
        if (!hasGames)
        {
            // 库里有游戏、只是没搜到，跟「库是空的」要给不同引导。
            var noMatch = searching && _data.Games.Count > 0;
            EmptyIcon.Text = noMatch ? "\uE721" : "\uE710";
            EmptyTitle.Text = noMatch ? "没有找到匹配的游戏" : "游戏库还是空的";
            EmptyDesc.Text = noMatch
                ? $"没有与「{_searchText}」匹配的游戏，换个关键词试试。"
                : "点击这里添加第一款游戏，之后所有启动都在一个地方。";
            EmptyAddButton.Visibility = noMatch ? Visibility.Collapsed : Visibility.Visible;
        }
        GameCountText.Text = searching
            ? $"{ordered.Count}/{_data.Games.Count}"
            : ordered.Count.ToString();

        var latest = _data.Games
            .Where(g => g.LastPlayedAt.HasValue)
            .OrderByDescending(g => g.LastPlayedAt!.Value)
            .FirstOrDefault();
        LibraryMetaText.Text = latest == null
            ? (hasGames ? "还没有启动过游戏" : "从一款游戏开始")
            : $"最近启动 · {latest.Name} · {latest.LastPlayedLabel}";
    }

    /// <summary>搜索匹配：只比对游戏名称和重点标签。</summary>
    private static bool MatchesSearch(GameEntry game, string query)
    {
        const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
        return game.Name.Contains(query, cmp) || game.Highlight.Contains(query, cmp);
    }

    private void OnSearchHostMouseEnter(object sender, MouseEventArgs e) => UpdateSearchUnderline();

    private void OnSearchHostMouseLeave(object sender, MouseEventArgs e) => UpdateSearchUnderline();

    private void OnSearchBoxFocusChanged(object sender, KeyboardFocusChangedEventArgs e) => UpdateSearchUnderline();

    /// <summary>点击搜索框以外的地方时让搜索框失焦。</summary>
    private void OnRootPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (SearchBox.IsKeyboardFocused && !SearchHost.IsMouseOver) Keyboard.ClearFocus();
    }

    /// <summary>悬停、获焦或已有输入内容时显示底部高亮线。</summary>
    private void UpdateSearchUnderline()
        => SearchUnderline.Opacity =
            SearchBox.Text.Length > 0 || SearchBox.IsKeyboardFocused || SearchHost.IsMouseOver ? 1 : 0;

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
        UpdateSearchUnderline();
    }

    private void UpdateSearchChrome()
    {
        var empty = SearchBox.Text.Length == 0;
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchClearButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        UpdateSearchUnderline();
    }


    /// <summary>轮播组里显示的游戏：按最近启动排序，最多 RailCapacity() 个。</summary>
    private List<GameEntry> RailGames()
        => _data.Games
            .OrderByDescending(g => g.LastPlayedAt ?? DateTimeOffset.MinValue)
            .ThenBy(g => g.AddedAt)
            .Take(RailCapacity())
            .ToList();

    private void RefreshRail()
    {
        RailPanel.Children.Clear();
        var games = RailGames();

        foreach (var game in games)
        {
            var selected = game.Id == _featured?.Id;
            var tileSize = selected ? 68 : 58;
            var border = new Border
            {
                Width = tileSize,
                Height = tileSize,
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(selected ? 2 : 1),
                Padding = selected ? new Thickness(3) : new Thickness(0),
                BorderBrush = selected
                    ? (Brush)FindResource("AppAccentBrush")
                    : new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0)),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = new ArtworkView
                {
                    GameName = game.Name,
                    SeedText = game.Id.ToString(),
                    ImagePath = game.CoverPathResolved,
                    DecodeWidth = 160,
                    CornerRadius = selected ? 8 : 9,
                },
            };

            var button = new Button
            {
                Style = (Style)FindResource("RailButton"),
                Width = 72,
                Height = 74,
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 2, 0, 2),
                Content = border,
                ToolTip = game.Name,
                Tag = game,
            };
            button.Click += OnRailGameClick;
            RailPanel.Children.Add(button);
        }

    }

    // =====================================================================
    // 启动 / 增删改
    // =====================================================================

    private int RailCapacity()
    {
        // 放大的图标更占纵向空间，窗口较矮时自动减少。
        if (ActualHeight <= 0) return 5;
        return ActualHeight >= 850 ? 5 : 4;
    }

    private void OnHeroSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_loaded || !e.HeightChanged) return;
        RefreshRail();
    }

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
        RefreshHero();
        RefreshCards();
        RefreshRail();
        ShowToast(result.Message);

        // 服务端是后台进程，启动后保持启动器可见；客户端才收起窗口，等游戏退出再还原。
        if (server)
        {
            TrackServerSession(game, result.Process);
        }
        else if (TrackPlaySession(game, result.Process))
        {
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

        var elapsed = DateTime.Now - session.StartedAt;
        if (_closing) return;

        // Exited 在后台线程触发，回到 UI 线程再改数据和界面。
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                CommitPlayTime(session.GameId, elapsed);
                if (lastSession) RestoreAfterPlay();
            }));
        }
        catch
        {
            // 窗口已经关闭时忽略，关闭前 SettlePlaySessions 已经结算过。
        }
    }

    private void CommitPlayTime(Guid gameId, TimeSpan elapsed)
    {
        if (_closing) return;
        var seconds = (long)Math.Round(elapsed.TotalSeconds);
        if (seconds <= 0) return;

        var game = _data.Games.FirstOrDefault(g => g.Id == gameId);
        if (game == null) return;

        game.PlayTimeSeconds += seconds;
        SaveLibrary();
        RefreshCards();
    }

    /// <summary>关闭程序时游戏还在运行：把进行中的会话结算掉再退出。</summary>
    private void SettlePlaySessions()
    {
        List<PlaySession> sessions;
        lock (_playSessionGate)
        {
            if (_playSessions.Count == 0) return;
            sessions = _playSessions.Values.ToList();
            _playSessions.Clear();
        }

        var now = DateTime.Now;
        foreach (var session in sessions)
        {
            var seconds = (long)Math.Round((now - session.StartedAt).TotalSeconds);
            if (seconds <= 0) continue;
            var game = _data.Games.FirstOrDefault(g => g.Id == session.GameId);
            if (game != null) game.PlayTimeSeconds += seconds;
        }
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

    private void TogglePin(GameEntry game)
    {
        if (game.Pinned)
        {
            game.Pinned = false;
            game.PinOrder = 0;
        }
        else
        {
            long nextOrder = _data.Games
                .Where(g => g.Pinned)
                .Select(g => g.PinOrder)
                .DefaultIfEmpty(0)
                .Max() + 1;
            game.Pinned = true;
            game.PinOrder = nextOrder;
        }

        SaveLibrary();
        // 等右键菜单完全关闭后再重建卡片，避免鼠标抬起落到新卡片上误触“启动游戏”。
        Dispatcher.BeginInvoke(new Action(RefreshCards), DispatcherPriority.Background);
        ShowToast(game.Pinned ? $"已置顶「{game.Name}」" : $"已取消置顶「{game.Name}」");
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

    /// <summary>主视觉背景就是当前游戏封面：只刷新显示方式和高亮色。</summary>
    private void ApplyBackgroundSettings(bool applyAccentNow)
    {
        HeroArtwork.ImageStretch = BackgroundLibrary.ToStretch(_data.Settings.Background.DisplayMode);
        if (applyAccentNow) ApplyAccentNow();
        else ScheduleAccentRefresh();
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

        var app = Application.Current;
        if (app != null)
        {
            app.Resources["AppAccentBrush"] = accent;
            app.Resources["AppAccentTextBrush"] = text;
            app.Resources["AppAccentSoftBrush"] = soft;
            app.Resources["AppAccentHoverBrush"] = hover;
            app.Resources["AppAccentSelectedBrush"] = selected;
        }
        else
        {
            Resources["AppAccentBrush"] = accent;
            Resources["AppAccentTextBrush"] = text;
            Resources["AppAccentSoftBrush"] = soft;
            Resources["AppAccentHoverBrush"] = hover;
            Resources["AppAccentSelectedBrush"] = selected;
        }

        var tint = new RadialGradientBrush
        {
            Center = new Point(0.78, 0.35),
            GradientOrigin = new Point(0.78, 0.35),
            RadiusX = 0.65,
            RadiusY = 0.8,
        };
        tint.GradientStops.Add(new GradientStop(Color.FromArgb(72, color.R, color.G, color.B), 0));
        tint.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1));
        HeroTint.Background = tint;
        if (_loaded) RefreshRail();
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

    private void OnHeroLaunchClick(object sender, RoutedEventArgs e)
    {
        if (_featured != null) LaunchGame(_featured, false);
    }

    private void OnHeroServerClick(object sender, RoutedEventArgs e)
    {
        if (_featured != null) LaunchGame(_featured, true);
    }

    private void OnHeroFolderClick(object sender, RoutedEventArgs e)
    {
        if (_featured != null) OpenGameFolder(_featured);
    }

    private void OnHeroEditClick(object sender, RoutedEventArgs e)
    {
        if (_featured != null) EditGame(_featured);
    }

    private void OnRailGameClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: GameEntry game })
        {
            _featured = game;
            RefreshHero();
            RefreshRail();
        }
    }

    /// <summary>在主视觉上滚动滚轮：一格切一款游戏，到头循环。</summary>
    private void OnHeroMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_loaded || e.Delta == 0) return;
        e.Handled = true;

        // 只在轮播组（右侧缩略图）内部循环，不跨到列表里其他游戏。
        var games = RailGames();
        if (games.Count == 0) return;

        var index = games.FindIndex(g => g.Id == _featured?.Id);
        if (index < 0) index = 0;
        index = (index + (e.Delta > 0 ? -1 : 1) + games.Count) % games.Count;

        _featured = games[index];
        RefreshHero();
        RefreshRail();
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
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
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

        try
        {
            if (WindowState == WindowState.Maximized)
            {
                var mouse = PointToScreen(e.GetPosition(this));
                var restoreWidth = RestoreBounds.Width > 0 ? RestoreBounds.Width : Width;
                WindowState = WindowState.Normal;
                Left = mouse.X - restoreWidth / 2;
                Top = mouse.Y - 18;
            }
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

        if (WindowState == WindowState.Normal && previous == WindowState.Maximized && _loaded)
        {
            _applyingWindowedSize = true;
            Width = _windowedWidth;
            Height = _windowedHeight;
            _applyingWindowedSize = false;
        }

        UpdateMaximizeGlyph();
    }

    /// <summary>
    /// 主视觉文字、列表标题、卡片区的左右留白按窗口宽度等比缩放：
    /// 宽窗口最多 64px，窄窗口收到 24px，避免小窗口时两侧显得太空。
    /// </summary>
    private void UpdatePagePadding()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        if (width <= 0) return;

        var pad = Math.Clamp(Math.Round(width * 0.032), 20, 56);
        if (Math.Abs(pad - _pagePadding) < 0.5) return;
        _pagePadding = pad;

        // 原布局是「左边 56 / 右边 96」，右侧多出来的 40px 留给缩略图栏。
        var heroRight = pad + 40;
        HeroGamePanel.Margin = new Thickness(pad, 0, heroRight, 46);
        HeroEmptyPanel.Margin = new Thickness(pad, 0, heroRight, 48);
        GamesHeader.Margin = new Thickness(pad, _heroCollapsed ? 74 : 18, pad, 0);
        GamesScroll.Margin = new Thickness(pad, 16, Math.Max(16, pad - 4), 0);
        EmptyPanel.Margin = new Thickness(pad, 16, pad, 26);
        // 缩略图栏和最右侧卡片对齐：卡片右留白是 pad-4，缩略图栏用同一数值。
        RailPanel.Margin = new Thickness(0, 78, Math.Max(16, pad - 4), 0);
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdatePagePadding();
        if (!_loaded || _applyingWindowedSize || WindowState != WindowState.Normal) return;
        _windowedWidth = ActualWidth;
        _windowedHeight = ActualHeight;
        Dispatcher.BeginInvoke(new Action(() => { if (_loaded) RefreshRail(); }), DispatcherPriority.Background);
    }

    private void UpdateMaximizeGlyph()
    {
        if (MaximizeGlyph == null) return;
        MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = WindowState == WindowState.Maximized ? "还原" : "最大化";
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
        else if (e.Key == Key.Escape && AppMenu.IsOpen)
        {
            AppMenu.IsOpen = false;
            e.Handled = true;
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        _toastTimer.Stop();
        _accentTimer.Stop();

        // 最大化时 RestoreBounds 才是用户调过的那份尺寸；普通状态下直接用实际尺寸，
        // 这样无论是拖动边框还是被系统改过尺寸，都能记下来。
        var bounds = WindowState == WindowState.Maximized
            ? RestoreBounds
            : new Rect(Left, Top, ActualWidth, ActualHeight);
        if (bounds.Width >= MinWidth && bounds.Height >= MinHeight)
        {
            _data.Window.Width = bounds.Width;
            _data.Window.Height = bounds.Height;
        }
        _data.Window.Maximized = WindowState == WindowState.Maximized;
        SettlePlaySessions();
        try { _store.Save(_data); } catch { }
    }

    /// <summary>滚动游戏列表：往下滚时收起上方主视觉，滚回顶部时再展开。</summary>
    private void OnGamesScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (!_loaded || _heroAnimating) return;

        var offset = GamesScroll.VerticalOffset;
        if (!_heroCollapsed)
        {
            // 内容本身不够滚动时不折叠，避免列表很空的时候来回抖动。
            if (offset >= HeroCollapseOffset && GamesScroll.ScrollableHeight >= 80)
            {
                SetHeroCollapsed(true);
            }
        }
        else if (offset <= 0.5 && e.VerticalChange < 0)
        {
            SetHeroCollapsed(false);
        }
    }

    private void SetHeroCollapsed(bool collapse)
    {
        if (_heroCollapsed == collapse || _heroAnimating) return;
        _heroCollapsed = collapse;

        var duration = TimeSpan.FromMilliseconds(collapse ? 320 : 380);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var heroTo = new GridLength(collapse ? 0 : 1.08, GridUnitType.Star);
        var headerMargin = new Thickness(_pagePadding, collapse ? 74 : 18, _pagePadding, 0);

        _heroAnimating = true;

        var rowAnimation = new GridLengthAnimation
        {
            From = HeroRow.Height,
            To = heroTo,
            Duration = duration,
            EasingFunction = ease,
        };
        rowAnimation.Completed += (_, _) =>
        {
            HeroRow.BeginAnimation(RowDefinition.HeightProperty, null);
            HeroRow.Height = heroTo;
            GamesHeader.BeginAnimation(FrameworkElement.MarginProperty, null);
            GamesHeader.Margin = headerMargin;
            TopBarScrim.BeginAnimation(OpacityProperty, null);
            TopBarScrim.Opacity = collapse ? 1 : 0;
            _heroAnimating = false;
        };
        HeroRow.BeginAnimation(RowDefinition.HeightProperty, rowAnimation);

        GamesHeader.BeginAnimation(FrameworkElement.MarginProperty,
            new ThicknessAnimation(headerMargin, duration) { EasingFunction = ease });
        TopBarScrim.BeginAnimation(OpacityProperty,
            new DoubleAnimation(collapse ? 1 : 0, TimeSpan.FromMilliseconds(220)));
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
    // 最大化时不要遮住任务栏
    // =====================================================================

    private const int WmGetMinMaxInfo = 0x0024;
    private const int MonitorDefaultToNearest = 0x00000002;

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
        var info = new MinMaxInfo();
        Marshal.StructureToPtr(info, lParam, false);
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return;

        var monitorInfo = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref monitorInfo)) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        var work = monitorInfo.Work;
        var screen = monitorInfo.Monitor;
        info.MaxPosition.X = Math.Abs(work.Left - screen.Left);
        info.MaxPosition.Y = Math.Abs(work.Top - screen.Top);
        info.MaxSize.X = work.Right - work.Left;
        info.MaxSize.Y = work.Bottom - work.Top;
        info.MinTrackSize.X = (int)(MinWidth * dpi.DpiScaleX);
        info.MinTrackSize.Y = (int)(MinHeight * dpi.DpiScaleY);
        Marshal.StructureToPtr(info, lParam, true);
    }
}


