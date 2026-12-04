using System.Globalization;
using System.IO.Abstractions;
using Microsoft.Extensions.Logging;
using Testably.Abstractions;
using Testably.Abstractions.Testing;
using WheelWizard.ApplicationData;
using WheelWizard.Dolphin.Paths;
using WheelWizard.DolphinInstaller;
using WheelWizard.Localization;
using WheelWizard.Recomp;
using WheelWizard.Settings;
using WheelWizard.Settings.Types;
using WheelWizard.Shared.Platform;
using WheelWizard.Shared.Processes;

namespace WheelWizard.Test.Features.Settings;

[CollectionDefinition("SettingsFeature", DisableParallelization = true)]
public sealed class SettingsFeatureCollection;

[Collection("SettingsFeature")]
public class SettingsManagerTests
{
    [Fact]
    public void RecommendedSettings_CanReenableAfterPartialDisableFailure()
    {
        using var manager = CreateManager(new MockFileSystem(), out _, out var dolphinManager, out _);
        var children = dolphinManager
            .ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IDolphinSettingManager.RegisterSetting))
            .Select(call => (IDolphinSetting)call.GetArguments()[0]!)
            .ToDictionary(setting => setting.Name);
        Assert.True(manager.Set(manager.RECOMMENDED_SETTINGS, true));
        var recommendedShaderMode = children["ShaderCompilationMode"].GetStringValue();
        var failure = new IOException("disk full");
        var fail = true;
        dolphinManager
            .When(m => m.SaveSettings(Arg.Any<string>(), Arg.Is<IDolphinSetting>(s => s.Name == "MSAA")))
            .Do(_ =>
            {
                if (fail)
                    throw failure;
            });

        Assert.False(manager.Set(manager.RECOMMENDED_SETTINGS, false));
        Assert.Same(failure, manager.RECOMMENDED_SETTINGS.SaveError);
        Assert.NotEqual(recommendedShaderMode, children["ShaderCompilationMode"].GetStringValue());
        Assert.False(manager.Get<bool>(manager.RECOMMENDED_SETTINGS));

        fail = false;
        Assert.True(manager.Set(manager.RECOMMENDED_SETTINGS, true));
        Assert.Equal(recommendedShaderMode, children["ShaderCompilationMode"].GetStringValue());
        Assert.True(manager.Get<bool>(manager.RECOMMENDED_SETTINGS));
        Assert.Null(manager.RECOMMENDED_SETTINGS.SaveError);
    }

    [Theory]
    [InlineData("ShaderCompilationMode")]
#if WINDOWS
    [InlineData("WaitForShadersBeforeStarting")]
