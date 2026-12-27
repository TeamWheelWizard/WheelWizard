using WheelWizard.Localization;

namespace WheelWizard.Test.Features.Localization;

public class TranslationFunctionsTests
{
    [Fact]
    public void AppAndSharedLabelsUseTheSameLanguage()
    {
        var shared = new YamlLocalizationService();
        var app = new EmbeddedYamlLocalizationService();
        app.SetLanguage("nl-NL");

        Assert.False(shared.TryTranslateForLanguage("page_title.home", "nl", out _));
        Assert.True(app.TryTranslateForLanguage("page_title.home", "nl", out var home));
        Assert.Equal(home, app.Translate("page_title.home"));
        foreach (var key in new[] { "attribute.mii.default_name", "action.more_actions" })
        {
            Assert.True(shared.TryTranslateForLanguage(key, "nl", out var text));
            Assert.Equal(text, app.Translate(key));
        }
    }

    [Fact]
    public void AnExplicitResourceAssemblyIsIsolatedFromBothCatalogs()
    {
        var service = new EmbeddedYamlLocalizationService(typeof(TranslationFunctionsTests).Assembly);

        Assert.True(service.TryTranslateForLanguage("plain", "en", out _));
        Assert.False(service.TryTranslateForLanguage("component.dropdown.empty", "en", out _));
        Assert.False(service.TryTranslateForLanguage("page_title.home", "en", out _));
    }

    [Fact]
    public void CountIsReservedEvenWithoutAnExplicitCountArgument()
    {
        Assert.Throws<ArgumentException>(() => TranslationFunctions.tFormat("%{count}", new { count = 99 }));
        Assert.Throws<ArgumentException>(() => TranslationFunctions.t("items", new { count = 99 }));
    }

    [Fact(DisplayName = "Format with no params returns default string")]
    public void FormatWithNoParams_ShouldReturnDefaultString()
    {
        const string value = "Hello, World!";

        var result = TranslationFunctions.tFormat(value);

        Assert.Equal(value, result);
    }

    [Fact(DisplayName = "Format with null object param returns string with empty value")]
    public void FormatWithNullObjectParam_ShouldReturnStringWithEmptyValue()
    {
        const string value = "Hello, %{name}!";

        var result = TranslationFunctions.tFormat(value, new { name = (string?)null });

        Assert.Equal("Hello, !", result);
    }

    [Fact(DisplayName = "Format with object param returns string with object")]
    public void FormatWithObjectParam_ShouldReturnStringWithObject()
    {
        const string value = "Hello, %{name}!";

        var result = TranslationFunctions.tFormat(value, new { name = "World" });

        Assert.Equal("Hello, World!", result);
    }

    [Fact]
    public void NamedArgumentsRespectTranslationOrderAndDoNotExpandInsertedValues()
    {
        var result = TranslationFunctions.tFormat(
            "%{second} / %{first} / %{second} / %{missing}",
            new { first = "%{second}", second = "Alex" }
        );

        Assert.Equal("Alex / %{second} / Alex / %{missing}", result);
    }
}
