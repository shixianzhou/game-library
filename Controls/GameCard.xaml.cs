using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using GameLibrary.Models;
using GameLibrary.Services;

namespace GameLibrary.Controls;

public sealed class GameCardActionEventArgs : EventArgs
{
    public GameCardActionEventArgs(GameEntry game, bool server = false)
    {
        Game = game;
        Server = server;
    }

    public GameEntry Game { get; }
    public bool Server { get; }
}

public partial class GameCard : UserControl
{
    public static readonly DependencyProperty GameProperty = DependencyProperty.Register(
        nameof(Game), typeof(GameEntry), typeof(GameCard),
        new PropertyMetadata(null, OnGameChanged));

    public GameEntry? Game
    {
        get => (GameEntry?)GetValue(GameProperty);
        set => SetValue(GameProperty, value);
    }

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(GameCard),
        new PropertyMetadata(false));

    /// <summary>当前卡片是否对应右侧详情面板里显示的游戏。</summary>
    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    public static readonly DependencyProperty IsFavoriteProperty = DependencyProperty.Register(
        nameof(IsFavorite), typeof(bool), typeof(GameCard),
        new PropertyMetadata(false, (d, _) => ((GameCard)d).UpdateBadges()));

    /// <summary>封面右上角的收藏标识。</summary>
    public bool IsFavorite
    {
        get => (bool)GetValue(IsFavoriteProperty);
        set => SetValue(IsFavoriteProperty, value);
    }

    public static readonly DependencyProperty IsPinnedProperty = DependencyProperty.Register(
        nameof(IsPinned), typeof(bool), typeof(GameCard),
        new PropertyMetadata(false, (d, _) =>
        {
            var card = (GameCard)d;
            card.UpdateBadges();
            card.UpdatePinBadgeTip();
        }));

    /// <summary>该游戏的封面是否被固定为背景（图钉角标）。</summary>
    public bool IsPinned
    {
        get => (bool)GetValue(IsPinnedProperty);
        set => SetValue(IsPinnedProperty, value);
    }

    public static readonly DependencyProperty CanPinBackdropProperty = DependencyProperty.Register(
        nameof(CanPinBackdrop), typeof(bool), typeof(GameCard),
        new PropertyMetadata(true, (d, _) => ((GameCard)d).UpdatePinBadgeTip()));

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

    public GameCard()
    {
        InitializeComponent();
        CardBorder.SizeChanged += (_, _) => ApplyCardClip();
    }

    /// <summary>悬浮时整卡轻微浮起：放大 + 描边柔光，选中描边随根 Grid 一起缩放。</summary>
    private void OnMouseEnter(object sender, MouseEventArgs e) => AnimateHover(1.03, 0.28);

    private void OnMouseLeave(object sender, MouseEventArgs e) => AnimateHover(1.0, 0.0);

    private void AnimateHover(double scale, double glowOpacity)
    {
        var duration = TimeSpan.FromMilliseconds(150);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(scale, duration) { EasingFunction = easing });
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(scale, duration) { EasingFunction = easing });
        GlowBorder.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(glowOpacity, duration) { EasingFunction = easing });
    }

    private void ApplyCardClip()
    {
        var w = CardBorder.ActualWidth;
        var h = CardBorder.ActualHeight;
        if (w <= 0 || h <= 0) return;
        CardBorder.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 10, 10);
    }

    private static void OnGameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (GameCard)d;
        card.DataContext = e.NewValue;
        card.ServerButton.Visibility = card.Game?.IsSeparated == true ? Visibility.Visible : Visibility.Collapsed;
        card.MenuLaunchServer.Visibility = card.ServerButton.Visibility;
        card.CardMenu.DataContext = e.NewValue;
        card.UpdateBadges();
        card.UpdatePinBadgeTip();
    }

    /// <summary>外部改过启动程序后，让卡片重新判断一次是否缺失。</summary>
    public void RefreshReadiness() => UpdateBadges();

    /// <summary>
    /// 右上角三个角标统一排布：图钉占最上，爱心次之，缺失最后；
    /// 谁不存在就省掉它的槽位、后面的依次上移补齐。
    /// </summary>
    private void UpdateBadges()
    {
        const double slot = 32;
        double top = 8;

        PinBadge.Visibility = IsPinned ? Visibility.Visible : Visibility.Collapsed;
        if (IsPinned) top += slot;

        FavoriteBadge.Visibility = IsFavorite ? Visibility.Visible : Visibility.Collapsed;
        if (IsFavorite)
        {
            FavoriteBadge.Margin = new Thickness(0, top, 8, 0);
            top += slot;
        }

        if (Game == null)
        {
            MissingBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var ready = LaunchReadiness.TryCheck(Game, out var reason);
        MissingBadge.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        MissingBadge.Margin = new Thickness(0, top, 8, 0);
        MissingBadge.ToolTip = ready ? null : reason + "\n\n右键卡片可编辑并重新指定启动程序。";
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
            // 双击直接启动，符合启动器的习惯；编辑走右键菜单或详情面板。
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

    private void OnServerClick(object sender, RoutedEventArgs e)
    {
        if (Game == null) return;
        e.Handled = true;
        LaunchServerRequested?.Invoke(this, new GameCardActionEventArgs(Game, true));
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
