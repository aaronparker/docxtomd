using DocxToMd.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;

[assembly: WinRT.GeneratedWinRTExposedExternalType(typeof(System.Collections.Generic.List<DocxToMd.RecentDocument>))]
[assembly: WinRT.GeneratedWinRTExposedExternalType(typeof(DocxToMd.RecentDocument))]

namespace DocxToMd;

public sealed partial class MainPage
{
    private readonly Queue<(string Arguments, Exception? RedirectError)> pendingRecentShortcuts = new();
    private readonly Queue<string?[]> pendingShellFiles = new();
    private readonly Queue<(string Title, Exception Error)> pendingShellErrors = new();
    private bool recentShortcutsReady;
    private bool shellFilesReady;
    private bool processingRecentShortcut;
    private bool processingShellFiles;

    internal void QueueRecentShortcut(string arguments, Exception? redirectError)
    {
        pendingRecentShortcuts.Enqueue((arguments, redirectError));
        ProcessRecentShortcuts();
    }

    internal void QueueShellFiles(IReadOnlyList<string?> paths)
    {
        pendingShellFiles.Enqueue(paths.ToArray());
        ProcessShellFiles();
    }

    internal void QueueShellError(string title, Exception exception)
    {
        pendingShellErrors.Enqueue((title, exception));
        ProcessShellFiles();
    }

    private async void ProcessRecentShortcuts()
    {
        if (!recentShortcutsReady || processingRecentShortcut || processingShellFiles || loading || transitioning) return;
        if (pendingRecentShortcuts.Count == 0)
        {
            ProcessShellFiles();
            return;
        }
        processingRecentShortcut = true;
        try
        {
            while (pendingRecentShortcuts.Count > 0 && !loading && !transitioning)
            {
                var (arguments, redirectError) = pendingRecentShortcuts.Dequeue();
                if (Settings.Visibility == Visibility.Visible)
                    Navigation.SelectedItem = isConvertPage ? ConvertNav : WorkspaceNav;
                var item = RecentShortcut.Find(arguments, RecentDocuments.Read());
                if (item is null)
                    ShowError("Could not open the recent document", new FileNotFoundException("This shortcut is no longer in recent documents."));
                else
                    await OpenRecentAsync(item);
                if (redirectError is not null)
                    ShowError("Could not redirect the recent document to another window", redirectError);
            }
        }
        catch (Exception ex) { ShowError("Could not open the recent document", ex); }
        finally
        {
            processingRecentShortcut = false;
            ProcessShellFiles();
        }
    }

    private async void ProcessShellFiles()
    {
        if (!shellFilesReady || processingShellFiles || processingRecentShortcut || loading || transitioning ||
            pendingShellFiles.Count == 0 && pendingShellErrors.Count == 0) return;
        processingShellFiles = true;
        try
        {
            while (pendingShellFiles.Count > 0 && !loading && !transitioning)
                await OpenIncomingFilesAsync(pendingShellFiles.Dequeue());

            while (pendingShellErrors.Count > 0 && !loading && !transitioning)
            {
                var (title, exception) = pendingShellErrors.Dequeue();
                ShowExternalFileError(title, exception);
            }
        }
        finally
        {
            processingShellFiles = false;
            ProcessRecentShortcuts();
            if (pendingShellFiles.Count > 0 || pendingShellErrors.Count > 0)
                ProcessShellFiles();
        }
    }

    internal Task HandleDroppedFilesAsync(IReadOnlyList<string?> paths) => OpenIncomingFilesAsync(paths);

    internal void ReportExternalFileError(Exception exception) =>
        ShowExternalFileError("Could not read the dropped files", exception);

    private void ShowExternalFileInformation(string title, string message)
    {
        ShowExternalFileStatus();
        ShowInformation(title, message);
    }

    private void ShowExternalFileError(string title, Exception exception)
    {
        ShowExternalFileStatus();
        ShowError(title, exception);
    }

    private void ShowExternalFileStatus()
    {
        if (Settings.Visibility == Visibility.Visible)
            Navigation.SelectedItem = isConvertPage ? ConvertNav : WorkspaceNav;
        HideRecent();
    }

    private async Task OpenIncomingFilesAsync(IReadOnlyList<string?> paths)
    {
        if (!IncomingDocument.TryCreate(paths, out var incoming, out var validationError))
        {
            ShowExternalFileInformation("Could not open the selected item", validationError);
            return;
        }

        if (loading || transitioning)
        {
            ShowExternalFileInformation(
                "Could not open the document", "Finish the current operation before opening another file.");
            return;
        }

        HideRecent();
        transitioning = true;
        UpdateCommands();
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(incoming.Path));
            if (!await StopConversionForTransitionAsync()) return;

