# Perifericious design: "Neon arcade"

Dark violet surfaces, one hot pink -> cyan gradient, soft rounded shapes, bold titles. The look should feel playful and still be calm to use every day.
This file is the spec for every page. The tokens live in `src\UiTheme.cs`. The helpers live in `src\UiKit.cs` (`K.*`, `UiPage`). The window shell lives in `src\UiMainWindow.cs`.

Rules that always apply:
- **C# 5 only.**
- **Software rendering.** Keep effects cheap: no blur, nothing that animates on its own, and glow only where this file allows it.
- **Colours come from resource keys**, set with `SetResourceReference` or `K.T(..., "Key")`. Never write a hex colour in a page. The theme switches live between dark and light.

## 1. Colour tokens

Every key exists in both themes. Solid keys are `SolidColorBrush`, so `UiTheme.Get(key)` returns their `Color`.

| Key | Dark | Light | Use |
|---|---|---|---|
| `Bg` | `#0E0B1A` | `#F6F3FF` | window / page background |
| `Rail` | `#0A0814` | `#EFEAFD` | nav rail and title bar (shell only) |
| `Card` | `#171230` | `#FFFFFF` | cards |
| `Raised` | `#211A42` | `#FFFFFF` | popups, drop-downs, menus, tooltips, dialog |
| `Control` | `#1F193E` | `#FAF8FF` | inputs, secondary buttons, unselected chips |
| `Hover` | `#C8B4FF` @ 10 % | `#5B3DD6` @ 6 % | hover overlay (over anything) |
| `Press` | `#C8B4FF` @ 6 % | `#5B3DD6` @ 11 % | pressed overlay |
| `NavSel` | `#2A1F55` | `#E4DBFF` | selected nav entry / selected list item |
| `Stroke` | `#2A2150` | `#E3DCFA` | card border, dividers |
| `StrokeStrong` | `#3D3273` | `#CBC0F0` | input and button borders, popup border |
| `Text` | `#F4F0FF` | `#1B1430` | main text |
| `TextDim` | `#B9B0D9` | `#574D79` | secondary text, descriptions, values |
| `TextFaint` | `#9088B5` | `#6C6390` | hints, notes, captions (>= 4.5:1 on Card and Bg) |
| `TextDecor` | `#6A6192` | `#9F97BF` | decoration only, never information |
| `Track` | `#2B2350` | `#E6E0F8` | slider / progress track |
| `ThumbFill` | `#FFFFFF` | `#FFFFFF` | slider thumb centre |
| `ScrollThumb` | `#C8B4FF` @ 31 % | `#5B3DD6` @ 33 % | scroll bar thumb |
| `Focus` | `#2BD2FF` | `#08769F` | keyboard focus ring (cyan) |
| `Accent` | `#FF3CAC` | `#C7137D` | solid accent; also safe as **text** (5.5:1) |
| `AccentText` | `#1A0526` | `#FFFFFF` | text/icon on a solid `Accent` fill |
| `AccentSoft` | `#FF3CAC` @ 18 % | `#FF3CAC` @ 12 % | tinted background behind `Accent` text |
| `Accent2` | `#2BD2FF` | `#08769F` | cyan, text-safe; second highlight (sparingly) |
| `Violet` | `#9C85FF` | `#5B3FD9` | third pop colour, text-safe; sparingly |
| `OnGradient` | `#14061F` | `#14061F` | text/icon on any gradient fill (>= 5.9:1 everywhere) |
| `GradHover` / `GradPress` | white @ 15 % / black @ 12 % | same | overlays on gradient fills |
| `Good` / `GoodSoft` | `#3EE0A0` / 15 % | `#0B7A53` / `#12B07A` @ 12 % | connected, verified, healthy |
| `Warn` / `WarnSoft` | `#FFC24B` / 15 % | `#985600` / `#F0A500` @ 15 % | asleep, low battery, caution |
| `Bad` / `BadSoft` | `#FF6B5E` / 16 % | `#CC2E3E` / `#E03040` @ 11 % | errors, very low battery, destructive |
| `Neutral` / `NeutralSoft` | `#958DBA` / lilac 12 % | `#6C6390` / violet 8 % | unknown, off, untested |
| `Backdrop` | `#05030E` @ 69 % | `#1B1430` @ 45 % | behind the confirm dialog |
| `MarkBg` | `#1E1542` | `#1E1542` | the logo tile (dark in both themes) |

