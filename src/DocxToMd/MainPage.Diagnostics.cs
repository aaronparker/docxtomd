using System.Reflection;
using DocxToMd.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace DocxToMd;

public sealed partial class MainPage
{
    private const string BundledPandocVersion = "3.14";
    private ConversionDiagnostics? standaloneDiagnostics;
    private bool standaloneDiagnosticsDismissed;
    private ConversionDiagnostics? CurrentDiagnostics => isConvertPage ? SelectedConversion?.Diagnostics : standaloneDiagnostics;

    private static ConversionDiagnostics NewDiagnostics(string source, string direction) =>
        new(source, direction, typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(App).Assembly.GetName().Version?.ToString() ?? "Unavailable");

    private static string ComposeDiagnostics(ConversionDiagnostics diagnostics) =>
        diagnostics.Compose(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private static string PreviewGenerationFailure(Exception error) =>
        "Markdown preview generation failed: " + (error switch
        {
            UnauthorizedAccessException => "access denied.",
            InvalidDataException => "invalid data.",
            IOException => "I/O error.",
            _ => "unexpected error."
        });

    private async void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var diagnostics = CurrentDiagnostics;
        if (diagnostics?.IsComplete is not true) return;
        try
        {
            var data = new DataPackage();
            data.SetText(ComposeDiagnostics(diagnostics));
            Clipboard.SetContent(data);
            Clipboard.Flush();
        }
        catch (Exception ex) { await ShowDiagnosticsErrorAsync("Could not copy diagnostics", ex); }
    }

    private void DismissStandaloneDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        standaloneDiagnosticsDismissed = true;
        UpdateCommands();
    }

    private async void SaveDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        var diagnostics = CurrentDiagnostics;
        if (diagnostics?.IsComplete is not true || transitioning || conversionCancellation is not null) return;
        transitioning = true;
        UpdateCommands();
        try
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(App.Window.AppWindow.Id)
            {
                DefaultFileExtension = ".txt",
                SuggestedFileName = Path.GetFileNameWithoutExtension(diagnostics.Source) + "-diagnostics"
            };
            picker.FileTypeChoices.Add("Text", new List<string> { ".txt" });
            var file = await picker.PickSaveFileAsync();
            if (file is null) return;
            await File.WriteAllTextAsync(file.Path, ComposeDiagnostics(diagnostics));
        }
        catch (Exception ex) { await ShowDiagnosticsErrorAsync("Could not save diagnostics", ex); }
        finally { transitioning = false; UpdateCommands(); }
    }

    private async Task ShowDiagnosticsErrorAsync(string title, Exception ex)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = title,
            Content = ex.Message,
            CloseButtonText = "Close"
        };
        await dialog.ShowAsync();
    }
}