#endif
    [InlineData("MSAA")]
    [InlineData("SSAA")]
    public void RecommendedSettings_PropagatesChildSaveFailureAndCanRetry(string failedSetting)
    {
        using var manager = CreateManager(new MockFileSystem(), out _, out var dolphinManager, out _);
        var children = dolphinManager
            .ReceivedCalls()
            .Where(call => call.GetMethodInfo().Name == nameof(IDolphinSettingManager.RegisterSetting))
            .Select(call => (IDolphinSetting)call.GetArguments()[0]!)
            .ToDictionary(setting => setting.Name);
        ((DolphinSetting<bool>)children["SSAA"]).Set(true, skipSave: true);
        var failure = new IOException("disk full");
        var fail = true;
        dolphinManager
            .When(m => m.SaveSettings(Arg.Any<string>(), Arg.Is<IDolphinSetting>(s => s.Name == failedSetting)))
            .Do(_ =>
            {
                if (fail)
                    throw failure;
            });
        var notifications = 0;
        manager.RECOMMENDED_SETTINGS.Changed += _ => notifications++;

        Assert.False(manager.Set(manager.RECOMMENDED_SETTINGS, true));
        Assert.Same(failure, manager.RECOMMENDED_SETTINGS.SaveError);
        Assert.False(manager.Get<bool>(manager.RECOMMENDED_SETTINGS));
        Assert.Equal(0, notifications);

        fail = false;
        Assert.True(manager.Set(manager.RECOMMENDED_SETTINGS, true));
        Assert.True(manager.Get<bool>(manager.RECOMMENDED_SETTINGS));
        Assert.Null(manager.RECOMMENDED_SETTINGS.SaveError);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public void Get_InfersTheTypeFromTheSetting()
    {
        var manager = CreateManager(new MockFileSystem(), out _, out _, out _);

        string language = manager.Get(manager.WW_LANGUAGE);
        Assert.Equal("en", language);
    }

    [Fact]
    public void SettingApiExposesOnlyItsDeclaredValueType()
    {
        var setter = typeof(Setting<bool>).GetMethod("Set")!;
        Assert.Equal(typeof(bool), setter.GetParameters()[0].ParameterType);
        Assert.Equal(typeof(bool), typeof(Setting<bool>).GetProperty("Value")!.PropertyType);
        Assert.Null(typeof(Setting).GetMethod("Set"));
        Assert.Null(typeof(Setting).GetMethod("Get"));
    }

    [Fact]
    public void Set_Throws_WhenProvidedValueIsNull()
    {
        var manager = CreateManager(new MockFileSystem(), out _, out _, out _);

        Assert.Throws<ArgumentNullException>(() => manager.Set<string>(manager.WW_LANGUAGE, null!));
    }

    [Fact]
    public void Set_ReturnsFalse_WhenValidationFails()
    {
        var manager = CreateManager(new MockFileSystem(), out _, out _, out _);

        var result = manager.Set(manager.FOCUSED_USER, 99, skipSave: true);

        Assert.False(result);
        Assert.Equal(0, manager.Get<int>(manager.FOCUSED_USER));
    }

    [Theory]
    [InlineData(0.49)]
    [InlineData(2.01)]
    public void SavedWindowScale_RejectsValuesOutsideBounds(double scale)
    {
        var manager = CreateManager(new MockFileSystem(), out _, out _, out _);

        var result = manager.Set(manager.SAVED_WINDOW_SCALE, scale, skipSave: true);

        Assert.False(result);
        Assert.Equal(1.0, manager.Get<double>(manager.SAVED_WINDOW_SCALE));
    }

    [Theory]
    [InlineData(0.49)]
    [InlineData(2.01)]
    public void WindowScalePreview_RejectsValuesOutsideBounds(double scale)
    {
        var manager = CreateManager(new MockFileSystem(), out _, out _, out _);

        var result = manager.Set(manager.WINDOW_SCALE, scale, skipSave: true);

        Assert.False(result);
        Assert.Equal(1.0, manager.Get<double>(manager.WINDOW_SCALE));
    }

    [Fact]
    public void ValidateCorePathSettings_ReturnsAllExpectedIssues_WhenDefaultsAreInvalid()
    {
        var manager = CreateManager(new RealFileSystem(), out _, out _, out _);

        var result = manager.ValidateCorePathSettings();

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsValid);
        Assert.Contains(result.Value.Issues, issue => issue.Code == SettingsValidationCode.InvalidUserFolderPath);
        Assert.Contains(result.Value.Issues, issue => issue.Code == SettingsValidationCode.InvalidDolphinLocation);
        Assert.Contains(result.Value.Issues, issue => issue.Code == SettingsValidationCode.InvalidGameLocation);
    }

    [Fact]
    public void PathsSetupCorrectly_ReturnsTrue_WhenCorePathsAreValid()
    {
        var fileSystem = new MockFileSystem();
        var manager = CreateManager(fileSystem, out _, out _, out _);
        var userFolderPath = $"/wheelwizard-user-{Guid.NewGuid():N}";
        var gameFilePath = Path.Combine(userFolderPath, "game.iso");
        var dolphinLocation = SettingsTestUtils.GetValidDolphinLocation(fileSystem);
        fileSystem.Directory.CreateDirectory(userFolderPath);
        fileSystem.File.WriteAllText(gameFilePath, "iso");

        Assert.True(manager.Set(manager.USER_FOLDER_PATH, userFolderPath, skipSave: true));
        Assert.True(manager.Set(manager.GAME_LOCATION, gameFilePath, skipSave: true));
        Assert.True(manager.Set(manager.DOLPHIN_LOCATION, dolphinLocation, skipSave: true));
        Assert.True(manager.PathsSetupCorrectly());
    }

    [Fact]
    public void LoadSettings_CallsUnderlyingManagersOnlyOnce()
    {
        var manager = CreateManager(new MockFileSystem(), out var whWzManager, out var dolphinManager, out var recompManager);

        manager.LoadSettings();
        manager.LoadSettings();

        whWzManager.Received(1).LoadSettings(Path.Combine(SettingsTestUtils.CreateApplicationDataLocation().DirectoryPath, "config.json"));
        dolphinManager.Received(1).LoadSettings(Path.Combine("", "Config"));
        recompManager.Received(1).LoadSettings(SettingsTestUtils.CreateRecompPaths().ConfigFilePath);
    }

    [Fact]
    public void LoadSettings_UsesUserDirectoryLoadedFromOwnJson_ForDolphinSettings()
    {
        var fs = new MockFileSystem();
        var userFolder = fs.Path.GetFullPath("/owned-dolphin-user");
        fs.Directory.CreateDirectory(userFolder);
        var configPath = fs.Path.Combine(SettingsTestUtils.CreateApplicationDataLocation().DirectoryPath, "config.json");
        fs.Directory.CreateDirectory(fs.Path.GetDirectoryName(configPath)!);
        fs.File.WriteAllText(configPath, System.Text.Json.JsonSerializer.Serialize(new { UserFolderPath = userFolder }));
        var dolphinManager = Substitute.For<IDolphinSettingManager>();
        using var manager = new SettingsManager(
            new WhWzSettingManager(Substitute.For<ILogger<WhWzSettingManager>>(), fs),
            dolphinManager,
            Substitute.For<IRecompSettingManager>(),
            fs,
            SettingsTestUtils.CreateSettingsSignalBus(),
            new DolphinPathResolver(fs, new RuntimeEnvironment()),
            SettingsTestUtils.CreateApplicationDataLocation(),
            SettingsTestUtils.CreateRecompPaths(),
            new RuntimeEnvironment(),
            Substitute.For<IUnixCommandService>()
        );

        manager.LoadSettings();

        dolphinManager.Received(1).LoadSettings(fs.Path.Combine(userFolder, "Config"));
    }

    [Theory]
    [InlineData("WirelessMac = ", "02:01:02:03:04:05")]
    [InlineData("WirelessMac = 00:17:ab", "02:01:02:03:04:05")]
    [InlineData("WirelessMac = zz:17:AB:00:00:01", "02:01:02:03:04:05")]
    [InlineData("WirelessMac = 00:17:ab:5c:0d:9e", "00:17:ab:5c:0d:9e")]
    public void MacAddress_FallsBackToDefaultWithoutRewritingDolphin_WhenIniValueIsBlankOrMalformed(string line, string expected)
    {
        var fs = new MockFileSystem();
        var userFolder = fs.Path.GetFullPath("/mac-dolphin-user");
        var iniPath = fs.Path.Combine(userFolder, "Config", "Dolphin.ini");
        fs.Directory.CreateDirectory(fs.Path.GetDirectoryName(iniPath)!);
        fs.File.WriteAllLines(iniPath, ["[General]", line]);
        var configPath = fs.Path.Combine(SettingsTestUtils.CreateApplicationDataLocation().DirectoryPath, "config.json");
        fs.Directory.CreateDirectory(fs.Path.GetDirectoryName(configPath)!);
        fs.File.WriteAllText(configPath, System.Text.Json.JsonSerializer.Serialize(new { UserFolderPath = userFolder }));
        using var manager = new SettingsManager(
            new WhWzSettingManager(Substitute.For<ILogger<WhWzSettingManager>>(), fs),
            new DolphinSettingManager(fs),
            Substitute.For<IRecompSettingManager>(),
            fs,
            SettingsTestUtils.CreateSettingsSignalBus(),
            new DolphinPathResolver(fs, new RuntimeEnvironment()),
            SettingsTestUtils.CreateApplicationDataLocation(),
            SettingsTestUtils.CreateRecompPaths(),
            new RuntimeEnvironment(),
            Substitute.For<IUnixCommandService>()
        );

        manager.LoadSettings();

        Assert.Equal(expected, manager.Get<string>(manager.MACADDRESS));
        Assert.Equal(["[General]", line], fs.File.ReadAllLines(iniPath));
    }

    private static SettingsManager CreateManager(
        IFileSystem fileSystem,
        out IWhWzSettingManager whWzSettingManager,
        out IDolphinSettingManager dolphinSettingManager,
        out IRecompSettingManager recompSettingManager
    )
    {
        whWzSettingManager = Substitute.For<IWhWzSettingManager>();
        dolphinSettingManager = Substitute.For<IDolphinSettingManager>();
        recompSettingManager = Substitute.For<IRecompSettingManager>();
        var commands = Substitute.For<IUnixCommandService>();
        commands.IsCommandAvailable("/usr/bin/env").Returns(true);

        return new SettingsManager(
            whWzSettingManager,
            dolphinSettingManager,
            recompSettingManager,
            fileSystem,
            SettingsTestUtils.CreateSettingsSignalBus(),
            new DolphinPathResolver(fileSystem, new RuntimeEnvironment()),
            SettingsTestUtils.CreateApplicationDataLocation(),
            SettingsTestUtils.CreateRecompPaths(),
            new RuntimeEnvironment(),
            commands
        );
    }
}

