// Controller-model recovery integrated from the locally play-tested KK_VR 2.7.1 patch.
// Upstream: https://github.com/IllusionMods/KKS_VR/tree/90b37eb999ae136ec77e14c82e3a039b174fc1de
// Does not force tool enable, synthesize success, or change input/focus. VRGIN remains hash-gated.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using HarmonyLib;
using UnityEngine;
using Valve.VR;
using VRGIN.Controls;


namespace KK_VR.Fixes
{
    internal sealed class ControllerModelRecovery : MonoBehaviour
    {
        private sealed class Watch
        {
            internal readonly RecoveryState State = new RecoveryState();
            internal TrackedRoutine Routine;
            internal int StartedFrame;
            internal bool WaitReported;
        }

        private static ControllerModelRecovery active;
        private readonly Dictionary<SteamVR_RenderModel, Watch> watches = new Dictionary<SteamVR_RenderModel, Watch>();
        private static BepInEx.Logging.ManualLogSource Logger { get { return VRPlugin.Logger; } }
        private Harmony harmony;
        private MethodInfo updateModel;
        private MethodInfo setName;
        private float nextCheck;

        private void Awake()
        {
            try
            {
                RequireHash(typeof(SteamVR_RenderModel).Assembly.Location, "4753cec2d86ebeac4fb198e6d786370386c69fb1eee5f1cc044a224b67f96643");
                updateModel = Required(typeof(SteamVR_RenderModel), "UpdateModel", Type.EmptyTypes);
                setName = AccessTools.PropertySetter(typeof(SteamVR_RenderModel), "renderModelName");
                if (setName == null) throw new MissingMethodException("renderModelName setter");
                active = this;
                harmony = new Harmony("kk.vr.game.controller-model-recovery");
                Patch(typeof(SteamVR_RenderModel), "SetModelAsync", new Type[] { typeof(string) }, "WrapModelLoad", false);
                Patch(typeof(SteamVR_RenderModel), "SetModel", new Type[] { typeof(string) }, "ModelBuilt", false);
                Patch(typeof(SteamVR_RenderModel), "OnDisable", Type.EmptyTypes, "ModelDisabled", true);
                Patch(typeof(SteamVR_RenderModel), "OnEnable", Type.EmptyTypes, "ModelEnabled", true);
                Patch(typeof(Controller), "_OnRenderModelLoaded", new Type[] { typeof(SteamVR_RenderModel), typeof(bool) }, "CallbackObserved", false);
                Logger.LogInfo("Recovery hooks installed; maxRetries=3, timeout=10s; integrated into MainGameVR; original VRGIN unchanged.");
            }
            catch (Exception error)
            {
                if (harmony != null) harmony.UnpatchSelf();
                active = null;
                Logger.LogError("Recovery disabled: " + error);
            }
        }

