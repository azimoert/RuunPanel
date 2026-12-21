# Ruun Panel release history

The fourth number counts builds across releases. Earlier numbers are retrospective. Use the original labels to match binaries and archive names. Dates refer to the development log. Some checks were completed later.

## 1.0.1.43 · Application folder
2026-12-22 · Only the executable remains at the top level. Runtime files are in app and documentation is in docs. Data and language folders keep their locations.

## 1.0.0.42 · First stable release

2026-12-21 · Manage local engines, chat interfaces and generation in one window. The source archive includes corrected translation tests for the compact menu.

RC 3 was tested on a clean Windows 11 Pro 23H2 Hyper-V guest. The original suite passed 35 of 37 cases. Both remaining tests checked hidden navigation labels. Opening the menu before checking the labels brought the result to 37 of 37 on the same application binary. Keyboard shortcuts and display scaling were also checked manually. The guest used the same physical PC.

## 0.9.9.41 · Release candidate 3

2026-12-21 · Fixed keyboard focus when opening notifications and the console. Separated offline tests from checks that require installed components.

Local checks cover keyboard navigation, isolated builds and stability on one Windows PC. Independent Windows acceptance remains open.

## 0.9.9.40 · Release candidate 2

2026-12-21 · English source comments and a verification history in both archives. The fourth version component now counts builds across releases.

Local regression and archive checks cover this candidate. Independent Windows acceptance is still pending.

## 0.9.9.39 · Release candidate 1 (original 0.9.9.0)

2026-12-21 · RC label, archive checks and SHA-256 checksums for both packages.

36 local scenarios and 16 isolated checks passed. The isolated copy used the same Windows installation.

## 0.9.8.38 · Language packs (original 0.9.8.2)

2026-12-20 · Add translations in the Languages folder without rebuilding the app. Missing entries use English.

36 offline suites passed. Community translations still need review by their authors.

## 0.9.8.37 · Interface language (original 0.9.8.1)

2026-12-20 · Choose Russian or English in setup or settings. The panel remembers your choice.

35 offline suites passed. Message composition and scaling need further visual review.

## 0.9.8.36 · Pre-release build (original 0.9.8.0)

2026-12-20 · Fixed LibreChat status detection during direct profile checks. Limited preview dimensions without enlarging small images. Tested portable startup, recovery and local services.

34 offline suites and live service checks ran on one PC. Clean-machine acceptance remained open.

## 0.9.7.35 · About (original 0.9.7.5)

2026-12-20 · F1 help, link search, license, and built-in version log.

Offline help and version navigation were checked without opening external links.

## 0.9.7.34 · Gallery (original 0.9.7.4)

2026-12-20 · Added a thumbnail grid, editable repeat requests and an aspect ratio lock. Checked dimension updates and preservation of the original request.

32 offline suites passed. Layout checks did not require a live generation server.

## 0.9.7.33 · Notifications (original 0.9.7.3)

2026-12-20 · Event center via Ctrl+J, navigation to results and errors, and graph pinning.

Session feed and navigation checks ran offline. No external delivery was tested.

## 0.9.7.32 · Transfer (original 0.9.7.2)

2026-12-20 · Selective configuration transfer, emergency recovery, and temporary profile. Verified transfer between folders on one PC.

Isolated imports included interrupted writes. External programs and models were outside the transfer.

## 0.9.7.31 · Connecting programs (original 0.9.7.1-r2)

2026-12-20 · In the wizard, you can specify the path to an already installed component.

Existing installation paths were checked with fixtures. Discovery depends on local layouts.

## 0.9.7.30 · Profile settings (original 0.9.7.1)

2026-12-20 · First-run wizard, component search, and reconfiguration.

Setup checks used local fixtures. A live download was checked in a later build.

## 0.9.7.29 · Stack plan (original 0.9.7.0)

2026-12-20 · Dependency viewing and action confirmation before launch.

A simulated executor checked plans without changing running services.

## 0.9.6.28 · Drafts (original 0.9.6.2)

2026-12-20 · Optional draft persistence and manual queue recovery.

Offline draft and queue checks used isolated state. Live crash recovery remained open.

## 0.9.6.27 · Portable version (original 0.9.6.1)

2026-12-20 · ZIP delivery, separate data and source folders. Verified unpacking on one PC.

Both archives were checked on the development PC. A clean Windows machine remained outstanding.

## 0.9.6.0 · Release readiness (review only)

2026-12-20 · Feature review and portability requirements.

Documentation review only. No executable or build number was issued.

## 0.9.5.26 · Quick access (original 0.9.5.0)

2026-12-20 · Global search, hotkeys, and personalization.

Quick access checks exercised command dispatch. Physical keyboard focus remained a separate check.

## 0.9.4.25 · Form styling (original 0.9.4.0)

2026-12-20 · Unified display of loading, errors, and unsaved changes.

Form checks covered feedback and pending edits. Visual review remained open.

## 0.9.3.24 · Main screen (original 0.9.3.0)