[Collection("SettingsFeature")]
public class SettingsSignalBusTests
{
    [Fact]
    public void Publish_NotifiesActiveSubscribers()
    {
        var signalBus = SettingsTestUtils.CreateSettingsSignalBus();
        var setting = new WhWzSetting<int>("Volume", 10);
        SettingChangedSignal? receivedSignal = null;
        using var _ = signalBus.Subscribe(signal => receivedSignal = signal);

        signalBus.Publish(setting);

        Assert.True(receivedSignal.HasValue);
        Assert.Same(setting, receivedSignal.Value.Setting);
    }

    [Fact]
    public void DisposeSubscription_StopsReceivingSignals()
    {
        var signalBus = SettingsTestUtils.CreateSettingsSignalBus();
        var setting = new WhWzSetting<int>("Volume", 10);
        var receiveCount = 0;
        var subscription = signalBus.Subscribe(_ => receiveCount++);

        signalBus.Publish(setting);
        subscription.Dispose();
        signalBus.Publish(setting);

        Assert.Equal(1, receiveCount);
    }

    [Fact]
    public void Subscribe_Throws_WhenHandlerIsNull()
    {
        var signalBus = SettingsTestUtils.CreateSettingsSignalBus();

        Assert.Throws<ArgumentNullException>(() => signalBus.Subscribe(null!));
    }
}

