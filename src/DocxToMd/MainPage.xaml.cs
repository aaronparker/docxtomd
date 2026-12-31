using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using DocxToMd.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.ViewManagement;

namespace DocxToMd;

public sealed partial class MainPage : Page
{
    private const double SplitEnterWidth = 984;
    private const double SplitExitWidth = 936;
    private const double MinimumPaneWidth = 400;
    private MarkdownDocument? document;
    private WebView2? preview;
    private bool loading;
    private bool initializingPreview;
    private ulong previewNavigationId;
    private bool savingPaneSplitOnClose;
    private PreviewContent? previewContent;
    private string? loadingMessage;
    private string? conversionMessage;
    private string? sourcePath;
    private string? conversionSourcePath;
    private string? pendingSourcePath;
    private string? pendingDestination;
    private ConversionResult? result;
    private CancellationTokenSource? conversionCancellation;
    private Task? conversionTask;
    private bool transitioning;
    private bool allowClose;
    private bool updatingText;
    private bool compactPreviewLayout;
    private bool responsiveLayoutInitialized;
    private bool tabsView;
    private bool lastFocusedPreview;
    private bool changingLayout;
    private double paneSplit = 0.5;
    private string? expectedEditorText;
    private string? pandocDirectory;
    private ReferenceDocumentPreference referencePreference = null!;
    private string? wordResultPath;
    private readonly UISettings uiSettings = new();
    private readonly DispatcherTimer previewTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    internal event Action<bool>? SearchContentChanged;
    internal bool HasSearchableMarkdown => !isConvertPage && Workspace.Visibility == Visibility.Visible &&
        pendingSourcePath is null && document is not null;
    internal string SearchText => HasSearchableMarkdown ? MarkdownText.Text : "";

