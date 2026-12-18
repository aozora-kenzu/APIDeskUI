# APIDeskUI v1.0.2 — Release Notes (2026-12-19)

Add ForceSmoothAnimations and ReducedMotion controls for smooth Avalonia UI.

### Added
- **Force Smooth Animations (`ForceSmoothAnimations` & `ReducedMotion`)**: Added persistent, mutually exclusive animation settings in `Settings -> General` (default `ForceSmoothAnimations = true`, applied instantaneously without restart) so Avalonia UI animations, transitions, and Markdown streaming cadence stay smooth even when Windows *Animation effects* is turned off, backed by `UiAnimationPolicy` and 10 new offline unit test cases (`UiAnimationPolicyTests.cs`, total **93/93 tests**).