[Collection("SettingsFeature")]
public class SettingsLocalizationServiceTests
{
    [Fact]
    public void LanguageDisplayNames_UseAppliedYamlLanguage()
    {
        var originalLanguage = LocalizationProvider.Current.CurrentLanguage;
        var localizationService = new EmbeddedYamlLocalizationService();
        LocalizationProvider.Use(localizationService);

        try
        {
            localizationService.SetLanguage("nl");
            var englishInDutch = SettingValues.WhWzLanguages["en"]();

            localizationService.SetLanguage("de");
            var englishInGerman = SettingValues.WhWzLanguages["en"]();

            Assert.Contains(localizationService.TranslateForLanguage("value.language.english", "nl"), englishInDutch);
            Assert.Contains(localizationService.TranslateForLanguage("value.language.english", "de"), englishInGerman);
            Assert.NotEqual(englishInDutch, englishInGerman);
        }
        finally
        {
            localizationService.SetLanguage(originalLanguage);
            LocalizationProvider.Use(localizationService);
        }
    }

    [Fact]
    public void TranslateForLanguage_FallsBackToEnglish_WhenLanguageDoesNotOverrideKey()
    {
        var localizationService = new EmbeddedYamlLocalizationService();

        var translated = localizationService.TranslateForLanguage("page_title.home", "ar");

        Assert.Equal(localizationService.TranslateForLanguage("page_title.home", "en"), translated);
    }

