# Changelog

## Unreleased

- Reuse stable part-module metadata while sampling engine, TVC, resource, temperature and flight-menu state at their existing rates. Structure broadcasts share one UTF-8 payload across devices.
- Update heat colors in place on the vessel diagram and refresh only the visible RCS rows on nozzle-effect updates. Other pages receive fresh crew and telemetry without repainting the hidden vessel inspector.
- The health endpoint now reports the time spent collecting the part snapshot and the complete regular telemetry cycle.

## 0.1.3 · 2026-11-16

This package includes the changes developed since 0.1.1, including the 0.1.2 development builds.

- Open a sidebar page directly, bookmark it, or refresh it in place. Browser Back and Forward restore the selected page.
- When kOS is installed, open the read-only kOS terminal to see the active vessel's processor screens. Switch processors to follow printed output, in-place updates and screen clears.
- On the Vessel page, inspect individual engines, RCS jets, RealFuels ignition and propellant status, stock and KIU TVC controls, and flight-available solar-panel actions.
- The console adds four palettes, revised touch controls and a planetary ground-track map. Details follow below.

### Frontend

- Added selected-part solar-panel Extend/Retract actions, including Mengzhou's stock `ModuleDeployableSolarPanel`. Actions follow the native flight menu's availability and invoke only the selected module; non-retractable, moving, damaged or stale actions are not forced.
- Added per-nozzle RCS plumes in the existing vessel view, including simultaneous nozzles on the same part and on separate parts. Physics-step samples feed a separate, up-to-20 Hz visual stream; mesh images keep their low-frequency refresh. Selected RCS modules show actual thrust and firing-nozzle counts. No fixed RCS close-up view is added.
- Fixed engine clicks lost during part-panel refreshes by retaining unchanged controls and protecting pointer gestures. Engine activation now checks restart/shielding restrictions and verifies that the engine accepted the requested state. Removed the separate activated/idle badge.
- Added optional RealFuels remaining-ignition and native propellant-status readouts. Unlimited ignition settings are respected, and RF rich-text tags are removed safely.
- Added live per-engine specific impulse and immediate 0–100% TVC-limit sliders. KIU's `ModuleUnifiedGimbalController` is the authoritative target for shared limit/lock edits; native Gimbals remain separate on non-KIU parts. Focused slider drafts survive telemetry while engine readings remain live. KIU integration is optional and does not modify KIU.dll.
- Added per-engine actual thrust, engine throttle, operating state and native engine reports. Engine list rows update in place and no longer show an unlabeled temperature percentage in place of engine status; activation-only telemetry from older DLLs is explicitly marked as incomplete.
- Added low-frequency nozzle-aligned thrust plumes using all `ModuleEngines` subclasses, including RealFuels engines missed by Vessel Viewer 0.8.9's stock-name lookup. Actual output drives plume visibility; activation with zero thrust does not produce a plume.
- Reworked the console layout across flight, telemetry, vessel, planning, guidance and map pages, with a labeled desktop navigation rail and a keyboard-accessible mobile navigation drawer.
- Reduced duplicate headings and secondary labels, increased small-text legibility, and unified form controls, telemetry readouts and chart layouts across phone, tablet and wide displays.
- Added four switchable palettes: Orbital, Graphite, Tidal and Daylight. Appearance is saved per browser; the shared server-language setting is unchanged. SVG charts and recorder series adapt to the palette, while terrain overlays retain legible colors over the basemap.
- Fixed the flight-page dynamic-pressure indicator to follow the active MechJeb limit instead of a fixed decorative percentage, and made combined flight-envelope limit names independently localizable.
- Reorganized Flight into a fixed navball/core-flight layout, compact orbital readouts and a current-task shortcut. Full telemetry remains on Flight Panel. SAS, throttle ownership and web-control release remain visible on phones and other pages.
- Separated target candidates from current-target telemetry, moved autopilot start/abort controls above configuration, moved part search ahead of inspection details, and labeled recorder pause as display-only. Node charts explicitly describe existing nodes, not an unsent planning form.
- Fixed envelope readback to protect only edited/focused fields. Envelope and Trajectories settings send field-level patches; display switches cannot submit unfinished computation edits. Drafts survive failures and older acknowledgements, with explicit apply/discard and confirmation state.
- Added per-stream freshness indicators and unavailable-vessel states instead of zero-valued flight data. Cross-vessel late telemetry is rejected; fast-telemetry loss releases continuous web input without automatically resuming it on reconnect.
- Fixed node-execution status and made abort commands immediate; remove-all-nodes retains its separate confirmation.
- Live-tested the browser abort action on a lunar-orbit vessel while MechJeb was waiting for a future node: execution stopped, the node time and delta-v were retained, throttle stayed at zero, and manual web throttle became available again. This check did not exercise aborting an active burn.
- Cleared stale MJ throttle locks and system/action-group states when the active vessel disappears or changes. Controls wait for valid vessel telemetry, then re-enable from fresh state instead of presenting the previous vessel's switches.
- Fixed continuous-control throttle ownership on both sides of the connection. Attitude-only packets and their release/expiry do not modify game throttle; the first packet is retained when binding a vessel. Explicit web throttle commands update KSP's native throttle setting: releasing, timing out or disconnecting retains the last value instead of cutting thrust or reverting to the pre-web value. The throttle gesture stops resending when released, allowing later native or other-device inputs. MJ thrust control remains authoritative and old web values are not replayed by a callback. Updated web controls require both `control.independentThrottle` and `control.persistentThrottle`.
- Live checks on an engine-free launchpad test capsule verified attitude-only throttle preservation and per-field MJ setting synchronization, but exposed the earlier temporary-throttle implementation's reversion to the native value. The corrected persistent-throttle implementation has separate production-method regression tests modeling native input independently of frame output. After deployment and restart, live checks confirmed retention of 12% after release and 18% after disconnect/expiry. A real browser slider release also allowed a later second-client 20% setting to remain unchanged for 25 seconds (574 frames); the original throttle was explicitly restored. These are engine-free ground checks, not a live validation of active-MJ throttle locking or airborne control. No package or release has been published.

