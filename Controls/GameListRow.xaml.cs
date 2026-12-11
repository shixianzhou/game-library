using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GameLibrary.Models;
using GameLibrary.Services;

namespace GameLibrary.Controls;

/// <summary>列表视图中的一行：封面 + 名称 / 状态 / 标签 + 启动按钮。</summary>
public partial class GameListRow : UserControl
{
    public static readonly DependencyProperty GameProperty = DependencyProperty.Register(
        nameof(Game), typeof(GameEntry), typeof(GameListRow),
        new PropertyMetadata(null, OnGameChanged));

    public GameEntry? Game
    {
        get => (GameEntry?)GetValue(GameProperty);
        set => SetValue(GameProperty, value);
    }

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(GameListRow),
        new PropertyMetadata(false));

    /// <summary>当前行是否对应右侧详情面板里显示的游戏。</summary>
    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public static readonly DependencyProperty IsFavoriteProperty = DependencyProperty.Register(
        nameof(IsFavorite), typeof(bool), typeof(GameListRow),
        new PropertyMetadata(false, OnIsFavoriteChanged));

    /// <summary>缩略图右上角的收藏标识。</summary>
    public bool IsFavorite
    {
        get => (bool)GetValue(IsFavoriteProperty);
        set => SetValue(IsFavoriteProperty, value);
    }

    public event EventHandler<GameCardActionEventArgs>? Selected;
    public event EventHandler<GameCardActionEventArgs>? LaunchRequested;
    public event EventHandler<GameCardActionEventArgs>? LaunchServerRequested;
    public event EventHandler<GameCardActionEventArgs>? EditRequested;
    public event EventHandler<GameCardActionEventArgs>? DeleteRequested;
    public event EventHandler<GameCardActionEventArgs>? OpenFolderRequested;

    public GameListRow()
    {
        InitializeComponent();
    }

    private static void OnGameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (GameListRow)d;
        row.DataContext = e.NewValue;
        row.MenuLaunchServer.Visibility = row.Game?.IsSeparated == true ? Visibility.Visible : Visibility.Collapsed;
        row.RowMenu.DataContext = e.NewValue;
        row.UpdateMissingBadge();
    }

    private static void OnIsFavoriteChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (GameListRow)d;
        if (row.FavoriteBadge == null) return;
        row.FavoriteBadge.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
        row.UpdateMissingBadge();
    }

    public void RefreshReadiness() => UpdateMissingBadge();

    private void UpdateMissingBadge()
    {
        if (MissingBadge == null) return;

        // 有收藏标识时把缺失图标挪到它下方，没有时直接占 (3,3)。
        MissingBadge.Margin = IsFavorite ? new Thickness(0, 24, 3, 0) : new Thickness(0, 3, 3, 0);

        if (Game == null)
        {
            MissingBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var ready = LaunchReadiness.TryCheck(Game, out var reason);
        MissingBadge.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        MissingBadge.ToolTip = ready ? null : reason + "\n\n右键可编辑并重新指定启动程序。";
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Game == null) return;

        if (e.ClickCount == 2)
        {
            LaunchRequested?.Invoke(this, new GameCardActionEventArgs(Game));
            e.Handled = true;
            return;
        }

        Selected?.Invoke(this, new GameCardActionEventArgs(Game));
    }

    private void OnLaunchClick(object sender, RoutedEventArgs e)
    {
        if (Game == null) return;
        e.Handled = true;
        LaunchRequested?.Invoke(this, new GameCardActionEventArgs(Game));
    }

    private void OnMenuLaunch(object sender, RoutedEventArgs e)
    {
        if (Game != null) LaunchRequested?.Invoke(this, new GameCardActionEventArgs(Game));
    }

    private void OnMenuLaunchServer(object sender, RoutedEventArgs e)
    {
        if (Game != null) LaunchServerRequested?.Invoke(this, new GameCardActionEventArgs(Game, true));
    }

    private void OnMenuEdit(object sender, RoutedEventArgs e)
    {
        if (Game != null) EditRequested?.Invoke(this, new GameCardActionEventArgs(Game));
    }

    private void OnMenuOpenFolder(object sender, RoutedEventArgs e)
    {
        if (Game != null) OpenFolderRequested?.Invoke(this, new GameCardActionEventArgs(Game));
    }

    private void OnMenuDelete(object sender, RoutedEventArgs e)
    {
        if (Game != null) DeleteRequested?.Invoke(this, new GameCardActionEventArgs(Game));
    }
}
