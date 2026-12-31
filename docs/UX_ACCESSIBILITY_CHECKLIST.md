# UX And Accessibility Checklist

*Also available in French: [fr/UX_ACCESSIBILITY_CHECKLIST.md](fr/UX_ACCESSIBILITY_CHECKLIST.md).*

Use this checklist for every new tool and during significant UX refactors.

## Keyboard

- The primary input receives focus on load.
- The primary action is reachable without a mouse.
- `Enter` or `Ctrl+Enter` is wired when the tool has a clear main action.
- The tab order is explicit when the layout is dense or non-linear.
- Icon-only buttons have a tooltip and an automation name.

## Async Behavior

- Long-running operations show visible progress.
- Inputs that should not change during execution are disabled or read-only.
- A visible `Stop` or `Cancel` action exists when cancellation is supported.
- Repeated clicks cannot start duplicate concurrent runs.

## Feedback States

- Validation errors are shown inline.
- Empty states are explicit and localized.
- Results surfaces stay hidden until there is meaningful content.
- Filtered-no-result states are different from first-use empty states when relevant.

## Layout

- The tool remains usable in split view or narrow panes.
- Dense action bars wrap instead of crushing the main input.
- Large result grids hide secondary columns before becoming unreadable.
- Footers and status areas stay readable on narrow widths.

## Sidebar And Search

- Session sidebar search and inline actions stay on a single row: search takes the remaining width (`MinWidth=120`), followed by three icon buttons: **Filters**, **+** (a menu: Add Session, Add Tool, Add Gateway, New Folder) and **More actions** (`...`), whose menu holds the import submenu, Export Sessions, Export the last recording, Recovered edits, **Expand all** and **Collapse all**.
- The filter result count is a hint `TextBlock` that collapses to 0 height when no filter is active; the toolbar row only grows when there is something to show.
- Icon-only sidebar actions keep localized tooltips and `AutomationProperties.Name`.
- Long session names preserve the leading identifier; tooltips expose the full `DisplayName`.
- The status dot on each row reflects either the active session state or, when disconnected, the reachability verdict from `SessionHealthMonitor` (green=Up, red=Down, orange=Probing, gray=Unknown). The probes are off by default (`Settings > Advanced > Diagnostics` turns them on, and they stay on): a disconnected row then keeps a gray ring, and its tooltip and spoken name give the connection state. **Test reachability** in the right-click menu checks one session on demand.

## Contrast And Color

