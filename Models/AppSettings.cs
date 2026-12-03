namespace GameLibrary.Models;

public sealed class AppSettings
{
    public BackgroundSettings Background { get; set; } = new();
}

public sealed class BackgroundSettings
{
    /// <summary>填充 / 适应：主视觉里的游戏封面是铺满裁切，还是完整留边。</summary>
    public string DisplayMode { get; set; } = "填充";

    /// <summary>从当前游戏封面提取主色，用在高亮文字、选中框和环境光上。</summary>
    public bool DynamicColor { get; set; } = false;

    /// <summary>关闭动态配色时使用的高亮色，#RRGGBB。</summary>
    public string AccentColor { get; set; } = "#80A94E";
}
