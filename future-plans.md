# UAM future plans

A ranked list of follow-up ideas for UAM. Ranked by value, highest first.
Nothing here is implemented unless the item says so. No item has a start date.

1. **Run the registered v0.4 study and analyse it.**
   The protocol is registered at revision 4 (`v0.4-registered`): section 18
   decisions are fixed, the registration marker is committed, and the pilot
   and capture checks are recorded in `docs/research/v0.4-run-log.md`. Collect
   the calibration and experimental sessions for participant 1 before the
   2027-03-31 end date, then run the frozen analysis. Any protocol change now
   goes through the section 16 amendment log, not an edit in place.
   *Why:* the design is fixed, but the registered sessions still need to be
   collected and analysed, so the main aim claim is still untested. No UI text
   can honestly say that gains improve aim until this study runs.

2. **Finish release signing and the update story.**
   The Settings page already has **Check for updates**, which opens the GitHub
   releases page in the browser, and the release workflow signs
   `SHA256SUMS.txt` when `RELEASE_GPG_PRIVATE_KEY` is configured. Still
   missing: configure that secret (if not already set) and publish the
   signature and public key, decide on an opt-in in-app version check (which
   needs a documented network exception, since the project rules forbid
   network code), and sign the Windows `.exe` so SmartScreen stops warning.
   *Why:* both binaries remain unsigned and Windows shows a SmartScreen
   warning. The browser link lets users look for updates but does not tell
   them their installed version is old.

3. **Add automatic game detection.**
   Map the foreground application to a game id. Show the guess and let the
   user fix it. Ask for confirmation on the first session.
   *Why:* users still type a game id by hand. A wrong id puts data under the
   wrong game. `DesktopForegroundApplicationDetector` already reports the
   foreground process or app id on Windows and Linux for the transformation
   boundary picker, so the lookup can reuse it.
   *Done:* The Game Feedback page detects the foreground application, shows
   the guess, lets the user correct it, and asks for confirmation on the first
   saved calibration.

4. **Ship a real passive monitoring source.**
   Add a read-only adapter for Windows and Linux that never blocks or changes
   input.
   *Why:* the input layer has a passive mode, but no platform source ships.
   Today that mode records only what a test adapter supplies. A passive source
   lets users collect clean data with no transformation risk.
   *Done:* Read-only sources ship for Windows and Linux. The Input page starts
   and stops passive monitoring and shows aggregate telemetry.

5. **Add a generic CSV or table import with column mapping.**
   Let the user map columns to the canonical fields and show a preview before
   import.
   *Why:* the engine is provider-neutral, but intake is limited to UAM Lab
   documents and gated Aimlabs files. Many aim trainers export simple tables.
   This widens the usable data without a third-party service.
   *Done:* The Integrations page imports CSV, semicolon or tab tables with
   column mapping, a preview and the normal validation path.

6. **Package the CLI in the releases.**
   Include the CLI in the `.deb` and in a small Windows archive.
   *Why:* the README documents a full CLI pipeline, but
   `scripts/package.sh` publishes only the desktop app, so users must build
   the CLI from source. Packaging makes existing features usable for normal
   users.
   *Done:* The `.deb` includes `uam-cli`, the release workflow adds a Windows
   CLI zip, and `scripts/package.sh` stages the CLI in both packages.

7. **Calibrate speed bands per player.**
   Fit the three speed bands from the player's own sessions. Fall back to the
   defaults with a visible note when there is too little data.
   *Why:* `PerformanceAnalyzer` still splits speeds with global defaults
   (`SlowSpeedUpperBound` 300 px/s, `FastSpeedLowerBound` 900 px/s), so one
   speed range may fit poorly for many players. This directly improves model
   correctness.
   *Done:* `SpeedBandCalibration` fits the bounds from the player's own
   sessions, falls back to the defaults, and shows a note when data is short.

8. **Add automatic local backups with a clear retention limit.**
   Keep a small set of dated copies beside the database. Make the limit
   explicit and let the user turn it off.
   *Why:* UAM writes a backup only on manual request and one upgrade copy
   when the version changes. Routine work and bad restores have no recovery
   point. The project promises never to delete user files without consent, so
   the limit must be visible and optional.
   *Done:* One dated automatic backup is written at the first start of each
   day. The default keeps five, the limit is adjustable, and turning it off
   stops new copies and cleanup. Manual, upgrade and restore copies are never
   pruned.

