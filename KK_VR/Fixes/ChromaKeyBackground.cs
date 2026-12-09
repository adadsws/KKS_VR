// KK_VR 2.7.1, upstream 90b37eb: https://github.com/IllusionMods/KKS_VR
// 仅补VRGIN一次性复制相机背景的缺口；不读取6键、不改变地图/非VR设置或手柄。
using KK_VR.Interpreters;
using UnityEngine;
using VRGIN.Core;

namespace KK_VR.Fixes
{
    internal sealed class ChromaKeyBackground : MonoBehaviour
    {
        // SteamVR dashboard colour table: green=value 2, #00FF00 (not its blue=value 3).
        internal static readonly Color KeyGreen = new Color(0f, 1f, 0f, 1f);
        private VRCamera owner;
        private UnityEngine.Camera target, blueprint;
        private CameraClearFlags savedFlags;
        private Color savedColor;

        private void LateUpdate()
        {
            if (KoikGameInterp.CurrentScene != KoikGameInterp.SceneType.HScene)
            {
                Release();
                return;
            }
            VRCamera current = VR.Camera;
            if (current == null || current.SteamCam == null) { Release(); return; }
            Apply(current, current.SteamCam.GetComponent<UnityEngine.Camera>(), current.Blueprint, !Manager.Config.EtcData.Map);
        }

        internal void Apply(VRCamera current, UnityEngine.Camera camera, UnityEngine.Camera source, bool hidden)
        {
            if (!hidden || camera != target || source != blueprint) Release();
            if (!hidden || camera == null) return;
            if (target == null)
            {
                owner = current;
                target = camera;
                blueprint = source;
                savedFlags = camera.clearFlags;
                savedColor = camera.backgroundColor;
                VRPlugin.Logger.LogInfo("H-scene map hidden: VR background #00FF00 (SteamVR green).");
            }
            target.clearFlags = CameraClearFlags.SolidColor;
            target.backgroundColor = KeyGreen;
        }

        private void Release()
        {
            // 不恢复到已换场景的相机，也不覆盖其他组件在退出前写入的新颜色。
            if (target != null && owner != null && owner.Blueprint == blueprint
                && target.clearFlags == CameraClearFlags.SolidColor && target.backgroundColor == KeyGreen)
            {
                // CameraKiller会将原相机设为Nothing，不能把这个内部值复制到VR相机。
                bool nativeClear = blueprint != null && (blueprint.clearFlags == CameraClearFlags.Skybox || blueprint.clearFlags == CameraClearFlags.SolidColor);
                target.clearFlags = nativeClear ? blueprint.clearFlags : savedFlags;
                target.backgroundColor = nativeClear ? blueprint.backgroundColor : savedColor;
                VRPlugin.Logger.LogInfo("VR chroma-key background released; original camera background restored.");
            }
            owner = null;
            target = blueprint = null;
        }

        private void OnDisable() { Release(); }
    }
}
