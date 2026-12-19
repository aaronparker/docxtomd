using DocxToMd.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

// These types cross the WinRT ABI when the conversion list is bound in trimmed builds.
[assembly: WinRT.GeneratedWinRTExposedExternalType(typeof(System.Collections.ObjectModel.ReadOnlyObservableCollection<ConversionItem>))]
[assembly: WinRT.GeneratedWinRTExposedExternalType(typeof(ConversionItem))]

namespace DocxToMd;

public sealed partial class MainPage
{
    private readonly ConversionBatch batch = new();
    private bool isConvertPage;
    private MarkdownWorkspaceState? markdownWorkspace;
    private InfoBarState? batchInfo;
    private bool HasBatch => batch.Items.Count > 0;
    private ConversionItem? SelectedConversion => ConversionList.SelectedItem as ConversionItem;

    public static Visibility ConversionStatusVisibility(ConversionItemStatus status, ConversionItemStatus expected) =>
        status == expected ? Visibility.Visible : Visibility.Collapsed;

    private sealed record InfoBarState(bool IsOpen, string Title, string Message, InfoBarSeverity Severity);
    private sealed record MarkdownWorkspaceState(
        MarkdownDocument? Document, string? SourcePath, string? PendingSourcePath,
        string? PendingDestination, ConversionResult? Result, string? WordResultPath, InfoBarState Info);

    private InfoBarState CaptureInfo() => new(ErrorBar.IsOpen, ErrorBar.Title, ErrorBar.Message, ErrorBar.Severity);

    private void RestoreInfo(InfoBarState? state)
    {
        ErrorBar.IsOpen = state?.IsOpen is true;
        if (state is null) return;
        ErrorBar.Title = state.Title;
        ErrorBar.Message = state.Message;
        ErrorBar.Severity = state.Severity;
    }

    private void SwitchWorkspace(bool convert)
    {
        if (isConvertPage == convert) return;
        if (convert)
        {
            if (previewTimer.IsEnabled)
            {
                previewTimer.Stop();
                RefreshResultPreview();
            }
            markdownWorkspace = new(document, sourcePath, pendingSourcePath, pendingDestination,
                result, wordResultPath, CaptureInfo());
            document = null;
            sourcePath = pendingSourcePath = pendingDestination = null;
            result = null;
            SetWordResultAction(null);
            RestoreInfo(batchInfo);
        }
        else
        {
            batchInfo = CaptureInfo();
            var state = markdownWorkspace!;
            document = state.Document;
            sourcePath = state.SourcePath;
            pendingSourcePath = state.PendingSourcePath;
            pendingDestination = state.PendingDestination;
            result = state.Result;
            SetWordResultAction(state.WordResultPath);
            RestoreInfo(state.Info);
            markdownWorkspace = null;
        }
        isConvertPage = convert;
        UpdateBatchWorkspace();
        RenderPreview();
    }

    private void InitializeBatch()
    {
        ConversionList.ItemsSource = batch.Items;
        batch.Changed += (_, _) => UpdateBatchWorkspace();
    }

    private void UpdateBatchWorkspace()
    {
        ConversionListPane.Visibility = isConvertPage ? Visibility.Visible : Visibility.Collapsed;
        ConversionListEmptyState.Visibility = HasBatch ? Visibility.Collapsed : Visibility.Visible;
        MarkdownText.Visibility = !isConvertPage && pendingSourcePath is null ? Visibility.Visible : Visibility.Collapsed;
        SourceDetails.Visibility = !isConvertPage && pendingSourcePath is not null ? Visibility.Visible : Visibility.Collapsed;
        MarkdownPlaceholder.Visibility = !isConvertPage && pendingSourcePath is null && document is null && result is null
            ? Visibility.Visible : Visibility.Collapsed;
        DocumentTitle.Text = CompactDocumentTitle.Text = isConvertPage ? "Files" : "Document";
        AutomationProperties.SetName(DocumentTab, isConvertPage ? "Files" : "Document");
        AutomationProperties.SetName(DocumentHeadingTab, isConvertPage ? "Files" : "Document");
        AutomationProperties.SetName(MarkdownPane, isConvertPage ? "Files pane" : "Document pane");
        if (HasBatch && (SelectedConversion is null || !batch.Items.Contains(SelectedConversion)))
            ConversionList.SelectedItem = batch.Items[0];
        UpdateBatchSelection();
    }

    private void ConversionList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateBatchSelection();