            if (Settings.Visibility == Visibility.Visible)
                Navigation.SelectedItem = isConvertPage && incoming.Kind == IncomingDocumentKind.Word
                    ? ConvertNav : WorkspaceNav;
            else if (isConvertPage && incoming.Kind == IncomingDocumentKind.Markdown)
                Navigation.SelectedItem = WorkspaceNav;

            if (isConvertPage && incoming.Kind == IncomingDocumentKind.Word)
            {
                AddBatchSources(new[] { file.Path });
                return;
            }

            if (!await ConfirmUnsavedAsync()) return;

            SetLoading(true, "Opening document...");
            await OpenSelectedFileAsync(file);
        }
        catch (Exception ex) { ShowExternalFileError("Could not open the document", ex); }
        finally
        {
            transitioning = false;
            SetLoading(false);
            ProcessRecentShortcuts();
            ProcessShellFiles();
        }
    }

    private async void UpdateRecentJumpList()
    {
        try { await RecentJumpList.UpdateAsync(); }
        catch (Exception ex) { ShowError("Could not update the Windows Jump List", ex); }
    }

    private void HideRecent()
    {
        RecentPane.Visibility = Visibility.Collapsed;
        DocumentContent.Visibility = Visibility.Visible;
        RecentToggle.Label = "Show recent documents";
    }

    private void RecentToggle_Click(object sender, RoutedEventArgs e)
    {
        if (RecentPane.Visibility == Visibility.Visible)
        {
            HideRecent();
            return;
        }

        try
        {
            RefreshRecent();
            if (compactPreviewLayout) CombinedTabs.SelectedItem = DocumentTab;
            DocumentContent.Visibility = Visibility.Collapsed;
            RecentPane.Visibility = Visibility.Visible;
            RecentToggle.Label = "Hide recent documents";
        }
        catch (Exception ex) { ShowError("Could not load recent documents", ex); }
    }

    private void RefreshRecent()
    {
        var entries = RecentDocuments.Read();
        RecentList.ItemsSource = entries;
        RecentEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RecordRecent(params string[] paths)
    {
        if (paths.Length == 0) return;
        try
        {
            RecentDocuments.Record(paths);
            if (RecentPane.Visibility == Visibility.Visible) RefreshRecent();
            UpdateRecentJumpList();
        }
        catch (Exception ex) { ShowError("Could not update recent documents", ex); }
    }

    private async void ClearRecent_Click(object sender, RoutedEventArgs e)
    {
        if (loading || transitioning || conversionCancellation is not null) return;
        transitioning = true;
        UpdateCommands();
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Clear recent documents?",
                Content = "Remove all recent documents from history? Your files and current work will not be deleted.",
                PrimaryButtonText = "Clear history",
                CloseButtonText = "Cancel",
                PrimaryButtonStyle = (Style)Application.Current.Resources["AccentButtonStyle"]
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            RecentDocuments.Clear();
            RefreshRecent();
            await RecentJumpList.UpdateAsync();
            SettingsErrorBar.IsOpen = false;
        }
        catch (Exception ex) { ShowSettingsError("Could not clear recent documents", ex); }
        finally { transitioning = false; UpdateCommands(); }
    }

    private async void RecentList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RecentDocument item) await OpenRecentAsync(item);
    }

    private async Task OpenRecentAsync(RecentDocument item)
    {
        if (loading || transitioning) return;
        transitioning = true;
        UpdateCommands();
        try
        {
            if (!await StopConversionForTransitionAsync()) return;
            StorageFile file;
            try { file = await StorageFile.GetFileFromPathAsync(item.Path); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException or IOException)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = "Could not open recent document",
                    Content = $"{item.Path}\n\n{ex.Message}\n\nRemove this entry from recent documents?",
                    PrimaryButtonText = "Remove",
                    CloseButtonText = "Keep"
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    RecentDocuments.Remove(item.Path);
                    RefreshRecent();
                    UpdateRecentJumpList();
                }
                return;
            }

            if (isConvertPage && item.IsWord)
            {
                AddBatchSources(new[] { file.Path });
                RecordRecent(file.Path);
            }
            else
            {
                if (isConvertPage) Navigation.SelectedItem = WorkspaceNav;
                if (!await ConfirmUnsavedAsync()) return;
                await OpenSelectedFileAsync(file);
            }
            HideRecent();
        }
        catch (Exception ex) { ShowError("Could not open the recent document", ex); }
        finally { transitioning = false; SetLoading(false); }
    }
}
