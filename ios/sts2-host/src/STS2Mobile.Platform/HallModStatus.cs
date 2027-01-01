namespace STS2Mobile.Platform;

/// <summary>Current settings and blockers take precedence over the previous game launch.</summary>
public sealed record HallModStatus(string Text, bool Warning)
{
    public static HallModStatus Describe(ModLibraryItem item, bool masterEnabled, bool pending, ModStartRecord? lastStart)
    {
        if (!item.On) return new("已关闭此模组", false);
        if (!masterEnabled) return new("已选择，需打开模组总开关", false);
        if (item.OffInGame) return new("游戏内已禁用，请在游戏设置的「模组」中开启", true);
        if (item.Refused) return new(Refusal(item.Status), true);
        if (item.Issues.Count > 0)
        {
            string more = item.Issues.Count > 1 ? $"，另有 {item.Issues.Count - 1} 项问题" : "";
            return new(Issue(item.Issues[0]) + more, true);
        }
        if (pending) return new("设置已保存，待下次启动加载", false);

        // A missing or unrelated record is not evidence of a successful launch.
        ModStartResult? previous = lastStart?.Mods.FirstOrDefault(mod => mod.Id == item.Id);
        if (previous == null)
            return lastStart is { ReachedMenu: false }
                ? new("上次启动未到主菜单，暂无此模组记录", true)
                : new("已选择，暂无加载记录", false);

        switch (previous.State)
        {
            case ModStartState.Failed:
                return new(WithReason("上次加载失败", previous.Reason), true);
            case ModStartState.Skipped:
                return new(previous.Reason == "the game's loader left it Disabled."
                    ? "上次被游戏禁用，未加载"
                    : WithReason("上次启动时被跳过", previous.Reason), true);
            case ModStartState.NotReached:
                return new(lastStart!.StoppedIn == item.Id
                    ? "上次启动在加载此模组时中断"
                    : "上次启动中断，未加载到此模组", true);
            case ModStartState.Loaded:
                if (previous.FailedPatches.Count > 0)
                {
                    FailedPatch patch = previous.FailedPatches[0];
                    return new(WithReason($"上次已加载，{previous.FailedPatches.Count} 处补丁失败",
                        string.IsNullOrWhiteSpace(patch.Reason) ? patch.Method : patch.Reason), true);
                }
                if (!lastStart!.ReachedMenu) return new("上次已加载，但启动未到主菜单", true);
                if (previous.RefusedHosts.Count > 0) return new("上次已加载，部分网络请求被拒绝", true);
                if (previous.SteamCalls.Count > 0) return new("上次已加载，曾以你的账号直接请求 Steam", true);
                return new("上次启动已加载", false);
            default:
                return new("上次加载结果未知", true);
        }
    }

    private static string Refusal(string status) => status switch
    {
        "The manifest could not be read. Import its zip again." => "无法读取模组清单，请重新安装",
        "The manifest names a different mod." => "模组清单与目录不符，请重新安装",
        "The mod's code file is missing. Import its zip again." => "缺少模组代码文件，请重新安装",
        "The mod's prepared pack is missing. Import its zip again." => "缺少模组资源包，请重新安装",
        _ => WithReason("无法加载", status),
    };

    // ModDiagnostics currently only exposes the names and version numbers in its message.
    // Keep unknown messages intact if its wording changes.
    private static string Issue(ModIssue issue)
    {
        string text = issue.Text;
        string? Between(string prefix, string suffix) =>
            text.StartsWith(prefix, StringComparison.Ordinal) && text.EndsWith(suffix, StringComparison.Ordinal)
                && text.Length > prefix.Length + suffix.Length ? text[prefix.Length..^suffix.Length] : null;

        return issue.Kind switch
        {
            ModIssueKind.MissingDependency => WithReason("缺少前置模组", Between("Needs ", ", which is not installed.") ?? text),
            ModIssueKind.DisabledDependency when Between("Needs ", ", which is turned off in the game's settings.") is { } inGameName =>
                WithReason("游戏内已禁用前置模组", inGameName),
            ModIssueKind.DisabledDependency => WithReason("请开启前置模组", Between("Needs ", ", which is turned off.") ?? text),
            ModIssueKind.DependencyTooOld => VersionIssue(text, "Needs ", " or later; the installed one is ", "前置模组需要"),
            ModIssueKind.NeedsNewerGame when Between("Its minimum game version (", ") cannot be read, so the game will not load it.") is { } version =>
                WithReason("无法识别最低游戏版本", version),
            ModIssueKind.NeedsNewerGame => VersionIssue(text, "Needs game version ", " or later; this game is ", "游戏需升级至"),
            ModIssueKind.DependencyLoop => WithReason("模组依赖存在循环", Between("Is in or waits on a dependency loop (", "), so the game will not load it.") ?? text),
            _ => WithReason("无法加载", text),
        };
    }

    private static string VersionIssue(string text, string prefix, string separator, string title)
    {
        int split = text.IndexOf(separator, StringComparison.Ordinal);
        if (split <= prefix.Length || !text.StartsWith(prefix, StringComparison.Ordinal)) return WithReason("版本不兼容", text);
        string current = text[(split + separator.Length)..].TrimEnd('.');
        return Brief($"{title} {text[prefix.Length..split]}（当前{(current == "unversioned" ? "版本未知" : " " + current)}）");
    }

    private static string WithReason(string title, string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? title : $"{title} · {Brief(reason)}";

    private static string Brief(string text)
    {
        string line = text.Trim().Split(['\r', '\n'], 2)[0];
        if (line.Length <= 56) return line;
        return line[..(char.IsHighSurrogate(line[55]) ? 55 : 56)] + "…";
    }
}
