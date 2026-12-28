using System.IO.Abstractions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using WheelWizard.GameBanana;
using WheelWizard.GameBanana.Domain;
using WheelWizard.Mods.ViewModels;
using WheelWizard.Shared.Downloads;
using WheelWizard.Shared.Downloads.Presentation;
using WheelWizard.Shared.MessageTranslations;
using WheelWizard.Views.Components;
using WheelWizard.Views.Dialogs;
using WheelWizard.Views.Dialogs.Base;
using WheelWizard.Views.Shell;

namespace WheelWizard.Mods.Views.Dialogs;

public partial class ModContent : UserControl
{
    private readonly IFileSystem fileSystem;

    private IModManager ModManager { get; }

    private IGameBananaSingletonService GameBananaService { get; }

    private IDownloadService Downloads { get; }

    private IGameBananaMediaService Media { get; }

    private IModPaths ModPaths { get; }

    private IModOperationPresentation ModPresentation { get; }

    private bool loadingVisual;
    private CancellationTokenSource? _loadCancellation;
    private GameBananaModDetails? CurrentMod { get; set; }
    private string? OverrideDownloadUrl { get; set; }

    public ModContent(
        IFileSystem fileSystem,
        IModManager modManager,
        IGameBananaSingletonService gameBananaService,
        IDownloadService downloads,
        IGameBananaMediaService media,
        IModPaths modPaths,
        IModOperationPresentation modPresentation
    )
    {
        this.fileSystem = fileSystem;
        ModManager = modManager;
        GameBananaService = gameBananaService;
        Downloads = downloads;
        Media = media;
        ModPaths = modPaths;
        ModPresentation = modPresentation;
        InitializeComponent();
        ResetVisibility();
        UnInstallButton.IsVisible = false;
    }

    private void ResetVisibility()
    {
        // Method returns false if the details page is not shown
        if (loadingVisual)
        {
            LoadingView.IsVisible = true;
            NoDetailsView.IsVisible = false;
            DetailsView.IsVisible = false;
            return;
        }

        if (CurrentMod == null)
        {
            LoadingView.IsVisible = false;
            NoDetailsView.IsVisible = true;
            DetailsView.IsVisible = false;
            return;
        }

        LoadingView.IsVisible = false;
        NoDetailsView.IsVisible = false;
        DetailsView.IsVisible = true;
    }

