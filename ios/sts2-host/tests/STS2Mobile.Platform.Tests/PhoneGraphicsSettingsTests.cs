using System.Text.Json;

namespace STS2Mobile.Platform.Tests;

public sealed class PhoneGraphicsSettingsTests : IDisposable
{
    private static readonly PhoneGraphicsSettings Defaults = PhoneGraphicsSettings.Default;
    private readonly string _directory = Directory.CreateTempSubdirectory("sts2-phone-graphics-").FullName;
    private string SettingsFile => Path.Combine(_directory, PhoneGraphicsSettings.FileName);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static readonly PhoneGraphicsSettings Off = Defaults.WithPreset(BatteryPreset.Off);

    [Fact]
    public void DefaultsAreCrispNativeOffPresetWithSafeAreaAndMutedHaptics()
    {
        Assert.Equal(BatteryPreset.Off, Defaults.Preset);
        Assert.Equal(RenderResolution.Full, Defaults.Resolution);
        Assert.Equal(ScreenFit.SafeArea, Defaults.ScreenFit);
        Assert.False(Defaults.HapticsEnabled);
    }

    [Fact]
    public void OffKeepsTheGamesBehaviour()
    {
        Assert.Equal(BatteryPreset.Off, Off.Preset);
        Assert.Equal(1, Off.ResolutionFactor);
    }

    [Fact]
    public void BalancedPreset()
    {
        var balanced = Off.WithPreset(BatteryPreset.Balanced);
        Assert.True(balanced is { Resolution: RenderResolution.Reduced, LowerIdleFrameRate: false, CoolDownWhenHot: true, Preset: BatteryPreset.Balanced });
    }

    [Fact]
    public void MaximumPreset()
    {
        var maximum = Off.WithPreset(BatteryPreset.Maximum);
        Assert.True(maximum is { Resolution: RenderResolution.Low, LowerIdleFrameRate: true, CoolDownWhenHot: true, Preset: BatteryPreset.Maximum });
    }

    [Fact]
    public void OtherCombinationsAreCustom()
    {
        Assert.Equal(BatteryPreset.Custom, (Off with { LowerIdleFrameRate = true }).Preset);
        Assert.Equal(Defaults, Defaults.WithPreset(BatteryPreset.Custom));
    }

    [Fact]
    public void MissingFileGivesTheDefaults() => Assert.Equal(Defaults, PhoneGraphicsSettings.Load(SettingsFile));

    [Fact]
    public void SettingsSurviveSaveAndLoad()
    {
        var chosen = Defaults.WithPreset(BatteryPreset.Off) with { MsaaCleared = true };
        chosen.Save(SettingsFile);
        Assert.Equal(chosen, PhoneGraphicsSettings.Load(SettingsFile));
        Assert.False(File.Exists(SettingsFile + ".partial"));
    }

    [Fact]
    public void NativeReaderGetsAPlainRenderScale()
    {
        Defaults.WithPreset(BatteryPreset.Maximum).Save(SettingsFile);
        var saved = JsonDocument.Parse(File.ReadAllText(SettingsFile)).RootElement;
        Assert.Equal(0.6667, saved.GetProperty("renderScale").GetDouble(), 1e-9);
    }

    [Fact]
    public void UnreadableFileGivesTheDefaults()
    {
        File.WriteAllText(SettingsFile, "{ not json");
        Assert.Equal(Defaults, PhoneGraphicsSettings.Load(SettingsFile));
    }

    [Fact]
    public void WronglyTypedValuesFallBackOneByOne()
    {
        File.WriteAllText(SettingsFile, "{\"resolution\":\"reduced\",\"coolDownWhenHot\":\"yes\"}");
        Assert.True(PhoneGraphicsSettings.Load(SettingsFile) is { Resolution: RenderResolution.Reduced, CoolDownWhenHot: false, PortraitMode: false, PortraitDefault: false });
    }

