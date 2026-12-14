# Theming

UAM ships six built-in palettes (Graphite, Porcelain, Arctic, Midnight,
Obsidian and Aurora) and lets a user create and save their own. Themes change
presentation only: they never touch the database, analysis, profiles or
estimates.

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

Built-in palettes are read-only. Editing one and pressing **Save and apply**
creates a custom copy. A saved custom palette can be overwritten or deleted;
the tile picker in the sidebar updates immediately.

## Contrast warnings

The editor checks the draft palette against the WCAG 2 relative-luminance
formula. Pairs below 4.5:1 — primary, secondary, muted and input-label text on
cards, primary text on the background, input labels on the background, text on
the accent, and status text on cards — are listed with their measured ratio.
The warning is advisory: a user may still save an intentionally low-contrast
palette. The check is in `ThemeContrast` and is covered by tests.

## Persistence

The selected theme id and every custom palette are stored as JSON in
`uam.themes.json` beside the local database:

- Fresh installs: the per-user data folder (`%LOCALAPPDATA%\UAM` on Windows,
  `~/.local/share/UAM` on Linux), unless `UAM_DATA_DIR` is set.
- Existing working-directory installs: the folder that already holds
  `uam.db` (or one of the other local state files) keeps using that folder.

An older palette saved before the input-label token existed is still accepted;
its input labels fall back to the muted-text colour. A missing, broken or
unreadable theme file leaves the built-in defaults in place instead of
painting a half-valid palette.

## Import and export

**Export JSON…** writes the current draft to a portable versioned envelope
(`format: "uam-theme"`, `version: 1`). **Import JSON…** reads such a file,
checks the format, version, name and every colour, then loads it into the
editor as an unsaved copy. The user still has to review and save it, so an
import never repaints the app by itself. Files over 64 KiB or with a malformed
palette are refused with a readable message.

## Implementation notes

- `UamTheme` holds the tokens and `IsValid()`; `ThemeCatalog` defines the
  built-ins; `ThemePreferences` owns the file; `ThemeService` applies the
  palette through `DynamicResource` brushes and is the only place that calls
  `ThemePreferences.Save`.
- `ThemeEditor` previews with local brushes so an invalid or half-typed value
  cannot leak into application resources.
- `ThemeTransfer` serializes the versioned file; `ColorPickerControl` is a
  local control with no third-party colour-picker dependency.
