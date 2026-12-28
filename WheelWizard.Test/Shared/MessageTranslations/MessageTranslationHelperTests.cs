using WheelWizard.Shared;
using WheelWizard.Shared.MessageTranslations;

namespace WheelWizard.Test.Shared.MessageTranslations;

public class MessageTranslationHelperTests
{
    [Fact]
    public void GetErrorInfoText_UnauthorizedAccessInOneDrive_AppendsHint()
    {
        var error = OperationError.Fail(
            new UnauthorizedAccessException(@"Access to the path 'C:\Users\user\OneDrive\Documents\Dolphin Emulator\Wii' is denied.")
        );

        var text = MessageTranslationHelper.GetErrorInfoText(error);

        Assert.StartsWith(error.Message, text);
        Assert.Contains("OneDrive", text);
        Assert.Contains("Dolphin User Folder", text);
    }

    [Fact]
    public void GetErrorInfoText_AccessDeniedMessageWithLowercaseOneDrive_AppendsHint()
    {
        var error = OperationError.Fail(@"Access is denied: C:\users\user\onedrive\dolphin");

        var text = MessageTranslationHelper.GetErrorInfoText(error);

        Assert.StartsWith(error.Message, text);
        Assert.Contains("Dolphin User Folder", text);
    }

    [Fact]
    public void GetErrorInfoText_UnauthorizedAccessOutsideOneDrive_ReturnsOriginalMessage()
    {
        var error = OperationError.Fail(new UnauthorizedAccessException(@"Access to the path 'C:\Games\Dolphin\Wii' is denied."));

        var text = MessageTranslationHelper.GetErrorInfoText(error);

        Assert.Equal(error.Message, text);
    }

    [Fact]
    public void GetErrorInfoText_NonAccessDeniedInOneDrive_ReturnsOriginalMessage()
    {
        var error = OperationError.Fail(@"File not found: C:\Users\user\OneDrive\Documents\Dolphin Emulator\Wii");

        var text = MessageTranslationHelper.GetErrorInfoText(error);

        Assert.Equal(error.Message, text);
    }
}