    [Fact]
    public void PortraitSettingsRoundTripAndKeepBatteryPresetsIndependent()
    {
        var portraitOnly = Defaults.WithPortraitMode(true);
        Assert.True(portraitOnly is { PortraitMode: true, PortraitDefault: false, StartInPortrait: false, Preset: BatteryPreset.Off });
        portraitOnly.Save(SettingsFile);
        Assert.Equal(portraitOnly, PhoneGraphicsSettings.Load(SettingsFile));

        var portraitAtLaunch = portraitOnly.WithPortraitDefault(true);
        Assert.True(portraitAtLaunch is { PortraitMode: true, PortraitDefault: true, StartInPortrait: true, Preset: BatteryPreset.Off });
        Assert.True(portraitAtLaunch.WithPreset(BatteryPreset.Balanced) is { PortraitMode: true, PortraitDefault: true, Preset: BatteryPreset.Balanced });
        portraitAtLaunch.Save(SettingsFile);
        Assert.Equal(portraitAtLaunch, PhoneGraphicsSettings.Load(SettingsFile));

        var backToLandscape = portraitAtLaunch.WithPortraitMode(false);
        Assert.True(backToLandscape is { PortraitMode: false, PortraitDefault: false, StartInPortrait: false });
    }

    [Fact]
    public void PortraitDefaultIsClearedOnLoadWhenPortraitModeIsOff()
    {
        File.WriteAllText(SettingsFile, "{\"resolution\":\"low\",\"portraitMode\":false,\"portraitDefault\":true}");
        Assert.True(PhoneGraphicsSettings.Load(SettingsFile) is { PortraitMode: false, PortraitDefault: false, StartInPortrait: false, ScreenFit: ScreenFit.SafeArea });
    }

    [Fact]
    public void ScreenFitRoundTripsAndStaysIndependentOfBatteryPresets()
    {
        var full = Defaults with { ScreenFit = ScreenFit.FullScreen };
        Assert.Equal(BatteryPreset.Off, full.Preset);
        Assert.Equal(ScreenFit.FullScreen, full.WithPreset(BatteryPreset.Balanced).ScreenFit);
        full.Save(SettingsFile);
        Assert.Equal(full, PhoneGraphicsSettings.Load(SettingsFile));
        Assert.Equal("fullscreen", JsonDocument.Parse(File.ReadAllText(SettingsFile)).RootElement.GetProperty("screenFit").GetString());

        var safe = full with { ScreenFit = ScreenFit.SafeArea };
        safe.Save(SettingsFile);
        Assert.Equal(safe, PhoneGraphicsSettings.Load(SettingsFile));
        Assert.Equal("safearea", JsonDocument.Parse(File.ReadAllText(SettingsFile)).RootElement.GetProperty("screenFit").GetString());
    }

    [Theory]
    [InlineData("{\"resolution\":\"low\"}")]
    [InlineData("{\"resolution\":\"low\",\"screenFit\":\"bogus\"}")]
    [InlineData("{\"resolution\":\"low\",\"screenFit\":\"99\"}")]
    [InlineData("{\"resolution\":\"low\",\"screenFit\":true}")]
    public void MissingOrInvalidScreenFitDefaultsToSafeArea(string json)
    {
        File.WriteAllText(SettingsFile, json);
        Assert.Equal(ScreenFit.SafeArea, PhoneGraphicsSettings.Load(SettingsFile).ScreenFit);
    }

    [Fact]
    public void HapticsRoundTripAndDefaultOff()
    {
        var enabled = Defaults with { HapticsEnabled = true };
        Assert.Equal(BatteryPreset.Off, enabled.Preset);
        Assert.True(enabled.WithPreset(BatteryPreset.Balanced).HapticsEnabled);
        enabled.Save(SettingsFile);
        Assert.Equal(enabled, PhoneGraphicsSettings.Load(SettingsFile));
        Assert.True(JsonDocument.Parse(File.ReadAllText(SettingsFile)).RootElement.GetProperty("hapticsEnabled").GetBoolean());

        File.WriteAllText(SettingsFile, "{\"resolution\":\"low\"}");
        Assert.False(PhoneGraphicsSettings.Load(SettingsFile).HapticsEnabled);

        File.WriteAllText(SettingsFile, "{\"resolution\":\"low\",\"hapticsEnabled\":\"on\"}");
        Assert.False(PhoneGraphicsSettings.Load(SettingsFile).HapticsEnabled);
    }