### Connection lifecycle

- Fixed the realtime WebSocket close response being cancelled before transmission. The sender now finishes the close frame before shutdown, with a bounded drain timeout, validated status/reason payloads, and no telemetry after Close.
- Added close/ping handling to the vessel-image channel, including cleanup when no image updates are available. Images remain latest-only; the channel does not accept game commands. Failed writes unblock the receiver, and server shutdown interrupts idle image connections.
- Regression checks cover both channels, repeated graceful closes, malformed close payloads, abrupt disconnection, idle shutdown, and command isolation. MJ throttle locking was also verified on an engine-free capsule with ascent enabled and waiting for liftoff: explicit web throttle was ignored and small attitude inputs did not cancel MJ. This does not replace airborne or active-node testing.

### Planet Map

- Added an independent, touch-friendly Map page with a north-up planetary basemap, ground tracks, orbit readouts, a distance scale, and pan/zoom controls.
- Added automatic extraction of supported in-game global color textures, including the installed Sol/Parallax configuration. Color maps are cached; only low-resolution DDS mip data is read where available. PNG compression runs off the game thread.
- Added per-device relative start-time selectors and 1/3/5/10-hour windows. Defaults use the next five hours, or the specified atmospheric-entry/airless-impact window when its event time is available.
- Added altitude-based solid/dashed/hidden track sections, dateline-safe drawing, real sampled history, and body-rotation-aware orbit predictions. Atmospheric paths use available Trajectories data rather than vacuum substitutes.
- Map paths use on-demand 1 Hz WebSocket updates; equal device windows share calculations. Missing history, missing predictions, unavailable textures, disconnections, and stale map data are reported explicitly.
- Added English and Simplified Chinese localization for the new page without changing the shared server-language behavior.
- Added current-body KSP waypoints, a toggleable marker layer, native-navigation highlighting, and a touch-friendly waypoint list. Centering a waypoint in the web map does not change the game's navigation target; no third-party Waypoint Manager dependency is required.
- Added the currently selected vessel target to the map. Landed/splashed targets use a static position marker; flying targets use a separate purple ground track in the selected future window. Docking-port targets resolve to their vessel. Target tracks follow the same altitude limits and stop at atmospheric entry, impact, the next maneuver, or a SOI transition without borrowing the active vessel's atmospheric prediction. The target layer and camera-centering control do not change the game target. Compilation and offline regression passed; live checks covered the actual CommsSatUltra orbital target at Saturn and a landed lunar base, including native target identity/readouts, independent 5-hour/1-hour windows, purple rendering at 4K, and camera/layer controls. The landed target's coordinates also matched the saved native vessel data and neither window produced a target orbit line. Live splashdown, docking-port, target-clearing and cross-body cases remain pending.
- Made the Show waypoints switch explicit, with a hidden-on-map status and a per-browser preference that survives refresh. It affects map pins and names only, not game navigation or other devices.
- Added read-only map timing diagnostics for first-load texture readback, background PNG encoding, and subscribed map capture.
- Avoided repeated full-scene Trajectories-module searches by caching validated modules per game/scene, with destroyed-object checks. Landed and EVA map frames skip unused prediction and collision calculations.
- Fixed first-frame basemap calibration using a potentially stale ScaledSpace world rotation; calibration now uses body-fixed coordinates.
- Fixed browser basemap decoding under the existing content-security policy, without relaxing that policy. Download and decode failures now have explicit status and rate-limited retries.
- Guarded map sampling outside flight scenes and kept vessel identifiers consistent with existing telemetry channels.
- Server startup logs now report the actual assembly version instead of a hardcoded older version.
- Live checks confirmed corrected Earth basemap alignment, the native Drone Ship waypoint, browser decoding, independent device windows at approximately 1 Hz, body-fixed orbit projection, and atmospheric-path delivery. Safe no-vessel handling was checked during startup, at the space center, and in the editor. The loaded performance-optimized DLL was also checked on Earth and the Moon; detailed native atmospheric-impact matching remains pending.
- On the tested machine, two warm Earth launchpad intervals totaling 31 captures averaged approximately 0.155 ms per map capture with one distinct window, compared with the earlier approximately 29 ms ground baseline. Two Moon ground intervals totaling 31 captures averaged approximately 0.056 ms; a Moon orbit interval with two distinct windows averaged approximately 6.91 ms. These are scene-specific map capture timings, not whole-game frame times. Basemap preparation remains a one-time cost: the latest Earth extraction/readback took approximately 74.1 ms on the game thread and PNG encoding approximately 295.9 ms in the background; Moon timings were approximately 13.0 ms and 275.4 ms respectively. Warm intervals exclude texture preparation and context transitions.
- An observed Saturn interval with two distinct map windows and the orbital target averaged approximately 1.59 ms over 10 warm captures. First Saturn basemap preparation took approximately 572.1 ms on the game thread, with approximately 408.7 ms of background PNG encoding; this one-time cost is separate from steady target updates and can cause a first-load hitch.
- An observed lunar surface interval with a landed target and two distinct windows averaged approximately 0.124 ms over 10 warm captures; the target remained a static square marker with no predicted track in either window.

