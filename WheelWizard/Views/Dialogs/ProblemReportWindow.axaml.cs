using Avalonia.Controls;
using Avalonia.Interactivity;
using WheelWizard.CrashReporting;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs.Base;
using WheelWizard.Views.Shell;

namespace WheelWizard.Views.Dialogs;

/// <summary>"Report a problem": a category, up to 500 characters of the user's own words and an optional contact.</summary>
public partial class ProblemReportWindow : ModalContent
{
    private static readonly (ProblemCategory Category, string Key)[] Categories =
    [
        (ProblemCategory.VrBr, "problem_report.category_vr"),
        (ProblemCategory.Miis, "problem_report.category_miis"),
        (ProblemCategory.Friends, "problem_report.category_friends"),
        (ProblemCategory.Mods, "problem_report.category_mods"),
        (ProblemCategory.Launching, "problem_report.category_launching"),
        (ProblemCategory.Other, "problem_report.category_other"),
    ];

    private Func<ProblemCategory, string, string?, Task<string?>>? _send;
    private bool _sending;

    public ProblemReportWindow()
        : base("Wheel Wizard")
    {
        InitializeComponent();
        IsDismissible = true;
        CategoryDropdown.ItemsSource = Categories.Select(category => new DropdownOption(t(category.Key))).ToArray();
        CategoryDropdown.SelectedIndex = Categories.Length - 1;
        DescriptionField.MaxLength = CrashReportCollector.MaxProblemLength;
        ContactField.MaxLength = CrashReportCollector.MaxContactLength;
        DescriptionField.TextChanged += (_, _) => UpdateState();
        UpdateState();
    }

    /// <summary>Preselects what the report is about.</summary>
    public ProblemReportWindow SetCategory(ProblemCategory category)
    {
        CategoryDropdown.SelectedIndex = Array.FindIndex(Categories, entry => entry.Category == category);
        return this;
    }

    /// <summary>
    /// Sends the report when the user clicks Send. Returns <see langword="null"/> on success, which closes the window,
    /// or an error message to show while keeping what the user wrote.
    /// </summary>
    public ProblemReportWindow OnSend(Func<ProblemCategory, string, string?, Task<string?>> send)
    {
        _send = send;
        return this;
    }

    private void PrivacyLink_OnClick(object? sender, RoutedEventArgs e) =>
        ViewUtils.OpenLink(CrashReportUploader.PrivacyPolicyUrl.ToString());

    private void UpdateState()
    {
        var length = DescriptionField.Text?.Length ?? 0;
        CounterText.Text = t("problem_report.counter", new { length, max = CrashReportCollector.MaxProblemLength });
        SendButton.IsEnabled = !_sending && !string.IsNullOrWhiteSpace(DescriptionField.Text);
    }

    // Edits made during the upload would be dropped, since the values were already sent.
    private void SetInputsEnabled(bool enabled)
    {
        CategoryDropdown.IsEnabled = enabled;
        DescriptionField.IsEnabled = enabled;
        ContactField.IsEnabled = enabled;
    }

    private async void SendButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_send is null || _sending || string.IsNullOrWhiteSpace(DescriptionField.Text))
            return;

        _sending = true;
        // Closing mid-upload would still send the report but hide its ID, so the form stays until it is done.
        IsDismissible = false;
        CancelButton.IsEnabled = false;
        SetInputsEnabled(false);
        ErrorText.IsVisible = false;
        SendButton.Text = t("problem_report.sending");
        UpdateState();
        try
        {
            var category = Categories[Math.Max(CategoryDropdown.SelectedIndex, 0)].Category;
            var error = await _send(category, DescriptionField.Text, ContactField.Text);
            if (error is null)
            {
                Close();
                return;
            }

            ErrorText.Text = error;
            ErrorText.IsVisible = true;
        }
        finally
        {
            _sending = false;
            IsDismissible = true;
            CancelButton.IsEnabled = true;
            SetInputsEnabled(true);
            SendButton.Text = t("problem_report.send");
            UpdateState();
        }
    }

    private void CancelButton_Click(object? sender, RoutedEventArgs e) => Close();
}
