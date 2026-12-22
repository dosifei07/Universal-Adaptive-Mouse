# UAM future plans

A ranked list of follow-up ideas for UAM. Ranked by value, highest first.
Nothing here is implemented unless the item says so. No item has a start date.

1. **Finish the v0.4 study and its open decisions.**
   Close the open items in protocol section 18. Then freeze the protocol, run
   the pilot, register, and collect data.
   *Why:* the main aim claim is still untested. No UI text can honestly say
   that gains improve aim until this study runs.

2. **Add signing and a simple update check.**
   Start with a free step: publish a GPG signature for the `.deb` and a small
   version manifest on GitHub Releases. Then add an opt-in update check and a
   Windows signing certificate.
   *Why:* both files are unsigned, and Windows shows a SmartScreen warning.
   Users also have no way to learn that a new version exists. The project
   rules forbid network code, so the update check needs a clear, documented
   exception.

3. **Add automatic game detection.**
   Map the foreground process name to a game id. Show the guess and let the
   user fix it. Ask for confirmation on the first session.
   *Why:* users must type a game id today. A wrong id puts data under the
   wrong game. The Windows hook and some Linux compositors already report the
   front process.

4. **Ship a real passive monitoring source.**
   Add a read-only adapter for Windows and Linux that never blocks or changes
   input.
   *Why:* the input layer has a passive mode, but no platform source ships.
   Today that mode records only what a test adapter supplies. A passive source
   lets users collect clean data with no transformation risk.

5. **Add a generic CSV or table import with column mapping.**
   Let the user map columns to the canonical fields and show a preview before
   import.
   *Why:* the engine is provider-neutral, but intake is limited to UAM Lab and
   gated Aimlabs files. Many aim trainers export simple tables. This widens
   the usable data without a third-party service.

6. **Package the CLI in the releases.**
   Include the CLI in the `.deb` and in a small Windows archive.
   *Why:* the README documents a full CLI pipeline, but users must build it
   from source. Packaging makes existing features usable for normal users.

7. **Calibrate speed bands per player.**
   Fit the three speed bands from the player's own sessions. Fall back to the
   defaults with a visible note when there is too little data.
   *Why:* speed bands are global defaults now, so one speed range may fit
   poorly for many players. This directly improves model correctness.

8. **Add automatic local backups with a clear retention limit.**
   Keep a small set of dated copies beside the database. Make the limit
   explicit and let the user turn it off.
   *Why:* UAM writes an upgrade copy only when the version changes. Routine
   work and bad restores have no recovery point. The project promises never to
   delete user files without consent, so the limit must be visible and
   optional.

9. **Expand headless UI tests to the new pages.**
   Cover Input, Game Feedback and Data & Backup. Include the Experimental Mode
   off state, the transformation card state changes and the restore
   confirmation.
   *Why:* these pages came from the v1.2.8 split. The released self-test failed
   on the Input page before a last-minute fix. Headless tests would catch that
   class of bug before a tag.

10. **Improve keyboard access on the reorganized shell.**
    Add shortcuts for sidebar sections and full keyboard order for the new
    pages. Check screen reader names.
    *Why:* the sidebar now has sections and 13 pages. Keyboard users have more
    ground to cover. This is cheap and fits the existing accessibility fixes.

Lower-value ideas: a macOS package and adapter (large effort, low user count),
assistant voice controls (small gain).

Done after v1.2.8: a full-screen transparent click-through crosshair overlay,
available from the Crosshair page on Windows and X11 Linux.
