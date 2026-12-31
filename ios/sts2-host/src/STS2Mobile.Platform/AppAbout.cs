using System.Runtime.InteropServices;
using System.Text;

namespace STS2Mobile.Platform;

/// <summary>What the launcher's About, Typography, and Self-Update flows ask iOS for (<c>native/app_version.mm</c> and <c>native/link_prompts.mm</c>).</summary>
public static unsafe class AppAbout
{
    /// <summary>The version and build iOS has for the app, or null off the phone.</summary>
    public static (string Version, string Build)? Version()
    {
        var read = (delegate* unmanaged<byte*>)NativeExports.Find("sts2_app_version");
        if (read == null) return null;
        string[] parts = (Marshal.PtrToStringUTF8((nint)read()) ?? "").Split('\t');
        return parts.Length == 2 ? (parts[0], parts[1]) : null;
    }

    /// <summary>Readable CoreText Chinese system font path on iOS / macOS (e.g. PingFang.ttc), or empty when unavailable.</summary>
    public static string SystemCjkFontPath()
    {
        var read = (delegate* unmanaged<byte*>)NativeExports.Find("sts2_cjk_font_path");
        if (read == null) return "";
        return Marshal.PtrToStringUTF8((nint)read()) ?? "";
    }

    public static bool RequestStorePage()
    {
        var prompt = (delegate* unmanaged<int>)NativeExports.Find("sts2_request_store_page");
        return prompt != null && prompt() != 0;
    }

    public static bool RequestReleasesPage()
    {
        var prompt = (delegate* unmanaged<int>)NativeExports.Find("sts2_request_releases_page");
        return prompt != null && prompt() != 0;
    }

    public static bool RequestAppStorePage(uint appId)
    {
        var prompt = (delegate* unmanaged<uint, int>)NativeExports.Find("sts2_request_app_store_page");
        if (prompt != null) return prompt(appId) != 0;
        return RequestStorePage();
    }

    public static bool RequestNexusModsPage(uint appId)
    {
        var prompt = (delegate* unmanaged<uint, int>)NativeExports.Find("sts2_request_nexus_mods_page");
        return prompt != null && prompt(appId) != 0;
    }

    public static void StartUpdateCheck()
    {
        var call = (delegate* unmanaged<void>)NativeExports.Find("sts2_updater_check_start");
        if (call != null) call();
    }

    public static string PollUpdateStatusJson()
    {
        var call = (delegate* unmanaged<byte*>)NativeExports.Find("sts2_updater_poll_json");
        if (call == null) return "{\"state\":\"idle\"}";
        return Marshal.PtrToStringUTF8((nint)call()) ?? "{\"state\":\"idle\"}";
    }

    public static int InstallUpdateViaSideStore(string releaseTag, bool preferCnb)
    {
        var call = (delegate* unmanaged<byte*, int, int>)NativeExports.Find("sts2_updater_install_sidestore");
        if (call == null || string.IsNullOrWhiteSpace(releaseTag)) return 0;
        byte[] utf8 = Encoding.UTF8.GetBytes(releaseTag + '\0');
        fixed (byte* ptr = utf8)
        {
            return call(ptr, preferCnb ? 1 : 0);
        }
    }

    public static bool IsOnCellularNetwork()
    {
        string? forced = Environment.GetEnvironmentVariable("STEAMUX_FORCE_CELLULAR");
        if (forced == "1") return true;
        if (forced == "0") return false;
        var call = (delegate* unmanaged<int>)NativeExports.Find("sts2_network_is_cellular");
        return call != null && call() != 0;
    }

    /// <summary>Live fraction [0..0.78] of window height occluded from the bottom by the iOS keyboard (including IME candidate bar).</summary>
    public static double KeyboardBottomFraction()
    {
        string? forced = Environment.GetEnvironmentVariable("STEAMUX_TEST_KEYBOARD_FRACTION");
        if (!string.IsNullOrWhiteSpace(forced) &&
            double.TryParse(forced, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double fv) &&
            fv >= 0.0 && fv <= 0.78)
        {
            return fv;
        }
        var call = (delegate* unmanaged<double>)NativeExports.Find("sts2_keyboard_bottom_fraction");
        return call != null ? Math.Clamp(call(), 0.0, 0.78) : 0.0;
    }

    public static bool OpenNexusWebFlow(string url, string title)
    {
        var call = (delegate* unmanaged<byte*, byte*, int>)NativeExports.Find("sts2_nexus_web_open");
        if (call == null || string.IsNullOrWhiteSpace(url)) return false;
        byte[] u = Encoding.UTF8.GetBytes(url + '\0');
        byte[] t = Encoding.UTF8.GetBytes((title ?? "Nexus Mods") + '\0');
        fixed (byte* pu = u)
        fixed (byte* pt = t)
        {
            return call(pu, pt) != 0;
        }
    }

    public static string PollNexusWebFlowJson(bool consumeTerminal = true)
    {
        var call = (delegate* unmanaged<int, byte*>)NativeExports.Find("sts2_nexus_web_poll_json");
        if (call == null) return "{\"state\":\"idle\"}";
        return Marshal.PtrToStringUTF8((nint)call(consumeTerminal ? 1 : 0)) ?? "{\"state\":\"idle\"}";
    }

    public static void CloseNexusWebFlow()
    {
        var call = (delegate* unmanaged<void>)NativeExports.Find("sts2_nexus_web_close");
        if (call != null) call();
    }
}
