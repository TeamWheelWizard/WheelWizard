using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs.Base;
using WheelWizard.Views.Shell;
using Button = WheelWizard.Views.Components.ActionButton;

namespace WheelWizard.Views.Dialogs;

public partial class MessageBoxWindow : ModalContent
{
    public enum MessageType
    {
        Error,
        Warning,
        Message,
    }

    private MessageType messageType = MessageType.Message;

    public MessageBoxWindow()
        : base(t("attribute.message"))
    {
        InitializeComponent();
        IsDismissible = true;
        SetMessageType(messageType);
    }

    public MessageBoxWindow SetMessageType(MessageType newType)
    {
        messageType = newType;
        CancelButton.Tone = messageType == MessageType.Message ? ActionButtonTone.Brand : ActionButtonTone.Secondary;

        ModalTitle = messageType.ToString();
        TitleBorder.Classes.Add(messageType.ToString());
        return this;
    }

    public MessageBoxWindow SetTitleText(string mainText)
    {
        MessageTitleBlock.Text = mainText;
        return this;
    }

    public MessageBoxWindow SetInfoText(string extraText)
    {
        MessageInformationBlock.Text = extraText;
        return this;
    }

    public MessageBoxWindow SetWindowTitle(string title)
    {
        ModalTitle = title;
        return this;
    }

    public MessageBoxWindow SetLink(string url, string? label = null)
    {
        MessageLink.Text = label ?? url;
        MessageLink.Tag = url;
        MessageLink.IsVisible = true;
        return this;
    }

    private void MessageLink_OnClick(object? sender, RoutedEventArgs e) => ViewUtils.OpenLink((string)MessageLink.Tag!);

    /// <summary>Adds a button after OK; clicking it runs <paramref name="onClick"/> and leaves the message open.</summary>
    public MessageBoxWindow AddAction(
        string text,
        string iconResourceKey,
        Action onClick,
        ActionButtonTone tone = ActionButtonTone.Secondary
    )
    {
        var button = CreateActionButton(text, iconResourceKey, tone);
        button.Click += (_, _) => onClick();
        return this;
    }

    /// <summary>
    /// Adds a button after OK that runs async work. The button shows a spinner and ignores clicks until the work is done;
    /// <paramref name="onClick"/> gets the button so it can change its text or disable it afterwards. The message cannot be
    /// closed meanwhile, so the result is never shown in a message that is already gone.
    /// </summary>
    public MessageBoxWindow AddAsyncAction(
        string text,
        string iconResourceKey,
        Func<Button, Task> onClick,
        ActionButtonTone tone = ActionButtonTone.Secondary
    )
    {
        var button = CreateActionButton(text, iconResourceKey, tone);
        button.Click += async (_, _) =>
        {
            if (button.IsLoading)
                return;
            button.IsLoading = true;
            var wasDismissible = IsDismissible;
            IsDismissible = false;
            CancelButton.IsEnabled = false;
            try
            {
                await onClick(button);
            }
            finally
            {
                button.IsLoading = false;
                IsDismissible = wasDismissible;
                CancelButton.IsEnabled = true;
            }
        };
        return this;
    }

    /// <summary>A small line under the message, e.g. a notice or the result of an action.</summary>
    public MessageBoxWindow SetFooterText(string? text)
    {
        MessageFooterBlock.Text = text;
        MessageFooterBlock.IsVisible = !string.IsNullOrEmpty(text);
        return this;
    }

    private Button CreateActionButton(string text, string iconResourceKey, ActionButtonTone tone)
    {
        var button = new Button
        {
            Text = text,
            IconData = Avalonia.Application.Current?.FindResource(iconResourceKey) as Geometry,
            Tone = tone,
        };
        ButtonRow.Children.Add(button);
        // The extra buttons need more room than the single OK button does.
        RootGrid.Width = 560;
        CancelButton.Width = double.NaN;
        return button;
    }

    public MessageBoxWindow SetTag(string extraText)
    {
        MessageTag.Text = extraText;
        MessageTagBlock.IsVisible = true;
        return this;
    }

    protected override void BeforeOpen() => PlaySound(messageType);

    private static void PlaySound(MessageType messageType)
    {
        switch (messageType)
        {
            //todo: fix sounds for all platforms
            case MessageType.Error:
                // SystemSounds.Hand.Play();
                break;
            case MessageType.Warning:
                // SystemSounds.Exclamation.Play();
                break;
            case MessageType.Message
            or _:
                // SystemSounds.Hand.Play();
                break;
        }
    }

    private void OkButton_Click(object sender, RoutedEventArgs e) => Close();
}
