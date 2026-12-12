using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GameLibrary.Models;

namespace GameLibrary.Controls;

/// <summary>
/// 统计页：所有数据来自 LibraryData 的累计时长、最近游玩与 PlayRecords 会话记录。
/// 纯展示控件，不持有修改逻辑，由 MainWindow 在切页与会话结算后调用 Refresh。
/// </summary>
public partial class StatsPanel : UserControl
{
    private sealed class MonthBar
    {
        public string Month { get; set; } = "";
        public string Label { get; set; } = "";
        public double BarHeight { get; set; }
    }

    private sealed class RankRow
    {
        public int Rank { get; set; }
        public string Name { get; set; } = "";
        public double BarWidth { get; set; }
        public string Duration { get; set; } = "";
    }

    public StatsPanel()
    {
        InitializeComponent();
    }

    /// <summary>用当前库数据刷新全部统计。</summary>
    public void Refresh(LibraryData data)
    {
        var games = data.Games ?? new List<GameEntry>();

        TotalGamesText.Text = games.Count.ToString();

        var totalSeconds = games.Sum(g => g.PlayTimeSeconds);
        TotalTimeText.Text = FormatHours(totalSeconds);

        var now = DateTime.Now;
        var monthSeconds = SumRecords(data.PlayRecords, now.Year, now.Month);
        MonthTimeText.Text = FormatHours(monthSeconds);

        var topGame = games.Where(g => g.PlayTimeSeconds > 0)
            .OrderByDescending(g => g.PlayTimeSeconds)
            .FirstOrDefault();
        TopGameText.Text = topGame?.Name ?? "—";

        RefreshCheckIn(data.PlayRecords, now);
        RefreshMonthlyBars(data.PlayRecords, now);
        RefreshRanking(games);
    }

    // 热力图：格子高度固定、宽度随列自适应铺满（对应图例的 11px 方块）
    private const double Cell = 11;

    // 5 档配色的资源 key，由 MainWindow.ApplyAccent 根据主亮色派生，随换色自动更新。
    private static readonly string[] LevelBrushKeys =
    {
        "HeatmapBrush0", "HeatmapBrush1", "HeatmapBrush2", "HeatmapBrush3", "HeatmapBrush4",
    };

