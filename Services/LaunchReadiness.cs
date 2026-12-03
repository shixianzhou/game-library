using System.IO;
using GameLibrary.Models;

namespace GameLibrary.Services;

/// <summary>
/// 判断一款游戏当前能否启动，只做廉价的路径校验，不扫描游戏目录：
/// 1. 主目录（分离模式为客户端目录）已设置且存在；
/// 2. 必须手动指定启动程序（exe / bat / cmd），且该路径存在。
/// 没有指定启动程序时一律视为不能启动，卡片上会提示程序缺失。
/// </summary>
public static class LaunchReadiness
{
    public static bool TryCheck(GameEntry game, out string reason)
    {
        reason = "";

        var directory = game.PrimaryDirectory;
        if (string.IsNullOrWhiteSpace(directory))
        {
            reason = "还没有设置游戏目录。";
            return false;
        }

        if (!Directory.Exists(directory))
        {
            reason = "找不到游戏目录：\n" + directory;
            return false;
        }

        var configured = game.ExecutableFor(false);
        if (string.IsNullOrWhiteSpace(configured))
        {
            reason = "还没有设置启动程序。";
            return false;
        }

        if (ExecutableLocator.ResolveConfigured(directory, configured) == null)
        {
            reason = "找不到启动程序：\n" + configured;
            return false;
        }

        return true;
    }

    public static bool IsReady(GameEntry game) => TryCheck(game, out _);
}
