# KK ForceVR controller recovery

Based on KK_VR 2.7.1 (`90b37eb999ae136ec77e14c82e3a039b174fc1de`); the patched KK plugin is 2.7.1.5.

Fixes interrupted controller model loading during Steam Link startup, where missing native completion callbacks leave gameplay tools unavailable.

`KK_VR/VRPlugin.cs` starts the local components; `KK_VR/Fixes/ControllerModelRecovery.cs` retries the original model loader at most three times per model/device. Model assets can load while a loading overlay or dashboard owns input; active, connected physical controllers with current hand roles are required.

2.7.1.5 adds only `KK_VR/Fixes/ChromaKeyBackground.cs` and its startup call: while the H-scene map is hidden (the original 6-key toggle), the VR camera uses opaque `#00FF00`, matching SteamVR's green key option. Showing the map or leaving the scene releases the override, respecting a replacement scene camera and native skybox changes. The non-VR camera, map toggle, input bindings and controller-recovery source are unchanged. Choose green in SteamVR's per-app Key Content settings too. Fifteen offline state checks and an exact .4-to-.5 method comparison passed; rendered headset colour and passthrough remain untested.

2.7.1.4 also checks the game's controller assignment and tracking subscription. Persistent mismatches use the native manager's role assignment, native tracker subscription, or original model loading to initialize missing gameplay tools. These actions require a real valid pose, available input, no application pause and no controller focus lock. A fault must persist for two seconds; actions have a five-second cooldown and a three-attempt incident budget, reset after five continuous healthy seconds. Invalid roles, disconnection, invalid poses, dashboards and locks wait without consuming the budget. Device indices and headset/streaming brands are not hardcoded. Healthy controllers remain untouched. Existing model state and coroutine behavior are retained.

Each startup retains an independent `BepInEx/ForceVRRecoverySessions/<UTC timestamp>-<unique ID>/` directory: `session.log` mirrors full BepInEx events with timestamps and controller state changes/ten-second heartbeats. Background snapshots `LogOutput-latest.log` and `output_log-latest.txt` capture early startup too: every ten seconds for two minutes, then every minute. Snapshots can lag the last moments of a crash; the listener flushes each event. Previous startup directories are never overwritten or automatically deleted. Local logs may contain other plugins' game details; they are not published with this fork. File IO failures do not disable recovery.

Controller bindings, configuration, KKS and the original VRGIN remain unchanged. No forced tool activation, synthetic success events or transform writes. Recovery requires the supported official 2.7.1 VRGIN hash.

Build `KK_VR/KK_Game.csproj`. Back up and replace only `BepInEx/plugins/KK_MainGameVR/KoikatuVR.dll`; archive the separate `KK_ForceVRModelRecovery.dll` if previously installed.

Keep the upstream `AllowUnsafeBlocks=true` setting (`/unsafe+` for manual csc builds). It emits the original `UnverifiableCode` and `SkipVerification` metadata required for private game-member access. Omitting it causes `FieldAccessException` in fade initialization and H-scene camera setup, interrupting loading. An isolated probe using the game's Mono reproduces the failure without these markers and succeeds with them restored.

Validation: 29 model-recovery assertions, four real-DLL Harmony hook checks, 1,084 controller-policy/logging assertions and 65,536 old/new model-state transitions (1,387,008 comparisons) passed offline. Original model state/coroutines, embedded resources and private-access metadata are preserved; only Awake changes among the upstream method bodies. Previous 2.7.1.3 user feedback confirmed B-menu/trigger and Free H entry, but reported one intermittent startup tracking/input failure without a preserved faulty Unity log. Its root cause is not confirmed. This 2.7.1.4 build still requires headset testing; the added checks cover explicit state mismatches and cannot guarantee all tracking failures are resolved.
