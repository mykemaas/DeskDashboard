# Adding a widget

A widget is an options class, a view model and an Avalonia view, registered under a type id and placed on a page by the layout. Services own the data; widgets only display it.

Background: [plan/04-widgets.md](../plan/04-widgets.md) (widget anatomy and the built-in widgets), [plan/03-dashboard-app.md](../plan/03-dashboard-app.md) (layout config), [plan/design/](../plan/design/README.md) (tokens, components, mockups).

## The pieces

| Piece | Where | What it is |
|---|---|---|
| `WidgetViewModel` | [src/DeskDashboard.Core/Widgets/WidgetViewModel.cs](../src/DeskDashboard.Core/Widgets/WidgetViewModel.cs) | Base class: `Status`, `ErrorMessage`, `LoadingCaption`, `InitializeAsync`, `OnTap`, `OnLongPress`, detail view, `DisposeAsync` |
| `AddWidget<TViewModel, TOptions>(…)` | [src/DeskDashboard.Core/Widgets/WidgetServiceCollectionExtensions.cs](../src/DeskDashboard.Core/Widgets/WidgetServiceCollectionExtensions.cs) | Registers a widget type. There's also `AddWidget<TViewModel>(…)` for a widget with no options. |
| `AddBuiltInWidgets()` | [src/DeskDashboard.Widgets/WidgetsServiceCollectionExtensions.cs](../src/DeskDashboard.Widgets/WidgetsServiceCollectionExtensions.cs) | Where every built-in widget is registered |
| `ViewLocator` | [src/DeskDashboard.Core/UI/ViewLocator.cs](../src/DeskDashboard.Core/UI/ViewLocator.cs) | Finds the view by name: `FooWidgetViewModel` → `FooWidgetView`, same namespace, same assembly |
| `WidgetFactory` | [src/DeskDashboard.Core/Widgets/WidgetFactory.cs](../src/DeskDashboard.Core/Widgets/WidgetFactory.cs) | Creates each instance: binds its options, injects services, calls `InitializeAsync`. Exceptions become an error card, never a crash. |

## Worked example: the Placeholder widget

The smallest real widget, in [src/DeskDashboard.Widgets/Placeholder/](../src/DeskDashboard.Widgets/Placeholder). It holds a slot with a title and caption.

**Options and view model** ([PlaceholderWidget.cs](../src/DeskDashboard.Widgets/Placeholder/PlaceholderWidget.cs)):

```csharp
namespace DeskDashboard.Widgets.Placeholder;

public sealed class PlaceholderWidgetOptions
{
    public string Title { get; set; } = "Coming soon";
    public string? Caption { get; set; }
}

public sealed class PlaceholderWidgetViewModel : WidgetViewModel
{
    public PlaceholderWidgetViewModel(PlaceholderWidgetOptions options)
    {
        Title = options.Title;
        Caption = options.Caption ?? "";
        Status = WidgetStatus.Ok;
    }

    public string Title { get; }
    public string Caption { get; }
}
```

**View** ([PlaceholderWidgetView.axaml](../src/DeskDashboard.Widgets/Placeholder/PlaceholderWidgetView.axaml) plus a code-behind that only calls `InitializeComponent()`): a `UserControl` with `x:DataType="p:PlaceholderWidgetViewModel"` and compiled bindings to `Title` and `Caption`. Colours and sizes come from theme resources (`{DynamicResource Text3Brush}`, `{DynamicResource FontSizeTitle}`), so the night palette applies without extra work.

**Registration**, in `AddBuiltInWidgets()`:

```csharp
services.AddWidget<PlaceholderWidgetViewModel, PlaceholderWidgetOptions>("placeholder", "Placeholder", minWidth: 120);
```

**Placement**, in a page's `Widgets` list in the layout:

```json
{ "Type": "placeholder", "Id": "github", "Width": "*", "Options": { "Title": "GitHub", "Caption": "Coming later" } }
```

## Steps for a new widget

1. **Make a folder** `src/DeskDashboard.Widgets/<Name>/` with:
   - `<Name>WidgetOptions`: a class with a public parameterless constructor and settable properties with sensible defaults. It's bound from the instance's `Options` section in the layout.
   - `<Name>WidgetViewModel : WidgetViewModel`. Take the options and any services as constructor parameters; the factory supplies both.
   - `<Name>WidgetView.axaml` and `.axaml.cs`, in the **same namespace** as the view model. The names must match exactly apart from the `Model` suffix, or the panel shows "No view for …".
