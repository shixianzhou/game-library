using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GameLibrary.Controls;
using GameLibrary.Models;
using GameLibrary.Services;
using Microsoft.Win32;

namespace GameLibrary;

public partial class SettingsWindow : Window
{
    private readonly LibraryStore _store;
    private readonly MainWindow _main;
    private readonly AppSettings _settings;

    public SettingsWindow(AppSettings settings, LibraryStore store, MainWindow main)
    {
        _store = store;
        _main = main;
        _settings = Clone(settings);

        InitializeComponent();
        VersionText.Text = AppVersion.Display;
        Width = Math.Min(960, Math.Max(820, SystemParameters.WorkArea.Width - 56));
        Height = Math.Min(650, Math.Max(520, SystemParameters.WorkArea.Height - 56));

        SelectDisplayMode(_settings.Background.DisplayMode);
        _accentColor = _settings.Background.AccentColor;
        DynamicColorToggle.IsChecked = _settings.Background.DynamicColor;
        BuildAccentPalette();
        UpdateAccentHint();

        RefreshVersions();
        SelectTab(background: true);
    }

    public AppSettings? ResultSettings { get; private set; }

    private static AppSettings Clone(AppSettings source) => new()
    {
        Background = new BackgroundSettings
        {
            DisplayMode = source.Background.DisplayMode,
            DynamicColor = source.Background.DynamicColor,
            AccentColor = source.Background.AccentColor,
        },
    };

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 居中定位发生在 Loaded 之后，延后一轮再收进工作区（避免高 DPI 下保存按钮被挤出屏幕），
        // 位置定下来之后再取景做磨砂，否则会截到错的区域。
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            ClampToWorkArea();
            FrostedPanel.ClipContent(ContentRoot, 13);
            FrostedPanel.Apply(this, Panel, 14, 0xA0);
            Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }));

        BackgroundNav.Focus();
    }

    private void ClampToWorkArea()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 16);
        Height = Math.Min(Height, area.Height - 16);
        Left = Math.Clamp(Left, area.Left + 8, Math.Max(area.Left + 8, area.Right - Width - 8));
        Top = Math.Clamp(Top, area.Top + 8, Math.Max(area.Top + 8, area.Bottom - Height - 8));
    }

    // =====================================================================
    // 导航
    // =====================================================================

    private void OnBackgroundNavClick(object sender, RoutedEventArgs e) => SelectTab(true);

    private void OnVersionsNavClick(object sender, RoutedEventArgs e) => SelectTab(false);

    private void SelectTab(bool background)
    {
        BackgroundNav.Tag = background ? "selected" : null;
        VersionsNav.Tag = background ? null : "selected";
        BackgroundPanel.Visibility = background ? Visibility.Visible : Visibility.Collapsed;
        VersionsPanel.Visibility = background ? Visibility.Collapsed : Visibility.Visible;
        PageTitle.Text = background ? "背景" : "版本";
        FooterError.Text = "";
        if (!background) RefreshVersions();
    }

    /// <summary>关闭动态配色时可选的高亮色，按绿/蓝/紫/橙/红/青/粉/金排列。</summary>
    private static readonly (string Hex, string Name)[] AccentOptions =
    {
        ("#80A94E", "主题绿"),
        ("#5B9BD5", "蓝"),
        ("#9B7AD6", "紫"),
        ("#E08A3C", "橙"),
        ("#D45B5B", "红"),
        ("#4FB3A6", "青"),
        ("#D67AA0", "粉"),
        ("#C9A227", "金"),
    };

    private string _accentColor = "#80A94E";

    private void BuildAccentPalette()
    {
        AccentPalette.Children.Clear();
        var dynamicColor = DynamicColorToggle.IsChecked == true;

        foreach (var (hex, name) in AccentOptions)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var selected = string.Equals(hex, _accentColor, StringComparison.OrdinalIgnoreCase);

            var dot = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                Background = new SolidColorBrush(color),
                BorderThickness = new Thickness(2),
                BorderBrush = selected ? Brushes.White : Brushes.Transparent,
            };

            // 外圈只负责点击和悬浮描边，不铺底色。
            var host = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(18),
                Background = Brushes.Transparent,
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = dynamicColor ? Cursors.Arrow : Cursors.Hand,
                IsEnabled = !dynamicColor,
                ToolTip = name,
                Child = dot,
            };
            host.Opacity = dynamicColor ? 0.55 : 1;

            if (!dynamicColor)
            {
                host.MouseEnter += (_, _) => dot.BorderBrush = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
                host.MouseLeave += (_, _) => dot.BorderBrush = selected ? Brushes.White : Brushes.Transparent;
                host.MouseLeftButtonUp += (_, _) =>
                {
                    _accentColor = hex;
                    BuildAccentPalette();
                };
            }

            AccentPalette.Children.Add(host);
        }
    }

    private void OnDynamicColorChanged(object sender, RoutedEventArgs e)
    {
        UpdateAccentHint();
        BuildAccentPalette();
    }

    /// <summary>固定色只在关闭动态配色时生效，这里同步色板的可用状态。</summary>
    private void UpdateAccentHint()
    {
        if (AccentHint == null || AccentPalette == null) return;
        var dynamicColor = DynamicColorToggle.IsChecked == true;
        AccentHint.Text = dynamicColor
            ? "已开启：窗口高亮色跟随当前游戏封面变化，下面的色板暂时不生效。"
            : "关闭动态配色后，窗口高亮色固定使用这里的颜色。";
    }

    private void SelectDisplayMode(string mode)
    {
        foreach (var item in DisplayModeCombo.Items)
        {
            if (item is ComboBoxItem { Content: string text } && text == mode)
            {
                DisplayModeCombo.SelectedItem = item;
                return;
            }
        }
        DisplayModeCombo.SelectedIndex = 0;
    }

    // =====================================================================
    // 版本列表
    // =====================================================================

    private void RefreshVersions()
    {
        if (VersionsListPanel == null) return;
        VersionsListPanel.Children.Clear();

        var games = _main.CurrentGames.OrderBy(g => g.AddedAt).ToList();
        VersionsCount.Text = $"共 {games.Count} 个";
        VersionsEmptyPanel.Visibility = games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var game in games)
        {
            var row = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xB3, 0x17, 0x16, 0x14)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x2D, 0x28)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 8),
                ToolTip = game.PrimaryDirectory,
            };

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var artBorder = new Border
            {
                Width = 60,
                Height = 42,
                CornerRadius = new CornerRadius(6),
                ClipToBounds = true,
                Background = new SolidColorBrush(Color.FromRgb(0x0F, 0x0F, 0x0D)),
                Child = new ArtworkView
                {
                    GameName = game.Name,
                    SeedText = game.Id.ToString(),
                    ImagePath = game.CoverPathResolved,
                    DecodeWidth = 160,
                    CornerRadius = 6,
                },
            };
            Grid.SetColumn(artBorder, 0);
            grid.Children.Add(artBorder);

            var info = new StackPanel
            {
                Margin = new Thickness(12, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var titleGrid = new Grid();
            titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var titleColumn = 0;
            var highlightText = (game.Highlight ?? "").Trim();
            if (highlightText.Length > 0)
            {
                var pillText = new TextBlock
                {
                    Text = highlightText,
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                };
                pillText.SetResourceReference(TextBlock.ForegroundProperty, "AppAccentTextBrush");

                var pill = new Border
                {
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(6, 1, 6, 1),
                    Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = pillText,
                };
                pill.SetResourceReference(Border.BackgroundProperty, "AppAccentSoftBrush");
                pill.SetResourceReference(Border.BorderBrushProperty, "AppAccentBrush");
                Grid.SetColumn(pill, 0);
                titleGrid.Children.Add(pill);
                titleColumn = 1;
            }

            var nameText = new TextBlock
            {
                Text = game.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.Bold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(nameText, titleColumn);
            titleGrid.Children.Add(nameText);
            info.Children.Add(titleGrid);
            info.Children.Add(new TextBlock
            {
                Text = $"{game.LastPlayedLabel} · {(game.IsSeparated ? "客户端 + 服务端" : "本地游戏")}"
                       + (game.HasPlayTime ? $" · 已玩 {game.PlayTimeDuration}" : ""),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(0x8D, 0x92, 0x7F)),
                Margin = new Thickness(0, 3, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var folder = new Button
            {
                Style = (Style)FindResource("GhostButton"),
                Content = "目录",
                Height = 30,
                FontSize = 11,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(0, 0, 2, 0),
                ToolTip = string.IsNullOrWhiteSpace(game.PrimaryDirectory)
                    ? "还没有设置游戏目录"
                    : "打开目录：" + game.PrimaryDirectory,
            };
            folder.Click += (_, _) => _main.OpenGameFolderFromSettings(game);
            actions.Children.Add(folder);

            var edit = new Button
            {
                Style = (Style)FindResource("GhostButton"),
                Content = "编辑",
                Height = 30,
                FontSize = 11,
                Padding = new Thickness(10, 0, 10, 0),
            };
            edit.Click += (_, _) =>
            {
                _main.EditGameFromSettings(this, game);
                RefreshVersions();
            };
            actions.Children.Add(edit);

            var remove = new Button
            {
                Style = (Style)FindResource("GhostButton"),
                Content = "移除",
                Height = 30,
                FontSize = 11,
                Padding = new Thickness(8, 0, 8, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(0xD3, 0x7B, 0x70)),
                Margin = new Thickness(2, 0, 0, 0),
            };
            remove.Click += (_, _) =>
            {
                _main.DeleteGameFromSettings(this, game);
                RefreshVersions();
            };
            actions.Children.Add(remove);

            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            row.Child = grid;
            VersionsListPanel.Children.Add(row);
        }
    }

    private void OnAddVersionClick(object sender, RoutedEventArgs e)
    {
        _main.AddGameFromSettings(this);
        RefreshVersions();
    }

    // =====================================================================
    // 保存 / 关闭
    // =====================================================================

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        _settings.Background.DisplayMode =
            DisplayModeCombo.SelectedItem is ComboBoxItem { Content: string mode } ? mode : "填充";
        _settings.Background.DynamicColor = DynamicColorToggle.IsChecked == true;
        _settings.Background.AccentColor = _accentColor;
        ResultSettings = _settings;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnCloseClick(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || IsInsideButton(e.OriginalSource as DependencyObject)) return;
        try { DragMove(); } catch { }
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        var guard = 0;
        while (source != null && guard++ < 20)
        {
            if (source is ButtonBase) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OnSaveClick(sender, e);
            e.Handled = true;
        }
    }
}
