namespace GameLibrary.Services;

/// <summary>
/// 只校验用户手动指定的启动程序：相对路径按游戏目录补全，文件必须真实存在。
/// 不再扫描目录猜测启动程序。
/// </summary>
public static class ExecutableLocator
{
    /// <summary>校验手动指定的启动程序，并把相对路径补全；不存在时返回 null。</summary>
    public static string? ResolveConfigured(string directory, string configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return null;
        try
        {
            var value = configured.Trim().Trim('"');
            var path = System.IO.Path.IsPathRooted(value)
                ? value
                : System.IO.Path.Combine(directory, value);
            path = System.IO.Path.GetFullPath(path);
            return System.IO.File.Exists(path) ? path : null;
        }
        catch
        {
            return null;
        }
    }
}