    [Fact]
    public void LegacyFormat1FileMigratesToCrispSafeAreaAndMutedHaptics()
    {
        File.WriteAllText(SettingsFile, """
            {"format":1,"resolution":"low","renderScale":0.6667,"lowerIdleFrameRate":true,"coolDownWhenHot":true,"msaaCleared":true,"portraitMode":false,"portraitDefault":false,"screenFit":"fullscreen","hapticsEnabled":true}
            """);
        var migrated = PhoneGraphicsSettings.Load(SettingsFile);
        Assert.Equal(RenderResolution.Full, migrated.Resolution);
        Assert.False(migrated.LowerIdleFrameRate);
        Assert.False(migrated.CoolDownWhenHot);
        Assert.Equal(ScreenFit.SafeArea, migrated.ScreenFit);
        Assert.False(migrated.HapticsEnabled);
        Assert.True(migrated.MsaaCleared);
    }

    [Fact]
    public void GameStartReloadsLauncherSettingsWhenMsaaAlreadyCleared()
    {
        var initial = Defaults with { MsaaCleared = true };
        initial.Save(SettingsFile);

        var updatedInLauncher = initial
            .WithPreset(BatteryPreset.Balanced)
            .WithPortraitMode(true)
            .WithPortraitDefault(true) with { ScreenFit = ScreenFit.SafeArea };
        updatedInLauncher.Save(SettingsFile);

        int msaaClears = 0;
        var effective = PhoneGraphicsSettings.PrepareForGameStart(SettingsFile, () => msaaClears++);

        Assert.Equal(0, msaaClears);
        Assert.Equal(updatedInLauncher, effective);
        Assert.Equal(updatedInLauncher, PhoneGraphicsSettings.Load(SettingsFile));
    }

    [Fact]
    public void GameStartReloadsLauncherSettingsAndClearsMsaaOnFirstPlay()
    {
        var updatedInLauncher = Defaults
            .WithPreset(BatteryPreset.Off)
            .WithPortraitMode(true)
            .WithPortraitDefault(true) with { ScreenFit = ScreenFit.SafeArea };
        updatedInLauncher.Save(SettingsFile);

        int msaaClears = 0;
        var effective = PhoneGraphicsSettings.PrepareForGameStart(SettingsFile, () => msaaClears++);

        var expected = updatedInLauncher with { MsaaCleared = true };
        Assert.Equal(1, msaaClears);
        Assert.Equal(expected, effective);
        Assert.Equal(expected, PhoneGraphicsSettings.Load(SettingsFile));
    }

    [Fact]
    public void GameStartNormalizesNonDefaultPortraitModeWhileKeepingLauncherChanges()
    {
        var saved = Defaults.WithPortraitMode(true) with { MsaaCleared = true, ScreenFit = ScreenFit.SafeArea };
        Assert.False(saved.StartInPortrait);
        saved.Save(SettingsFile);

        int msaaClears = 0;
        var effective = PhoneGraphicsSettings.PrepareForGameStart(SettingsFile, () => msaaClears++);

        var expected = saved.WithPortraitMode(false);
        Assert.Equal(0, msaaClears);
        Assert.Equal(expected, effective);
        Assert.Equal(expected, PhoneGraphicsSettings.Load(SettingsFile));
    }

    [Fact]
    public void GameStartCreatesMissingFileWithMsaaCleared()
    {
        int msaaClears = 0;
        var effective = PhoneGraphicsSettings.PrepareForGameStart(SettingsFile, () => msaaClears++);

        var expected = Defaults with { MsaaCleared = true };
        Assert.Equal(1, msaaClears);
        Assert.True(File.Exists(SettingsFile));
        Assert.Equal(expected, effective);
        Assert.Equal(expected, PhoneGraphicsSettings.Load(SettingsFile));
    }

    [Fact]
    public void GameStartPersistsMigratedFormat2ForBalancedLegacyFile()
    {
        File.WriteAllText(SettingsFile, """
            {"format":1,"resolution":"reduced","renderScale":0.8333,"lowerIdleFrameRate":false,"coolDownWhenHot":true,"msaaCleared":true,"portraitMode":false,"portraitDefault":false,"screenFit":"safearea","hapticsEnabled":false}
            """);

        int msaaClears = 0;
        var effective = PhoneGraphicsSettings.PrepareForGameStart(SettingsFile, () => msaaClears++);

        Assert.Equal(0, msaaClears);
        Assert.Equal(BatteryPreset.Balanced, effective.Preset);
        var saved = JsonDocument.Parse(File.ReadAllText(SettingsFile)).RootElement;
        Assert.Equal(2, saved.GetProperty("format").GetInt32());
        Assert.Equal(0.8333, saved.GetProperty("renderScale").GetDouble(), 1e-9);
    }
}
