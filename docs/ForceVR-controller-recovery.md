# KK ForceVR controller recovery

Based on KK_VR 2.7.1 (`90b37eb999ae136ec77e14c82e3a039b174fc1de`); the patched KK plugin is 2.7.1.1.

Fixes interrupted controller model loading during Steam Link startup, where missing native completion callbacks leave gameplay tools unavailable.

Changes: `KK_VR/VRPlugin.cs` starts the recovery component and adds the version suffix; `KK_VR/Fixes/ControllerModelRecovery.cs` retries the original model loader at most three times per model/device. Recovery waits for an active, connected controller with the correct role and available input; healthy models are untouched.

Controller bindings, configuration, KKS and the original VRGIN remain unchanged. No forced tool activation or synthetic success events. Recovery requires the supported official 2.7.1 VRGIN hash.

Build `KK_VR/KK_Game.csproj`. Back up and replace only `BepInEx/plugins/KK_MainGameVR/KoikatuVR.dll`; archive the separate `KK_ForceVRModelRecovery.dll` if previously installed.

Validation: 29 behavior assertions and five real-DLL Harmony hook checks passed. Only Awake changes among the original method bodies. The standalone fix restored B-menu and trigger clicks in play; the integrated build still needs headset verification.
