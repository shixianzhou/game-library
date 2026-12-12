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
        new PropertyMetadata(false, (d, _) => ((GameListRow)d).UpdateBadges()));

    /// <summary>缩略图右上角的收藏标识。</summary>
    public bool IsFavorite
    {
        get => (bool)GetValue(IsFavoriteProperty);
        set => SetValue(IsFavoriteProperty, value);
    }

    public static readonly DependencyProperty IsPinnedProperty = DependencyProperty.Register(
        nameof(IsPinned), typeof(bool), typeof(GameListRow),
        new PropertyMetadata(false, (d, _) =>
        {
            var row = (GameListRow)d;
            row.UpdateBadges();
            row.UpdatePinBadgeTip();
        }));

    /// <summary>该游戏的封面是否被固定为背景（图钉角标）。</summary>
    public bool IsPinned
    {
        get => (bool)GetValue(IsPinnedProperty);
        set => SetValue(IsPinnedProperty, value);
    }

    public static readonly DependencyProperty CanPinBackdropProperty = DependencyProperty.Register(
        nameof(CanPinBackdrop), typeof(bool), typeof(GameListRow),
        new PropertyMetadata(true, (d, _) => ((GameListRow)d).UpdatePinBadgeTip()));

    /// <summary>当前设置是否允许固定背景（模糊关闭时置灰菜单项）。</summary>
    public bool CanPinBackdrop
    {
        get => (bool)GetValue(CanPinBackdropProperty);
        set => SetValue(CanPinBackdropProperty, value);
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
        row.UpdateBadges();
        row.UpdatePinBadgeTip();
    }

    public void RefreshReadiness() => UpdateBadges();

    /// <summary>
    /// 缩略图右上角三个角标横排：从左到右依次为图钉 → 爱心 → 缺失，整组靠右上角对齐；
    /// 不存在的角标省掉槽位，剩下的往右靠补齐。
    /// </summary>
    private void UpdateBadges()
    {
        if (MissingBadge == null) return;

        const double slot = 21;   // 角标宽 18 + 间距 3
        double right = 3;         // 从右上角起排布，从右往左依次：缺失 → 爱心 → 图钉

        if (Game == null)
        {
            MissingBadge.Visibility = Visibility.Collapsed;
        }
        else
        {
            var ready = LaunchReadiness.TryCheck(Game, out var reason);
            MissingBadge.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            MissingBadge.ToolTip = ready ? null : reason + "\n\n右键可编辑并重新指定启动程序。";
        }
        if (MissingBadge.Visibility == Visibility.Visible)
        {
            MissingBadge.Margin = new Thickness(0, 3, right, 0);
            right += slot;
        }

        FavoriteBadge.Visibility = IsFavorite ? Visibility.Visible : Visibility.Collapsed;
        if (IsFavorite)
        {
            FavoriteBadge.Margin = new Thickness(0, 3, right, 0);
            right += slot;
        }

        PinBadge.Visibility = IsPinned ? Visibility.Visible : Visibility.Collapsed;
        if (IsPinned)
        {
            PinBadge.Margin = new Thickness(0, 3, right, 0);
        }
    }

    /// <summary>图钉角标提示：关模糊时说明固定状态仍在但暂不生效。</summary>
    private void UpdatePinBadgeTip()
    {
        PinBadge.ToolTip = IsPinned
            ? (CanPinBackdrop ? "背景已固定为这款游戏" : "背景已固定，开启模糊封面背景后生效")
            : null;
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