    internal void RevealSearchMatch(int offset, int length)
    {
        Navigation.SelectedItem = WorkspaceNav;
        if (RecentPane.Visibility == Visibility.Visible) HideRecent();
        if (compactPreviewLayout) CombinedTabs.SelectedItem = DocumentTab;
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) as Control;
        MarkdownText.Focus(FocusState.Programmatic);
        MarkdownText.Select(offset, length);
        MarkdownText.UpdateLayout();
        if (FindScrollViewer(MarkdownText) is { } scroll)
        {
            var rect = MarkdownText.GetRectFromCharacterIndex(offset, false);
            scroll.ChangeView(null, scroll.VerticalOffset + rect.Top - scroll.ViewportHeight / 2, null, true);
        }
        focused?.Focus(FocusState.Programmatic);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer scroll) return scroll;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }

    public MainPage()
    {
        InitializeComponent();
        InitializeBatch();
        previewTimer.Tick += (_, _) => { previewTimer.Stop(); RefreshResultPreview(); };
        Navigation.SelectedItem = WorkspaceNav;
        LightPreviewToggle.IsChecked = AppSettings.GetValue("LightPreview") is true;
        LightPreviewToggle.Checked += LightPreview_Toggled;
        LightPreviewToggle.Unchecked += LightPreview_Toggled;
        tabsView = AppSettings.GetValue("WorkspaceView") as string == "Tabs";
        AutoViewItem.IsChecked = !tabsView;
        TabsViewItem.IsChecked = tabsView;
        CombinedTabs.SelectedItem = DocumentTab;
        FullPathToggle.IsOn = AppSettings.GetValue("ShowFullPath") is not false;
        FullPathToggle.Toggled += FullPath_Toggled;
        SearchBoxToggle.IsOn = AppSettings.GetValue("ShowSearchBox") is not false;
        SearchBoxToggle.Toggled += SearchBox_Toggled;
        referencePreference = new ReferenceDocumentPreference(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            AppSettings.GetValue("ReferenceDocument") as string);
        UpdateDefaultDestination();
        UpdateReferenceDocument();
        var stored = AppSettings.GetValue("Theme") as string;
        ThemePicker.SelectedIndex = stored switch { "Light" => 1, "Dark" => 2, _ => 0 };
        RestorePaneSplit();
        UpdatePreviewSurface();
        UpdateCommands();
        ActualThemeChanged += (_, _) =>
        {
            RenderPreview();
            UpdateBatchCommandForegrounds();
        };
        Loaded += async (_, _) =>
        {
            if (!savingPaneSplitOnClose)
            {
                App.Window.AppWindow.Closing += (_, _) => SavePaneSplit();
                App.Window.AppWindow.Closing += Window_Closing;
                savingPaneSplitOnClose = true;
            }
            if (App.Window.Content is FrameworkElement root) root.RequestedTheme = RequestedTheme;
            UpdateRecentJumpList();
            await InitializePreviewAsync();
            recentShortcutsReady = true;
            shellFilesReady = true;
            ProcessRecentShortcuts();
            ProcessShellFiles();
        };
    }

    private void RestorePaneSplit()
    {
        if (AppSettings.GetValue("PaneSplit") is not double ratio) return;
        if (!double.IsFinite(ratio) || ratio <= 0 || ratio >= 1)
        {
            Debug.WriteLine($"Ignoring invalid stored pane split: {ratio}");
            return;
        }
        paneSplit = ratio;
    }

    private void SavePaneSplit()
    {
        if (compactPreviewLayout) return;
        var total = MarkdownColumn.ActualWidth + PreviewColumn.ActualWidth;
        // Columns have no size while Settings is shown; keep the previous value.
        if (total <= 0) return;
        paneSplit = MarkdownColumn.ActualWidth / total;
        AppSettings.Values["PaneSplit"] = paneSplit;
    }

    private void PanesGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateWorkspaceLayout(e.NewSize.Width);
    }

    private void UpdateWorkspaceLayout(double width)
    {
        if (width <= 0) return;
        var compact = tabsView || width < (compactPreviewLayout ? SplitEnterWidth : SplitExitWidth);
        if (responsiveLayoutInitialized && compact == compactPreviewLayout) return;
        var wasInitialized = responsiveLayoutInitialized;
        responsiveLayoutInitialized = true;
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        var focusInPane = IsWithin(focused, MarkdownPane) || IsWithin(focused, PreviewPane) ||
            IsWithin(focused, DocumentHeading) || IsWithin(focused, PreviewHeading) ||
            IsWithin(focused, PreviewSplitter);
        if (wasInitialized && !compactPreviewLayout && compact) SavePaneSplit();
        compactPreviewLayout = compact;
        changingLayout = true;
        try
        {
            if (compact)
            {
                CombinedTabs.SelectedItem = lastFocusedPreview ? PreviewTab : DocumentTab;
                MarkdownColumn.MinWidth = 0;
                PreviewColumn.MinWidth = 0;
                SplitterColumn.Width = new GridLength(0);
                PreviewColumn.Width = new GridLength(0);
                MarkdownColumn.Width = new GridLength(1, GridUnitType.Star);
                Grid.SetColumn(PreviewPane, 0);
                PreviewSplitter.Visibility = Visibility.Collapsed;
                DocumentHeading.Visibility = Visibility.Collapsed;
                PreviewHeading.Visibility = Visibility.Collapsed;
                CombinedTabs.Visibility = Visibility.Visible;
                UpdateCompactTabIndicators(false);
                UpdateSelectedPane();
                if (focusInPane) (lastFocusedPreview ? PreviewTab : DocumentTab).Focus(FocusState.Keyboard);
            }
            else
            {
                MarkdownPane.Visibility = Visibility.Visible;
                PreviewPane.Visibility = Visibility.Visible;
                Grid.SetColumn(PreviewPane, 2);
                MarkdownColumn.MinWidth = MinimumPaneWidth;
                PreviewColumn.MinWidth = MinimumPaneWidth;
                SplitterColumn.Width = GridLength.Auto;
                MarkdownColumn.Width = new GridLength(paneSplit, GridUnitType.Star);
                PreviewColumn.Width = new GridLength(1 - paneSplit, GridUnitType.Star);
                PreviewSplitter.Visibility = Visibility.Visible;
                CombinedTabs.Visibility = Visibility.Collapsed;
                DocumentHeading.Visibility = Visibility.Visible;
                PreviewHeading.Visibility = Visibility.Visible;
                if (IsWithin(focused, CombinedTabs))
                    (lastFocusedPreview ? PreviewHeadingTab : DocumentHeadingTab).Focus(FocusState.Keyboard);
            }
        }
        finally { changingLayout = false; }
        UpdateStatus();
    }

    private static bool IsWithin(DependencyObject? element, DependencyObject parent)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element == parent) return true;
        return false;
    }

    private void DocumentPane_GotFocus(object sender, RoutedEventArgs e) => lastFocusedPreview = false;
    private void PreviewPane_GotFocus(object sender, RoutedEventArgs e) => lastFocusedPreview = true;

    public static double TabIndicatorOpacity(bool selected) => selected ? 1 : 0;

    private void CombinedTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changingLayout || !responsiveLayoutInitialized || !compactPreviewLayout) return;
        lastFocusedPreview = ReferenceEquals(CombinedTabs.SelectedItem, PreviewTab);
        UpdateCompactTabIndicators(true);
        UpdateSelectedPane();
    }

    private void UpdateCompactTabIndicators(bool animate)
    {
        var transitionDuration = TimeSpan.FromMilliseconds(200);
        var transitionsEnabled = animate && uiSettings.AnimationsEnabled;
        foreach (var (indicator, selected) in new[]
        {
            (CompactDocumentIndicator, ReferenceEquals(CombinedTabs.SelectedItem, DocumentTab)),
            (CompactPreviewIndicator, ReferenceEquals(CombinedTabs.SelectedItem, PreviewTab))
        })
        {
            indicator.OpacityTransition = transitionsEnabled ? new ScalarTransition { Duration = transitionDuration } : null;
            indicator.ScaleTransition = transitionsEnabled ? new Vector3Transition { Duration = transitionDuration } : null;
            indicator.Opacity = selected ? 1 : 0;
            indicator.Scale = new Vector3(selected ? 1 : 0.25f, 1, 1);
        }
    }

    private void UpdateSelectedPane()
    {
        var showPreview = ReferenceEquals(CombinedTabs.SelectedItem, PreviewTab);
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        if (IsWithin(focused, showPreview ? MarkdownPane : PreviewPane))
            (showPreview ? PreviewTab : DocumentTab).Focus(FocusState.Keyboard);
        MarkdownPane.Visibility = showPreview ? Visibility.Collapsed : Visibility.Visible;
        PreviewPane.Visibility = showPreview ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AutoView_Click(object sender, RoutedEventArgs e) => SetTabsView(false);
    private void TabsView_Click(object sender, RoutedEventArgs e) => SetTabsView(true);

    private void SetTabsView(bool value)
    {
        tabsView = value;
        AutoViewItem.IsChecked = !value;
        TabsViewItem.IsChecked = value;
        AppSettings.Values["WorkspaceView"] = value ? "Tabs" : "Auto";
        UpdateWorkspaceLayout(PanesGrid.ActualWidth);
    }

    private void Navigation_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!args.IsSettingsSelected && args.SelectedItem is NavigationViewItem selected)
            SwitchWorkspace(ReferenceEquals(selected, ConvertNav));
        Workspace.Visibility = args.IsSettingsSelected ? Visibility.Collapsed : Visibility.Visible;
        Settings.Visibility = args.IsSettingsSelected ? Visibility.Visible : Visibility.Collapsed;
        SearchContentChanged?.Invoke(true);
    }

    private async void DocumentShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (Workspace.Visibility != Visibility.Visible) return;
        args.Handled = true;
        switch (sender.Key)
        {
            case VirtualKey.O:
                if (isConvertPage) await AddFilesAsync();
                else await OpenDocumentAsync();
                break;
            case VirtualKey.S:
                if (!isConvertPage) await SaveFromCommandAsync(false);
                break;
            case VirtualKey.F5:
                if (!isConvertPage) await ReloadDocumentAsync();
                break;
        }
    }

    private void PaneNavigation_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        var historyVisible = RecentPane.Visibility == Visibility.Visible;
        Control historyFallback = compactPreviewLayout ? DocumentTab : DocumentHeadingTab;
        Control leftTarget = historyVisible ? RecentList.Items.Count > 0 ? RecentList : historyFallback :
            isConvertPage ? ConversionList : pendingSourcePath is null ? MarkdownText :
            conversionCancellation is null ? ChangeSourceDestinationButton : CancelButton;
        Control[] targets = Settings.Visibility == Visibility.Visible
            ? [WorkspaceNav, ThemePicker]
            : compactPreviewLayout ? [WorkspaceNav, ReferenceEquals(CombinedTabs.SelectedItem, PreviewTab) ? PreviewTab : leftTarget]
            : [WorkspaceNav, leftTarget, PreviewHeadingTab];
        var focused = FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        var current = -1;
        for (var element = focused; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element == MarkdownPane) { current = 1; break; }
            if (element == PreviewPane) { current = 2; break; }
            if (element == PreviewHeading || element == CombinedTabs && ReferenceEquals(CombinedTabs.SelectedItem, PreviewTab)) { current = compactPreviewLayout ? 1 : 2; break; }
            if (element == CombinedTabs || element == DocumentHeading) { current = 1; break; }
            if (element == Settings) { current = 1; break; }
            if (element == Navigation) { current = 0; break; }
        }

        var backwards = sender.Modifiers == VirtualKeyModifiers.Shift;
        var next = current < 0 ? (backwards ? targets.Length - 1 : 0)
            : (current + (backwards ? -1 : 1) + targets.Length) % targets.Length;
        args.Handled = targets[next].Focus(FocusState.Keyboard);
        if (!args.Handled && historyVisible && ReferenceEquals(targets[next], RecentList))
            args.Handled = historyFallback.Focus(FocusState.Keyboard);
    }

    private void Theme_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ThemePicker.SelectedItem is not ComboBoxItem item) return;
        var theme = item.Tag.ToString()!;
        AppSettings.Values["Theme"] = theme;
        RequestedTheme = theme switch { "Light" => ElementTheme.Light, "Dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        if (App.Window?.Content is FrameworkElement root) root.RequestedTheme = RequestedTheme;
        RenderPreview();
    }

    private void LightPreview_Toggled(object sender, RoutedEventArgs e)
    {
        AppSettings.Values["LightPreview"] = LightPreviewToggle.IsChecked is true;
        RenderPreview();
    }

    private void FullPath_Toggled(object sender, RoutedEventArgs e)
    {
        AppSettings.Values["ShowFullPath"] = FullPathToggle.IsOn;
        UpdateStatus();
    }

    private void SearchBox_Toggled(object sender, RoutedEventArgs e)
    {
        AppSettings.SetValue("ShowSearchBox", SearchBoxToggle.IsOn);
    }

    private void UpdateDefaultDestination()
    {
        var path = GetDefaultDestination();
        DefaultDestinationText.Text = string.IsNullOrWhiteSpace(path) ? "No default folder selected" : path;
    }

    private static string GetDefaultDestination()
    {
        var stored = AppSettings.GetValue("DefaultDestination") as string;
        return string.IsNullOrWhiteSpace(stored)
            ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            : stored;
    }

    private async void ChooseDefaultDestination_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = await PickConversionFolderAsync();
            if (folder is null) return;
            AppSettings.Values["DefaultDestination"] = folder;
            UpdateDefaultDestination();
        }
        catch (Exception ex) { ShowError("Could not set the default destination", ex); }
    }

    private void ClearDefaultDestination_Click(object sender, RoutedEventArgs e)
    {
        AppSettings.Values.Remove("DefaultDestination");
        UpdateDefaultDestination();
    }

    private void UpdateReferenceDocument() => ReferenceDocumentPathText.Text = referencePreference.EffectivePath;

    private async void BrowseReferenceDocument_Click(object sender, RoutedEventArgs e)
    {
        var previousPath = referencePreference.CustomPath;
        transitioning = true;
        BrowseReferenceDocumentButton.IsEnabled = false;
        ResetReferenceDocumentButton.IsEnabled = false;
        UpdateCommands();
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            foreach (var extension in new[] { ".docx", ".docm", ".dotm", ".dotx" })
                picker.FileTypeFilter.Add(extension);
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            var executable = await GetPandocAsync(CancellationToken.None);
            await referencePreference.SelectAsync(executable, file.Path);
            AppSettings.Values["ReferenceDocument"] = referencePreference.CustomPath;
            UpdateReferenceDocument();
            SettingsErrorBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            referencePreference = new ReferenceDocumentPreference(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), previousPath);
            UpdateReferenceDocument();
            ShowSettingsError("Could not use the Reference document", ex);
        }
        finally
        {
            transitioning = false;
            BrowseReferenceDocumentButton.IsEnabled = true;
            ResetReferenceDocumentButton.IsEnabled = true;
            UpdateCommands();
        }
    }

    private void ResetReferenceDocument_Click(object sender, RoutedEventArgs e)
    {
        var previousPath = referencePreference.CustomPath;
        try
        {
            AppSettings.Values.Remove("ReferenceDocument");
            referencePreference.Reset();
            UpdateReferenceDocument();
            SettingsErrorBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            referencePreference = new ReferenceDocumentPreference(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), previousPath);
            UpdateReferenceDocument();
            ShowSettingsError("Could not reset the Reference document", ex);
        }
    }

    private void ShowSettingsError(string title, Exception ex)
    {
        SettingsErrorBar.Title = title;
        SettingsErrorBar.Message = ex.Message;
        SettingsErrorBar.Severity = InfoBarSeverity.Error;
        SettingsErrorBar.IsOpen = true;
    }

    private Task<string?> ConfirmConversionAsync(string path) =>
        ConfirmConversionDestinationAsync(
            $"Convert {System.IO.Path.GetFileName(path)} and save {System.IO.Path.GetFileNameWithoutExtension(path)}.md to:",
            "The source document will not be modified. The Markdown result is saved before it replaces the current workspace.");

    private async Task<string?> ConfirmConversionDestinationAsync(string prompt, string explanation)
    {
        var destination = GetDefaultDestination();
        while (true)
        {
            if (string.IsNullOrWhiteSpace(destination))
            {
                destination = await PickConversionFolderAsync();
                if (destination is null) return null;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme,
                Title = "Confirm conversion",
                Content = $"{prompt}\n{destination}\n\n{explanation}",
                PrimaryButtonText = "Convert and save",
                PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
                SecondaryButtonText = "Change folder",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.Primary) return destination;
            if (choice != ContentDialogResult.Secondary) return null;
            destination = await PickConversionFolderAsync();
            if (destination is null) return null;
        }
    }

    private async Task<string?> PickConversionFolderAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(App.Window.AppWindow.Id)
        {
            CommitButtonText = "Select folder"
        };
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    private async Task<string?> PickSaveAsPathAsync(ConversionResult target)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(App.Window.AppWindow.Id)
        {
            DefaultFileExtension = ".md",
            ShowOverwritePrompt = false,
            SuggestedFileName = System.IO.Path.GetFileNameWithoutExtension(target.SourcePath)
        };
        picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    private async void Open_Click(object sender, RoutedEventArgs e) => await OpenDocumentAsync();

    private async Task OpenDocumentAsync()
    {
        if (loading || transitioning || isConvertPage) return;
        HideRecent();
        transitioning = true;
        UpdateCommands();
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
        picker.FileTypeFilter.Add(".md");
        picker.FileTypeFilter.Add(".markdown");
        picker.FileTypeFilter.Add(".docx");
        try
        {
            if (!await StopConversionForTransitionAsync()) return;
            SetLoading(true, "Choosing a document...");
            var file = await picker.PickSingleFileAsync();
            if (file is null || !await ConfirmUnsavedAsync()) return;
            await OpenSelectedFileAsync(file);
        }
        catch (Exception ex) { ShowError("Could not open the document", ex); }
        finally { transitioning = false; SetLoading(false); }
    }

    private async Task OpenSelectedFileAsync(StorageFile file)
    {
        if (System.IO.Path.GetExtension(file.Path).Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            var properties = await file.GetBasicPropertiesAsync();
            ShowSourceDetails(file.Path, properties.DateModified.LocalDateTime, properties.Size);
        }
        else
        {
            await LoadAsync(file.Path);
            ReleaseResult();
            sourcePath = null;
            HideSourceDetails();
        }
        SelectDocumentForNewFile();
        RecordRecent(file.Path);
    }

        private void ShowSourceDetails(string path, DateTime modified, ulong size)
        {
            SetWordResultAction(null);
            pendingSourcePath = path;
            SearchContentChanged?.Invoke(true);
            pendingDestination = GetDefaultDestination();
            SourceName.Text = Path.GetFileName(path);
            SourceFolder.Text = Path.GetDirectoryName(path) ?? path;
            SourceModified.Text = $"Modified: {modified:g}";
            SourceSize.Text = $"Size: {size:N0} bytes";
            SourceDestination.Text = string.IsNullOrWhiteSpace(pendingDestination)
                ? "Choose a destination folder" : pendingDestination;
            MarkdownText.Visibility = Visibility.Collapsed;
            MarkdownPlaceholder.Visibility = Visibility.Collapsed;
            SourceDetails.Visibility = Visibility.Visible;
            UpdatePreviewSurface();
            ErrorBar.IsOpen = false;
            UpdateCommands();
            UpdateStatus();
        }

        private void HideSourceDetails()
        {
            pendingSourcePath = null;
            pendingDestination = null;
            SourceDetails.Visibility = Visibility.Collapsed;
            MarkdownText.Visibility = Visibility.Visible;
            MarkdownPlaceholder.Visibility = document is null ? Visibility.Visible : Visibility.Collapsed;
            UpdatePreviewSurface();
            UpdateCommands();
            UpdateStatus();
        }

        private async void ChangeSourceDestination_Click(object sender, RoutedEventArgs e)
        {
            if (pendingSourcePath is null || loading || transitioning || conversionCancellation is not null) return;
            transitioning = true;
            UpdateCommands();
            try
            {
                var folder = await PickConversionFolderAsync();
                if (folder is null) return;
                pendingDestination = folder;
                SourceDestination.Text = folder;
            }
            catch (Exception ex) { ShowError("Could not choose a destination folder", ex); }
            finally { transitioning = false; UpdateCommands(); }
        }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await ReloadDocumentAsync();

    private async Task ReloadDocumentAsync()
    {
        if (isConvertPage || loading || transitioning || pendingSourcePath is not null || result is not null || sourcePath is not null || document is null) return;
        try
        {
            SetLoading(true, "Reloading...");
            await LoadAsync(document.Path);
        }
        catch (Exception ex) { ShowError("Could not reload the Markdown document", ex); }
        finally { SetLoading(false); }
    }

    private async Task LoadAsync(string path)
    {
        var next = await DocumentLoader.LoadAsync(path);
        document = next;
        SetWordResultAction(null);
        SetEditorText(next.Text);
        MarkdownPlaceholder.Visibility = Visibility.Collapsed;
        ErrorBar.IsOpen = false;
        RenderPreview();
    }

    private void SetLoading(bool value, string? message = null)
    {
        loading = value;
        loadingMessage = message;
        UpdateCommands();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (isConvertPage)
        {
            var completed = batch.Items.Count(item => item.Status == ConversionItemStatus.Succeeded);
            StatusText.Text = (conversionMessage is null ? "" : $"{conversionMessage} \u2014 ") +
                $"{completed}/{batch.Items.Count} completed" +
                (SelectedConversion is { } selected ? $" \u2014 {DisplayPath(selected.SourcePath)} \u2014 {selected.StatusLabel}" : "") +
                (loading ? $" \u2014 {loadingMessage}" : "");
            return;
        }
        var state = result is null || pendingSourcePath is not null ? "" : $"{(result.IsUnsaved ? " — Unsaved" : "")}" +
            (result.Destination is null ? "" : $" — Saved: {DisplayPath(result.Destination)}");
        StatusText.Text = (conversionMessage is null ? "" : $"{conversionMessage} — ") +
            $"{DisplayName()}{state}" +
            (loading ? $" — {loadingMessage}" : "") +
            (ErrorBar.IsOpen && ErrorBar.Severity == InfoBarSeverity.Error ? " — Error" : "");
    }

    private void SetConversionStatus(string? message)
    {
        conversionMessage = message;
        ConversionProgress.IsIndeterminate = message is not null;
        ConversionProgress.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateStatus();
        var peer = FrameworkElementAutomationPeer.FromElement(StatusText)
            ?? FrameworkElementAutomationPeer.CreatePeerForElement(StatusText);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private string DisplayName() => conversionSourcePath is not null ? DisplayPath(conversionSourcePath) :
        pendingSourcePath is not null ? DisplayPath(pendingSourcePath) :
        sourcePath is not null ? DisplayPath(sourcePath) :
        document is null ? "No document open" : DisplayPath(document.Path);

    private string DisplayPath(string path) =>
        FullPathToggle.IsOn && !compactPreviewLayout ? path : System.IO.Path.GetFileName(path);

    private void ShowError(string title, Exception ex)
    {
        OpenWordResultButton.Visibility = Visibility.Collapsed;
        ErrorBar.Title = title;
        ErrorBar.Severity = InfoBarSeverity.Error;
        ErrorBar.Message = ex.Message;
        ErrorBar.IsOpen = true;
        UpdateStatus();
    }

    private void ShowInformation(string title, string message)
    {
        OpenWordResultButton.Visibility = Visibility.Collapsed;
        ErrorBar.Title = title;
        ErrorBar.Severity = InfoBarSeverity.Informational;
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
        UpdateStatus();
    }

    private void UpdateCommands()
    {
        var busy = loading || transitioning;
        var converting = conversionCancellation is not null;
        var availability = GetConversionAvailability(busy || converting);
        var batchVisibility = isConvertPage ? Visibility.Visible : Visibility.Collapsed;
        var markdownVisibility = isConvertPage ? Visibility.Collapsed : Visibility.Visible;
        StandaloneDiagnosticsActions.Visibility = !isConvertPage && !standaloneDiagnosticsDismissed &&
            standaloneDiagnostics?.HasNotableDiagnostics is true && !busy && !converting
            ? Visibility.Visible : Visibility.Collapsed;
        BatchDiagnosticsActions.Visibility = isConvertPage && SelectedConversion?.Diagnostics?.HasNotableDiagnostics is true && !busy && !converting
            ? Visibility.Visible : Visibility.Collapsed;
        Navigation.IsEnabled = !busy && !converting;
        OpenButton.Visibility = SingleConvertCommand.Visibility = SaveCommand.Visibility = markdownVisibility;
        ReloadButton.Visibility = CloseButton.Visibility = markdownVisibility;
        AddFilesButton.Visibility = ListAddFolderButton.Visibility = ClearListButton.Visibility =
            BatchActionsSeparator.Visibility = RemoveFileButton.Visibility = SkipFileButton.Visibility =
            RetryFileButton.Visibility = BatchConvertButton.Visibility = batchVisibility;
        OpenButton.IsEnabled = !busy;
        AddFilesButton.IsEnabled = ListAddFolderButton.IsEnabled = !busy && !converting;
        ClearListButton.IsEnabled = !busy && !converting && HasBatch;
        RemoveFileButton.IsEnabled = !busy && !converting && SelectedConversion is not null;
        SkipFileButton.IsEnabled = !busy && !converting && SelectedConversion?.CanSkip is true;
        RetryFileButton.IsEnabled = !busy && !converting && SelectedConversion?.CanRetry is true;
        ReloadButton.IsEnabled = !isConvertPage && !busy && !converting && pendingSourcePath is null && result is null && sourcePath is null && document is not null;
        BatchConvertButton.IsEnabled = isConvertPage && availability.ToMarkdown;
        UpdateBatchCommandForegrounds();
        ConvertButton.IsEnabled = availability.ToMarkdown || availability.ToWord;
        ConvertButtonText.Text = availability.ToWord ? "Convert to Word" :
            availability.ToMarkdown ? "Convert to Markdown" : "Convert";
        ConvertToMarkdownItem.IsEnabled = availability.ToMarkdown;
        ConvertToWordItem.IsEnabled = availability.ToWord;
        SaveButton.IsEnabled = !busy && !converting && pendingSourcePath is null && result is not null;
        CancelButton.Visibility = converting ? Visibility.Visible : Visibility.Collapsed;
        CancelButton.Label = isConvertPage ? "Stop" : "Cancel";
        CancelButton.IsEnabled = !busy && converting;
        CloseButton.IsEnabled = !busy && !converting && (pendingSourcePath is not null || document is not null);
        LightPreviewToggle.IsEnabled = pendingSourcePath is null && document is not null &&
            preview?.CoreWebView2 is not null && PreviewUnavailable.Visibility != Visibility.Visible;
        PreviewConvertButton.IsEnabled = availability.ToMarkdown;
        ChangeSourceDestinationButton.IsEnabled = !busy && !converting;
        MarkdownText.IsReadOnly = result is null || converting || busy;
        ReadOnlyIndicator.Visibility = !isConvertPage && pendingSourcePath is null && document is not null && result is null
            ? Visibility.Visible : Visibility.Collapsed;
        CompactReadOnlyIndicator.Visibility = ReadOnlyIndicator.Visibility;
        SearchContentChanged?.Invoke(false);
        ProcessRecentShortcuts();
    }

    private void UpdateBatchCommandForegrounds()
    {
        var disabledForeground = DisabledCommandForegroundSource.Foreground;
        UpdateBatchCommandForeground(ClearListButton, disabledForeground);
        UpdateBatchCommandForeground(RemoveFileButton, disabledForeground);
        UpdateBatchCommandForeground(SkipFileButton, disabledForeground);
        UpdateBatchCommandForeground(RetryFileButton, disabledForeground);
        UpdateBatchCommandForeground(BatchConvertButton, disabledForeground);
    }

    private static void UpdateBatchCommandForeground(AppBarButton button, Brush disabledForeground)
    {
        if (button.IsEnabled)
        {
            button.ClearValue(Control.ForegroundProperty);
            return;
        }

        button.Foreground = disabledForeground;
    }

    private void SelectDocumentForNewFile()
    {
        lastFocusedPreview = false;
        if (compactPreviewLayout) CombinedTabs.SelectedItem = DocumentTab;
    }

    private void UpdatePreviewSurface()
    {
        if (isConvertPage)
        {
            var selected = SelectedConversion;
            var hasPreview = selected?.Preview is not null;
            FormattedPreview.Visibility = hasPreview ? Visibility.Visible : Visibility.Collapsed;
            PreviewEmpty.Visibility = hasPreview ? Visibility.Collapsed : Visibility.Visible;
            PreviewEmptyText.Text = selected?.Diagnostics?.PreviewUnavailable is not null && !hasPreview
                ? "Preview unavailable. The conversion outcome is unchanged."
                : selected is null ? "Select a file to see its preview." :
                $"{selected.Name}\n\n{selected.StatusLabel}\n{selected.Details}";
            PreviewConvertButton.Visibility = Visibility.Collapsed;
            return;
        }
        var empty = pendingSourcePath is not null || document is null;
        FormattedPreview.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        PreviewEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        PreviewEmptyText.Text = pendingSourcePath is null && document is null && standaloneDiagnostics?.PreviewUnavailable is not null
            ? "Preview unavailable. The conversion outcome is unchanged."
            : pendingSourcePath is not null
            ? "Convert to Markdown to see a preview."
            : "Open a Markdown document to see a preview.";
        PreviewConvertButton.Visibility = pendingSourcePath is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetEditorText(string text)
    {
        expectedEditorText = NormalizeLineEndings(text);
        updatingText = true;
        try { MarkdownText.Text = text; }
        finally { updatingText = false; }
        SearchContentChanged?.Invoke(true);
    }

    private void MarkdownText_Changed(object sender, TextChangedEventArgs e)
    {
        var text = NormalizeLineEndings(MarkdownText.Text);
        if (updatingText || result is null) return;
        SearchContentChanged?.Invoke(false);
        if (result.Text == text || expectedEditorText == text)
        {
            expectedEditorText = null;
            return;
        }
        expectedEditorText = null;
        result.Text = text;
        result.IsUnsaved = true;
        previewTimer.Stop();
        previewTimer.Start();
        UpdateStatus();
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private void RefreshResultPreview()
    {
        if (result is null) return;
        try
        {
            document = result.Render();
            if (standaloneDiagnostics?.PreviewUnavailable?.StartsWith("Markdown preview generation failed:", StringComparison.Ordinal) is true)
                standaloneDiagnostics.PreviewUnavailable = null;
            UpdatePreviewSurface();
            RenderPreview();
        }
        catch (Exception ex)
        {
            document = null;
            if (standaloneDiagnostics is not null) standaloneDiagnostics.PreviewUnavailable = PreviewGenerationFailure(ex);
            UpdatePreviewSurface();
            ShowError("Could not update the preview", ex);
        }
    }

    private void ReleaseResult()
    {
        previewTimer.Stop();
        var previous = result;
        result = null;
        previous?.Dispose();
    }

    private ConversionAvailability GetConversionAvailability(bool isBusy = false) =>
        isConvertPage ? new ConversionAvailability(!isBusy && conversionCancellation is null && batch.HasPending, false) :
        ConversionEligibility.GetAvailability(
            pendingSourcePath is not null || sourcePath is not null,
            pendingSourcePath is null && sourcePath is null && result is null && document is not null,
            result is not null,
            isBusy || loading || transitioning || conversionCancellation is not null);

    private async void Convert_Click(SplitButton sender, SplitButtonClickEventArgs e)
    {
        var availability = GetConversionAvailability();
        if (availability.ToMarkdown) await ConvertWordToMarkdownAsync();
        else if (availability.ToWord) await ConvertMarkdownToWordAsync();
    }

    private async void ConvertToMarkdown_Click(object sender, RoutedEventArgs e)
    {
        if (GetConversionAvailability().ToMarkdown) await ConvertWordToMarkdownAsync();
    }

    private async void ConvertToWord_Click(object sender, RoutedEventArgs e)
    {
        if (GetConversionAvailability().ToWord) await ConvertMarkdownToWordAsync();
    }

    private async Task ConvertWordToMarkdownAsync()
    {
        if (isConvertPage) { await ConvertBatchAsync(); return; }
        var source = pendingSourcePath ?? sourcePath;
        if (loading || transitioning || conversionCancellation is not null || source is null) return;
        transitioning = true;
        UpdateCommands();
        try
        {
            if (pendingSourcePath is null && !await ConfirmUnsavedAsync()) return;
            var destination = pendingSourcePath is null ? await ConfirmConversionAsync(source) : pendingDestination;
            if (destination is null) return;
            await StartConversionAsync(source, destination);
        }
        finally
        {
            transitioning = false;
            UpdateCommands();
            UpdateStatus();
        }
    }

    private async Task<string?> ConfirmWordConversionAsync(string path)
    {
        var destination = GetDefaultDestination();
        while (true)
        {
            if (string.IsNullOrWhiteSpace(destination))
            {
                destination = await PickConversionFolderAsync();
                if (destination is null) return null;
            }

            var outputName = Path.GetFileNameWithoutExtension(path) + ".docx";
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme,
                Title = "Confirm conversion",
                Content = $"Convert {Path.GetFileName(path)} and save {outputName} to:\n{destination}\n\n" +
                    "The Markdown file's frontmatter will be updated when needed, such as to record the template path. " +
                    "The Reference document supplies styles and page formatting only.",
                PrimaryButtonText = "Convert and save",
                PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
                SecondaryButtonText = "Change folder",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.Primary) return destination;
            if (choice != ContentDialogResult.Secondary) return null;
            destination = await PickConversionFolderAsync();
            if (destination is null) return null;
        }
    }

    private async Task ConvertMarkdownToWordAsync()
    {
        var availability = GetConversionAvailability();
        var source = document;
        if (!availability.ToWord || source is null) return;
        ConversionDiagnostics? diagnostics = null;
        transitioning = true;
        UpdateCommands();
        try
        {
            var destination = await ConfirmWordConversionAsync(source.Path);
            if (destination is null) return;
            standaloneDiagnosticsDismissed = false;
            standaloneDiagnostics = diagnostics = NewDiagnostics(source.Path, "Markdown to Word");
            var outputPath = Path.Combine(destination, Path.GetFileNameWithoutExtension(source.Path) + ".docx");
            var snapshot = await WordResultSaver.CaptureSnapshotAsync(outputPath);
            if (snapshot.Exists && !await ConfirmReplacementAsync(new[] { outputPath }))
            {
                diagnostics.Complete(ConversionAttemptOutcome.NotSaved);
                return;
            }
            var preference = new ReferenceDocumentPreference(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                referencePreference.CustomPath);
            SetWordResultAction(null);
            await StartMarkdownToWordAsync(source, outputPath, snapshot, preference);
        }
        catch (Exception ex)
        {
            if (diagnostics is { IsComplete: false })
                diagnostics.Complete(ConversionAttemptOutcome.Failed, error: ex.Message);
            ShowError("Could not prepare Word conversion", ex);
        }
        finally
        {
            transitioning = false;
            UpdateCommands();
            UpdateStatus();
        }
    }

    private async Task StartMarkdownToWordAsync(
        MarkdownDocument source, string destination, WordOutputSnapshot snapshot,
        ReferenceDocumentPreference preference)
    {
        var cancellation = new CancellationTokenSource();
        conversionCancellation = cancellation;
        conversionSourcePath = source.Path;
        transitioning = false;
        SetConversionStatus("Preparing converter...");
        var task = ConvertMarkdownToWordAndSaveAsync(source, destination, snapshot, preference, cancellation.Token);
        conversionTask = task;
        UpdateCommands();
        UpdateStatus();
        try { await task; }
        finally
        {
            conversionTask = null;
            conversionSourcePath = null;
            cancellation.Dispose();
            if (ReferenceEquals(conversionCancellation, cancellation)) conversionCancellation = null;
            UpdateCommands();
            SetConversionStatus(null);
        }
    }

    private async Task ConvertMarkdownToWordAndSaveAsync(
        MarkdownDocument source, string destination, WordOutputSnapshot snapshot,
        ReferenceDocumentPreference preference, CancellationToken token)
    {
        WordConversionResult? next = null;
        try
        {
            var executable = await GetPandocAsync(token);
            standaloneDiagnostics!.PandocVersion = BundledPandocVersion;
            token.ThrowIfCancellationRequested();
            SetConversionStatus("Converting Markdown to Word...");
            next = await MarkdownToWordConverter.ConvertAsync(executable, source, preference, token);
            token.ThrowIfCancellationRequested();
            SetConversionStatus("Saving Word result...");
            var cleanupWarning = await WordResultSaver.SaveAsync(
                next.OutputPath, source.Path, destination, snapshot,
                source.Text, next.ProposedMarkdown ?? source.Text, token);
            if (ReferenceEquals(document, source))
                await LoadAsync(source.Path);
            standaloneDiagnostics.Complete(ConversionAttemptOutcome.Succeeded, destination,
                string.Join(Environment.NewLine, new[] { next.Warnings, cleanupWarning }.Where(x => !string.IsNullOrWhiteSpace(x))));
            ShowWordResultSaved(destination, next.Warnings, cleanupWarning);
            RecordRecent(source.Path, destination);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            standaloneDiagnostics!.Complete(ConversionAttemptOutcome.Cancelled, standaloneDiagnostics.Destination, warnings: next?.Warnings ?? standaloneDiagnostics.Warnings);
            ShowInformation("Conversion cancelled", "The Markdown document and destination were preserved.");
        }
        catch (Exception ex)
        {
            standaloneDiagnostics!.Complete(ConversionAttemptOutcome.Failed, standaloneDiagnostics.Destination, warnings: next?.Warnings ?? standaloneDiagnostics.Warnings, error: ex.Message);
            ShowError("Word conversion failed", ex);
        }
        finally
        {
            try { next?.Dispose(); }
            catch (Exception ex)
            {
                if (string.Equals(wordResultPath, destination, StringComparison.OrdinalIgnoreCase))
                    ShowWordResultSaved(destination, next?.Warnings ?? "",
                        $"Temporary Word conversion data could not be removed: {ex.Message}");
                else ShowError("Could not clean up temporary Word conversion data", ex);
            }
        }
    }

    private void ShowWordResultSaved(string destination, string warnings, string? cleanupWarning)
    {
        SetWordResultAction(destination);
        var details = new List<string> { $"Saved to: {destination}" };
        if (!string.IsNullOrWhiteSpace(warnings)) details.Add(warnings);
        if (!string.IsNullOrWhiteSpace(cleanupWarning)) details.Add(cleanupWarning);
        ErrorBar.Severity = string.IsNullOrWhiteSpace(warnings) &&
            string.IsNullOrWhiteSpace(cleanupWarning) ? InfoBarSeverity.Success : InfoBarSeverity.Warning;
        ErrorBar.Title = ErrorBar.Severity == InfoBarSeverity.Success
            ? "Word conversion completed" : "Word conversion completed with warnings";
        ErrorBar.Message = string.Join(Environment.NewLine + Environment.NewLine, details);
        ErrorBar.IsOpen = true;
        UpdateStatus();
    }

    private void SetWordResultAction(string? path)
    {
        wordResultPath = path;
        OpenWordResultButton.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenWordResult_Click(object sender, RoutedEventArgs e)
    {
        if (wordResultPath is null) return;
        try
        {
            if (!File.Exists(wordResultPath))
                throw new FileNotFoundException($"The Word result is no longer available: {wordResultPath}", wordResultPath);
            Process.Start(new ProcessStartInfo(wordResultPath) { UseShellExecute = true });
        }
        catch (Exception ex) { ShowError("Could not open the Word result", ex); }
    }

    private async Task StartConversionAsync(string path, string destination)
    {
        standaloneDiagnosticsDismissed = false;
        standaloneDiagnostics = NewDiagnostics(path, "Word to Markdown");
        var cancellation = new CancellationTokenSource();
        conversionCancellation = cancellation;
        conversionSourcePath = path;
        transitioning = false;
        SetConversionStatus("Preparing converter...");
        var task = ConvertAsync(path, destination, cancellation.Token);
        conversionTask = task;
        UpdateCommands();
        UpdateStatus();
        try { await task; }
        finally
        {
            conversionTask = null;
            conversionSourcePath = null;
            cancellation.Dispose();
            if (ReferenceEquals(conversionCancellation, cancellation)) conversionCancellation = null;
            UpdateCommands();
            SetConversionStatus(null);
        }
    }

    private async Task ConvertAsync(string path, string destination, CancellationToken token)
    {
        ConversionResult? next = null;
        try
        {
            var executable = await GetPandocAsync(token);
            standaloneDiagnostics!.PandocVersion = BundledPandocVersion;
            token.ThrowIfCancellationRequested();
            SetConversionStatus("Converting document...");
            next = await PandocConverter.ConvertAsync(executable, path, token);
            token.ThrowIfCancellationRequested();
            SetConversionStatus("Preparing preview...");
            MarkdownDocument? rendered = null;
            try { rendered = await Task.Run(next.Render, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { standaloneDiagnostics.PreviewUnavailable = PreviewGenerationFailure(ex); }
            token.ThrowIfCancellationRequested();
            var outputPath = Path.Combine(destination,
                System.IO.Path.GetFileNameWithoutExtension(path) + ".md");
            SetConversionStatus("Saving Markdown...");
            string? saveError = null;
            if (!await SaveResultAsync(next, false, outputPath, confirmExisting: true, cancellationToken: token,
                reportError: message => saveError = message))
            {
                if (token.IsCancellationRequested) throw new OperationCanceledException(token);
                standaloneDiagnostics.Complete(saveError is not null
                    ? ConversionAttemptOutcome.Failed : ConversionAttemptOutcome.NotSaved,
                    destination: next.Destination, warnings: next.Warnings, error: saveError);
                if (!ErrorBar.IsOpen)
                    ShowInformation("Conversion not saved", "The previous workspace was preserved.");
                return;
            }

            var convertedText = next.Text;
            RecordRecent(path);
            var warnings = next.Warnings;
            standaloneDiagnostics.Complete(ConversionAttemptOutcome.Succeeded, next.Destination, warnings);
            if (PreviewUnavailable.Visibility == Visibility.Visible && rendered is not null)
                standaloneDiagnostics.PreviewUnavailable = "Formatted preview display failed.";
            var previous = result;
            previewTimer.Stop();
            result = next;
            next = null;
            document = rendered;
            sourcePath = path;
            SetEditorText(convertedText);
            HideSourceDetails();
            UpdatePreviewSurface();
            MarkdownPlaceholder.Visibility = Visibility.Collapsed;
            if (warnings.Length > 0)
            {
                ErrorBar.Severity = InfoBarSeverity.Warning;
                ErrorBar.Title = "Conversion completed";
                ErrorBar.Message = warnings;
                ErrorBar.IsOpen = true;
            }
            else
            {
                ErrorBar.IsOpen = false;
            }
            RenderPreview();
            try { previous?.Dispose(); }
            catch (Exception ex) { ShowError("Could not clean up the previous temporary result", ex); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            standaloneDiagnostics!.Complete(ConversionAttemptOutcome.Cancelled, next?.Destination ?? standaloneDiagnostics.Destination, warnings: next?.Warnings ?? standaloneDiagnostics.Warnings);
            ShowInformation("Conversion cancelled", "The previous workspace was preserved.");
        }
        catch (Exception ex)
        {
            standaloneDiagnostics!.Complete(ConversionAttemptOutcome.Failed, next?.Destination ?? standaloneDiagnostics.Destination, warnings: next?.Warnings ?? standaloneDiagnostics.Warnings, error: ex.Message);
            ShowError("Conversion failed", ex);
        }
        finally
        {
            try { next?.Dispose(); }
            catch (Exception ex) { ShowError("Could not clean up temporary conversion data", ex); }
        }
    }

    private async Task<string> GetPandocAsync(CancellationToken token)
    {
        if (pandocDirectory is not null) return System.IO.Path.Combine(pandocDirectory, "pandoc.exe");
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DocxToMd", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var archivePath = System.IO.Path.Combine(AppContext.BaseDirectory, "Dependencies", "Pandoc", "pandoc.zip");
            var executable = System.IO.Path.Combine(directory, "pandoc.exe");
            await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                using var archive = ZipFile.OpenRead(archivePath);
                var entry = archive.GetEntry("pandoc-3.14/pandoc.exe") ??
                    throw new InvalidDataException("The bundled Pandoc executable is missing.");
                entry.ExtractToFile(executable);
                File.SetAttributes(executable, System.IO.FileAttributes.Normal);
                token.ThrowIfCancellationRequested();
            }, token);
            pandocDirectory = directory;
            return executable;
        }
        catch
        {
            Directory.Delete(directory, true);
            throw;
        }
    }

    private async void CloseOrCancel_Click(object sender, RoutedEventArgs e)
    {
        if (loading || transitioning) return;
        if (conversionCancellation is not null)
        {
            CancelConversion();
            return;
        }
        if (isConvertPage) return;
        if (pendingSourcePath is null && document is null) return;
        transitioning = true;
        UpdateCommands();
        try
        {
            if (!await ConfirmUnsavedAsync()) return;
            ReleaseResult();
            document = null;
            sourcePath = null;
            SetWordResultAction(null);
            SetEditorText("");
            ErrorBar.IsOpen = false;
            HideSourceDetails();
            RenderPreview();
        }
        catch (Exception ex) { ShowError("Could not close the document", ex); }
        finally { transitioning = false; UpdateCommands(); UpdateStatus(); }
    }

    private void CancelConversion()
    {
        if (conversionCancellation is null) return;
        conversionCancellation.Cancel();
        SetConversionStatus("Cancelling conversion...");
    }

    private async Task<bool> StopConversionForTransitionAsync()
    {
        if (conversionCancellation is null) return true;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme,
            Title = "Cancel conversion?",
            Content = "The current conversion must stop before continuing.",
            PrimaryButtonText = "Stop conversion",
            PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
            CloseButtonText = "Keep working"
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
        CancelConversion();
        if (conversionTask is not null) await conversionTask;
        return true;
    }

    private Task<bool> ConfirmUnsavedAsync() => ConfirmUnsavedAsync(result);

    private async Task<bool> ConfirmUnsavedAsync(ConversionResult? current)
    {
        if (current?.IsUnsaved is not true) return true;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme,
            Title = "Save the Markdown result?",
            Content = "The current result has unsaved changes.",
            PrimaryButtonText = "Save",
            PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
            SecondaryButtonText = "Discard",
            CloseButtonText = "Cancel"
        };
        var choice = await dialog.ShowAsync();
        return choice == ContentDialogResult.Secondary ||
            (choice == ContentDialogResult.Primary && await SaveResultAsync(current, false));
    }

    private async void Save_Click(SplitButton sender, SplitButtonClickEventArgs e) => await SaveFromCommandAsync(false);
    private async void SaveAs_Click(object sender, RoutedEventArgs e) => await SaveFromCommandAsync(true);

    private async Task SaveFromCommandAsync(bool saveAs)
    {
        if (loading || transitioning || conversionCancellation is not null || pendingSourcePath is not null || result is null) return;
        transitioning = true;
        UpdateCommands();
        try { await SaveResultAsync(result, saveAs); }
        finally { transitioning = false; UpdateCommands(); UpdateStatus(); }
    }

    private async Task<bool> SaveResultAsync(
        ConversionResult target, bool saveAs, string? requestedDestination = null,
        bool confirmExisting = false, CancellationToken cancellationToken = default, Action<string>? reportError = null)
    {
        var destination = requestedDestination;
        if (destination is null && !saveAs) destination = target.Destination;
        if (destination is null)
        {
            try { destination = await PickSaveAsPathAsync(target); }
            catch (Exception ex) { reportError?.Invoke(ex.Message); ShowError("Could not choose an output file", ex); return false; }
            if (destination is null) return false;
            saveAs = true;
        }

        var changeRetries = 0;
        while (true)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (destination is null) return false;
                var activeDestination = destination;
                var snapshot = await ResultSaver.CaptureSnapshotAsync(target, activeDestination, cancellationToken);
                if (snapshot.DirectoryPaths.Count > 0)
                    throw new IOException("A folder occupies a required output file path: " +
                        string.Join(", ", snapshot.DirectoryPaths));

                var isSavedDestination = string.Equals(
                    target.Destination, activeDestination, StringComparison.OrdinalIgnoreCase);
                var savedSnapshot = isSavedDestination ? target.SavedSnapshot : null;
                var externalChanges = savedSnapshot is not null &&
                    snapshot.ChangedPathsFrom(savedSnapshot).Count > 0;
                if (externalChanges)
                {
                    var changed = snapshot.ChangedPathsFrom(savedSnapshot!);
                    var choice = await ConfirmExternalOverwriteAsync(changed);
                    if (choice == ContentDialogResult.Secondary)
                    {
                        destination = await PickSaveAsPathAsync(target);
                        if (destination is null) return false;
                        saveAs = true;
                        continue;
                    }
                    if (choice != ContentDialogResult.Primary) return false;
                }
                else if ((confirmExisting || !isSavedDestination || saveAs) && snapshot.ExistingFiles.Count > 0)
                {
                    if (!await ConfirmReplacementAsync(snapshot.ExistingFiles)) return false;
                }

                await ResultSaver.SaveAsync(target, activeDestination, snapshot, cancellationToken);
                ErrorBar.IsOpen = false;
                UpdateStatus();
                RecordRecent(activeDestination);
                return true;
            }
            catch (OutputChangedException) when (changeRetries++ < 3)
            {
                continue;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                reportError?.Invoke(ex.Message);
                ShowError("Could not save the complete output", ex);
                return false;
            }
        }
    }

    private async Task<bool> ConfirmReplacementAsync(IReadOnlyList<string> paths)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme,
            Title = "Replace required output files?",
            Content = "The following files will be replaced. Other files, including unused images, will be left alone:\n\n" +
                string.Join(Environment.NewLine, paths),
            PrimaryButtonText = "Replace these files",
            PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
            CloseButtonText = "Cancel"
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private async Task<ContentDialogResult> ConfirmExternalOverwriteAsync(IReadOnlyList<string> paths)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme,
            Title = "Saved output changed",
            Content = "These required output files changed outside the app:\n\n" +
                string.Join(Environment.NewLine, paths) + "\n\nOverwrite these files, choose another destination, or cancel.",
            PrimaryButtonText = "Overwrite",
            PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
            SecondaryButtonText = "Save As",
            CloseButtonText = "Cancel"
        };
        return await dialog.ShowAsync();
    }

    private async void Window_Closing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (allowClose) return;
        args.Cancel = true;
        if (transitioning || loading) return;
        transitioning = true;
        UpdateCommands();
        try
        {
            if (!await StopConversionForTransitionAsync() ||
                !await ConfirmUnsavedAsync(isConvertPage ? markdownWorkspace?.Result : result)) return;
            ReleaseResult();
            markdownWorkspace?.Result?.Dispose();
            markdownWorkspace = null;
            batch.Clear();
            if (pandocDirectory is not null) Directory.Delete(pandocDirectory, true);
            allowClose = true;
            App.Window.Close();
        }
        catch (Exception ex) { ShowError("Could not close the workspace", ex); }
        finally { transitioning = false; UpdateCommands(); }
    }

    private async void RetryPreview_Click(object sender, RoutedEventArgs e) => await InitializePreviewAsync();

    private async Task InitializePreviewAsync()
    {
        if (initializingPreview) return;
        initializingPreview = true;
        try
        {
            if (preview is not null) { PreviewHost.Children.Remove(preview); preview.Close(); }
            previewContent = null;
            previewNavigationId = 0;
            preview = new WebView2();
            PreviewHost.Children.Add(preview);
            // WebView2 can ignore its rounded XAML ancestor when the window uses Mica.
            var visual = ElementCompositionPreview.GetElementVisual(preview);
            var geometry = visual.Compositor.CreateRoundedRectangleGeometry();
            geometry.CornerRadius = new Vector2(4);
            geometry.Size = new Vector2((float)preview.ActualWidth, (float)preview.ActualHeight);
            preview.SizeChanged += (_, e) => geometry.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
            visual.Clip = visual.Compositor.CreateGeometricClip(geometry);
            await preview.EnsureCoreWebView2Async();
            var core = preview.CoreWebView2;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsScriptEnabled = false;
            core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                var resource = previewContent?.FindResource(e.Request.Uri);
                var expectedContext = e.Request.Uri == previewContent?.DocumentUri.AbsoluteUri
                    ? CoreWebView2WebResourceContext.Document : CoreWebView2WebResourceContext.Image;
                if (resource is null || e.Request.Method != "GET" || e.ResourceContext != expectedContext)
                {
                    e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
                    return;
                }

                e.Response = core.Environment.CreateWebResourceResponse(resource.OpenRead().AsRandomAccessStream(), 200, "OK",
                    $"Content-Type: {resource.ContentType}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
            };
            core.NavigationStarting += (_, e) =>
            {
                if (e.Uri == "about:blank" || e.Uri == "about:blank#blocked") return;
                // WinUI reports Navigate as user-initiated; trust only the current generated URL.
                if (!e.IsRedirected && e.Uri == previewContent?.DocumentUri.AbsoluteUri)
                {
                    previewNavigationId = e.NavigationId;
                    return;
                }
                if (!e.IsRedirected && e.IsUserInitiated && previewContent is not null &&
                    Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Fragment.Length > 0 &&
                    uri.GetLeftPart(UriPartial.Query) == previewContent.DocumentUri.AbsoluteUri)
                    return;
                e.Cancel = true;
                if (e.IsUserInitiated) OpenExternal(e.Uri);
            };
            core.NewWindowRequested += (_, e) => { e.Handled = true; if (e.IsUserInitiated) OpenExternal(e.Uri); };
            core.NavigationCompleted += (_, e) =>
            {
                if (e.NavigationId != previewNavigationId) return;
                if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    ShowPreviewError($"Navigation failed: {e.WebErrorStatus}");
                else if (e.IsSuccess)
                {
                    if (CurrentDiagnostics?.PreviewUnavailable is "WebView2 initialization failed." or "Formatted preview display failed.")
                        CurrentDiagnostics.PreviewUnavailable = null;
                    PreviewUnavailable.Visibility = Visibility.Collapsed;
                    PreviewHost.Visibility = Visibility.Visible;
                    UpdateCommands();
                }
            };
            core.ProcessFailed += (_, e) => ShowPreviewError($"WebView2 process failed: {e.ProcessFailedKind}");
            PreviewUnavailable.Visibility = Visibility.Collapsed;
            PreviewHost.Visibility = Visibility.Visible;
            RenderPreview();
            UpdateCommands();
        }
        catch (Exception ex)
        {
            if (preview is not null) { PreviewHost.Children.Remove(preview); preview.Close(); preview = null; }
            ShowPreviewError(ex.Message, initializationFailed: true);
        }
        finally { initializingPreview = false; }
    }

    private void RenderPreview()
    {
        if (preview?.CoreWebView2 is null) return;
        var dark = LightPreviewToggle.IsChecked is not true && ActualTheme == ElementTheme.Dark;
        var background = dark ? "#1f1f1f" : "#ffffff";
        var foreground = dark ? "#f5f5f5" : "#1a1a1a";
        var previewHtml = $$"""
            <!doctype html><html><head><meta charset="utf-8">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src 'self' data:; style-src 'unsafe-inline';">
            <style>:root{color-scheme:{{(dark ? "dark" : "light")}}}
            @media (forced-colors: none) {
            html::-webkit-scrollbar{width:12px}
            html::-webkit-scrollbar-track{background:transparent}
            html::-webkit-scrollbar-thumb{background:{{(dark ? "#aaa" : "#888")}};background-clip:padding-box;border:5px solid transparent;border-radius:6px}
            html::-webkit-scrollbar-thumb:hover{border-width:3px}
            html::-webkit-scrollbar-button{display:none}
            }
            body{font:15px 'Segoe UI',sans-serif;line-height:1.55;overflow-wrap:anywhere;padding:16px;background:{{background}};color:{{foreground}}}
            a{color:{{(dark ? "#8ab4f8" : "#005fb8")}}} pre,code{font-family:Consolas,monospace} pre{overflow:auto;padding:12px;background:{{(dark ? "#303030" : "#f3f3f3")}}}
            img{max-width:100%;height:auto} table{border-collapse:collapse} td,th{border:1px solid #888;padding:6px} blockquote{border-left:4px solid #888;padding-left:12px}
            @media (forced-colors: active) {
            td,th{border-color:CanvasText}
            pre{border:1px solid CanvasText}
            :focus-visible{outline:2px solid CanvasText;outline-offset:2px}
            }
            </style></head>
            <body>{{document?.PreviewBody ?? ""}}</body></html>
            """;
        try
        {
            previewContent = new PreviewContent(previewHtml, document?.Images);
            previewNavigationId = 0;
            preview.CoreWebView2.Navigate(previewContent.DocumentUri.AbsoluteUri);
        }
        catch (Exception ex)
        {
            ShowPreviewError(ex.Message);
        }
    }

    private void ShowPreviewError(string details, bool initializationFailed = false)
    {
        if (CurrentDiagnostics is { } diagnostics)
            diagnostics.PreviewUnavailable = initializationFailed ? "WebView2 initialization failed." : "Formatted preview display failed.";
        PreviewHost.Visibility = Visibility.Collapsed;
        PreviewUnavailable.Visibility = Visibility.Visible;
        var guidance = initializationFailed
            ? "WebView2 could not initialize. Check that the Microsoft Edge WebView2 Runtime is installed and working, then retry."
            : "The formatted preview could not be displayed. Retry the preview or reload the Markdown document.";
        PreviewError.Text = $"{guidance} Markdown text remains available. Details: {details}";
        UpdateCommands();
    }

    private void OpenExternal(string value)
    {
        var safe = DocumentLoader.SafeLink(value);
        if (safe.Length == 0) return;
        // Superseded preview navigations can be reported as user-initiated.
        if (Uri.TryCreate(safe, UriKind.Absolute, out var uri) &&
            string.Equals(uri.Host, PreviewContent.Host, StringComparison.OrdinalIgnoreCase)) return;
        try { Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true }); }
        catch (Exception ex) { ShowError("Could not open the link in your browser", ex); SetLoading(false); }
    }
}
