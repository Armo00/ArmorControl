# Consolidated acceptance — 2026-10-24

Overall result: **not fully accepted**. The offline suites pass, and the bounded live scenarios below pass. Unexecuted live scenarios are not counted as passed.

This is the current coverage index. `VALIDATION.md` contains chronological evidence; older entries saying a test was pending must be read together with later results, not treated as the current status.

## Evidence levels

- **Offline**: production-code tests, synthetic UI dispatch, or fixture rendering. Does not establish the resulting behavior in KSP.
- **Live / limited**: actual KSP and browser evidence, only for the stated vessel and scenario.
- **Pending**: no completed end-to-end evidence for this acceptance pass. Does not by itself establish a defect.
- **Blocked**: execution cannot currently proceed through the approved tool.

Test/build/preview tools and generated reports remain outside this Git repository, in the parent installation's `BuildTools` and `BuildArtifacts` directories. This document does not authorize a commit, push, tag, release, restart, or modifications to a main save.

## Current execution constraints

The user authorized batch side-effect tests in a disposable test save, including staging, EVA, separation, quickload, MJ tasks, control input, targets and part operations. Entry into that disposable save has not yet been confirmed. Do not infer readiness from permission to prepare it, and do not run that batch on the previously observed Guanghan main flight.

The user also explicitly authorized opening and operating `http://127.0.0.1:8765`. The browser tool nevertheless rejected access under its interruption/authorization check. This is a tool blocker, not missing user authorization. Do not request the same permission repeatedly or bypass the denial through a different access channel. Isolated fixture tests below do not connect to KSP.

## Completed offline suites

| Suite | Result and boundary |
| --- | --- |
| Production net461 build | 0 errors, 0 warnings; compilation is not live behavior validation |
| Throttle persistence | 12 production-method scenarios; native input separated from per-frame output |
| Frontend logic | 14 groups; stale/context handling, drafts/acknowledgements, controls, no-vessel state |
| Additional command acceptance | 10 groups; confirmations, EVA identity, eight switches, ten action groups, targets, warp, docking, landing, rendezvous |
| Layout and palettes | 130 checks; four palettes, 12 pages, five autopilot tabs; no reported overflow or script errors |
| Map regression | Synthetic paths, seams, target/waypoint states, camera, image decoding, responsive widths |
| Ascent settings | JS edit/readback/ack races and C# bridge/stub tests; not real ascent flight coverage |
| Localization | 1,490 English keys and shared-language checks |
| Review regression | Existing code/fixture regression groups pass |
| Transport | FIFO, deduplication, snapshots, eight clients, shared settings, map data, close/ping/disconnect behavior; 60 normal close cases in this run |

The additional command suite checks UI dispatch, not successful game effects. Its fake transport deliberately holds command acknowledgements; a sent command is not labeled a successful KSP action. Initial sandbox browser-launch failures were environment failures; the isolated suites subsequently passed with approved execution outside the sandbox.

## Page and scenario matrix

