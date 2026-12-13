# Windows assets and theme resources

This folder owns the fineQ application icon for the WPF port. The XAML theme
lives next to it in `../Resources/`.

## Files

| File | Purpose |
| --- | --- |
| `icon.png` | Verbatim copy of `apps/macos/fineq.icon/Assets/icon.png` (5000 x 5000 RGBA source artwork, transparent background). Canonical source, not loaded by the app. |
| `app-icon-256.png` | 256 x 256 composed application icon: the fineQ wave on the white rounded-square macOS icon background. Use for the Welcome brand pane, About box, or any in-app logo. |
| `fineq.ico` | Multi-size Windows icon: 16, 24, 32, 48, 64, 128 and 256 px, 32 bpp. The 256 px frame is PNG-compressed and the smaller frames are uncompressed DIBs, matching Microsoft's ICO guidance for maximum shell/compiler compatibility. Use for the executable and `Window.Icon`. |

Provenance: `app-icon-256.png` was extracted from the composed macOS app icon
in `target/macos/fineQ.app/Contents/Resources/fineq.icns`; `fineq.ico` was
packed on macOS from the same image with `sips` plus a DIB/PNG ICO packer. The
source `icon.png` checksum matches the macOS Icon Composer source exactly.

## Wiring the icon (csproj / window owner)

The Windows agents do not share a csproj edit, so apply this in `FineQ.csproj`:

```xml
<PropertyGroup>
  <!-- Explorer, taskbar and file-association icon -->
  <ApplicationIcon>Assets\fineq.ico</ApplicationIcon>
</PropertyGroup>

<ItemGroup>
  <!-- Needed for Window.Icon and the WelcomeView logo pack URI -->
  <Resource Include="Assets\fineq.ico" />
  <Resource Include="Assets\app-icon-256.png" />
</ItemGroup>
```

Then set the icon on the main window (WPF keeps its native title bar; do not
imitate macOS traffic lights):

```xml
<Window x:Class="FineQ.Windows.Views.MainWindow"
        Style="{StaticResource FineQWindowStyle}"
        Icon="/Assets/fineq.ico"
        ...>
```

The Welcome pane can display the composed icon instead of drawing a placeholder:

```xml
<Image Source="{StaticResource FineQAppIconImage}" Width="104" Height="104"
       RenderOptions.BitmapScalingMode="HighQuality" />
```

`FineQAppIconImage` (in `Resources/Icons.xaml`) is the pack-URI `BitmapImage`
for the same PNG, so no per-view URI strings are needed. `icon.png` is
intentionally not packed into the assembly; it is a 5000 px master.

## Regenerating the ICO

The committed `fineq.ico` already contains all sizes, so no build step is
required. If the source artwork changes, regenerate on Windows with ImageMagick:

```powershell
magick app-icon-256.png -define icon:auto-resize=256,128,64,48,32,24,16 fineq.ico
```

On macOS (how the committed file was produced):

```sh
# Composed 256 px master from the built app icon
iconutil -c iconset target/macos/fineQ.app/Contents/Resources/fineq.icns -o /tmp/fineq.iconset
cp /tmp/fineq.iconset/icon_128x128@2x.png apps/windows/Assets/app-icon-256.png

# Downscale each size, then pack the PNG files into an ICO directory
for s in 16 24 32 48 64 128 256; do
  sips -z "$s" "$s" apps/windows/Assets/app-icon-256.png --out "/tmp/fineq-icon-$s.png"
done
# Pack /tmp/fineq-icon-*.png as an ICO: DIB frames for 16-128, PNG for 256.
# Any ICO packer that follows that convention (including ImageMagick) is
# equivalent.
```

## Theme dictionaries

`Resources/Brushes.xaml` (palette and semantic brushes),
`Resources/Icons.xaml` (Segoe MDL2 glyph strings) and
`Resources/Styles.xaml` (type, controls, menus, DataGrid) are documented with
inline comments. `Styles.xaml` merges the other two, so one merge is enough:

```xml
<Application.Resources>
  <ResourceDictionary>
    <ResourceDictionary.MergedDictionaries>
      <ResourceDictionary Source="Resources/Styles.xaml" />
    </ResourceDictionary.MergedDictionaries>
  </ResourceDictionary>
</Application.Resources>
```

Merging `Brushes.xaml`, `Icons.xaml` and `Styles.xaml` explicitly, in that
order, also works.

### Important usage notes

* Apply `Style="{StaticResource FineQWindowStyle}"` to `MainWindow`
  explicitly. WPF implicit styles key on the concrete `Window` subclass, so an
  implicit `TargetType="Window"` style does not reach `MainWindow`. The same
  style sets the inherited `Foreground` the dark palette needs; without it,
  unstyled text remains black. `FineQUserControlStyle` is available for
  UserControl roots that are not hosted in a styled window.
* `Button`, `Menu`, `MenuItem`, `ContextMenu` and `ToolTip` have implicit dark
  styles. Named button styles (`PrimaryButtonStyle`, `SecondaryButtonStyle`,
  `SubtleButtonStyle`, `ToolbarButtonStyle`, `IconButtonStyle`,
  `TransportCueButtonStyle`, `GoButtonStyle`, `DangerButtonStyle`,
  `LinkButtonStyle`, `ToolbarToggleButtonStyle`, `ShowModeToggleButtonStyle`)
  override them per use.
* `Brushes.xaml` also bridges `SystemColors.*` keys to the dark palette. This
  keeps older views that use
  `{DynamicResource {x:Static SystemColors.WindowBrushKey}}` readable during
  migration. New code should use the semantic brushes directly
  (`WindowBackgroundBrush`, `SurfaceBrush`, `TextPrimaryBrush`, ...).
* Cue table rows use `CueDataGridStyle` with `AlternationCount="2"`; the row
  style alternates `CueRowBackgroundBrush` / `CueRowAlternateBackgroundBrush`.
  Row state brushes: `CueRowHoverBrush`, `CueRowSelectedBrush`,
  `CueRowStandbyBrush`, `CueRowRunningBrush`, `CueRowBrokenBrush`.
* Glyph buttons use `GlyphTextStyle` (or `GlyphSmallTextStyle` /
  `GlyphLargeTextStyle`) with an `Icon*` string resource. Prefer these keys over
  hardcoded `&#xE7xx;` values so the transport-cue mapping stays in one place.
* GO state borders: `GoReadyBrush`, `GoBrokenBrush`, `GoBlockedBrush`,
  `GoIdleBrush`.
* There is no .NET SDK on the macOS development host. These files were not
  compiled; validate on Windows before shipping.
