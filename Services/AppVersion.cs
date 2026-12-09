using System.Reflection;

namespace GameLibrary.Services;

/// <summary>程序版本号的统一出口，界面上的版本文字都从这里取，避免各处硬编码。</summary>
public static class AppVersion
{
    private static readonly Version Version =
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0);

    /// <summary>短版本号，例如“1.5”。</summary>
    public static string Short => $"{Version.Major}.{Version.Minor}";

    /// <summary>带 v 前缀的完整版本号（含修订号），例如“v1.5.1”。</summary>
    public static string Display => Full;

    /// <summary>完整版本号，例如“v1.5.1”。</summary>
    public static string Full => $"v{Version.Major}.{Version.Minor}.{Version.Build}";
}