    private void UpdateBatchSelection()
    {
        if (isConvertPage)
        {
            var next = SelectedConversion?.Preview;
            if (!ReferenceEquals(document, next))
            {
                document = next;
                RenderPreview();
            }
        }
        UpdatePreviewSurface();
        UpdateCommands();
        UpdateStatus();
    }

    private void AddBatchSources(IEnumerable<string> paths)
    {
        var previous = batch.Items.Select(item => item.SourcePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        batch.AddFiles(paths, GetDefaultDestination());
        RecordRecent(batch.Items.Where(item => !previous.Contains(item.SourcePath)).Select(item => item.SourcePath).ToArray());
        UpdateBatchWorkspace();
        SelectDocumentForNewFile();
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e) => await AddFilesAsync();

    private async Task AddFilesAsync()
    {
        if (loading || transitioning || conversionCancellation is not null) return;
        HideRecent();
        transitioning = true;
        UpdateCommands();
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, App.WindowHandle);
            picker.FileTypeFilter.Add(".docx");
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count > 0) AddBatchSources(files.Select(file => file.Path));
        }
        catch (Exception ex) { ShowError("Could not add source documents", ex); }
        finally { transitioning = false; UpdateCommands(); }
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (loading || transitioning || conversionCancellation is not null) return;
        HideRecent();
        transitioning = true;
        UpdateCommands();
        try
        {
            var folder = await PickConversionFolderAsync();
            if (folder is null) return;
            var recursive = new CheckBox { Content = "Include subfolders", IsChecked = false };
            AutomationProperties.SetAutomationId(recursive, "IncludeSubfolders");
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme,
                Title = "Add Word documents",
                Content = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = folder, TextWrapping = TextWrapping.Wrap },
                        recursive
                    }
                },
                PrimaryButtonText = "Add files",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var includeSubfolders = recursive.IsChecked is true;
            SetLoading(true, "Finding Word documents...");
            var paths = await Task.Run(() => ConversionBatch.DiscoverSources(folder, includeSubfolders));
            if (paths.Length == 0)
            {
                ShowInformation("No Word documents found", "No .docx files were found in the selected folders.");
                return;
            }
            AddBatchSources(paths);
        }
        catch (Exception ex) { ShowError("Could not add the source folder", ex); }
        finally { transitioning = false; SetLoading(false); }
    }

    private async void ClearList_Click(object sender, RoutedEventArgs e) => await ClearBatchAsync();

    private async Task ClearBatchAsync()
    {
        if (!HasBatch || loading || transitioning || conversionCancellation is not null) return;
        transitioning = true;
        UpdateCommands();
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme,
                Title = "Clear conversion list?",
                Content = $"Remove all {batch.Items.Count} files from the conversion list? Source documents and saved outputs will not be deleted.",
                PrimaryButtonText = "Clear list",
                PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"],
                CloseButtonText = "Cancel"
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            batch.Clear();
            document = null;
            ErrorBar.IsOpen = false;
            RenderPreview();
            UpdateBatchWorkspace();
        }
        catch (Exception ex) { ShowError("Could not clear the conversion list", ex); }
        finally { transitioning = false; UpdateCommands(); }
    }

    private void RemoveFile_Click(object sender, RoutedEventArgs e)
    {
        if (loading || transitioning || conversionCancellation is not null || SelectedConversion is not { } item) return;
        try
        {
            batch.Remove(item);
            if (!HasBatch)
            {
                document = null;
                RenderPreview();
                UpdateBatchWorkspace();
            }
        }
        catch (Exception ex) { ShowError("Could not remove the file", ex); }
    }

    private void SkipFile_Click(object sender, RoutedEventArgs e)
    {
        if (loading || transitioning || conversionCancellation is not null || SelectedConversion is not { CanSkip: true } item) return;
        batch.Skip(item);
    }

    private void RetryFile_Click(object sender, RoutedEventArgs e)
    {
        if (loading || transitioning || conversionCancellation is not null || SelectedConversion is not { CanRetry: true } item) return;
        batch.Retry(item);
    }

    private async void BatchConvert_Click(object sender, RoutedEventArgs e) => await ConvertBatchAsync();

    private async Task ConvertBatchAsync()
    {
        if (loading || transitioning || conversionCancellation is not null || !batch.HasPending) return;
        transitioning = true;
        UpdateCommands();
        try
        {
            var count = batch.Items.Count(item => item.Status == ConversionItemStatus.Pending);
            var destination = await ConfirmConversionDestinationAsync(
                $"Convert {count} {(count == 1 ? "file" : "files")} and save the Markdown results to:",
                "The source documents will not be modified. Existing outputs will require confirmation before replacement.");
            if (destination is null) return;

            using var cancellation = new CancellationTokenSource();
            conversionCancellation = cancellation;
            transitioning = false;
            ErrorBar.IsOpen = false;
            var task = batch.RunAsync((item, token) => ConvertBatchItemAsync(item, destination, token), cancellation.Token);
            conversionTask = task;
            UpdateCommands();
            await task;
            var completed = batch.Items.Count(item => item.Status == ConversionItemStatus.Succeeded);
            var failed = batch.Items.Count(item => item.Status == ConversionItemStatus.Failed);
            var skipped = batch.Items.Count(item => item.Status == ConversionItemStatus.Skipped);
            ShowInformation(cancellation.IsCancellationRequested ? "Conversion stopped" : "Conversion finished",
                $"{completed} completed, {failed} failed, {skipped} skipped. See each file for details.");
        }
        catch (Exception ex) { ShowError("Could not run the conversion list", ex); }
        finally
        {
            transitioning = false;
            conversionTask = null;
            conversionSourcePath = null;
            conversionCancellation = null;
            SetConversionStatus(null);
            UpdateBatchWorkspace();
        }
    }

    private async Task<BatchConversionOutcome> ConvertBatchItemAsync(
        ConversionItem item, string destination, CancellationToken token)
    {
        ConversionResult? next = null;
        var diagnostics = NewDiagnostics(item.SourcePath, "Word to Markdown");
        item.SetDiagnostics(diagnostics);
        conversionSourcePath = item.SourcePath;
        try
        {
            token.ThrowIfCancellationRequested();
            item.SetDestination(destination);
            SetConversionStatus($"Converting {item.Name}...");
            var executable = await GetPandocAsync(token);
            diagnostics.PandocVersion = BundledPandocVersion;
            next = await PandocConverter.ConvertAsync(executable, item.SourcePath, token);
            MarkdownDocument? rendered = null;
            try { rendered = await Task.Run(next.Render, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { diagnostics.PreviewUnavailable = PreviewGenerationFailure(ex); }
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var output = item.Destination!;
                var conflicts = batch.FindOutputConflicts(next, output);
                if (conflicts.Count == 0) break;
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme,
                    Title = "Output belongs to another file",
                    Content = "Choose another folder to protect source documents and earlier converted files:\n\n" +
                        string.Join(Environment.NewLine, conflicts),
                    PrimaryButtonText = "Change folder",
                    CloseButtonText = "Skip file"
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                {
                    diagnostics.Complete(ConversionAttemptOutcome.NotSaved, warnings: next.Warnings);
                    return BatchConversionOutcome.Skipped("Output conflicts with another file in the conversion list.");
                }
                var alternate = await PickConversionFolderAsync();
                token.ThrowIfCancellationRequested();
                if (alternate is null)
                {
                    diagnostics.Complete(ConversionAttemptOutcome.NotSaved, warnings: next.Warnings);
                    return BatchConversionOutcome.Skipped("Another destination was not selected.");
                }
                item.SetDestination(alternate);
            }
            SetConversionStatus($"Saving {item.Name}...");
            ErrorBar.IsOpen = false;
            if (!await SaveResultAsync(next, false, item.Destination, confirmExisting: true, cancellationToken: token))
            {
                token.ThrowIfCancellationRequested();
                if (ErrorBar.IsOpen && ErrorBar.Severity == InfoBarSeverity.Error)
                    throw new IOException(ErrorBar.Message);
                diagnostics.Complete(ConversionAttemptOutcome.NotSaved, warnings: next.Warnings);
                return BatchConversionOutcome.Skipped("Output replacement was declined.");
            }
            diagnostics.Complete(ConversionAttemptOutcome.Succeeded, next.Destination, next.Warnings);
            if (PreviewUnavailable.Visibility == Visibility.Visible && SelectedConversion == item && rendered is not null)
                diagnostics.PreviewUnavailable = "Formatted preview display failed.";
            var outcome = BatchConversionOutcome.Saved(next, rendered);
            RecordRecent(item.SourcePath, item.Destination!);
            next = null;
            return outcome;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            diagnostics.Complete(ConversionAttemptOutcome.Cancelled, next?.Destination ?? diagnostics.Destination, warnings: next?.Warnings ?? diagnostics.Warnings);
            throw;
        }
        catch (Exception ex)
        {
            diagnostics.Complete(ConversionAttemptOutcome.Failed, next?.Destination ?? diagnostics.Destination, warnings: next?.Warnings ?? diagnostics.Warnings, error: ex.Message);
            throw;
        }
        finally
        {
            next?.Dispose();
        }
    }
}
