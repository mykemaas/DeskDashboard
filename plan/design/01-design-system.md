# 01: Design System

The tokens here are the source of truth. [mockups/assets/tokens.css](mockups/assets/tokens.css) holds them for the mockups. The app's `src/DeskDashboard.App/Resources/Theme.axaml` is **generated** from tokens.css by [tools/gen-theme.cs](../../tools/gen-theme.cs), so change tokens.css and regenerate; never edit Theme.axaml by hand (see [Mapping to Avalonia](#mapping-to-avalonia-themeaxaml)).

## Canvas

| Property | Value |
|---|---|
| Resolution | **1480 × 320** logical px (landscape), scaling 1.0 |
| Active area | About **295 × 64 mm** (11.9" diagonal) |
| Density | About **127 ppi**, so **1 px ≈ 0.2 mm** and 5 px ≈ 1 mm |
| Viewing distance | 60–80 cm, looking slightly down, below the monitors |
| Outer padding and gaps | **12 px** (`--gutter`) on every edge and between cards |
| Card height | **296 px** (320 − 2 × 12) |

**One row per page.** With only 296 px of card height, every page is a single row of cards. A widget can split itself internally (like the KVM's two buttons), but the layout system doesn't stack cards.

### Page widths

| Page | Columns | Notes |
|---|---|---|
| 1 · Home | Clock **400** · Weather **\*** (672) · KVM **360** | The clock needs 400 px for "10:42" plus AM/PM at 120 px |
| 2 · Controls | KVM **300** · PC Controls **\*** (1144) | Fits 7 launchers plus "More" at 120 px |
| Context panel | Covers x = 424 → 1468 (Wide), or 424 → 1096 (Half) | The clock stays visible in both widths |

## Colour

Dark by default. Colour carries meaning: PC identity, status, and weather. It's never decoration. Contrast is measured against `--surface` (cards).

### Day palette

| Token | Hex | Use | Contrast |
|---|---|---|---|
| `--bg` | `#0A0D12` | Panel background behind cards | — |
| `--surface` | `#131820` | Cards | — |
| `--surface-2` | `#1B222C` | Buttons, chips, forecast days | — |
| `--surface-3` | `#252E3A` | Pressed state, slider track | — |
| `--border` | `#263040` | 1 px card hairline | — |
| `--text` | `#E9EEF5` | Numerals, labels | 15.3 : 1 |
| `--text-2` | `#A3AFBF` | Captions, units, secondary values | 8.0 : 1 |
| `--text-3` | `#667386` | Hints, disabled, tertiary | 3.7 : 1 |
| `--home` | `#4FC3F7` | Home PC accent. Ink on it: `#04202C` (8.4 : 1) | 8.9 : 1 |
| `--work` | `#FFB74D` | Work PC accent. Ink on it: `#2B1800` (9.8 : 1) | 10.3 : 1 |
| `--ok` | `#66BB6A` | Confirmed, awake, synced | 7.5 : 1 |
| `--warn` | `#FFCA28` | Unconfirmed, stale, not synced, header notes | 11.6 : 1 |
| `--danger` | `#EF5350` | Destructive actions, muted. White on it: 3.5 : 1 (bold 17 px+ only) | 5.1 : 1 |
| `--info` | `#90A4FF` | "Asleep" dot | — |
| `--sun` · `--rain` · `--cloud` | `#FFD54F` · `#64B5F6` · `#B0BEC5` | Weather icon tints | — |

**PC accents are configurable** per machine in the admin site (`Kvm:Machines[].Accent`). The defaults are a cool and a warm hue, so they stay distinguishable for the common colour-vision deficiencies. Every state that uses an accent also uses a word or an icon, so colour is never the only signal.

### Night palette

Applied by night mode (sunset → sunrise, or a schedule). The backlight can't be dimmed (the PWM mod is shelved), so **the palette is the dimmer**. A pure black background puts the floor at the LCD's light leak. Text is warm and at about a third of the day luminance.

| Token | Hex | Contrast |
|---|---|---|
| `--bg` / `--surface` | `#000000` / `#07080A` | — |
| `--text` | `#B9876A` | 6.4 : 1 |
| `--text-2` | `#7A5A47` | 3.2 : 1 |
| `--text-3` | `#5E4636` | 2.3 : 1 (hints only) |
| `--home` / `--work` | `#2D6F8C` / `#8F6630` | 3.6 / 3.9 : 1 |
| `--ok` / `--warn` / `--danger` | `#3E6E40` / `#8C7020` / `#A33B37` | 3.3 / 4.2 / 3.1 : 1 |
| `--info` | `#4F5A8C` | 3.0 : 1 ("Asleep" dot) |

Night contrast is deliberately lower than WCAG AA for body text. It's a bedside-level ambient display, not a reading surface. Everything that matters at night (the time and the selected PC) is large text, where 3 : 1 is enough.

The palette switch cross-fades over 2 s. In Avalonia, swap the `ThemeVariant` (`Dark` ↔ a custom `Night` variant) and use `BrushTransition`s on the main surfaces.

## Typography

**Inter** (variable, OFL), embedded in the app, with tabular numerals (`tnum`) on everywhere so digits don't shift as values change.

| Token | Size | Weight | Use |
|---|---|---|---|
| `--fs-display` | **120 px** (digits ≈ 17 mm tall) | 250 (Light) | Clock |
| `--fs-hero` | 72 px | 300 | Current temperature; volume % (at 40 px) |
| `--fs-title` | 28 px | 600–650 | KVM machine names (upper case), page and panel titles |
| `--fs-body` | 20 px | 450 | Default text, date line (22 px) |
| `--fs-label` | 17 px | 550–600 | Button and tile labels |
| `--fs-caption` | 15 px | 450 | Secondary information, state lines |
| `--fs-micro` | 13 px, upper case, +0.08 em | 600 | Badges, section labels |

Nothing on the panel is smaller than 13 px (about 2.6 mm). Labels stay to one or two words.

## Spacing and shape

- **4 px base:** 4 · 8 · 12 · 16 · 24 · 32 (`--s1` … `--s6`).
- **Card padding:** 24 px, or 22–24 px where a widget needs every pixel.
- **Radius:** cards 20 px, tiles 18 px, buttons 16 px, chips fully rounded.
- **Elevation:** cards are flat (a 1 px border). Only things that float over the page cast a shadow: the context panel (`-24 0 40 rgba(0,0,0,.55)`), toasts, and the slider thumb. Overlays sit on a 72% black scrim instead.

## Touch

| Rule | Value |
|---|---|
| Minimum target | **56 × 56 px** (11 mm). It is the hit area; the visible glyph can be smaller (the slider thumb is 36 px). |
| Context panel buttons | Height fills the panel (about 214 px). Width is shared equally: about 115 px with 8 buttons, about 190 px with 5. |
| Launcher tiles | 120 × 120 px |
| Spacing between targets | At least 8 px, usually 12 px |
| Long-press | 600 ms |
| Swipe | More than 80 px horizontally, and more horizontal than vertical |
| Confirm (two taps) | The second tap must come within 2 s |
| Edges | Keep destructive targets away from the outer 12 px |

## Motion

The Pi has no headroom for decoration. Motion only explains a change.

| Token | Value | Used for |
|---|---|---|
| `--t-press` | 90 ms | Press feedback: scale to 0.96–0.97 plus `--surface-3` |
| `--t-fade` | 160 ms | Overlays and scrim in, toast in and out, context panel content swap |
| `--t-slide` | 250 ms, `cubic-bezier(.2,.8,.2,1)` | Context panel in (out is 200 ms) |
| Page swipe | 300 ms, same ease | Page change |
| Night cross-fade | 2 s | Palette change |

Animate only `TranslateTransform`, `Opacity` and brushes, never layout properties. Nothing loops: no spinning icons. The "switching" state is a static progress bar, not an animation.

## Icons

- One line style: 24 px grid, 2 px stroke, round caps and joins (Lucide-style). The mockups' set is in [icons.js](mockups/assets/icons.js). For the app, either use the Lucide SVG paths (ISC licence) as `PathIcon` geometry, or ship the same set as an icon font.
- Sizes: 16 / 20 / 24 / 32 / 40–48 (tiles) / 64 / 96 (current weather). Stroke drops to 1.25–1.75 px above 48 px so large icons don't look heavy.
- Weather icons map from WMO codes to: sun / moon (clear, by `is_day`), cloud-sun, cloud, cloud-rain, plus later: fog, snow, thunder.
- Launchers use **the app's own icon** (extracted by the agent, sent once and cached by hash). Panel buttons use the built-in set, an emoji, or a custom PNG.

## Mapping to Avalonia (`Theme.axaml`)

`Theme.axaml` is generated from [tokens.css](mockups/assets/tokens.css), so the mockups and the app can't drift apart:

```sh
dotnet run tools/gen-theme.cs               # writes Resources/Theme.axaml and Resources/ThemeVariants.g.cs
dotnet run tools/gen-theme.cs -- --check    # exits 1 if either is out of date (for CI or a pre-build step)
```

It's a .NET 10 single-file app with no packages. It writes two files:

- **`Theme.axaml`:** a resource dictionary. The colours sit in two theme dictionaries, `Dark` (the day palette) and `Night`. A colour that `.night` doesn't override (today only `--scrim`, which is already near-black) keeps its day value in `Night`.
- **`ThemeVariants.g.cs`:** `AppThemeVariants.Day` (= `ThemeVariant.Dark`) and `AppThemeVariants.Night` (`new ThemeVariant("Night", ThemeVariant.Dark)`). Avalonia only accepts the built-in variant names as string keys, so the night dictionary refers to this class with `x:Static`.

| tokens.css | Avalonia resource | Example key |
|---|---|---|
| Any colour (`#hex`, `rgb()`, `rgba()`) | `Color` plus `SolidColorBrush`, in both theme dictionaries | `--surface-2` → `Surface2Color`, `Surface2Brush` |
| `--fs-*` | `x:Double` | `--fs-display` → `FontSizeDisplay` |
| `--s1` … `--s6` | `x:Double` | `--s3` → `Space3` |
| `--gutter` | `Thickness` and `x:Double` | `Gutter`, `GutterSize` |
| `--r-*` | `CornerRadius` | `--r-card` → `CardRadius` |
| `--touch-*` | `x:Double` | `--touch-min` → `TouchMin` |
| `--t-*` | `TimeSpan` | `--t-slide` → `DurationSlide` |
| `--ease-*` (`cubic-bezier`) | `SplineEasing` | `--ease-out` → `EaseOut` |
| `--font` | `FontFamily` (the embedded Inter) | `UiFont` |

A token that doesn't fit a rule stops the generator with an error, so a new kind of token gets a deliberate name. `.night` may only change colours. The output was checked by compiling it into a test Avalonia 11.3 project: every key resolves, with the right type, for both variants.

Using it in the app:

```xml
<!-- App.axaml -->
<Application.Resources>
  <ResourceDictionary>
    <ResourceDictionary.MergedDictionaries>
      <ResourceInclude Source="avares://DeskDashboard.App/Resources/Theme.axaml" />
    </ResourceDictionary.MergedDictionaries>
  </ResourceDictionary>
</Application.Resources>

<!-- a view -->
<Border Background="{DynamicResource SurfaceBrush}" CornerRadius="{StaticResource CardRadius}" />
```

```csharp
// Night mode on and off
Application.Current!.RequestedThemeVariant = night ? AppThemeVariants.Night : AppThemeVariants.Day;
```

- Brushes are `DynamicResource`, so a night switch repaints without rebuilding views. Sizes, radii and timings never change, so `StaticResource` is fine for them.
- **Machine accents are data, not theme.** Bind the KVM views to the `Accent` in each machine's config. The theme only provides the defaults.
- Turn on tabular numerals with `FontFeatures="+tnum"` (Avalonia 11.1+) on the root `TextBlock` style.
