using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.AppLifecycle;
using System.ComponentModel;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int argumentCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint LocalFree(nint memory);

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
        string?[] incomingFilePaths = [];
        Exception? commandLineError = null;
        try
        {
            incomingFilePaths = activation.Kind switch
            {
                ExtendedActivationKind.File when activation.Data is IFileActivatedEventArgs fileActivation =>
                    fileActivation.Files.Select(file => (string?)file.Path).ToArray(),
                ExtendedActivationKind.Launch when !isRecentShortcut =>
                    GetCommandLineFileArguments(arguments).Select(path => (string?)path).ToArray(),
                _ => []
            };
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidDataException) { commandLineError = ex; }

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

                string[] commandLinePaths;
                try { commandLinePaths = GetCommandLineFileArguments(redirected.Arguments); }
                catch (Exception ex) when (ex is Win32Exception or InvalidDataException)
                {
                    if (!DispatcherQueue.TryEnqueue(() => ((MainWindow)Window).QueueShellError(
                        "Could not parse the command-line file paths", ex)))
                        System.Diagnostics.Debug.WriteLine("Could not dispatch a command-line parsing error.");
                    return;
                }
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
        if (incomingFilePaths.Length > 0)
            ((MainWindow)Window).QueueShellFiles(incomingFilePaths);
        if (commandLineError is not null)
            ((MainWindow)Window).QueueShellError("Could not parse the command-line file paths", commandLineError);
        if (registrationError is not null)
            ((MainWindow)Window).QueueShellError("Could not register file associations", registrationError);
        if (isRecentShortcut)
            ((MainWindow)Window).OpenRecentShortcut(arguments, redirectError);
    }

    private static string[] GetCommandLineFileArguments(string activationArguments)
    {
        if (!AppSettings.HasPackageIdentity)
        {
            var processArguments = Environment.GetCommandLineArgs().Skip(1).ToArray();
            if (processArguments.Length > 0) return processArguments;
        }

        if (string.IsNullOrWhiteSpace(activationArguments)) return [];
        var argv = CommandLineToArgvW($"DocxToMd.exe {activationArguments}", out var argumentCount);
        if (argv == nint.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not parse the command-line file paths.");

        try
        {
            var filePaths = new string[argumentCount - 1];
            for (var index = 1; index < argumentCount; index++)
            {
                var argument = Marshal.ReadIntPtr(argv, index * IntPtr.Size);
                filePaths[index - 1] = Marshal.PtrToStringUni(argument)
                    ?? throw new InvalidDataException("A command-line file path could not be read.");
            }
            return filePaths;
        }
        finally { _ = LocalFree(argv); }
    }
}
