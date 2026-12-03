using System.Windows.Media;

namespace GameLibrary.Services;

/// <summary>主视觉背景就是当前游戏封面，这里只负责把「显示方式」翻译成拉伸规则。</summary>
public static class BackgroundLibrary
{
    public static Stretch ToStretch(string displayMode) => displayMode switch
    {
        "适应" => Stretch.Uniform,
        _ => Stretch.UniformToFill,
    };
}