    private void RefreshCheckIn(List<PlayRecord>? records, DateTime now)
    {
        // 按本地日期聚合每天的游玩秒数
        var byDay = new Dictionary<DateTime, long>();
        if (records != null)
        {
            foreach (var r in records)
            {
                var day = r.StartedAt.Date;
                byDay.TryGetValue(day, out var prev);
                byDay[day] = prev + r.Seconds;
            }
        }

        // 自然年视图：从今年 1 月 1 日所在周（周一为起点）排到本周，1 月贴左边、不留白
        var today = now.Date;
        var yearStart = new DateTime(now.Year, 1, 1);
        var startDow = ((int)yearStart.DayOfWeek + 6) % 7; // 周一=0
        var startMonday = yearStart.AddDays(-startDow);
        var weeks = (today - startMonday).Days / 7 + 1; // 1月1日所在周到本周的总列数

        // 时长分档：按当天时长相对「2 小时」缩放，最多到 4 档
        static int Level(long seconds)
        {
            if (seconds <= 0) return 0;
            var hours = seconds / 3600.0;
            if (hours < 0.5) return 1;
            if (hours < 1.5) return 2;
            if (hours < 3) return 3;
            return 4;
        }

        var grid = HeatmapGrid;
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        grid.ColumnDefinitions.Clear();

        // 列 = 周（等分铺满可用宽度），行 = 7 天（周一到周日，行高固定）
        for (var w = 0; w < weeks; w++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var d = 0; d < 7; d++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Cell + 3) });

        var labelRow = new RowDefinition { Height = GridLength.Auto };
        grid.RowDefinitions.Insert(0, labelRow);

        // 月份标签：左对齐锚定在该月第一周的列上（GitHub 做法）。
        // 相邻标签间距 = 前一个月周数，恒定均匀；12月虽短也不影响与11月的间隔。
        void AddMonthLabel(int month, int col)
        {
            var label = new TextBlock
            {
                Text = month + "月",
                FontSize = 10.5,
                Foreground = (Brush)FindResource("MutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(label, 0);
            Grid.SetColumn(label, col);
            // 跨 3 列只为给「N月」文字留够宽度，左对齐仍锚定在月初列，不影响间距
            Grid.SetColumnSpan(label, Math.Min(3, weeks - col));
            grid.Children.Add(label);
        }

        var lastMonth = -1;
        for (var w = 0; w < weeks; w++)
        {
            var weekMonday = startMonday.AddDays(w * 7);
            var mid = weekMonday.AddDays(3);
            if (mid.Month != lastMonth)
            {
                AddMonthLabel(mid.Month, w);
                lastMonth = mid.Month;
            }
        }

        // 格子
        for (var w = 0; w < weeks; w++)
        {
            for (var d = 0; d < 7; d++)
            {
                var date = startMonday.AddDays(w * 7 + d);
                if (date > today) continue; // 未来的日子留空

                byDay.TryGetValue(date, out var seconds);
                var level = Level(seconds);
                var cell = new Border
                {
                    Height = Cell,
                    Margin = new Thickness(1.5, 0, 1.5, 0),
                    CornerRadius = new CornerRadius(2),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    ToolTip = seconds > 0
                        ? $"{date:M月d日} · {FormatHours(seconds)}"
                        : $"{date:M月d日} · 未游玩",
                };
                cell.SetResourceReference(Border.BackgroundProperty, LevelBrushKeys[level]);
                Grid.SetRow(cell, d + 1);
                Grid.SetColumn(cell, w);
                grid.Children.Add(cell);
            }
        }

        // 连续天数：今天有记录从今天算，否则从昨天算
        var streak = 0;
        var cursor = byDay.ContainsKey(today) ? today : today.AddDays(-1);
        while (byDay.ContainsKey(cursor))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }
        StreakText.Text = $"连续 {streak} 天";

        var activeDays = records == null ? 0 : records
            .Where(r => r.StartedAt.Year == now.Year && r.StartedAt.Month == now.Month)
            .Select(r => r.StartedAt.Date)
            .Distinct()
            .Count();
        ActiveDaysText.Text = $"本月活跃 {activeDays} 天";
    }

    private static long SumRecords(IEnumerable<PlayRecord>? records, int year, int month)
    {
        if (records == null) return 0;
        return records.Where(r => r.StartedAt.Year == year && r.StartedAt.Month == month)
            .Sum(r => r.Seconds);
    }

    private void RefreshMonthlyBars(List<PlayRecord>? records, DateTime now)
    {
        var months = new List<(int Year, int Month)>();
        for (var i = 11; i >= 0; i--)
        {
            var d = new DateTime(now.Year, now.Month, 1).AddMonths(-i);
            months.Add((d.Year, d.Month));
        }

        var values = months.Select(m => SumRecords(records, m.Year, m.Month)).ToList();
        var max = values.Count == 0 ? 0 : values.Max();
        const double maxHeight = 144;

        var bars = new List<MonthBar>();
        for (var i = 0; i < months.Count; i++)
        {
            var (year, month) = months[i];
            bars.Add(new MonthBar
            {
                Month = month + "月",
                Label = $"{year}年{month}月 · {FormatHours(values[i])}",
                BarHeight = max <= 0 ? 0 : Math.Max(values[i] > 0 ? 2 : 0, values[i] / (double)max * maxHeight),
            });
        }
        MonthlyBars.ItemsSource = bars;
    }

    private void RefreshRanking(List<GameEntry> games)
    {
        var ranked = games.Where(g => g.PlayTimeSeconds > 0)
            .OrderByDescending(g => g.PlayTimeSeconds)
            .Take(8)
            .ToList();

        var max = ranked.Count == 0 ? 0 : ranked[0].PlayTimeSeconds;
        const double maxWidth = 260;

        RankingList.ItemsSource = ranked.Select((g, i) => new RankRow
        {
            Rank = i + 1,
            Name = g.Name,
            BarWidth = max <= 0 ? 0 : Math.Max(2, g.PlayTimeSeconds / (double)max * maxWidth),
            Duration = FormatHours(g.PlayTimeSeconds),
        }).ToList();

        RankingEmptyText.Visibility = ranked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>把秒数写成「N 时 / N 分钟」，与列表里的口径保持一致。</summary>
    private static string FormatHours(long seconds)
    {
        if (seconds <= 0) return "0 时";
        var minutes = (int)(seconds / 60);
        if (minutes < 60) return minutes < 1 ? "不足 1 分" : minutes + " 分钟";
        var hours = minutes / 60;
        var rest = minutes % 60;
        return rest > 0 ? $"{hours} 时 {rest} 分" : $"{hours} 时";
    }
}