- Buttons, glyphs, and indicators painted on `AccentBrush` use `TextOnAccentBrush` (per-theme dark on light-accent variants, white on dark-accent variants). Direct `#FFFFFF` `Foreground` over an accent fill is a regression - the contrast collapses to ~2:1 on the light-pastel-accent Dracula variants (DraculaPro, Drakula, Blade, Buffy, Bathory, Lincoln, VanHelsing, Morbius).
- Semantic status text (Success / Warning / Error / Info) uses `SuccessTextBrush` / `WarningTextBrush` / `ErrorTextBrush` / `InfoTextBrush` for `Foreground`, and accent-coloured text uses `AccentTextBrush`. These `*TextBrush` keys are derived per theme by `HeimdallThemeService` on every theme and accent change: the theme colour is kept as it is when it already reaches 4.5:1 on `BackgroundColor`, on `SurfaceAltColor` (the card), on a hovered row (`SelectionColor`) and on a selected row (the accent at 18% over the window), otherwise its lightness moves, hue kept, until it does. `ThemeSurfaceTokenContrastTests` holds that ratio on every shipped theme. The plain `*Brush` keys and `AccentBrush` remain reserved for borders, badge fills, underlines, and icon backgrounds - as text they fall under 4.5:1 on cards (the Drakul error red is 2.91:1 on the card). `SemanticTextForegroundGuardTests` refuses a raw key on a text foreground through each of its four doors: a XAML `Foreground` attribute or setter, a converter bound to a `Foreground`, a view-model key bound to one, and a C# statement that assigns one. Where one key serves a fill and the text drawn on it, `SemanticTextBrushes.TextKeyFor` gives the text its derived key.
- Secondary and tertiary text (`TextSecondaryBrush`, `TextTertiaryBrush`) is the derived `SecondaryTextColor`, held at 4.5:1 on the same four grounds; `TextSecondaryColor` itself stays the theme's colour for the disabled text, the input border and the scroll thumb. Dracula's comment-coloured secondary text was 3.03:1 on its window and 1.94:1 on a card.
- Accent outlines (focus rings, focused inputs, selected items, checked toggles) use `AccentBorderBrush`, derived to 3:1 on the window and on a card from the accent the application paints. ThemeForge applies an accent tint to the accent brushes only, so every accent the bridge derives or tints a surface with (`AccentTextBrush`, `TreeRowSelectedBrush`, `LocalBadgeBrush`) starts from `ActiveAccentColor`, never from the theme's `AccentColor`. The one raw `AccentBrush` outline left is the primary button's, drawn on its own accent fill.
- An input's outline (`InputBorderBrush`) is the derived `InputBorderColor`, held at 3:1 on the window and on a card; on the raw `TextSecondaryColor` the Dracula outline was 1.94:1 on every Settings card. A status outline or glyph (`BorderBrush`, `Fill`, `Stroke`: warning borders, an input in error, danger outlines, status marks) uses an `*IndicatorBrush`, never the raw semantic brush, which was 2.91:1 on a Dracula card; the one exception is an outline drawn on its own fill.
- Secondary and tertiary text is never dimmed with `Opacity` on top of its brush, which is sized to 4.5:1 at full opacity (at 0.85 it was 4.48:1 on Parchment). The JWT parser's part colours are derived from the blue, green and orange to 4.5:1 on the window and on a card (the raw header blue was 4.00:1 on a Drakul card). The RDP toolbar's health dot paints the `*IndicatorBrush` colours, `NeutralIndicatorBrush` at rest (it was `TextDisabledBrush`, 1.85:1).
- The terminal page asks xterm.js for `minimumContrastRatio` 4.5, so every ANSI colour reads on the cell it is drawn on whatever the scheme (Solarized Dark's own palette fails for 9 of 16 colours). Its search bar takes its colours from the active scheme through `TerminalSearchChrome`: text at 4.5:1, borders and the focus outline at 3:1; it was fixed Dracula greys, its no-match status 3.77:1. The loading text and the scrollbar take the same colours: the thumb at 3:1 on its track, the hovered thumb and the loading text at 4.5:1; they were Dracula colours too, near white loading text on the light schemes.
- A primary button's hover fill is `AccentHoverFillBrush`, not `AccentHoverBrush`: `HeimdallThemeService` picks the hover shade where `TextOnAccentBrush` reads on it at 4.5:1 and the pressed shade where it does not (Parchment and Folio, whose lightened hover shade leaves no label colour at 4.5:1). A pressed primary button keeps the accent fill and outlines it with `AccentPressedBrush`, for the same reason on the dark themes.
- A line that marks a region or a component boundary (the sidebar divider, the toolbar, status bar and tool header and footer rules, grid column header separators, section cards) uses `BorderStrongBrush`, derived the same way from `BorderColor` to reach 3:1 on the background and on the card (WCAG 1.4.11); `BorderBrush` stays decorative, a faint outline that no boundary depends on.
- Hints, captions, placeholders, and watermarks use `TextSecondaryBrush`. `TextDisabledBrush` (secondary text at 55 percent, 2.40:1 on the light themes) is reserved for `IsEnabled=False` states and for state glyphs dimmed on purpose; `TextDisabledBrushGuardTests` refuses it on readable text.
- Theme-aware brush converters follow the dual `IValueConverter` + `IMultiValueConverter` pattern with a `ThemeRevision` trigger so a runtime theme swap re-evaluates colors without a rebind.

## Localization

- No user-visible placeholder or default text is hardcoded in XAML.
- Visible demo values are avoided unless they are intentional product presets.
- Watermarks, labels, tooltips, and status messages come from i18n keys.

## Validation Pass

- Run `dotnet build Heimdall.slnx -c Debug`.
- Open the tool in a narrow pane and a normal pane.
- Test first-use empty state, error state, loading state, and success state.
- Test the full flow without using the mouse.
