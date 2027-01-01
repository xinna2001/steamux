namespace STS2Mobile.Platform.Tests;

public sealed class HallModStatusTests
{
    private static readonly ModLibraryItem Item = new("A", "Mod A", "Prepared for this launch");
    private static readonly ModStartResult Loaded = new("A", "Mod A", ModStartState.Loaded);
    private static readonly ModStartRecord Previous = new(DateTimeOffset.UnixEpoch, true, [Loaded]);

    private static HallModStatus Describe(ModLibraryItem item) => HallModStatus.Describe(item, true, false, Previous);

    private static HallModStatus FromResult(ModStartResult result, bool reachedMenu = true) =>
        HallModStatus.Describe(Item, true, false, Previous with { ReachedMenu = reachedMenu, Mods = [result] });

    [Fact]
    public void WorkshopReplacementKeepsTheUsersDisabledChoiceDespiteAnEarlierSuccessfulLoad()
    {
        var selection = ModSelectionSettings.Empty.WithEnabled("A", false).Added("A", new ModWorkshopRecord(7, 2, 3));
        var status = HallModStatus.Describe(Item with { On = selection.IsEnabled("A") }, true, true, Previous);
        Assert.Equal(new HallModStatus("已关闭此模组", false), status);
    }

    [Fact]
    public void MasterSwitchAndGameSettingsTakePriorityOverPendingAndPreviousSuccess()
    {
        var item = Item with { OffInGame = true };
        Assert.Contains("总开关", HallModStatus.Describe(item, false, true, Previous).Text);
        Assert.Equal(new HallModStatus("游戏内已禁用，请在游戏设置的「模组」中开启", true),
            HallModStatus.Describe(item, true, true, Previous));
    }

    [Fact]
    public void PendingAndUnknownAreNeverReportedAsLoaded()
    {
        Assert.Contains("待下次启动", HallModStatus.Describe(Item, true, true, Previous).Text);
        var expected = new HallModStatus("已选择，暂无加载记录", false);
        Assert.Equal(expected, HallModStatus.Describe(Item, true, false, null));
        Assert.Equal(expected, FromResult(Loaded with { Id = "B" }));
        Assert.Equal(new HallModStatus("上次启动已加载", false), Describe(Item));
    }

    [Fact]
    public void BrokenPackageCarriesTheRepairReason()
    {
        var status = Describe(Item with { Refused = true, Status = "The mod's prepared pack is missing. Import its zip again." });
        Assert.True(status.Warning);
        Assert.Contains("缺少模组资源包", status.Text);
        Assert.Contains("未知格式", Describe(Item with { Refused = true, Status = "未知格式" }).Text);
    }

    [Theory]
    [InlineData(ModIssueKind.MissingDependency, "缺少前置模组", "BaseLib")]
    [InlineData(ModIssueKind.DisabledDependency, "请开启前置模组", "基础库")]
    [InlineData(ModIssueKind.DependencyTooOld, "基础库 2.0", "1.0")]
    [InlineData(ModIssueKind.NeedsNewerGame, "0.120.0", "0.111.1")]
    [InlineData(ModIssueKind.DependencyLoop, "循环", "BaseLib")]
    public void DiagnosticsKeepTheAffectedModAndVersions(ModIssueKind kind, string expected, string detail)
    {
        var mods = new List<ModManifestInfo>
        {
            new("A", "Mod A", "1.0", [new("BaseLib", "2.0")], "0.120.0"),
        };
        if (kind != ModIssueKind.MissingDependency)
            mods.Add(new("BaseLib", "基础库", "1.0", [new("A", null)], null));
        var disabled = new HashSet<string>();
        if (kind == ModIssueKind.DisabledDependency) disabled.Add("BaseLib");
        var issue = ModDiagnostics.Check(mods, disabled, "0.111.1").Single(i => i.ModId == "A" && i.Kind == kind);
        var status = HallModStatus.Describe(Item with { Issues = [issue] }, true, true, Previous);
        Assert.True(status.Warning);
        Assert.Contains(expected, status.Text);
        Assert.Contains(detail, status.Text);
    }

    [Theory]
    [InlineData(ModStartState.Skipped, "跳过")]
    [InlineData(ModStartState.Failed, "失败")]
    public void LoaderProblemsIncludeTheFirstLineOfTheCause(ModStartState state, string expected)
    {
        var status = FromResult(Loaded with { State = state, Reason = "依赖不满足\n详细日志" });
        Assert.True(status.Warning);
        Assert.Contains(expected, status.Text);
        Assert.Contains("依赖不满足", status.Text);
        Assert.DoesNotContain("详细日志", status.Text);
    }

    [Fact]
    public void IncompleteLaunchIsDistinguishedFromAModThatWasNotReached()
    {
        var pending = Loaded with { State = ModStartState.NotReached };
        var record = Previous with { ReachedMenu = false, Mods = [pending with { Id = "B" }, pending] };
        Assert.Contains("未加载到", HallModStatus.Describe(Item, true, false, record).Text);
        Assert.Contains("加载此模组时中断", FromResult(pending, false).Text);
        Assert.Contains("未到主菜单", FromResult(Loaded, false).Text);
        Assert.True(FromResult(Loaded, false).Warning);
    }

    [Fact]
    public void PartialPatchFailureAndNetworkWarningsAreNotReportedAsCleanSuccess()
    {
        var partial = FromResult(Loaded with { FailedPatches = [new("Example", "方法不存在")] });
        Assert.True(partial.Warning);
        Assert.Contains("补丁失败", partial.Text);
        Assert.Contains("方法不存在", partial.Text);
        Assert.True(FromResult(Loaded with { RefusedHosts = ["example.invalid"] }).Warning);
        Assert.True(FromResult(Loaded with { SteamCalls = ["Request"] }).Warning);
    }

    [Fact]
    public void PrerequisiteDisabledInGameMarksDependentModAsBlockedBeforeLaunch()
    {
        var mods = new List<ModManifestInfo>
        {
            new("BaseLib", "基础库", "1.0", [], null),
            new("ChildMod", "子模组", "1.0", [new("BaseLib", null)], null),
        };
        var issues = ModDiagnostics.Check(mods, new HashSet<string>(), "0.115.0", new HashSet<string> { "BaseLib" });
        var childIssue = Assert.Single(issues);
        Assert.Equal("ChildMod", childIssue.ModId);
        Assert.Equal(ModIssueKind.DisabledDependency, childIssue.Kind);
        var status = HallModStatus.Describe(Item with { Id = "ChildMod", Issues = [childIssue] }, true, true, Previous);
        Assert.True(status.Warning);
        Assert.Contains("游戏内已禁用前置模组", status.Text);
        Assert.Contains("基础库", status.Text);
    }
}