| Page / area | Completed evidence | Remaining live acceptance |
| --- | --- | --- |
| Flight | Offline live-value binding, task navigation, missing/stale context; live MJ ownership and restored manual throttle | Airborne attitude/navball comparison and all live task transitions |
| Flight panel | Layout and existing telemetry regression | Field-by-field comparison against current in-game readings in ground/flight/orbit contexts |
| Flight envelope | Offline patch/focus/ack tests; live dynamic-pressure draft and acceleration readback test, original values restored | Actual enforcement of all limits and automatic staging on disposable craft |
| Recorder | Existing recorder regression and layout | Clear to T+0, sample continuity, all six groups and CSV during a complete live run |
| Vessel | Layout and isolated part-policy regression; live JPEG reception and clean close | Part selection/highlight, thermal threshold, FAR state, individual/group operations and supported part-mod events |
| Crew | Synthetic selected Kerbal/part identity and full-slide dispatch | Successful EVA on disposable crewed craft; unavailable hatch/crew conditions |
| Target | Synthetic candidate versus actual target separation, apply/clear dispatch | Live target types, target invalidation, cross-device propagation |
| Trajectory | Offline settings patch isolation, map/rendering regressions | Actual reentry prediction, waypoint target, impact/time/speed comparison and settings effect |
| Maneuver planner | Offline immediate abort versus confirmed remove-all; live abort of waiting executor preserves node | Node creation/execution and active-burn abort; all maneuver-specific options and Porkchop selection |
| Map | Offline ground/orbit targets, waypoints, seams, camera, time-window cases; prior live map evidence remains in chronological log | Current-build scenario sweep including atmosphere/impact/escape and selected targets |
| Autopilot: ascent | Offline settings bridge; live waiting-liftoff MJ throttle lock and additive input | Actual powered ascent, launch modes and target orbital values |
| Autopilot: landing | Synthetic coordinates, configuration dispatch, targeted/untargeted start ordering and stop | Active landing, throttle rejection, attitude input does not cancel MJ, outcome/readout comparison |
| Autopilot: Smart A.S.S. | Existing offline regression/layout | Mode, frame, three offsets/step controls and real attitude response |
| Autopilot: rendezvous | Synthetic numeric validation, start values and stop | Real task startup, readback and stop with a valid target |
| Autopilot: docking | Synthetic forced roll, distance overrides, start/stop | Real axis/control-point behavior, override effect and forced roll while docking |
| Basic control | Live throttle persistence/release/timeout/disconnect/second-client update on engine-less ground pod; synthetic systems/groups and slide controls | Powered-craft behavior, actual system/group effects, staging and quickload on disposable save |
| Shared language / connection | Offline shared settings, multi-client/FIFO, stale/reconnect checks; live realtime and image close handshakes | Full multi-device settings/control scenario during the disposable-save run |

## Backend command inventory

58 names are present in the backend dispatch (updated 2026-11-13 for TVC limit control). Group membership below is an inventory, **not a statement that every listed command passed a behavior test**. The recorder `mark` name is a compatibility alias, not a requirement for a separate visible UI button.

| Area | Exact command names | Coverage boundary |
| --- | --- | --- |
| Quicksave | `game.quicksave.load` | Synthetic slide only; live load pending |
| Ascent | `mechjeb.ascent.setting`, `mechjeb.ascent.start`, `mechjeb.ascent.stop` | Settings bridge and stop dispatch offline; waiting-liftoff observation live; powered launch pending |
| Staging / warp | `mechjeb.autostage.toggle`, `mechjeb.autowarp.set` | Synthetic system mapping and both warp controls; actual effect pending |
| Docking | `mechjeb.docking.configure`, `mechjeb.docking.start`, `mechjeb.docking.stop` | Synthetic dispatch; live effect pending |
| Envelope | `mechjeb.envelope.set` | Offline patch handling and limited live setting/readback; enforcement sweep pending |
| Landing | `mechjeb.landing.configure`, `mechjeb.landing.setTarget`, `mechjeb.landing.stop`, `mechjeb.landing.target`, `mechjeb.landing.untargeted` | Start/target/stop dispatch offline; complete live scenario pending |
| Maneuvers | `mechjeb.maneuver.create`, `mechjeb.node.abort`, `mechjeb.node.executeAll`, `mechjeb.node.executeOne`, `mechjeb.node.removeAll` | Abort/remove confirmation offline; waiting-node abort live; creation/execution/burning abort pending |
| Porkchop | `mechjeb.porkchop.create`, `mechjeb.porkchop.solve` | Existing static/fixture regression; new full live solve/select/create scenario pending |
| Recorder | `mechjeb.recorder.clear`, `mechjeb.recorder.mark` | Existing regression; live clear/export continuity pending; mark is compatibility alias |
| Rendezvous | `mechjeb.rendezvous.start`, `mechjeb.rendezvous.stop` | Synthetic dispatch/validation; live task pending |
| Smart A.S.S. | `mechjeb.smartass.off`, `mechjeb.smartass.set` | Existing offline checks; current live mode/offset sweep pending |
| Language | `server.language.set` | Offline shared-setting/localization checks; current multi-device live sweep pending |
| Targets | `target.clear`, `target.set` | Synthetic candidate/apply/clear checks; current live sweep pending |
| Trajectories | `trajectories.profile.set`, `trajectories.settings.set`, `trajectories.target.clear`, `trajectories.target.set`, `trajectories.update` | Offline settings/rendering regression; live effects/predictions pending |
| Action groups | `vessel.actionGroup.toggle` | All ten indices checked offline; live configured-action effects pending |
| Vessel systems | `vessel.antenna.toggle`, `vessel.solar.toggle`, `vessel.system.toggle` | Eight switch routes checked offline; live effects pending |
| Continuous input | `vessel.control.release`, `vessel.control.set` | Production-method and UI tests; live ground-pod persistence and MJ waiting lock; airborne/landing cases pending |
| EVA | `vessel.crew.eva` | Synthetic full-slide and identity checks; live EVA pending |
| Generic part events | `vessel.part.action` | Offline policy checks; each installed part/mod event pending in live batch |
| Individual part controls | `vessel.part.cargo.set`, `vessel.part.engine.setActive`, `vessel.part.engine.setThrustLimit`, `vessel.part.gear.set`, `vessel.part.gimbal.set`, `vessel.part.light.set`, `vessel.part.rcs.set` | Current live per-part sweep pending |
| TVC limiter | `vessel.part.gimbal.setLimit` | Stock/KIU adapter and synthetic UI tests pass; native in-game effect pending deployment |
| Group controls | `vessel.partGroup.set` | Current live all-on/all-off sweep pending |
| Stage | `vessel.stage` | Both slide entry points checked offline; live stage pending |
| Vessel view | `vessel.view.fit`, `vessel.view.mode`, `vessel.view.rotate`, `vessel.view.selectPart` | Layout/image transport checks are not per-command behavior acceptance; live view/highlight sweep pending |

