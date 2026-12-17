using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;

[assembly: WinRT.GeneratedWinRTExposedExternalType(typeof(System.Collections.Generic.List<DocxToMd.RecentDocument>))]
[assembly: WinRT.GeneratedWinRTExposedExternalType(typeof(DocxToMd.RecentDocument))]

namespace DocxToMd;

public sealed partial class MainPage
{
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