    [Fact]
    public void TranslationFunction_UsesCardinalVariant()
    {
        var originalLanguage = LocalizationProvider.Current.CurrentLanguage;
        var localizationService = new EmbeddedYamlLocalizationService();
        LocalizationProvider.Use(localizationService);

        try
        {
            localizationService.SetLanguage("en");

            Assert.Equal("1 day", TranslationFunctions.t("time.days", 1));
            Assert.Equal("2 days", TranslationFunctions.t("time.days", count: 2));
        }
        finally
        {
            localizationService.SetLanguage(originalLanguage);
            LocalizationProvider.Use(localizationService);
        }
    }

    [Fact]
    public void Initialize_SetsCurrentCulture_FromLanguageSetting()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        var originalDefaultCulture = CultureInfo.DefaultThreadCurrentCulture;
        var originalDefaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        var originalLanguage = LocalizationProvider.Current.CurrentLanguage;
        var signalBus = SettingsTestUtils.CreateSettingsSignalBus();
        var settingsManager = Substitute.For<ISettingsManager>();
        var languageSetting = new WhWzSetting<string>("WW_Language", "fr");
        settingsManager.WW_LANGUAGE.Returns(languageSetting);
        settingsManager.Get<string>(Arg.Any<Setting<string>>()).Returns(_ => (string)languageSetting.Get());
        var yamlLocalizationService = new EmbeddedYamlLocalizationService();
        using var localizationService = new SettingsLocalizationService(settingsManager, signalBus, yamlLocalizationService);

        try
        {
            localizationService.Initialize();

            Assert.Equal("fr", CultureInfo.CurrentCulture.TwoLetterISOLanguageName);
            Assert.Equal("fr", CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
            Assert.Equal("fr", CultureInfo.DefaultThreadCurrentCulture?.TwoLetterISOLanguageName);
            Assert.Equal("fr", CultureInfo.DefaultThreadCurrentUICulture?.TwoLetterISOLanguageName);
            Assert.Equal("fr", yamlLocalizationService.CurrentLanguage);
            Assert.Equal("fr", LocalizationProvider.Current.CurrentLanguage);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
            CultureInfo.DefaultThreadCurrentCulture = originalDefaultCulture;
            CultureInfo.DefaultThreadCurrentUICulture = originalDefaultUiCulture;
            yamlLocalizationService.SetLanguage(originalLanguage);
            LocalizationProvider.Use(yamlLocalizationService);
        }
    }

    [Fact]
    public void PublishLanguageSignal_UpdatesCulture_WhenLanguageChanges()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        var originalDefaultCulture = CultureInfo.DefaultThreadCurrentCulture;
        var originalDefaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        var originalLanguage = LocalizationProvider.Current.CurrentLanguage;
        var signalBus = SettingsTestUtils.CreateSettingsSignalBus();
        var settingsManager = Substitute.For<ISettingsManager>();
        var languageSetting = new WhWzSetting<string>("WW_Language", "en");
        settingsManager.WW_LANGUAGE.Returns(languageSetting);
        settingsManager.Get<string>(Arg.Any<Setting<string>>()).Returns(_ => (string)languageSetting.Get());
        var yamlLocalizationService = new EmbeddedYamlLocalizationService();
        using var localizationService = new SettingsLocalizationService(settingsManager, signalBus, yamlLocalizationService);

        try
        {
            localizationService.Initialize();
            languageSetting.Set("de", skipSave: true);
            signalBus.Publish(languageSetting);

            Assert.Equal("de", CultureInfo.CurrentCulture.TwoLetterISOLanguageName);
            Assert.Equal("de", CultureInfo.CurrentUICulture.TwoLetterISOLanguageName);
            Assert.Equal("de", CultureInfo.DefaultThreadCurrentCulture?.TwoLetterISOLanguageName);
            Assert.Equal("de", CultureInfo.DefaultThreadCurrentUICulture?.TwoLetterISOLanguageName);
            Assert.Equal("de", yamlLocalizationService.CurrentLanguage);
            Assert.Equal("de", LocalizationProvider.Current.CurrentLanguage);

            localizationService.Dispose();
            languageSetting.Set("fr", skipSave: true);
            signalBus.Publish(languageSetting);

            Assert.Equal("de", CultureInfo.CurrentCulture.TwoLetterISOLanguageName);
            Assert.Equal("de", yamlLocalizationService.CurrentLanguage);
            Assert.Throws<ObjectDisposedException>(() => localizationService.Initialize());
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
            CultureInfo.DefaultThreadCurrentCulture = originalDefaultCulture;
            CultureInfo.DefaultThreadCurrentUICulture = originalDefaultUiCulture;
            yamlLocalizationService.SetLanguage(originalLanguage);
            LocalizationProvider.Use(yamlLocalizationService);
        }
    }
}

