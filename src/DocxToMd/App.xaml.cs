using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.AppLifecycle;
using System.IO.MemoryMappedFiles;
using Windows.ApplicationModel.Activation;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace DocxToMd;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private const string InstancePrefix = "DocxToMd-window-";
    private const string ActivityPrefix = @"Local\DocxToMd.WindowActivity.";
    private MemoryMappedFile? windowActivity;
    private MemoryMappedViewAccessor? windowActivityView;

    private static long GetWindowActivity(string key)
    {
        try
        {
            using var memory = MemoryMappedFile.OpenExisting(ActivityPrefix + key, MemoryMappedFileRights.Read);
            using var view = memory.CreateViewAccessor(0, sizeof(long), MemoryMappedFileAccess.Read);
            return view.ReadInt64(0);
        }
        catch (FileNotFoundException) { return 0; }
    }
    /// <summary>
    /// The main application window. Use <c>App.Window</c> from any class that needs
    /// the window reference (for dialogs, pickers, interop, etc.).
    /// </summary>
    public static Window Window { get; private set; } = null!;

    /// <summary>
    /// The UI thread dispatcher. Use <c>App.DispatcherQueue</c> to marshal calls
    /// to the UI thread. Fully qualified to avoid CS0104 ambiguity with
    /// <see cref="Windows.System.DispatcherQueue"/>.
    /// </summary>
    public static Microsoft.UI.Dispatching.DispatcherQueue DispatcherQueue { get; private set; } = null!;

    /// <summary>
    /// The native window handle (HWND). Use for file pickers,
    /// <c>DataTransferManager</c>, and any WinRT interop that requires
    /// <c>InitializeWithWindow</c>.
    /// </summary>
    public static nint WindowHandle =>
        WinRT.Interop.WindowNative.GetWindowHandle(Window);

    /// <summary>
    /// Initializes the singleton application object.
    /// </summary>
    public App()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    /// <param name="args">Details about the launch request and process.</param>
    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        var arguments = activation.Kind == ExtendedActivationKind.Launch &&
            activation.Data is ILaunchActivatedEventArgs launch ? launch.Arguments : "";
        var isRecentShortcut = RecentShortcut.IsShortcut(arguments);
        string?[] shellFiles = activation.Kind switch
        {
            ExtendedActivationKind.File when activation.Data is IFileActivatedEventArgs fileActivation =>
                fileActivation.Files.Select(file => (string?)file.Path).ToArray(),
            ExtendedActivationKind.Launch when !isRecentShortcut =>
                GetCommandLineFileArguments(arguments).Select(path => (string?)path).ToArray(),
            _ => []
        };
        Exception? registrationError = null;
        if (!AppSettings.HasPackageIdentity)
        {
            try
            {
                ActivationRegistrationManager.RegisterForFileTypeActivation(
                    [".docx", ".md", ".markdown"], string.Empty, "DocxToMd", ["open"], string.Empty);
            }
            catch (Exception ex) { registrationError = ex; }
        }

        Exception? redirectError = null;
        if (AppSettings.HasPackageIdentity && isRecentShortcut)
        {
            var target = AppInstance.GetInstances()
                .Where(instance => instance.Key.StartsWith(InstancePrefix, StringComparison.Ordinal))
                .OrderByDescending(instance => GetWindowActivity(instance.Key))
                .FirstOrDefault();
            if (target is not null)
            {
                try
                {
                    await target.RedirectActivationToAsync(activation);
                    Exit();
                    return;
                }
                catch (Exception ex) { redirectError = ex; }
            }
        }

        if (AppSettings.HasPackageIdentity)
        {
            var key = InstancePrefix + Environment.ProcessId;
            var instance = AppInstance.FindOrRegisterForKey(key);
            windowActivity = MemoryMappedFile.CreateNew(ActivityPrefix + key, sizeof(long));
            windowActivityView = windowActivity.CreateViewAccessor(0, sizeof(long));
            instance.Activated += (_, activationArgs) =>
            {
                if (activationArgs.Kind == ExtendedActivationKind.File &&
                    activationArgs.Data is IFileActivatedEventArgs fileActivation)
                {
                    var paths = fileActivation.Files.Select(file => (string?)file.Path).ToArray();
                    if (!DispatcherQueue.TryEnqueue(() => ((MainWindow)Window).QueueShellFiles(paths)))
                        System.Diagnostics.Debug.WriteLine("Could not dispatch a file activation.");
                    return;
                }

                if (activationArgs.Kind != ExtendedActivationKind.Launch ||
                    activationArgs.Data is not ILaunchActivatedEventArgs redirected) return;
                if (RecentShortcut.IsShortcut(redirected.Arguments))
                {
                    if (!DispatcherQueue.TryEnqueue(() => ((MainWindow)Window).OpenRecentShortcut(redirected.Arguments)))
                        System.Diagnostics.Debug.WriteLine("Could not dispatch a recent-document activation.");
                    return;
                }

                var commandLinePaths = GetCommandLineFileArguments(redirected.Arguments);
                if (commandLinePaths.Length > 0 &&
                    !DispatcherQueue.TryEnqueue(() => ((MainWindow)Window).QueueShellFiles(
                        commandLinePaths.Select(path => (string?)path).ToArray())))
                    System.Diagnostics.Debug.WriteLine("Could not dispatch a command-line file activation.");
            };
            Window = new MainWindow();
            Window.Activated += (_, eventArgs) =>
            {
                if (eventArgs.WindowActivationState != WindowActivationState.Deactivated)
                    windowActivityView.Write(0, DateTime.UtcNow.Ticks);
            };
            Window.Closed += (_, _) =>
            {
                windowActivityView.Dispose();
                windowActivity.Dispose();
            };
        }
        else
            Window = new MainWindow();
        Window.Activate();
        if (shellFiles.Length > 0)
            ((MainWindow)Window).QueueShellFiles(shellFiles);
        if (registrationError is not null)
            ((MainWindow)Window).QueueShellRegistrationError(registrationError);
        if (isRecentShortcut)
            ((MainWindow)Window).OpenRecentShortcut(arguments, redirectError);
    }

    private static string[] GetCommandLineFileArguments(string activationArguments)
    {
        if (AppSettings.HasPackageIdentity)
            return string.IsNullOrWhiteSpace(activationArguments)
                ? []
                : [activationArguments.Trim().Trim('"')];

        var processArguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (processArguments.Length > 0) return processArguments;
        return string.IsNullOrWhiteSpace(activationArguments)
            ? []
            : [activationArguments.Trim().Trim('"')];
    }
}