## 0.1.1

### Localization

- English is now the default language. Simplified Chinese remains supported.
- Language is now shared across all devices connected to the same server. Change it from either the web interface or the in-game ArmorControl toolbar panel; the selection is saved to `settings.cfg` and synchronized automatically.
- Expanded translation coverage for telemetry, flight-recorder charts, part controls, autopilot settings and statuses, tooltips, and accessibility labels.
- Fixed translation matching that could alter parts of unrelated text. Vessel, Kerbal, part, and resource names are preserved.
- Improved handling of rapid language changes, dictionary-loading failures, and settings-save failures.
- Localization files now use English source-text keys, with updated instructions for translation contributors.
- Improved localization file parsing without adding framework dependencies to KSP.

### MechJeb Ascent Guidance

- Ascent settings now synchronize between the web interface and MechJeb without restarting ascent guidance.
- While editing a numeric input, only that field pauses its live updates. Press Enter or leave the field to submit; press Escape to cancel. Toggles and supported drop-down settings apply immediately.
- Each edit updates only the selected setting, avoiding accidental overwrites of changes made in game or on another device.
- Fixed target inclination reverting to its previous value when the native MechJeb window was open. Inclination and LAN changes now update both MechJeb's flight settings and its native input values.
- Added acknowledgement and readback handling, with recovery when a setting update fails or times out.
- Starting ascent now uses MechJeb's current settings. Launch timing and countdown remain options applied when starting ascent, rather than being armed while editing.

### Other Fixes

- Fixed rounding at minute and hour boundaries in MET and countdown displays, preventing values such as `00:09:60.0`.

### Compatibility and Upgrade Notes

- For KSP 1.12.5.
- Requires MechJeb 2.14.3 (assembly version 2.14.3.0) and Vessel Viewer. MechJeb 2.15.x is not supported.
- Trajectories is recommended for the trajectory prediction page.
- Restart KSP after updating the DLL, then refresh the web interface to load the matching frontend.
- Preserve your existing `settings.cfg`. Browser-local language preferences are no longer used; choose the shared language through the web interface or toolbar.