2026-12-20 · Compact module rows, filters, quick actions, and icons.

Dashboard checks covered filtering and module controls. Physical input testing remained open.

## 0.9.2.23 · Navigation (original 0.9.2.0)

2026-12-20 · Shared visual style and sidebar navigation.

Navigation checks covered the WPF views. Display scaling still needs hardware checks.

## 0.9.1.22 · Maintenance (original 0.9.1.0)

2026-12-20 · Updates, backups, rollback, and cache clearing.

21 offline suites covered recovery and rollback using test files. No production rollback was required.

## 0.9.0.21 · Tray (original 0.9.0.0)

2026-12-20 · Panel menu and control from the notification area.

Tested hiding and restoring the window. Windows login behavior needs separate verification.

## 0.8.2.20 · Console (original 0.8.2.1)

2026-12-20 · Console filters and resizing. Live testing on 0.8 branch conducted.

Live checks covered LibreChat, GPU inference and the generation queue on one host.

## 0.8.2.19 · Diagnostics (original 0.8.2.0)

2026-12-20 · Component status checks and reports.

Inspection scenarios used local diagnostics. The next build added live stack coverage.

## 0.8.1.18 · Queue (original 0.8.1.0)

2026-12-19 · View operations, task progress, and cancel jobs.

Queue scenarios used controlled jobs. Live cancellation was checked later.

## 0.8.0.17 · Monitoring (original 0.8.0.0)

2026-12-19 · Resource graphs and performance metrics.

Monitoring checks covered sample history. Device counters depend on installed drivers.

## 0.7.1.16 · Video Memory (original 0.7.1.0)

2026-12-19 · Model loading and unloading management.

Memory planning checks used estimates. Actual device allocations may differ.

## 0.7.0.15 · Tasks (original 0.7.0.0)

2026-12-19 · Profiles for different work scenarios.

Task profile checks used local fixtures. Resource needs depend on the selected models.

## 0.6.5.14 · Background Execution (original 0.6.5.1)

2026-12-19 · Kept background process output available after the window closes. Verified MOSS generation and gallery repeats.

Background process output was tested separately. Third-party process behavior can vary.

## 0.6.5.13 · Modules (original 0.6.5.0)

2026-12-19 · Management of additional components.

The follow-up audit passed 11 regression suites and exercised LibreChat and generation. Optional tools were not all installed.

## 0.6.4.12 · History (original 0.6.4.4)

2026-12-18 · Image and video gallery with request re-run.

Gallery fixtures covered local results. Live repeat testing followed during the next audit.

## 0.6.4.11 · Generation (original 0.6.4.3)

2026-12-18 · Editing workflow parameters from the panel.

Four offline suites passed. Parameter validation did not render every combination.

## 0.6.4.10 · Generation Models (original 0.6.4.2)

2026-12-18 · Model and LoRA catalog with compatibility checks.

Four offline suites passed. Model selection does not prove that a LoRA will work at runtime.

## 0.6.4.9 · Video (original 0.6.4.1)

2026-12-18 · Select CPU or GPU for VAE, diagnostics, and Wan 2.2 profile.

Offline workflow and error checks only. The earlier Wan trial used a separate workflow.

## 0.6.4.8 · ComfyUI (original 0.6.4.0)

2026-12-18 · Generation manager. Verified MOSS image, FLUX Klein edit, and Wan 2.2 video.

Live MOSS generation, FLUX Klein editing and Wan video trials covered one local setup. Video required a corrected save step.

## 0.6.3.7 · Language Models (original 0.6.3.0)

2026-12-17 · Model manager. Verified Qwen3-14B response in KoboldCpp.

A subsequent live CPU test used Qwen3-14B with a 2048-token context. Other backends were outside this check.

## 0.6.2.6 · LibreChat (original 0.6.2.2)

2026-12-17 · Meilisearch compatibility restored. Six containers and temporary search index verified.

All six services started and stopped. A temporary search index kept conversation indexing disabled.

## 0.6.2.5 · Stability (original 0.6.2.1)

2026-12-17 · Reviewed startup order and dependency handling.

Live startup exposed a Meilisearch data compatibility issue. See the following build.

## 0.6.2.4 · Engines (original 0.6.2.0)

2026-12-17 · Profiles for KoboldCpp, Ollama, and LM Studio.

Detected KoboldCpp locally. Detection alone did not establish inference support for every engine.

## 0.6.1.3 · Frontends (original 0.6.1.0)

2026-12-17 · Profiles for LibreChat, AnythingLLM, and Open WebUI.

Reviewed shell plans against existing projects. Coverage varied by installed shell.

## 0.6.0.2 · Dependencies (original 0.6.0.2)

2026-12-17 · Group start and stop of frontend services.

Read Compose configuration and status from an existing project without changing its state.

## 0.6.0.1 · Single Window (original 0.6.0.1)

2026-12-17 · Panel sections, hints, and project links.

WPF pages were constructed without showing the window. Visual inspection remained open.