Status colours are always a pair: the strong colour for text, icon or dot, and the `...Soft` colour as the background behind it (`K.Pill(glyph, text, "Good", "GoodSoft")`).
Bad is coral, not pink, so it never looks like the accent.

### Gradients (LinearGradientBrush keys)

| Key | Stops | Use |
|---|---|---|
| `AccentGradient` | `#FF3CAC` -> `#A07CFF` (0.5) -> `#2BD2FF`, left to right | primary buttons, selected chips, switch on, slider fill, progress, meters, badges |
| `AccentGradientV` | same, top to bottom | nav selection bar, vertical fills, combo item marker |
| `AccentGradientD` | same, top-left to bottom-right | round things: slider thumb ring, swatch ring, radio dot, check box, logo |
| `AccentLine` | dark: same as `AccentGradient`; light: `#E0187F` -> `#0F9BD0` | thin strokes on a card (EQ curve, sparkline) |
| `AccentArea` | pink @ 28 % -> cyan @ 28 % (light 19 %) | soft fill under a curve |
| `WordmarkGradient` | dark: pink -> `#A86CFF` -> cyan; light: `#E0187F` -> `#7B4DFF` -> `#0F9BD0` | the wordmark, big gradient numbers |
| `PageWash` | faint pink/violet from the top right | shell background only |

In code: `UiTheme.Pink`, `UiTheme.Cyan`, `UiTheme.VioletPop` (`#7B5CFF`), `UiTheme.GradMid`, `UiTheme.Gradient(x0, y0, x1, y1)` for a new frozen brush, and `UiTheme.Brush(key)` for any themed brush.
Custom-drawn controls repaint on `UiTheme.Changed`.

### Glow (frozen DropShadowEffect keys)

- `GlowFx` (pink, blur 16, dark 60 % / light 40 %): a **hovered or keyboard-focused primary button**. The template already does this.
- `GlowSoftFx` (pink, blur 8): **small active marks**: the selected nav bar, a hovered or dragged slider thumb, a hovered switch that is on.
- From code: `K.Glow(fe)` / `K.GlowSoft(fe)` / `K.NoGlow(fe)`.
- **Never** put a glow on a card, on text, on a whole row, on more than one thing per card, or on anything that is always shown. Put it on the fill element, never on the element that holds the text, so the text stays crisp.

## 2. Shape, spacing, type

- **Radii:** `K.RCard` = 16 for cards, `K.RInput` = 10 for combo boxes (text boxes use 8), `K.RSmall` = 8 for list rows, menu items and small tiles. `K.RPill` = 16 for buttons, chips, switches, tags and pills: it draws a full pill at the 32 px control height. The dialog uses 20. Empty-state tiles use 12 (small) or 24 (big).
- **Spacing scale:** `K.S1`..`K.S8` = 4 / 8 / 12 / 16 / 24 / 32. Use nothing else.
  - Card padding is 24 x 20.
  - The gap between cards is 12.
  - The gap between rows is 8 (4 + 4).
  - Card header to the first row is 16.
  - The page side margin is 32.
- **Hit targets:** every control is at least 32 tall (`MinHeight = 32`). Switches have a 32 tall hit area. Swatches are 32 x 32.
- **Narrow window** (below `K.CompactWidth` = 900): `K.SetCompact` makes the page title 22 (resource `TitleFs`), the label column 112 instead of 176, and chips tighter (resources `ChipPad`, `ChipMinW`, `ChipGap`). Do not give numeric chips their own `MinWidth`, so they follow it.
- **Type:** Segoe UI Variable Text, or Segoe UI where that is missing. Titles use `UiTheme.DisplayFont` (Segoe UI Variable Display).
  - `K.FsTitle` = 28, Bold, display face: the page title. `UiPage` already does this.
  - `K.FsHero` = 32, Bold, display face: big numbers (DPI, battery, a level).
  - Dialog and empty-state titles: 20, Bold.
  - `K.FsCard` = 15, SemiBold: card titles.
  - `K.FsBody` = 13: body text and row labels.
  - `K.FsSmall` = 12: descriptions, hints, values.
  - `K.FsCaption` = 11, SemiBold, UPPER CASE: section labels (`K.Caption`).
