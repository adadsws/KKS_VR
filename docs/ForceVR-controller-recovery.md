# KK ForceVR controller recovery

This fork is based on KK_VR 2.7.1, commit `90b37eb999ae136ec77e14c82e3a039b174fc1de`. The KK plugin identifies itself as 2.7.1.1. KKS is unchanged.

Steam Link can interrupt the original controller render-model coroutine during initialization. In the observed failure, the original model-loaded callbacks never arrive, leaving the gameplay tools unavailable. This patch moves an already play-tested standalone recovery into the KK plugin.

Only two production files change: `KK_VR/VRPlugin.cs` starts the component and adds the local version suffix; `KK_VR/Fixes/ControllerModelRecovery.cs` contains the recovery. It observes native loading, cancels a stale coroutine and lets the original VRGIN model loader retry. Interrupted loads wait at least one second; otherwise the timeout is ten seconds and at least thirty frames. Recovery requires an active, connected physical controller with its current left/right role and available input. There are at most three retries per model/device identity. Healthy models are untouched.

The patch does not force gameplay tools on, send synthetic model-loaded events, or change controller bindings, focus, mouse behavior, or configuration. The existing VRGIN remains unchanged and is restricted to SHA256 `4753cec2d86ebeac4fb198e6d786370386c69fb1eee5f1cc044a224b67f96643`. Other VRGIN builds disable recovery with a logged explanation.

Install the rebuilt `KoikatuVR.dll` over the same file in `BepInEx/plugins/KK_MainGameVR/`, preserving the remaining 2.7.1 files. Back up the old DLL first. Remove the separate `KK_ForceVRModelRecovery.dll` from the active plugins folder if it was installed; the recovery is now integrated.

The original standalone fix was accepted in Steam Link play: B opened the menu and the trigger clicked. The integrated build passes the same 29 behavior assertions and five real-DLL Harmony hook checks. Comparing an unmodified baseline and this fork with the same compiler confirms that only the original plugin Awake method changes; all 1595 other original method bodies and embedded resources are identical. The integrated build still requires headset verification.

## Current Quest operation tables

[Editable XLSX](ForceVR-controls.xlsx) and [printable PDF](ForceVR-controls.pdf) contain the same 54 operation rows, with separate group headings and matching Excel/PDF row numbers. The table is Chinese and reflects one configured setup: right main hand, continuous exploration rotation, physical crouching and GripMove locomotion enabled; IK, full-axis GripMove rotation and AutoTouch disabled; male PoV with automatic rotation follow. SensibleH-only functions are excluded. Current settings can change which operations apply. Green cells indicate configured expectations; blank v/x cells are untested, with the two accepted actions recorded separately in comments.

The original source, license, input handling and VRGIN submodule pins are preserved. Build the KK project `KK_VR/KK_Game.csproj` with its game reference dependencies; do not redistribute proprietary game assemblies.