## Single batch execution order once unblocked

1. Confirm the disposable save and active vessel identity; capture baseline nodes, settings, target, stage, crew and part state. Refuse to continue if the identity changes unexpectedly. Preserve an explicitly designated disposable quicksave before destructive actions.
2. On a crewed ground test craft: readback/settings, targets, systems, groups, individual parts and supported right-click events; record both command acknowledgements and resulting game telemetry. Test confirmation cancel/partial/full, then EVA, staging, release/decouple/fairing/parachute actions using resets within this disposable save as necessary.
3. On a suitable powered test craft: MJ ascent and landing throttle rejection, short additive attitude inputs, normal stop, and telemetry transitions. Verify no unintended MJ cancellation. No success claim based solely on waiting-liftoff behavior.
4. On a suitable orbital craft with target and fuel: create and execute a node, abort during actual burn, preserve the node, and verify executor/thrust state. Exercise rendezvous/docking, settings/axis changes and stop.
5. During the same scenarios, check flight/panel/recorder, map, prediction and vessel display rather than requiring separate repeated user setup for every page. Check second-device updates and disconnect/reconnect behavior.
6. Load the designated disposable quicksave, verify scene/vessel transition resets stale UI/input, and publish one matrix with pass/fail/not-covered per scenario. Leave KSP running. Missing craft/mod capability remains explicitly not covered, not silently passed.

## Evidence locations (outside repository)

- `BuildArtifacts/ArmorControl.CommandAcceptance/report.json`: ten additional synthetic command/safety groups.
- `BuildArtifacts/ArmorControl.FrontendLogicTests/report.json`: fourteen frontend logic groups.
- `BuildArtifacts/ArmorControl.FrontendQA/report.json`: layout/palette results.
- `BuildArtifacts/ArmorControl.ControlLiveAudit/2026-10-24T02-55-49-694Z-controls.json`: ground-pod controls.
- `BuildArtifacts/ArmorControl.ControlLiveAudit/2026-10-24T02-58-24-249Z-browser-check.json`: browser release and subsequent second-client throttle.
- `BuildArtifacts/ArmorControl.ControlLiveAudit/2026-10-24T05-01-57-858Z-mj-lock.json`: MJ waiting-liftoff lock, not powered ascent.
- `BuildArtifacts/ArmorControl.ControlLiveAudit/2026-10-24T05-11-43-736Z-close-live.json`: idle close handshakes.
- `BuildArtifacts/ArmorControl.ControlLiveAudit/2026-10-24T05-24-34-544Z-image-close-live.json`: actual JPEG and realtime close handshakes.
- `BuildArtifacts/ArmorControl.ControlLiveAudit/2026-10-24T05-27-10-653Z-node-watch.json` and `2026-10-24T05-28-43-704Z-node-watch.json`: waiting-node baseline and post-abort observation; not a continuous trace across the click.
