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

    public MessageBoxWindow SetLink(string url)
    {
        MessageLink.Text = url;
        MessageLink.Tag = url;
        MessageLink.IsVisible = true;
        return this;
    }

    private void MessageLink_OnClick(object? sender, RoutedEventArgs e) => ViewUtils.OpenLink((string)MessageLink.Tag!);

    /// <summary>Adds a button after OK; clicking it runs <paramref name="onClick"/> and leaves the message open.</summary>
    public MessageBoxWindow AddAction(string text, string iconResourceKey, Action onClick)
    {
        var button = new Button
        {
            Text = text,
            IconData = Avalonia.Application.Current?.FindResource(iconResourceKey) as Geometry,
            Tone = ActionButtonTone.Secondary,
        };
        button.Click += (_, _) => onClick();
        ButtonRow.Children.Add(button);
        // The extra buttons need more room than the single OK button does.
        RootGrid.Width = 560;
        CancelButton.Width = double.NaN;
        return this;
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
