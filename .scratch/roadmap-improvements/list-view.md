## Shared list styling

Both tabs use a **WinUI 3 `ListView`** with single selection. The list sits over a separate rounded `Border`:

- Background: `CardBackgroundFillColorDefaultBrush`
- Border: `CardStrokeColorDefaultBrush`, thickness `1`
- Corner radius: `OverlayCornerRadius`
- List padding: `4,6,4,6` DIP
- Each `ListViewItem` stretches horizontally and has `12` DIP padding.

The item style is based on WinUI’s **`DefaultListViewItemStyle`**. The app does not draw its own selection indicator: the framework supplies the rounded selected background, accent-colored vertical bar, pointer-over and focus states. In the screenshot, the selected row has a light-gray fill and teal bar. Colors depend on the active theme and Windows accent color.

```xml
<Border Background="{ThemeResource CardBackgroundFillColorDefaultBrush}"
        BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}"
        BorderThickness="1"
        CornerRadius="{ThemeResource OverlayCornerRadius}" />

<ListView Padding="4,6,4,6"
          SelectionMode="Single"
          HorizontalContentAlignment="Stretch">
    <ListView.ItemContainerStyle>
        <Style TargetType="ListViewItem"
               BasedOn="{StaticResource DefaultListViewItemStyle}">
            <Setter Property="HorizontalContentAlignment" Value="Stretch" />
            <Setter Property="Padding" Value="12" />
        </Style>
    </ListView.ItemContainerStyle>
</ListView>
```

Place the border and list as siblings in a `Grid`. The padding compensates for WinUI’s default item-background insets, creating an approximately **8-DIP outer gap**. Row height is content-driven, not fixed.

## Watch item

Each item is a three-column, three-row `Grid`: columns `Auto, *, Auto`; rows all `Auto`; column spacing `16` and row spacing `8` DIP.

- **Left:** a top-aligned 32 × 32 `Image`, spanning all three rows. Folder, Downloads and Screenshots use different packaged PNG icons.
- **Center, top:** wrapping folder path using `BodyStrongTextBlockStyle`; the full path is also a tooltip.
- **Center, middle:** optional strong status text, followed by activity counts in `CaptionTextBlockStyle`, with `4` DIP between them.
- **Right, top:** a horizontal stack containing the “Watching” or disabled label and a native `ToggleSwitch`, separated by `12` DIP. The switch’s own on/off text is empty.
- **Right, middle:** a native **Remove** button, `FontSize="12"`, `MinHeight="24"`, `Padding="8,0"`, aligned to the switch track. It appears when the row is **selected or hovered**. An invisible, non-interactive copy reserves its space when hidden, preventing layout shifts.
- **Bottom:** optional wrapping detail text in `CaptionTextBlockStyle`, spanning the center and right columns.

## Images item

The Images tab uses the same container and grid structure. Its content differs:

- **Left:** 32 × 32 packaged file-type icon; failures use a broken-file icon.
- **Top:** filename in `BodyStrongTextBlockStyle`; status is right-aligned, wrapping, and capped at `120` DIP wide.
- **Middle:** three equal-width columns for original size, result size and savings. Labels use `CaptionTextBlockStyle`; values use `BodyTextBlockStyle`.
- **Bottom:** wrapping detail text in `CaptionTextBlockStyle`.

The source is in `src\Crushimg\MainPage.xaml`: Images at lines 85–160 and Watch at lines 218–300. The hover/selection logic for Remove is in `src\Crushimg\MainPage.xaml.cs`, around line 282.