- **Model names** go through `K.DisplayName(name)`: "VOID WIRELESS v2" becomes "Void Wireless v2", also inside brackets ("Headset Earphone (CORSAIR VOID ...)"), and a shouted "V2" in an all-caps name becomes "v2". `K.ShortName` already calls it. Do this for every device name you show (Updates and Supported lists included).

## 3. Kit helpers: what to use for what

| Need | Use |
|---|---|
| Card | `K.Card(child)`: Card fill, 1 px `Stroke`, radius 16 |
| Card title row | `K.CardHeader(title, desc, right)`. For the one hero card of a page you may use `K.CardHeaderAccent(...)`, which adds a small gradient tick. |
| Settings row | `K.Row(label, hint, control)`, `K.SliderRow(slider, K.ValueText(w))`, `K.Note(text, indent)`, `K.Status(...)` |
| Section label | `K.Caption("Corsair")` |
| Divider | `K.Divider()` |
| Primary action | `K.Primary(text, click)` = `K.Btn(text, "AccentBtn", click)`: gradient pill, dark ink, glows on hover |
| Secondary action | `K.Btn(text, null, click)` / `K.IconBtn(glyph, text, null, click)`: quiet pill |
| Tertiary / link | style `"GhostBtn"`, or `K.GlyphBtn(glyph, tip, click)` for icon-only row actions |
| Destructive | `K.Danger(text, click)` (style `"DangerBtn"`), always behind `UiMainWindow.Ask(...)` |
| One of a few choices | `K.Chip(text, group, tag)`: segmented pills, the chosen one is gradient |
| On / off | `K.Switch()` |
| Plain check box / radio | `new CheckBox { Content = "..." }`, `new RadioButton { Content = "..." }` (implicit styles) |
| Colour choice | `K.Swatch(color, group, tip)` + `K.HexBox(out box)` |
| Number in a range | `new Slider { ... }` (implicit style) + `SliderCommit`; vertical: style `"VSlider"` |
| Drop-down | `K.Combo(maxWidth)` + `K.ComboItem(text, tag, tip)`; long names (Windows audio devices): `K.ComboItemTrimmed(K.DisplayName(name), tag, fullName)` ends in "..." |
| Live level | `K.Meter()` (gradient) or `K.Meter("Good")` |
| Progress | `new ProgressBar()` (implicit style: 6 px gradient) |
| Status chip | `K.Pill(glyph, text, "Good", "GoodSoft")`, `UiPage.BatteryPill(...)` |
| Calm tag next to a title | `K.Tag("Demo", "Accent", "AccentSoft", tip)`, `K.Tag("Untested model", "TextDim", "NeutralSoft", tip)` |
| List of things (apps, models, updates) | `K.ListRow(content)`: hover tint, radius 10, padding 12 x 8, at least 40 tall. Mark the selected one with `Background = NavSel`. |
| Empty card | `UiPage.EmptyState(glyph, title, text)` (accent tile) |
| Empty page / not connected | `UiPage.StateBlock(glyph, brush, ...)` (big tile, 20 px bold title) |
| Big number | `K.Display("1600", K.FsHero)`, or `K.GradientText("1600", K.FsHero, FontWeights.Bold, "WordmarkGradient")` for one hero number per page |
| Accent bar | `K.GradientBar(width, height)` |
| Logo | `K.Mark(size)`, `K.Wordmark("PERIFERICIOUS", size, spacing)` (shell only) |
| Messages | `page.ShowMessage(text, error)` / `ShowError(text)`: inline bar under the header, never a modal |
| Persistent caution notice (page) | A `WarnSoft` bar, radius 12, at the top of the page body: `Warn` glyph, `Text` body copy, close with `K.GlyphBtn(G.Close, tip, click)`. Example: the vendor app notice in `UiDevicePage.VendorNotice` ("iCUE is running..."). No tooltip on the body text. |
| Inline hint under a row | `TextFaint` 12 px sentence + a `GhostBtn` link (glyph `G.ChevronRight` after the text), each in a line at least 32 tall so it wraps evenly. A status line that warns uses a small `Warn` glyph + `Text`. Example: `AudioCard.Hints`. |
| "Here it is" pointer | After a link jumps to a row: `page.ScrollIntoView(card.Root)`, then a 2 px `Accent` border (no fill) on a frame around the row for 1.5 s (one `DispatcherTimer`), and focus its control. Never a fill: it must not look selected or on. Example: `PcAudioCard.Reveal`. |
| Confirm | `UiMainWindow.Ask(title, body, okText, onOk)` |