[Collection("SettingsFeature")]
public class SettingsStartupInitializerTests
{
    [Fact]
    public void Initialize_LoadsSettings_AndInitializesLocalization()
    {
        var settingsManager = Substitute.For<ISettingsManager>();
        var signalBus = SettingsTestUtils.CreateSettingsSignalBus();
        var localizationService = Substitute.For<ISettingsLocalizationService>();
        var logger = Substitute.For<ILogger<SettingsStartupInitializer>>();
        settingsManager.ValidateCorePathSettings().Returns(Ok(new SettingsValidationReport([])));
        var initializer = new SettingsStartupInitializer(settingsManager, localizationService, logger);

        initializer.Initialize();

        settingsManager.Received(1).LoadSettings();
        localizationService.Received(1).Initialize();
    }

    [Fact]
    public void Initialize_DoesNotThrow_WhenValidationFails()
    {
        var settingsManager = Substitute.For<ISettingsManager>();
        var signalBus = SettingsTestUtils.CreateSettingsSignalBus();
        var localizationService = Substitute.For<ISettingsLocalizationService>();
        var logger = Substitute.For<ILogger<SettingsStartupInitializer>>();
        settingsManager.ValidateCorePathSettings().Returns(Fail("validation failed"));
        var initializer = new SettingsStartupInitializer(settingsManager, localizationService, logger);

        var exception = Record.Exception(initializer.Initialize);

        Assert.Null(exception);
        settingsManager.Received(1).LoadSettings();
        localizationService.Received(1).Initialize();
    }
}

internal static class SettingsTestUtils
{
    public static IRecompPaths CreateRecompPaths()
    {
        var paths = Substitute.For<IRecompPaths>();
        paths.ConfigFilePath.Returns(Path.GetFullPath("/settings-test-data/Recomp/Config.toml"));
        return paths;
    }

    public static IApplicationDataLocation CreateApplicationDataLocation()
    {
        var location = Substitute.For<IApplicationDataLocation>();
        location.DirectoryPath.Returns(Path.GetFullPath("/settings-test-data"));
        return location;
    }

    public static ISettingsSignalBus CreateSettingsSignalBus()
    {
        var logger = Substitute.For<ILogger<SettingsSignalBus>>();
        return new SettingsSignalBus(logger);
    }

    public static string GetValidDolphinLocation(IFileSystem fileSystem)
    {
        if (!OperatingSystem.IsWindows())
            return "/usr/bin/env";

        const string exePath = @"C:\WheelWizardTests\Dolphin.exe";
        var directoryPath = fileSystem.Path.GetDirectoryName(exePath);
        if (!string.IsNullOrWhiteSpace(directoryPath))
            fileSystem.Directory.CreateDirectory(directoryPath);

        fileSystem.File.WriteAllText(exePath, "test");
        return exePath;
    }

    public static ISettingsManager CreateSettingsStub(string userFolderPath, string dolphinLocation = "dolphin-emu")
    {
        var settings = Substitute.For<ISettingsManager>();
        var userFolderSetting = new WhWzSetting<string>("UserFolderPath", userFolderPath);
        var dolphinLocationSetting = new WhWzSetting<string>("DolphinLocation", dolphinLocation);

        settings.USER_FOLDER_PATH.Returns(userFolderSetting);
        settings.DOLPHIN_LOCATION.Returns(dolphinLocationSetting);

        settings
            .Get<string>(Arg.Is<Setting<string>>(setting => ReferenceEquals(setting, userFolderSetting)))
            .Returns(_ => (string)userFolderSetting.Get());
        settings
            .Get<string>(Arg.Is<Setting<string>>(setting => ReferenceEquals(setting, dolphinLocationSetting)))
            .Returns(_ => (string)dolphinLocationSetting.Get());

        return settings;
    }
}
