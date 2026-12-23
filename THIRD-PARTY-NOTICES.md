# Third-party notices

UAM relies on the packages locked in the `packages.lock.json` files and on the
third-party assets listed below.

## Infinity-Gen-Icons

The sidebar and action icons are selected from the **Infinity-Gen-Icons** pack
by leoerdman, pinned at commit
`d3ec6386a57197d50503a88d19838c4cb1a0e460`
(`https://github.com/leoerdman/Infinity-Gen-Icons`).

Licence: **MIT License** — Copyright (c) 2026 Infinity Gen. The full licence
text is kept at `licenses/Infinity-Gen-Icons/LICENSE`.

The selected icons are stored as Avalonia geometry resources in
`src/UAM.Desktop/Theming/Icons.axaml`. They were normalized from the pack's
two-tone SVGs to single-colour outline geometry by
`tools/infinity-gen-icons/generate_icons.py`; the source SVGs for the subset
are kept in `tools/infinity-gen-icons/svg/` and are not compiled into the
application.
