# Theming

UAM ships eight built-in palettes: six flat themes (Graphite, Porcelain,
Arctic, Midnight, Obsidian and Aurora) and two opt-in **Liquid Glass** themes
(`glass-light`, "Liquid Glass Light", and `glass-dark`, "Liquid Glass Dark").
Users can also create and save their own. Themes change presentation only:
they never touch the database, analysis, profiles or estimates.

## Editing a palette

Open **Settings → Appearance → Custom theme colours**. The editor offers a
colour field for every theme token:

- **Brand** — accent, accent hover, soft accent and text on accent.
- **Background and surfaces** — app background, sidebar/header, card, card
  hover, border, divider and table header.
- **Text** — primary, secondary, muted and **input labels**. The input-label
  token colours the captions beside text boxes, sliders and colour fields, so
  form labels can be made stronger than ordinary muted copy without changing
  every caption.
- **Status** — success, warning and danger.
- **Heatmap colours** (under the advanced expander) — no data, insufficient,
  centred, overshoot and undershoot.

Each field is a `#RRGGBB` text box with a swatch. Typing updates the live
preview beside the editor. Clicking a swatch opens an HSV picker with a
saturation/brightness square, a hue strip and a preview/readout; edits in the
picker write back into the hex box and trigger the same live preview. Invalid
hex values are rejected when saving.

The **Liquid glass surfaces** checkbox sets the theme's material. Built-in
glass themes open with it checked; the six flat themes open with it cleared.
Saving a custom copy keeps the material, so a copy of a glass theme stays
glass and a copy of a flat theme stays flat. When a draft palette has a
low-contrast pair the preview falls back to flat surfaces, so the warning is
never hidden behind a translucent card.

Built-in palettes are read-only. Editing one and pressing **Save and apply**
creates a custom copy. A saved custom palette can be overwritten or deleted;
the picker in the sidebar updates immediately and lists every theme name and
description, including the two glass themes.

## Liquid Glass material

Liquid Glass is a **static material**, not real-time refraction. Avalonia
cannot cheaply reproduce the WebGL backdrop blur from the React demo, and
real window blur is unreliable on Linux/X11, so UAM does not use window-level
acrylic, transparency or any blur pipeline. Instead the glass look comes from
semi-opaque layered surfaces, a crisp rim highlight, a soft ambient shadow,
pill geometry and short damped transitions.

When the active theme has `Material = LiquidGlass` (and solid surfaces is
off), `ThemeService` derives these resources from the active palette tokens,
so any palette works:

- Dark: card surface ≈82% alpha of `Card`, chrome/surface ≈87% alpha of
  `Surface`, rim `#24FFFFFF`, inner highlight `#1AFFFFFF`, shadow
  `0 10 28 0 #55000000`.
- Light: card surface ≈86% alpha of `Card`, rim `#1F000000`, inner highlight
  `#80FFFFFF`, shadow `0 8 24 0 #14000000`.
- Geometry: glass cards 17 px radius (flat cards are 14), glass chips 999 px,
  selected navigation 14 px (flat 10 px), glass inputs and actions 11 px
  (flat 8). The selected navigation row keeps a rounded rectangle instead of
  a full pill so the wide, short row does not look like a lens.
- Backdrop: `GlassBackdropBrush` gives the main content area a calm two-stop
  background based on the theme background and soft accent. It stays
  low-contrast so data stays readable.

The material is applied through explicit style classes, not global
restyling:

- `.glass-card` — alongside `.card` only on selected surfaces: Dashboard KPI
  tiles, Settings cards and the Optimization recommendation panels.
- `.glass-pill` — navigation selection, status chips.
- `.glass-action` — primary action buttons.
- `.glass-chrome` — sidebar and header chrome.

Training History tables and rows, ERROR CHANGE / EXCLUSION columns, Aim
Analysis sector/heatmap grids and speed-band tables, inline validation and
error text, data tables, form text boxes and the Lab canvas stay flat even in
a glass theme. Because the classes are explicit, an untouched card stays flat.
`TextWrapping="Wrap"` and `TextTrimming="CharacterEllipsis"` are unchanged so
long scenario names do not collide with translucent edges.

Motion applies only to interactive glass controls: 150 ms ease-out transitions
on background, border and opacity, and a pressed state via slight darkening
and opacity. Tables and numeric readouts have no transitions.

## Effect switches

The Appearance card has two checkboxes, stored as optional booleans in
`uam.themes.json`:

- **Use solid surfaces** (`solidSurfaces`) — `ThemeService` substitutes the
  flat card, surface, border, shadow and radius resources, so every glass
  class becomes visually identical to a flat card.
- **Reduce motion** (`reducedMotion`) — the transition style file is removed
  from the application styles, so state changes apply immediately.

Both fields default to `false` when missing, and the existing broken-file
fallback still leaves the built-in defaults in place. Choosing a flat theme
such as Graphite or Midnight returns to flat styling in one click even while
the flags stay as set.

## Contrast warnings

The editor checks the draft palette against the WCAG 2 relative-luminance
formula. Pairs below 4.5:1 — primary, secondary, muted and input-label text on
cards, primary text on the background, input labels on the background, text on
the accent, and status text on cards — are listed with their measured ratio.
For a Liquid Glass palette, `ThemeContrast` composites the translucent card
colour over the page background before measuring, so the reported ratio
matches what a user sees. Both built-in glass themes pass the checks. The
warning is advisory: a user may still save an intentionally low-contrast
palette. The check is in `ThemeContrast` and is covered by tests.

## Persistence

The selected theme id, every custom palette and the two effect flags are
stored as JSON in `uam.themes.json` beside the local database:

- Fresh installs: the per-user data folder (`%LOCALAPPDATA%\UAM` on Windows,
  `~/.local/share/UAM` on Linux), unless `UAM_DATA_DIR` is set.
- Existing working-directory installs: the folder that already holds
  `uam.db` (or one of the other local state files) keeps using that folder.

An older palette saved before the input-label token existed is still accepted;
its input labels fall back to the muted-text colour. An older theme file
without the `material` field loads as `Flat`. A missing, broken or unreadable
theme file leaves the built-in defaults in place instead of painting a
half-valid palette.

## Import and export

**Export JSON…** writes the current draft to a portable versioned envelope
(`format: "uam-theme"`, `version: 1`). **Import JSON…** reads such a file,
checks the format, version, name and every colour, then loads it into the
editor as an unsaved copy. The user still has to review and save it, so an
import never repaints the app by itself. Files over 64 KiB or with a malformed
palette are refused with a readable message.

The envelope stays at version 1 for compatibility: `material` is an optional
field (`"flat"` or `"liquidGlass"`). Older exports without it load as `Flat`,
and an export from a glass palette round-trips the material. Copied, saved,
exported and imported themes all preserve the material.

## Implementation notes

- `UamTheme` holds the tokens, `Material` and `IsValid()`; `ThemeCatalog`
  defines the eight built-ins; `ThemePreferences` owns the file and the effect
  flags; `ThemeService` applies the palette, the glass resources and the motion
  style through `DynamicResource` and is the only place that calls
  `ThemePreferences.Save`.
- `GlassPalette` computes the derived glass colours, radii inputs and the
  composited card colour shared by `ThemeService` and `ThemeContrast`.
- `LiquidGlass.axaml` defines the style classes and default resources;
  `GlassMotion.axaml` holds the transitions and can be removed at runtime.
- `ThemeEditor` previews with local brushes so an invalid or half-typed value
  cannot leak into application resources.
- `ThemeTransfer` serializes the versioned file; `ColorPickerControl` is a
  local control with no third-party colour-picker dependency.
