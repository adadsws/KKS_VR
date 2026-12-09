# KK ForceVR controller recovery

Based on KK_VR 2.7.1 (`90b37eb999ae136ec77e14c82e3a039b174fc1de`); the patched KK plugin is 2.7.1.3.

Fixes interrupted controller model loading during Steam Link startup, where missing native completion callbacks leave gameplay tools unavailable.

Changes: `KK_VR/VRPlugin.cs` starts the recovery component and adds the version suffix; `KK_VR/Fixes/ControllerModelRecovery.cs` retries the original model loader at most three times per model/device. Recovery requires an active, connected physical controller with the current hand role; model assets can load while a loading overlay or dashboard owns input. Waiting reasons and retries are logged; healthy models are untouched.

2.7.1.3 removes the diagnostic-only callback observer, unused callback flag and test-only overload, folds the redundant completion flag into pending state, and removes input/pause queries from retry logging. The four loading/lifecycle hooks, coroutine disposal, re-enable recovery, polling, identity checks and retry timing remain unchanged.

Controller bindings, configuration, KKS and the original VRGIN remain unchanged. No forced tool activation or synthetic success events. Recovery requires the supported official 2.7.1 VRGIN hash.

Build `KK_VR/KK_Game.csproj`. Back up and replace only `BepInEx/plugins/KK_MainGameVR/KoikatuVR.dll`; archive the separate `KK_ForceVRModelRecovery.dll` if previously installed.

Keep the upstream `AllowUnsafeBlocks=true` setting (`/unsafe+` for manual csc builds). It emits the original `UnverifiableCode` and `SkipVerification` metadata required for private game-member access. Omitting it causes `FieldAccessException` in fade initialization and H-scene camera setup, interrupting loading. An isolated probe using the game's Mono reproduces the failure without these markers and succeeds with them restored.

Validation: 29 behavior assertions, four real-DLL Harmony hook checks and 65,536 old/new state transitions (1,387,008 comparisons) passed. Compared with 2.7.1.2, exactly two methods were removed and five expected methods changed; the other 1,623 methods are identical. Only Awake changes among the upstream method bodies, with embedded resources and private-access metadata preserved. On 2026-12-09, the user confirmed working B-menu/trigger controls and successful Free H entry using Steam Link with 2.7.1.2. The simplified 2.7.1.3 build has not yet been headset-tested; the earlier playtest is historical acceptance, not acceptance of this build.
