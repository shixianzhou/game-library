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
        new PropertyMetadata(false, (d, e) =>
        {
            var card = (GameCard)d;
            card.FavoriteBadge.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
            card.UpdateMissingBadge();
        }));

    /// <summary>封面右上角的收藏标识。</summary>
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

    public GameCard()
    {
        InitializeComponent();
        CardBorder.SizeChanged += (_, _) => ApplyCardClip();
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
        card.UpdateMissingBadge();
    }

    /// <summary>外部改过启动程序后，让卡片重新判断一次是否缺失。</summary>
    public void RefreshReadiness() => UpdateMissingBadge();

    /// <summary>目录或手动指定的启动程序不存在时，在封面上提示“程序缺失”。</summary>
    private void UpdateMissingBadge()
    {
        // 收藏爱心在 (8,8)，缺失图标与它同列垂直对齐：有爱心时下移 32px，没有爱心时占爱心位置。
        MissingBadge.Margin = IsFavorite ? new Thickness(0, 40, 8, 0) : new Thickness(0, 8, 8, 0);

        if (Game == null)
        {
            MissingBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var ready = LaunchReadiness.TryCheck(Game, out var reason);
        MissingBadge.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        MissingBadge.ToolTip = ready ? null : reason + "\n\n右键卡片可编辑并重新指定启动程序。";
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