2. **If it needs data**, put the fetching in a service, not the widget. Register the service as a singleton (the app's services are registered in `AddDeskDashApp`, [src/DeskDashboard.App/Hosting/DeskDashHosting.cs](../src/DeskDashboard.App/Hosting/DeskDashHosting.cs)). The Slack widget ([SlackViewModels.cs](../src/DeskDashboard.Widgets/Slack/SlackViewModels.cs)) shows the pattern:
   - inject the service (`SlackState`) and subscribe to its `Changed` event in the constructor
   - update properties through `OnUi(…)`, because events can arrive on any thread
   - take a `TimeProvider` (defaulting to `TimeProvider.System`) for anything time-based, so tests can control the clock
   - unsubscribe and dispose timers in `DisposeAsync()`, because widgets are rebuilt when the layout changes
3. **Set `Status`.** It starts as `Loading` (the card shows `LoadingCaption` after 1 s). Set `Ok` when there's data, `Stale` when showing old data, or call `SetError("what's wrong and what to do")`.
4. **Register it** in `AddBuiltInWidgets()`:

   ```csharp
   services.AddWidget<FooWidgetViewModel, FooWidgetOptions>("foo", "Foo", minWidth: 300, preferredWidth: 400);
   ```

   | Argument | Meaning |
   |---|---|
   | `typeId` | The layout's `Type` value. Lower-case, dashes (`claude-usage`). |
   | `displayName` | Shown in error messages and on the admin Layout page |
   | `minWidth` | Narrowest it can be drawn, in px at the 320 px panel height. A `*` column won't shrink below it, and the Layout page warns when a page doesn't leave enough room. |
   | `preferredWidth` | Optional. The width the Layout page gives a newly added instance (otherwise `*`). |
   | `chrome` | `WidgetChrome.Card` (default: a rounded card with padding) or `WidgetChrome.None` (the widget draws its own surfaces, like the KVM buttons) |

5. **Add it to a page.** Either:
   - in the shipped layout, the `Dashboard:Pages` section of [src/DeskDashboard.App/appsettings.json](../src/DeskDashboard.App/appsettings.json): `Type`, a unique `Id`, `Width` (pixels such as `"400"`, or a share: `"*"`, `"2*"`), and optional `Options`; or
   - on the Pi, from the admin **Layout** page (`/layout`).
6. **Write tests** in [tests/DeskDashboard.Widgets.Tests/](../tests/DeskDashboard.Widgets.Tests) (xUnit v3). Construct the view model directly with options and fakes. Use `[Fact]` for plain logic and `[AvaloniaFact]` when the view model touches the UI thread (`OnUi`, dispatcher timers); the project runs Avalonia headless. Use `FakeTimeProvider` for time. [ClockTests.cs](../tests/DeskDashboard.Widgets.Tests/ClockTests.cs) has both kinds.
7. **Run it**: `dotnet run --project src/DeskDashboard.App` opens the 1480×320 window on Windows; `dotnet test DeskDashboard.slnx`. Then deploy ([pi-setup.md](pi-setup.md#4-deploy-updates)).

## The admin Layout page and your options

The Layout page builds an options form for each widget **automatically** from its options class. It reads the public, settable properties:

| Property type | Form field |
|---|---|
| `bool` | Switch |
| `int`, `long` | Whole number |
| `double`, `float`, `decimal` | Number |
| `string` | Text |
| any `enum` | Choice of the enum's names |

Nullable versions work too. Defaults come from a fresh instance of the options class. Nested objects and lists don't get a field; whatever the layout already has for them is left as it is. So keep options flat and simple if you want them editable from the browser.

The Layout page saves to a **`CustomLayout`** section in `/var/lib/deskdashboard/settings.json`. While that section has pages, it **replaces** the shipped `Dashboard` layout entirely, so a widget you add to `appsettings.json` won't appear on a Pi that has a saved custom layout until you add it on the Layout page (or use **Reset to default** there). Why it works this way: [phase 6 § Decisions](../plan/phases/phase-6-screen-power-polish.md#decisions-before-starting-2026-11-25).

## Checklist

- [ ] Options class with defaults; view model derives from `WidgetViewModel`
- [ ] View named `<Name>WidgetView`, same namespace as the view model; theme resources via `DynamicResource`
- [ ] Data in a service; events marshalled with `OnUi`; cleaned up in `DisposeAsync`
- [ ] `Status` set; errors say what to do
- [ ] Registered in `AddBuiltInWidgets()` with a realistic `minWidth`
- [ ] Placed in a layout; tests in `tests/DeskDashboard.Widgets.Tests`
