using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using DocxToMd.Core;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace DocxToMd;

/// <summary>
/// The application window. This hosts a Frame that displays pages. Add your
/// UI and logic to MainPage.xaml / MainPage.xaml.cs instead of here so you
/// can use Page features such as navigation events and the Loaded lifecycle.
/// </summary>
public sealed partial class MainWindow : Window
{
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowPlacement(IntPtr window, ref WindowPlacement placement);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPlacement(IntPtr window, in WindowPlacement placement);

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public uint Length;
        public uint Flags;
        public uint ShowCommand;
        public PointInt32 MinPosition;
        public PointInt32 MaxPosition;
        public NativeRect NormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private const uint ShowNormal = 1;
    private const uint ShowMinimized = 2;
    private const uint ShowMaximized = 3;
    private const uint RestoreToMaximized = 2;
    private const int MinimumWindowWidth = 737;
    private readonly MarkdownSearch _search = new();
    private MainPage? _page;
    private string _searchText = "";
    private bool _hasSearchableMarkdown;

    internal void OpenRecentShortcut(string arguments, Exception? redirectError = null)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter &&
            presenter.State == OverlappedPresenterState.Minimized)
            presenter.Restore();
        Activate();
        _page!.QueueRecentShortcut(arguments, redirectError);
    }

    internal void QueueShellFiles(IReadOnlyList<string?> paths)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter &&
            presenter.State == OverlappedPresenterState.Minimized)
            presenter.Restore();
        Activate();
        _page!.QueueShellFiles(paths);
    }

    internal void QueueShellRegistrationError(Exception exception) =>
        _page!.QueueShellRegistrationError(exception);

    public MainWindow()
    {
        InitializeComponent();
        AppSettings.ValueChanged += AppSettings_ValueChanged;
        ApplySearchBoxVisibility();
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        UpdateMinimumWindowWidth(scale);
        RootFrame.Loaded += (_, _) =>
        {
            var root = RootFrame.XamlRoot;
            root.Changed += (_, _) => UpdateMinimumWindowWidth(root.RasterizationScale);
            UpdateMinimumWindowWidth(root.RasterizationScale);
        };
        AppWindow.Resize(new SizeInt32((int)(1280 * scale), (int)(800 * scale)));

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppTitleBar.ActualThemeChanged += (_, _) => UpdateTitleBarTheme();
        UpdateTitleBarTheme();

        AppWindow.SetIcon("Assets/AppIcon.ico");

        // Navigate the root frame to the main page on startup.
        RootFrame.Navigate(typeof(MainPage));
        _page = (MainPage)RootFrame.Content;
        _page.SearchContentChanged += Page_SearchContentChanged;
        UpdateSearchAvailability();
        RestoreWindowPlacement();
        AppWindow.Closing += (_, _) => SaveWindowPlacement();
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.None;
            return;
        }

        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Open with DocxToMd";
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsGlyphVisible = true;
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            await _page!.HandleDroppedFilesAsync([]);
            return;
        }

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items.Select(item => item is StorageFile ? item.Path : null).ToArray();
            await _page!.HandleDroppedFilesAsync(paths);
        }
        catch (Exception ex) { _page!.ReportExternalFileError(ex); }
    }

    private void UpdateMinimumWindowWidth(double scale)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            var width = (int)Math.Ceiling(MinimumWindowWidth * scale);
            if (presenter.PreferredMinimumWidth != width)
                presenter.PreferredMinimumWidth = width;
        }
    }

    private void AppSettings_ValueChanged(string key, object? value)
    {
        if (key == "ShowSearchBox")
            ApplySearchBoxVisibility();
    }

    private void ApplySearchBoxVisibility()
    {
        var visible = AppSettings.GetValue("ShowSearchBox") is not false;
        SearchControls.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (!visible)
        {
            SearchBox.IsSuggestionListOpen = false;
            SearchBox.Text = "";
            _search.SetQuery("");
            UpdateSearchDisplay(false);
        }
    }

    private void Page_SearchContentChanged(bool replaced)
    {
        if (_page is null) return;
        var text = _page.SearchText;
        var available = _page.HasSearchableMarkdown;
        if (replaced)
        {
            _search.ReplaceText(text);
            SearchBox.Text = "";
            SearchBox.IsSuggestionListOpen = false;
        }
        else if (text != _searchText || available != _hasSearchableMarkdown)
            _search.UpdateText(text);
        else
            return;
        _searchText = text;
        _hasSearchableMarkdown = available;
        UpdateSearchAvailability();
        UpdateSearchDisplay(true);
    }

    private void UpdateSearchAvailability()
    {
        SearchBox.IsEnabled = _page?.HasSearchableMarkdown == true;
        if (!SearchBox.IsEnabled) SearchBox.IsSuggestionListOpen = false;
        UpdateSearchDisplay(false);
    }

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _search.SetQuery(sender.Text);
        UpdateSearchDisplay(true, true);
    }

    private void UpdateSearchDisplay(bool refreshSuggestions, bool openSuggestions = false)
    {
        if (SearchCount is null) return;
        var count = _search.Matches.Count;
        SearchCount.Text = _search.Query.Length == 0 ? "" : count == 0 ? "No matches" :
            _search.CurrentIndex < 0 ? $"{count} matches" : $"{_search.CurrentIndex + 1} of {count}";
        PreviousMatchButton.IsEnabled = NextMatchButton.IsEnabled = SearchBox.IsEnabled && count > 0;
        if (refreshSuggestions)
            SearchBox.ItemsSource = Enumerable.Range(0, Math.Min(20, count))
                .Select(index => new SearchSuggestion(index, _search.Describe(index))).ToArray();
        if (openSuggestions) SearchBox.IsSuggestionListOpen = count > 0;
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is SearchSuggestion chosen)
            ShowMatch(_search.Choose(chosen.Index));
        else
            ShowMatch(_search.Move(1));
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            SearchBox.IsSuggestionListOpen = false;
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Enter &&
            Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            SearchBox.IsSuggestionListOpen = false;
            ShowMatch(_search.Move(-1));
            e.Handled = true;
        }
    }

    private void PreviousMatch_Click(object sender, RoutedEventArgs e) => ShowMatch(_search.Move(-1));
    private void NextMatch_Click(object sender, RoutedEventArgs e) => ShowMatch(_search.Move(1));

    private void ShowMatch(int offset)
    {
        if (offset < 0 || _page?.HasSearchableMarkdown != true) return;
        SearchBox.IsSuggestionListOpen = false;
        _page.RevealSearchMatch(offset, _search.Query.Length);
        UpdateSearchDisplay(false);
        SearchBox.IsSuggestionListOpen = false;
    }

    private void Find_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (SearchControls.Visibility != Visibility.Visible || !SearchBox.IsEnabled) return;
        SearchBox.Focus(FocusState.Keyboard);
        args.Handled = true;
    }

    private void RestoreWindowPlacement()
    {
        var stored = AppSettings.GetValue("WindowPlacement");
        if (stored is null)
            return;

        WindowPlacementState? state = null;
        if (stored is string json)
        {
            try
            {
                state = JsonSerializer.Deserialize(json, WindowPlacementJsonContext.Default.WindowPlacementState);
            }
            catch (JsonException ex)
            {
                Debug.WriteLine($"Ignoring invalid saved window placement: {ex.Message}");
                return;
            }
        }
        else if (stored is ApplicationDataCompositeValue values &&
            values["Left"] is int left &&
            values["Top"] is int top &&
            values["Right"] is int right &&
            values["Bottom"] is int bottom &&
            values["Maximized"] is bool maximized)
        {
            state = new WindowPlacementState(left, top, right, bottom, maximized);
        }

        if (state is null ||
            (long)state.Right - state.Left is <= 0 or > int.MaxValue ||
            (long)state.Bottom - state.Top is <= 0 or > int.MaxValue)
        {
            Debug.WriteLine("Ignoring invalid saved window placement.");
            return;
        }

        // Placement uses workspace coordinates; Windows adjusts off-screen bounds
        // when the saved monitor is no longer available.
        var placement = new WindowPlacement
        {
            Length = (uint)Marshal.SizeOf<WindowPlacement>(),
            ShowCommand = state.Maximized ? ShowMaximized : ShowNormal,
            NormalPosition = new NativeRect
            {
                Left = state.Left, Top = state.Top, Right = state.Right, Bottom = state.Bottom
            }
        };
        if (!SetWindowPlacement(WinRT.Interop.WindowNative.GetWindowHandle(this), in placement))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not restore window placement.");
    }

    private void SaveWindowPlacement()
    {
        var placement = new WindowPlacement { Length = (uint)Marshal.SizeOf<WindowPlacement>() };
        if (!GetWindowPlacement(WinRT.Interop.WindowNative.GetWindowHandle(this), ref placement))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not save window placement.");

        // Never reopen minimized, but preserve the state it would restore to.
        var maximized = placement.ShowCommand == ShowMaximized ||
            (placement.ShowCommand == ShowMinimized && (placement.Flags & RestoreToMaximized) != 0);
        var state = new WindowPlacementState(placement.NormalPosition.Left, placement.NormalPosition.Top,
            placement.NormalPosition.Right, placement.NormalPosition.Bottom, maximized);
        AppSettings.Values["WindowPlacement"] =
            JsonSerializer.Serialize(state, WindowPlacementJsonContext.Default.WindowPlacementState);
    }

    internal sealed record WindowPlacementState(
        [property: JsonRequired] int Left,
        [property: JsonRequired] int Top,
        [property: JsonRequired] int Right,
        [property: JsonRequired] int Bottom,
        [property: JsonRequired] bool Maximized);

    [JsonSerializable(typeof(WindowPlacementState))]
    internal sealed partial class WindowPlacementJsonContext : JsonSerializerContext;

    private void UpdateTitleBarTheme()
    {
        var dark = AppTitleBar.ActualTheme == ElementTheme.Dark;
        var titleBar = AppWindow.TitleBar;
        titleBar.PreferredTheme = dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
        var foreground = dark ? Colors.White : Colors.Black;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonInactiveForegroundColor = Colors.Gray;
    }
}