        // SHA 锁定防止升级后误将补丁施加到不同初始化契约。
        private static void RequireHash(string path, string expected)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                if (actual != expected) throw new InvalidOperationException("Unsupported original DLL: " + Path.GetFileName(path) + " sha256=" + actual);
            }
        }

        private static MethodInfo Required(Type type, string name, Type[] args)
        {
            MethodInfo method = AccessTools.Method(type, name, args);
            if (method == null) throw new MissingMethodException(type.FullName, name);
            return method;
        }

        private void Patch(Type type, string name, Type[] args, string hook, bool prefix)
        {
            HarmonyMethod patch = new HarmonyMethod(Required(typeof(ControllerModelRecovery), hook, null));
            MethodInfo original = Required(type, name, args);
            harmony.Patch(original, prefix ? patch : null, prefix ? null : patch);
        }

        private bool IsOwnedModel(SteamVR_RenderModel model)
        {
            if (model == null) return false;
            Controller owner = model.GetComponentInParent<Controller>();
            return owner != null && owner.Model == model;
        }

        private Watch Find(SteamVR_RenderModel model, bool create)
        {
            Watch watch;
            if (watches.TryGetValue(model, out watch)) return watch;
            if (!create || !IsOwnedModel(model)) return null;
            watch = new Watch();
            watches.Add(model, watch);
            return watch;
        }

        private static void WrapModelLoad(SteamVR_RenderModel __instance, string __0, ref IEnumerator __result)
        {
            if (active == null || __result == null) return;
            try { active.Wrap(__instance, __0, ref __result); }
            catch (Exception error) { Logger.LogError("Observe load failed: " + error); }
        }

        private void Wrap(SteamVR_RenderModel model, string name, ref IEnumerator routine)
        {
            Watch watch = Find(model, true);
            if (watch == null || String.IsNullOrEmpty(name)) return;
            if (watch.State.Pending && watch.Routine != null)
            {
                TrackedRoutine previous = watch.Routine;
                watch.Routine = null;
                model.StopCoroutine(previous);
                previous.Dispose();
            }
            watch.State.Begin(name, Time.realtimeSinceStartup, (int)model.index);
            watch.StartedFrame = Time.frameCount;
            watch.WaitReported = false;
            TrackedRoutine tracked = null;
            tracked = new TrackedRoutine(routine,
                delegate { if (watch.Routine == tracked) watch.State.Interrupt(); },
                delegate(Exception error) { Logger.LogError("Model coroutine exception: " + name + " " + error); });
            watch.Routine = tracked;
            routine = tracked;
            Logger.LogInfo("Load started: index=" + (int)model.index + " model=" + name + " retry=" + watch.State.Attempts);
        }

        private static void ModelBuilt(SteamVR_RenderModel __instance, string __0, bool __result)
        {
            if (active == null) return;
            Watch watch = active.Find(__instance, false);
            if (watch == null) return;
            watch.State.Finish(__0, __result);
            Logger.LogInfo("Native model build: index=" + (int)__instance.index + " success=" + __result + " model=" + __0);
        }

        private static void CallbackObserved(Controller __instance, SteamVR_RenderModel __0, bool __1)
        {
            if (active == null || __0 == null || __instance.Model != __0) return;
            Watch watch = active.Find(__0, false);
            if (watch == null) return;
            watch.State.CallbackReceived = true;
            Logger.LogInfo("Original controller callback observed: index=" + (int)__0.index + " success=" + __1);
        }

        private static void ModelDisabled(SteamVR_RenderModel __instance)
        {
            if (active == null) return;
            Watch watch = active.Find(__instance, false);
            if (watch == null || !watch.State.Pending) return;
            watch.State.Interrupt();
            Logger.LogWarning("Model disabled while pending: index=" + (int)__instance.index + " model=" + watch.State.Name);
        }

        private static void ModelEnabled(SteamVR_RenderModel __instance)
        {
            if (active == null) return;
            try { active.PrepareRetry(__instance, "re-enabled"); }
            catch (Exception error) { Logger.LogError("Re-enable recovery failed: " + error); }
        }

        // Model assets must load even while a loading overlay/dashboard owns input.
        // Match the native loader: require a live physical controller, not input focus.
        private static string BlockedReason(SteamVR_RenderModel model)
        {
            if (!model.enabled) return "component-disabled";
            if (!model.gameObject.activeInHierarchy) return "inactive-hierarchy";
            if (OpenVR.System == null) return "runtime-unavailable";
            uint index = (uint)model.index;
            if (index == 0 || index == UInt32.MaxValue || !OpenVR.System.IsTrackedDeviceConnected(index)) return "disconnected";
            if (OpenVR.System.GetTrackedDeviceClass(index) != ETrackedDeviceClass.Controller) return "not-physical-controller";
            ETrackedControllerRole role = OpenVR.System.GetControllerRoleForTrackedDeviceIndex(index);
            if (role != ETrackedControllerRole.LeftHand && role != ETrackedControllerRole.RightHand) return "no-hand-role";
            return OpenVR.System.GetTrackedDeviceIndexForControllerRole(role) == index ? null : "stale-hand-role";
        }

        private bool PrepareRetry(SteamVR_RenderModel model, string reason)
        {
            Watch watch = Find(model, false);
            if (watch == null || !watch.State.Pending) return false;
            bool hadFrames = watch.State.Interrupted || Time.frameCount - watch.StartedFrame >= 30;
            if (!watch.State.CanRetry(Time.realtimeSinceStartup, hadFrames)) return false;
            string blocked = BlockedReason(model);
            if (blocked != null)
            {
                if (!watch.WaitReported) Logger.LogWarning("Recovery waiting: index=" + (int)model.index + " reason=" + blocked);
                watch.WaitReported = true;
                return false;
            }
            watch.WaitReported = false;
            if (watch.Routine != null)
            {
                TrackedRoutine previous = watch.Routine;
                watch.Routine = null;
                model.StopCoroutine(previous);
                previous.Dispose();
            }
            watch.State.Retrying(Time.realtimeSinceStartup);
            setName.Invoke(model, new object[] { null });
            Logger.LogWarning("Retry " + watch.State.Attempts + "/3: index=" + (int)model.index + " reason=" + reason + " model=" + watch.State.Name
                + " inputAvailable=" + OpenVR.System.IsInputAvailable() + " appPause=" + OpenVR.System.ShouldApplicationPause());
            return true;
        }

        private void Update()
        {
            if (active != this || Time.realtimeSinceStartup < nextCheck) return;
            nextCheck = Time.realtimeSinceStartup + 0.5f;
            foreach (SteamVR_RenderModel model in new List<SteamVR_RenderModel>(watches.Keys))
            {
                if (model == null) { watches.Remove(model); continue; }
                Watch watch = watches[model];
                try
                {
                    if (PrepareRetry(model, watch.State.Interrupted ? "interrupted" : "timeout")) updateModel.Invoke(model, null);
                    if (watch.State.Pending && watch.State.Attempts >= RecoveryState.MaximumRetries
                        && Time.realtimeSinceStartup - watch.State.StartedAt >= RecoveryState.LoadTimeout && !watch.State.ExhaustionReported)
                    {
                        watch.State.ExhaustionReported = true;
                        Logger.LogError("Recovery exhausted: index=" + (int)model.index + " model=" + watch.State.Name + "; no forced tool enable.");
                    }
                }
                catch (Exception error) { Logger.LogError("Recovery tick failed: " + error); }
            }
        }

        private void OnDestroy()
        {
            if (harmony != null) harmony.UnpatchSelf();
            if (active == this) active = null;
            watches.Clear();
        }
    }
}