Style keys you may set directly: `Btn`, `AccentBtn`, `GhostBtn`, `DangerBtn`, `Chip`, `Swatch`, `Switch`, `Nav` (shell), `VSlider`, `ListRow`, `ComboItem`, `FocusRing`, `FocusRingBox`, `FocusRingRound`, `FocusRingInset`.

## 4. Do and don't

**Primary vs secondary**
- At most **one** gradient (primary) button per card, and usually one per page. It is the action that writes or applies something ("Apply to profile 1", "Connect").
- Everything else is a secondary pill. Opening, showing, checking, retrying and folders are secondary.
- Links and "Show" toggles are `GhostBtn`.
- Put the primary action in the card header's right slot or at the end of the card, aligned right.
- Never two gradient buttons side by side.

**Laying out a card**
1. Use `K.CardHeader(title, desc, right)`. The right slot holds a switch, a pill or the primary button. In a card narrower than 560 a button (or a row of buttons) moves under the description by itself.
2. Add rows with `K.Row(...)`. Labels sit in the label column (`K.LabelColumn()`, which follows compact mode).
3. Put a `K.Divider()` only between groups of rows, never after the last one.
4. A `K.Note(...)` goes under the row it explains (indented), or at the end of the card.
5. Values sit at the right edge (`K.ValueText`).

**Gradient use**
- Use the gradient only for state and action: selected, on, filled, primary.
- Never use it on body text, card borders, whole backgrounds or icons in lists.
- A gradient number is allowed once per page (the hero value).
- On a gradient fill the text is always `OnGradient`. On a solid `Accent` fill it is `AccentText`.

**Status colours**
- Good = connected, verified, healthy. Warn = asleep, low battery (<= 30 %), caution. Bad = error, <= 15 % battery, destructive. Neutral = unknown, off, untested.
- Use a dot or a pill (`Strong` text on `Soft` fill). Never colour a whole card.
- Do not use pink or cyan for status: they mean "selected / brand".

**Empty and waiting states**
- Inside a card, use `UiPage.EmptyState`: one bold line and one helpful line that says what to do.
- For a whole page (not connected, no devices), use `UiPage.StateBlock` with `"Accent"` (or `"TextFaint"` for neutral). Give it one action button below it, primary only if it is the obvious next step.
- "Connecting..." / "Looking for devices..." needs no spinner.

**Text**
- Keep it plain, short and friendly. No jargon, no exclamation marks, US spelling.
- Sentence case everywhere except `K.Caption` labels.

**Accessibility**
- Text is >= 4.5:1. Every token above was picked for that on `Card` and `Bg`. `TextDecor` is decoration only.
- Every interactive element shows the cyan `Focus` ring with the keyboard and is at least 32 tall. Set `AutomationProperties.Name` on icon-only buttons. `K.GlyphBtn` and `K.IconBtn` do this for you.

**Performance**
- Glow only through the triggers in the styles, or one `K.Glow` on an element the user is acting on.
- No `BlurEffect`, no `VisualBrush`, no running storyboards. A short one-off fade (<= 150 ms) is fine.
- Freeze any brush or geometry you build in code.

## 5. Window shell (UiMainWindow)

- The rail is 224 wide, or 200 below 900 DIP window width (`K.CompactWidth`).
- The rail has a `Rail` background. The top holds the mark and the gradient wordmark, which shrinks to fit the compact rail. The version is in the brand tooltip.
- Nav groups are Devices / Audio / System, with `K.Caption` labels.
  - Entries are 38 tall.
  - The selected entry gets the `NavSel` pill, a glowing vertical gradient bar, an `Accent` icon and a SemiBold label.
  - Feature labels never wrap. Device labels wrap to two lines at most.
  - An empty battery column takes no room.
- The page area is `Bg`, with a faint `PageWash` in the top right.
- The page header is the `UiPage` title (28 Bold display face) plus tags, a `TextDim` subtitle and a chip row, with pills or buttons on the right.
- The confirm dialog is a `Raised` card with radius 20 over `Backdrop`, with Cancel (secondary) and OK (primary).
