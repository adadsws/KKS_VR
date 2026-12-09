# KK ForceVR controller recovery

Based on KK_VR 2.7.1 (`90b37eb999ae136ec77e14c82e3a039b174fc1de`); the patched KK plugin is 2.7.1.2.

Fixes interrupted controller model loading during Steam Link startup, where missing native completion callbacks leave gameplay tools unavailable.

Changes: `KK_VR/VRPlugin.cs` starts the recovery component and adds the version suffix; `KK_VR/Fixes/ControllerModelRecovery.cs` retries the original model loader at most three times per model/device. Recovery requires an active, connected physical controller with the current hand role; model assets can load while a loading overlay or dashboard owns input. Waiting reasons and retry input/pause state are logged; healthy models are untouched.

Controller bindings, configuration, KKS and the original VRGIN remain unchanged. No forced tool activation or synthetic success events. Recovery requires the supported official 2.7.1 VRGIN hash.

Build `KK_VR/KK_Game.csproj`. Back up and replace only `BepInEx/plugins/KK_MainGameVR/KoikatuVR.dll`; archive the separate `KK_ForceVRModelRecovery.dll` if previously installed.

Keep the upstream `AllowUnsafeBlocks=true` setting (`/unsafe+` for manual csc builds). It emits the original `UnverifiableCode` and `SkipVerification` metadata required for private game-member access. Omitting it causes `FieldAccessException` in fade initialization and H-scene camera setup, interrupting loading. An isolated probe using the game's Mono reproduces the failure without these markers and succeeds with them restored.

Validation: 29 behavior assertions and five real-DLL Harmony hook checks passed. Only Awake changes among the original method bodies. On 2026-12-09, the user confirmed working B-menu/trigger controls and successful Free H entry using Steam Link with 2.7.1.2; logs also confirmed both native model callbacks and GUI creation. Extended play and the remaining controls were not individually tested.