    /// <summary>
    /// Loads the details of the specified mod into the viewer.
    /// </summary>
    /// <param name="ModId">The ID of the mod to load.</param>
    /// <param name="newDownloadUrl">The download URL to use instead of the one from the mod details.</param>
    /// <param name="cancellationToken">Cancellation token to cancel the loading of the current details.</param>
    public async Task<bool> LoadModDetailsAsync(int ModId, string? newDownloadUrl = null, CancellationToken cancellationToken = default)
    {
        _loadCancellation?.Cancel();
        using var load = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loadCancellation = load;
        var token = load.Token;
        loadingVisual = true;
        CurrentMod = null;
        ModTitle.Text = t("state.loading");
        ReleaseImages();
        ResetVisibility();
        try
        {
            token.ThrowIfCancellationRequested();
            var modDetailsResult = await GameBananaService.GetModDetails(ModId);
            token.ThrowIfCancellationRequested();
            if (modDetailsResult.IsFailure)
            {
                OverrideDownloadUrl = null;
                NoDetailsView.Title = t("message_error.failed_retrieve_mod.title");
                NoDetailsView.BodyText = modDetailsResult.Error.Message;
                return false;
            }

            CurrentMod = modDetailsResult.Value;
            ModTitle.Text = CurrentMod.Name;
            AuthorName.Text = CurrentMod.Author.Name;
            CategoryBadge.Text = CurrentMod.Category.Name;
            CategoryBadge.IsVisible = !string.IsNullOrWhiteSpace(CurrentMod.Category.Name);
            VersionBadge.Text = CurrentMod.Version;
            VersionBadge.IsVisible = !string.IsNullOrWhiteSpace(CurrentMod.Version);
            LikesCountBox.Text = CurrentMod.LikeCount.ToString();
            ViewsCountBox.Text = CurrentMod.ViewCount.ToString();
            DownloadsCountBox.Text = CurrentMod.DownloadCount.ToString();
            ModDescriptionHtmlPanel.Text = $"<body>{CurrentMod.Text}</body>";
            OverrideDownloadUrl = newDownloadUrl;
            UpdateDownloadButtonState(ModId);
            DetailsScroll.Offset = default;

            // Details and actions are usable while the gallery loads.
            loadingVisual = false;
            ResetVisibility();
            var images = CurrentMod.PreviewMedia?.Images;
            if (images == null || images.Count == 0)
                return true;

            ImagesSection.IsVisible = true;
            ImagesLoading.IsVisible = true;
            foreach (var _ in images)
                ImageCarousel.Items.Add(new ModScreenshotViewModel($"{t("attribute.images")} {ImageCarousel.Items.Count + 1}"));
            ImageCarousel.SelectedIndex = 0;
            UpdateGallerySelection();
            for (var i = 0; i < images.Count; i++)
            {
                var image = images[i];
                var screenshot = (ModScreenshotViewModel)ImageCarousel.Items[i]!;
                token.ThrowIfCancellationRequested();
                var imageResult = await Media.GetImageAsync($"{image.BaseUrl}/{image.File}", token);
                token.ThrowIfCancellationRequested();
                if (imageResult.IsFailure)
                {
                    screenshot.Complete(null);
                    UpdateGallerySelection();
                    continue;
                }

                Bitmap bitmap;
                try
                {
                    using var stream = new MemoryStream(imageResult.Value, writable: false);
                    bitmap = new Bitmap(stream);
                }
                catch (ArgumentException)
                {
                    // A bad remote image must not prevent viewing or installing the mod.
                    screenshot.Complete(null);
                    UpdateGallerySelection();
                    continue;
                }
                screenshot.Complete(bitmap);
                UpdateGallerySelection();
            }
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, load))
            {
                _loadCancellation = null;
                loadingVisual = false;
                ImagesLoading.IsVisible = false;
                ImagesSection.IsVisible = ImageCarousel.Items.Count > 0;
                ResetVisibility();
            }
        }
    }

    private void ImageCarousel_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateGallerySelection();
        if (ImageCarousel.SelectedIndex >= 0)
            ImageCarousel.ScrollIntoView(ImageCarousel.SelectedIndex);
    }

    // Reveal thumbnails within their strip without scrolling the whole details page.
    private void ImageCarousel_RequestBringIntoView(object? sender, RequestBringIntoViewEventArgs e) => e.Handled = true;

    private void PreviousImage_Click(object? sender, RoutedEventArgs e) => ImageCarousel.SelectedIndex--;

    private void NextImage_Click(object? sender, RoutedEventArgs e) => ImageCarousel.SelectedIndex++;

    private void UpdateGallerySelection()
    {
        var index = ImageCarousel.SelectedIndex;
        var count = ImageCarousel.Items.Count;
        var selected = ImageCarousel.SelectedItem as ModScreenshotViewModel;
        BannerImage.Source = selected?.Image;
        // Keep the image's natural aspect ratio at the preferred height; XAML caps wide images to the viewport.
        BannerFrame.Width = selected?.Image is { } image ? image.Size.Width / image.Size.Height * (BannerFrame.Height - 2) + 2 : 464;
        BannerFrame.IsVisible = selected != null;
        BannerLoading.IsVisible = selected?.IsLoading == true;
        BannerUnavailable.IsVisible = selected?.HasFailed == true;
        ImagePosition.Text = count == 0 ? "" : $"{index + 1} / {count}";
        PreviousImage.IsEnabled = index > 0;
        NextImage.IsEnabled = index >= 0 && index < count - 1;
    }

    private void ReleaseImages()
    {
        BannerImage.Source = null;
        BannerFrame.IsVisible = false;
        ImagesSection.IsVisible = false;
        var images = ImageCarousel.Items.OfType<ModScreenshotViewModel>().ToArray();
        ImageCarousel.Items.Clear();
        UpdateGallerySelection();
        foreach (var image in images)
            image.Dispose();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _loadCancellation?.Cancel();
        ReleaseImages();
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateDownloadButtonState(int modId)
    {
        var isInstalled = ModManager.IsModInstalled(modId);
        InstallButton.Content = isInstalled ? t("state.installed") : t("action.download_and_install");
        InstallButton.IsEnabled = !isInstalled;
        UnInstallButton.IsVisible = isInstalled;
    }

    /// <summary>
    /// Clears the mod details from the viewer.
    /// </summary>
    private void ClearDetails()
    {
        _loadCancellation?.Cancel();
        ReleaseImages();
        ModTitle.Text = string.Empty;
        AuthorName.Text = t("state.unknown");
        LikesCountBox.Text = ViewsCountBox.Text = DownloadsCountBox.Text = "0";
        ModDescriptionHtmlPanel.Text = string.Empty;
        IsVisible = false;
    }

    private async void Install_Click(object sender, RoutedEventArgs e) => await InstallCurrentModAsync();

    private async Task InstallCurrentModAsync()
    {
        var mod = CurrentMod;
        if (mod == null || TopLevel.GetTopLevel(this) is not BaseWindow { IsVisible: true } owner)
            return;

        using var lifetime = new CancellationTokenSource();
        void OwnerClosed(object? sender, EventArgs e) => lifetime.Cancel();
        void ViewerDetached(object? sender, VisualTreeAttachmentEventArgs e) => lifetime.Cancel();
        owner.Closed += OwnerClosed;
        DetachedFromVisualTree += ViewerDetached;
        try
        {
            var question = new YesNoWindow().SetMainText(t("question.install_mod.title", new { modName = mod.Name }) ?? mod.Name);
            question.SetModalOwner(owner);
            var confirmation = await question.AwaitAnswer();
            lifetime.Token.ThrowIfCancellationRequested();
            if (!confirmation)
                return;

            var selectedUrl = await SelectDownloadUrlAsync(owner, mod, lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            if (selectedUrl is { IsCancelled: true })
                return;

            var installResult = await DownloadAndInstallCurrentModAsync(owner, mod, selectedUrl?.Url, lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            if (installResult.IsFailure)
            {
                MessageTranslationHelper.ShowMessage(
                    MessageTranslation.Error_ModDownloadFailed,
                    null,
                    new { error = installResult.Error.Message }
                );
            }
            else
            {
                new MessageBoxWindow()
                    .SetMessageType(MessageBoxWindow.MessageType.Message)
                    .SetTitleText(t("message_success.mod_installed.title"))
                    .SetInfoText(t("message_success.mod_installed.extra", new { modName = mod.Name })!)
                    .SetModalOwner(owner)
                    .Show();
            }
            await LoadModDetailsAsync(mod.Id, cancellationToken: lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            owner.Closed -= OwnerClosed;
            DetachedFromVisualTree -= ViewerDetached;
        }
    }

    private async Task<(string? Url, bool IsCancelled)?> SelectDownloadUrlAsync(
        BaseWindow owner,
        GameBananaModDetails mod,
        CancellationToken cancellationToken
    )
    {
        if (OverrideDownloadUrl != null)
            return (OverrideDownloadUrl, false);

        var files = mod.Files is { Count: > 0 } ? mod.Files : mod.ArchivedFiles ?? [];
        if (files.Count == 0)
            return (null, false);
        if (files.Count == 1)
            return (files[0].DownloadUrl, false);

        var picker = new ModFilePickerModal(files);
        picker.SetModalOwner(owner);
        using var cancelRegistration = cancellationToken.Register(() => Dispatcher.UIThread.Post(picker.Close));
        var chosen = await picker.AwaitChoiceAsync();
        cancellationToken.ThrowIfCancellationRequested();
        return chosen == null ? (null, true) : (chosen.DownloadUrl, false);
    }

    private async Task<OperationResult> DownloadAndInstallCurrentModAsync(
        BaseWindow owner,
        GameBananaModDetails mod,
        string? url,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(url))
            return Fail("No downloadable files were found for this mod.");

        var prepareResult = await PrepareToDownloadFile();
        cancellationToken.ThrowIfCancellationRequested();
        if (prepareResult.IsFailure)
            return prepareResult.Error;

        var progressWindow = new ProgressWindow(t("progress.downloading_mod", new { modName = mod.Name })!);
        progressWindow.SetModalOwner(owner);
        progressWindow.Show();
        progressWindow.SetExtraText(t("state.loading"));

        var fileName = GetFileNameFromUrl(url);
        var filePath = fileSystem.Path.Combine(ModPaths.DownloadFolderPath, fileName);
        OperationResult<string?> downloadResult;
        try
        {
            downloadResult = await DownloadModFileAsync(url, filePath, progressWindow, cancellationToken);
        }
        finally
        {
            progressWindow.Close();
        }
        cancellationToken.ThrowIfCancellationRequested();

        if (downloadResult.IsFailure)
            return downloadResult.Error;

        var downloadedFilePath = downloadResult.Value;
        if (string.IsNullOrWhiteSpace(downloadedFilePath))
        {
            TryDeleteTempModsFolder();
            return Ok();
        }

        if (!fileSystem.File.Exists(downloadedFilePath))
            return Fail(t("message_warning.unable_download_mod.extra"));

        var popup = new TextInputWindow()
            .SetMainText(t("attribute.name"))
            .SetInitialText(mod.Name)
            .SetValidation(ModManager.ValidateModName)
            .SetPlaceholderText(t("placeholder.enter_mod_name"));
        popup.SetModalOwner(owner);
        var modName = await popup.ShowDialog();
        cancellationToken.ThrowIfCancellationRequested();
        if (modName == null)
        {
            TryDeleteTempModsFolder();
            return Ok();
        }

        if (string.IsNullOrEmpty(modName))
        {
            TryDeleteTempModsFolder();
            return Fail("Mod name cannot be empty.");
        }

        var invalidChars = fileSystem.Path.GetInvalidFileNameChars();
        if (modName.Any(c => invalidChars.Contains(c)))
        {
            TryDeleteTempModsFolder();
            return Fail(t("message_warning.mod_name_invalid.extra"));
        }

        var installResult = await ModPresentation.RunAsync(
            (progress, _) => ModManager.InstallModFromFileAsync(downloadedFilePath, modName, mod.Author.Name, mod.Id, progress)
        );
        cancellationToken.ThrowIfCancellationRequested();
        if (installResult.IsFailure)
            return installResult.Error;

        return TryDeleteTempModsFolder();
    }

    /// <summary>
    /// Prepares the temporary folder for downloading files.
    /// </summary>
    private async Task<OperationResult> PrepareToDownloadFile()
    {
        try
        {
            var tempFolder = ModPaths.DownloadFolderPath;
            if (fileSystem.Directory.Exists(tempFolder))
                fileSystem.Directory.Delete(tempFolder, true);

            fileSystem.Directory.CreateDirectory(tempFolder);
            await Task.CompletedTask;
            return Ok();
        }
        catch (Exception ex)
        {
            return new OperationError { Message = $"Failed to prepare the temporary download folder: {ex.Message}", Exception = ex };
        }
    }

    private OperationResult TryDeleteTempModsFolder()
    {
        try
        {
            if (fileSystem.Directory.Exists(ModPaths.DownloadFolderPath))
                fileSystem.Directory.Delete(ModPaths.DownloadFolderPath, true);

            return Ok();
        }
        catch (Exception ex)
        {
            return new OperationError { Message = $"Failed to clean up the temporary download folder: {ex.Message}", Exception = ex };
        }
    }

    private async Task<OperationResult<string?>> DownloadModFileAsync(
        string url,
        string filePath,
        ProgressWindow progressWindow,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await Downloads.DownloadToLocationAsync(url, filePath, progressWindow, cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            return new OperationError { Message = $"Failed to download mod file: {ex.Message}", Exception = ex };
        }
    }

    /// <summary>
    /// Extracts the file name from a URL.
    /// </summary>
    private string GetFileNameFromUrl(string url)
    {
        return fileSystem.Path.GetFileName(new Uri(url).AbsolutePath);
    }

    /// <summary>
    /// Clears the mod details and hides the viewer.
    /// </summary>
    public void HideViewer()
    {
        ClearDetails();
        IsVisible = false;
    }

    private void AuthorLink_Click(object? sender, RoutedEventArgs eventArgs)
    {
        var profileUrl = CurrentMod?.Author.ProfileUrl;
        if (profileUrl != null)
            ViewUtils.OpenLink(profileUrl);
    }

    private void GameBananaLink_Click(object? sender, RoutedEventArgs eventArgs)
    {
        var profileUrl = CurrentMod?.ProfileUrl;
        if (profileUrl != null)
            ViewUtils.OpenLink(profileUrl);
    }

    private void ReportLink_Click(object? sender, RoutedEventArgs eventArgs)
    {
        var url = $"https://gamebanana.com/support/add?s=Mod.{CurrentMod?.Id}";
        ViewUtils.OpenLink(url);
    }

    private async void UnInstall_Click(object sender, RoutedEventArgs e)
    {
        var id = CurrentMod?.Id;
        if (id is null or -1)
            return;

        var deleteResult = await ModManager.DeleteModByIdAsync(id.Value);
        if (deleteResult.IsFailure)
        {
            MessageTranslationHelper.ShowMessage(deleteResult.Error);
            return;
        }

        await LoadModDetailsAsync(id.Value);
    }

    public sealed class ModFilePickerModal : ModalContent
    {
        private readonly TaskCompletionSource<GameBananaModFiles?> _choice = new();
        public IReadOnlyList<ActionButton> FileButtons { get; }
        public ActionButton CancelButton { get; }

        public ModFilePickerModal(IReadOnlyList<GameBananaModFiles> files)
            : base(t("question.choose_mod_file.title"))
        {
            IsDismissible = true;
            var downloadIcon = Application.Current?.FindResource("Download") as Geometry;
            var buttons = new List<ActionButton>(files.Count);
            var list = new StackPanel { Spacing = 8 };

            foreach (var file in files)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
                row.Children.Add(
                    new TextBlock
                    {
                        Text = file.FileName,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center,
                    }
                );
                var sizeText = FormatFileSize(file.FileSize);
                if (sizeText.Length > 0)
                {
                    var sizeBlock = new TextBlock
                    {
                        Text = sizeText,
                        Opacity = 0.75,
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(sizeBlock, 1);
                    row.Children.Add(sizeBlock);
                }

                var button = new ActionButton
                {
                    Tone = ActionButtonTone.Secondary,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(12, 10),
                    MinHeight = 40,
                    IconData = downloadIcon,
                    Content = row,
                };
                button.Click += (_, _) =>
                {
                    _choice.TrySetResult(file);
                    Close();
                };
                buttons.Add(button);
                list.Children.Add(button);
            }

            FileButtons = buttons;
            CancelButton = new ActionButton
            {
                Text = t("action.cancel"),
                Tone = ActionButtonTone.Secondary,
                Variant = ActionButtonVariant.Ghost,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            CancelButton.Click += (_, _) => Close();

            var headingText = new TextBlock
            {
                Text = ModalTitle,
                FontSize = 18,
                Foreground = Application.Current?.FindResource("IntenseTitleColor") as IBrush,
                TextWrapping = TextWrapping.Wrap,
            };
            headingText.Classes.Add("TitleText");
            var heading = new ModalHeading { Margin = new Thickness(0, 0, 0, 12), Content = headingText };

            var scroll = new ScrollViewer
            {
                Content = list,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            };
            var root = new Grid
            {
                Width = 440,
                MaxHeight = 520,
                RowDefinitions = new RowDefinitions("Auto,*,Auto"),
                RowSpacing = 12,
            };
            root.Children.Add(heading);
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);
            Grid.SetRow(CancelButton, 2);
            root.Children.Add(CancelButton);
            Content = root;
        }

        protected override void BeforeClose() => _choice.TrySetResult(null);

        public Task<GameBananaModFiles?> AwaitChoiceAsync()
        {
            Show();
            return _choice.Task;
        }

        private static string FormatFileSize(int bytes) =>
            bytes switch
            {
                <= 0 => "",
                < 1024 => $"{bytes} B",
                < 1024 * 1024 => $"{bytes / 1024d:0.#} KB",
                < 1024 * 1024 * 1024 => $"{bytes / (1024d * 1024):0.##} MB",
                _ => $"{bytes / (1024d * 1024 * 1024):0.##} GB",
            };
    }
}