9. **Finish headless UI coverage of the reorganized pages.**
   `PageReorganizationTests` now renders Input, Game Feedback, Data & Backup
   and Settings and checks the Experimental Mode off state. Still missing are
   headless checks for the transformation card's state changes (currently
   view-model tests only), the restore confirmation flow, and the failure
   states of the new pages.
   *Why:* the released self-test failed on the Input page before a last-minute
   fix. The rendering checks are a good start, but they do not exercise state
   transitions.
   *Done:* Headless tests cover transformation card state changes, the restore
   confirmation and failure states.

10. **Improve keyboard access on the reorganized shell.**
    Add shortcuts for sidebar sections and check full keyboard order and
    screen-reader names on the new pages. Only Ctrl+R and Escape are global
    shortcuts today, and `AccessibilityHeadlessTests` does not yet cover
    Input, Game Feedback, Crosshair or Assistant.
    *Why:* the sidebar now has sections and 13 pages. Keyboard users have more
    ground to cover. This is cheap and fits the existing accessibility fixes.
    *Done:* Sidebar shortcuts, keyboard-order checks and screen-reader names
    were added for the shell and reorganized pages.

11. **Smoke-test the new platform paths on real desktops.**
    Check the crosshair overlay's click-through, visibility and quit cleanup
    on Windows and X11, and Windows assistant voice playback, stop and
    cancellation. Automated tests cover the view models with a fake overlay,
    and the Linux CI host cannot exercise the Windows style or `PlaySound`
    calls or a real X11 SHAPE error.
    *Why:* a silent failure in either native path could leave a full-screen
    window blocking clicks or audio that does not stop. Run this on a packaged
    build for each OS before shipping the next release.

12. **Extend the crosshair overlay.** **Partly done.**
    Add follow-cursor mode, let the user choose a monitor, and consider a
    native Wayland path.
    *Why:* the delivered overlay is centred on the primary screen only and
    needs Windows or X11. Multi-monitor users only see it on the primary
    screen, and Wayland-native sessions are refused. Follow-cursor was part of
    the earlier deferred design; Wayland support is compositor-specific and a
    larger effort.
    *Done:* Follow-cursor mode and monitor selection ship for Windows and X11
    Linux. Native Wayland without X11 is still refused.

13. **Evaluate the Infinity-Gen-Icons pack for UI icons.**
    [Infinity-Gen-Icons](https://github.com/leoerdman/Infinity-Gen-Icons) is a
    set of 265 white-on-transparent icons in SVG and PNG8, including 86 UI
    icons, released under the MIT licence. It could replace or supplement the
    current sidebar and page icons.
    *Why:* a consistent, licence-clear icon set can make navigation easier to
    scan. Re-check contrast in every theme before adopting it, and keep the
    pack's licence notice if the icons themselves are redistributed.
    *Done:* A 23-icon subset (13 sidebar icons and 10 action icons) is stored
    as Avalonia geometry resources generated offline from the pinned pack
    (commit `d3ec6386`). `AppIcon` tints them from the active theme, the
    licence and `THIRD-PARTY-NOTICES.md` ship with the package, and all
    navigation labels stay visible beside the icons.

Lower-value ideas: a macOS package and adapter (large effort, low user count),
assistant voice controls such as volume or voice selection (small gain).

Completed in v1.2.9: automatic
game detection, read-only passive monitoring sources, CSV/table import with
column mapping and preview, CLI packaging in the releases, per-player speed
bands, automatic local backups with a visible retention limit, headless page
transition coverage, sidebar keyboard shortcuts and accessibility checks,
plus the crosshair overlay with monitor choice and follow-cursor mode on
Windows and X11 Linux (off by default, click-through failure reporting,
cleanup on quit, PNG export unchanged).

Still open: the registered v0.4 study (item 1), release signing and the update
story (item 2), real-desktop smoke tests on Windows and X11 (item 11), and a
native Wayland overlay path (the rest of item 12).
