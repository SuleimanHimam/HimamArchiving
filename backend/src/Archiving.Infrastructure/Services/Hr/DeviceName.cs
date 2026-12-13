namespace Archiving.Infrastructure.Services.Hr;

/// <summary>A browser's long description of itself, cut to the system and the browser.</summary>
internal static class DeviceName
{
    public static string? Of(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent)) return null;
        bool Has(string part) => userAgent.Contains(part, StringComparison.OrdinalIgnoreCase);
        // Order matters: an Android phone also says Linux, an iPhone Mac OS, and every browser Safari.
        var system = Has("Android") ? "Android" : Has("iPhone") ? "iPhone" : Has("iPad") ? "iPad" : Has("Windows") ? "Windows"
            : Has("Mac OS") ? "Mac" : Has("Linux") ? "Linux" : null;
        var browser = Has("Edg") ? "Edge" : Has("SamsungBrowser") ? "Samsung Internet" : Has("OPR") ? "Opera" : Has("Firefox") || Has("FxiOS") ? "Firefox"
            : Has("Chrome") || Has("CriOS") ? "Chrome" : Has("Safari") ? "Safari" : null;
        var name = string.Join(" · ", new[] { system, browser }.OfType<string>());
        return name.Length > 0 ? name : userAgent.Trim()[..Math.Min(userAgent.Trim().Length, 100)];
    }
}