namespace KK_VR.Fixes
{
    internal sealed class RecoveryState
    {
        internal const int MaximumRetries = 3;
        internal const double LoadTimeout = 10.0;
        internal const double RetryGrace = 1.0;
        internal string Name;
        internal int DeviceIndex = -1;
        internal bool Pending;
        internal bool Completed;
        internal bool Interrupted;
        internal bool CallbackReceived;
        internal bool ExhaustionReported;
        internal int Attempts;
        internal double StartedAt;

        internal void Begin(string name, double now)
        {
            Begin(name, now, -1);
        }

        internal void Begin(string name, double now, int deviceIndex)
        {
            if (!String.Equals(Name, name, StringComparison.Ordinal) || DeviceIndex != deviceIndex)
            {
                Name = name;
                DeviceIndex = deviceIndex;
                Attempts = 0;
                ExhaustionReported = false;
            }
            Pending = true;
            Completed = false;
            Interrupted = false;
            CallbackReceived = false;
            StartedAt = now;
        }

        internal void Finish(string name, bool success)
        {
            if (!String.Equals(Name, name, StringComparison.Ordinal)) return;
            Completed = success;
            Pending = !success;
            Interrupted = !success;
        }

        internal void Interrupt()
        {
            if (Pending) Interrupted = true;
        }

        internal bool CanRetry(double now, bool usable)
        {
            if (!usable || !Pending || Completed || Attempts >= MaximumRetries) return false;
            double elapsed = now - StartedAt;
            return elapsed >= (Interrupted ? RetryGrace : LoadTimeout);
        }

        internal void Retrying(double now)
        {
            Attempts++;
            Interrupted = false;
            StartedAt = now;
        }
    }
}

namespace KK_VR.Fixes
{
    internal sealed class TrackedRoutine : IEnumerator, IDisposable
    {
        private readonly IEnumerator inner;
        private readonly Action stopped;
        private readonly Action<Exception> failed;
        private bool disposed;

        internal TrackedRoutine(IEnumerator inner, Action stopped, Action<Exception> failed)
        {
            if (inner == null) throw new ArgumentNullException("inner");
            this.inner = inner;
            this.stopped = stopped;
            this.failed = failed;
        }

        public object Current { get { return inner.Current; } }

        public bool MoveNext()
        {
            try
            {
                bool more = inner.MoveNext();
                if (!more) Dispose();
                return more;
            }
            catch (Exception error)
            {
                stopped();
                failed(error);
                throw;
            }
        }

        public void Reset() { inner.Reset(); }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                IDisposable resource = inner as IDisposable;
                if (resource != null) resource.Dispose();
            }
            finally { stopped(); }
        }
    }
}
