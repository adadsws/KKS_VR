// Controller-model recovery integrated from the locally play-tested KK_VR 2.7.1 patch.
// Upstream: https://github.com/IllusionMods/KKS_VR/tree/90b37eb999ae136ec77e14c82e3a039b174fc1de
// Reuses native assignment/loading; no synthetic success or input remapping. VRGIN remains hash-gated.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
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
            internal RecoveryState State = new RecoveryState();
            internal TrackedRoutine Routine;
            internal MonoBehaviour Host;
            internal int StartedFrame;
            internal bool WaitReported;
        }

        private static ControllerModelRecovery active;
        private readonly Dictionary<SteamVR_RenderModel, Watch> watches = new Dictionary<SteamVR_RenderModel, Watch>();
        private static BepInEx.Logging.ManualLogSource Logger { get { return VRPlugin.Logger; } }
        private Harmony harmony;
        private MethodInfo updateModel;
        private MethodInfo loadModel;
        private MethodInfo setName;
        private MethodInfo rescanDevice;
        private MethodInfo assignDevice;
        private MethodInfo restoreFocus;
        private readonly Dictionary<Controller, ControllerRecoveryState> controllers = new Dictionary<Controller, ControllerRecoveryState>();
        private readonly Dictionary<Controller, string> lastControllerState = new Dictionary<Controller, string>();
        private RecoverySessionLog sessionLog;
        private float nextHeartbeat;
        private float nextCheck;

        private void Awake()
        {
            // 日志失败不影响恢复；每次启动使用独立目录，保留完整插件日志。
            try
            {
                sessionLog = new RecoverySessionLog(BepInEx.Paths.BepInExRootPath, BepInEx.Paths.GameRootPath, VRPlugin.Version);
                BepInEx.Logging.Logger.Listeners.Add(sessionLog);
                Logger.LogInfo("Recovery session log: " + sessionLog.DirectoryPath);
            }
            catch (Exception error) { Logger.LogWarning("Session logging unavailable: " + error.Message); }
            try
            {
                RequireHash(typeof(SteamVR_RenderModel).Assembly.Location, "4753cec2d86ebeac4fb198e6d786370386c69fb1eee5f1cc044a224b67f96643");
                updateModel = Required(typeof(SteamVR_RenderModel), "UpdateModel", Type.EmptyTypes);
                loadModel = Required(typeof(SteamVR_RenderModel), "SetModelAsync", new Type[] { typeof(string) });
                setName = AccessTools.PropertySetter(typeof(SteamVR_RenderModel), "renderModelName");
                if (setName == null) throw new MissingMethodException("renderModelName setter");
                rescanDevice = Required(typeof(SteamVR_ControllerManager), "OnDeviceConnected", new Type[] { typeof(int), typeof(bool) });
                assignDevice = Required(typeof(SteamVR_ControllerManager), "SetTrackedDeviceIndex", new Type[] { typeof(int), typeof(uint) });
                restoreFocus = Required(typeof(SteamVR_ControllerManager), "OnInputFocus", new Type[] { typeof(bool) });
                active = this;
                harmony = new Harmony("kk.vr.game.controller-model-recovery");
                Patch(typeof(SteamVR_RenderModel), "SetModelAsync", new Type[] { typeof(string) }, "WrapModelLoad", false);
                Patch(typeof(SteamVR_RenderModel), "SetModel", new Type[] { typeof(string) }, "ModelBuilt", false);
                Patch(typeof(SteamVR_RenderModel), "OnDisable", Type.EmptyTypes, "ModelDisabled", true);
                Patch(typeof(SteamVR_RenderModel), "OnEnable", Type.EmptyTypes, "ModelEnabled", true);
                Patch(typeof(SteamVR_RenderModel), "UpdateModel", Type.EmptyTypes, "HostHiddenModel", true);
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
                (watch.Host ?? model).StopCoroutine(previous);
                previous.Dispose();
            }
            watch.State.Begin(name, Time.realtimeSinceStartup, (int)model.index);
            watch.StartedFrame = Time.frameCount;
            watch.WaitReported = false;
            watch.Host = CanHostHiddenModel(model) ? (MonoBehaviour)this : model;
            TrackedRoutine tracked = null;
            tracked = new TrackedRoutine(routine,
                delegate { if (watch.Routine == tracked) watch.State.Interrupt(); },
                delegate(Exception error) { Logger.LogError("Model coroutine exception: " + name + " " + error); },
                watch.Host == this ? (Func<bool>)(delegate { return CanHostHiddenModel(model) && BlockedReason(model) == null; }) : null);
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
            if (!model.gameObject.activeInHierarchy && (active == null || !active.CanHostHiddenModel(model))) return "inactive-hierarchy";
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
                (watch.Host ?? model).StopCoroutine(previous);
                previous.Dispose();
            }
            watch.State.Retrying(Time.realtimeSinceStartup);
            setName.Invoke(model, new object[] { null });
            Logger.LogWarning("Retry " + watch.State.Attempts + "/3: index=" + (int)model.index + " reason=" + reason + " model=" + watch.State.Name);
            return true;
        }

        private void Update()
        {
            if (sessionLog != null) sessionLog.Tick(Time.realtimeSinceStartup);
            if (active != this || Time.realtimeSinceStartup < nextCheck) return;
            nextCheck = Time.realtimeSinceStartup + 0.5f;
            try { CheckControllers(); }
            catch (Exception error) { Logger.LogError("Controller readiness check failed: " + error); }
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

        // 仅检查本游戏拥有的控制器；沿用锁定VRGIN的角色分配和追踪订阅。
        private void CheckControllers()
        {
            bool heartbeat = Time.realtimeSinceStartup >= nextHeartbeat;
            if (heartbeat) nextHeartbeat = Time.realtimeSinceStartup + 10f;
            foreach (Controller owner in new List<Controller>(controllers.Keys))
                if (owner == null) { controllers.Remove(owner); lastControllerState.Remove(owner); }
            SteamVR_ControllerManager[] managers = FindObjectsOfType<SteamVR_ControllerManager>();
            if (heartbeat && managers.Length == 0) Logger.LogInfo("Controller status: waiting-for-controller-manager");
            foreach (SteamVR_ControllerManager manager in managers)
            {
                if (!manager.isActiveAndEnabled) continue;
                CheckController(manager, manager.left, ETrackedControllerRole.LeftHand, heartbeat);
                CheckController(manager, manager.right, ETrackedControllerRole.RightHand, heartbeat);
            }
        }

        private void CheckController(SteamVR_ControllerManager manager, GameObject target, ETrackedControllerRole role, bool heartbeat)
        {
            if (target == null) return;
            Controller owner = target.GetComponent<Controller>();
            if (owner == null || owner.Tracking == null || owner.Model == null || owner.ActiveTool == null
                || owner.ActiveTool.GetType().FullName != "KK_VR.Controls.GameplayTool") return;
            CVRSystem system = OpenVR.System;
            uint wanted = system == null ? UInt32.MaxValue : system.GetTrackedDeviceIndexForControllerRole(role);
            bool valid = IsPhysicalRole(system, wanted, role);
            Watch watch = Find(owner.Model, false);
            ControllerSnapshot snapshot = new ControllerSnapshot
            {
                DeviceIndex = valid ? (int)wanted : -1, RoleValid = valid, PoseValid = valid && HasPose(wanted),
                Active = target.activeInHierarchy,
                IndexMatches = valid && (uint)owner.Tracking.index == wanted && (uint)owner.Model.index == wanted,
                TrackingEnabled = owner.Tracking.enabled, TrackingValid = owner.Tracking.isValid,
                ToolEnabled = owner.ActiveTool.enabled, ModelPending = watch != null && watch.State.Pending,
                InputAvailable = system != null && system.IsInputAvailable(), Paused = system == null || system.ShouldApplicationPause(),
                Locked = !owner.CanAcquireFocus()
            };
            ControllerRecoveryState state;
            if (!controllers.TryGetValue(owner, out state)) controllers.Add(owner, state = new ControllerRecoveryState());
            string status = role + " desired=" + wanted + " tracker=" + (int)owner.Tracking.index + " model=" + (int)owner.Model.index
                + " role=" + valid + " pose=" + snapshot.PoseValid + " active=" + snapshot.Active + " trackingEnabled=" + snapshot.TrackingEnabled
                + " trackingValid=" + snapshot.TrackingValid + " tool=" + snapshot.ToolEnabled + " modelPending=" + snapshot.ModelPending
                + " modelSelfActive=" + owner.Model.gameObject.activeSelf + " modelActive=" + owner.Model.gameObject.activeInHierarchy
                + " modelEnabled=" + owner.Model.enabled + " loadHost=" + (watch != null && watch.Host == this ? "recovery" : "native")
                + " input=" + snapshot.InputAvailable + " paused=" + snapshot.Paused + " locked=" + snapshot.Locked + " fault=" + snapshot.Fault;
            string previous;
            if (heartbeat || !lastControllerState.TryGetValue(owner, out previous) || previous != status)
            {
                Logger.LogInfo("Controller status: " + status + " repairs=" + state.Attempts);
                lastControllerState[owner] = status;
            }
            if (!state.TryRepair(snapshot, Time.realtimeSinceStartup)) return;
            Logger.LogWarning("Controller repair " + state.Attempts + "/3: " + status);
            RepairController(manager, owner, role, snapshot);
        }

        private static bool IsPhysicalRole(CVRSystem system, uint index, ETrackedControllerRole role)
        {
            return system != null && index > 0 && index < OpenVR.k_unMaxTrackedDeviceCount
                && system.IsTrackedDeviceConnected(index) && system.GetTrackedDeviceClass(index) == ETrackedDeviceClass.Controller
                && system.GetControllerRoleForTrackedDeviceIndex(index) == role
                && system.GetTrackedDeviceIndexForControllerRole(role) == index;
        }

        private static bool HasPose(uint index)
        {
            SteamVR_Render render = SteamVR_Render.instance;
            return render != null && render.poses != null && index < render.poses.Length
                && render.poses[index].bDeviceIsConnected && render.poses[index].bPoseIsValid;
        }

        private void RepairController(SteamVR_ControllerManager manager, Controller owner, ETrackedControllerRole role, ControllerSnapshot snapshot)
        {
            CVRSystem system = OpenVR.System;
            uint index = (uint)snapshot.DeviceIndex;
            // 动作前重新确认设备、位姿和输入所有权；不伪造设备、回调或手柄坐标。
            if (!IsPhysicalRole(system, index, role) || !HasPose(index) || !system.IsInputAvailable()
                || system.ShouldApplicationPause() || !owner.CanAcquireFocus()) return;
            switch (snapshot.Fault)
            {
                case ControllerFault.Binding:
                    int slot = manager.objects == null ? -1 : Array.IndexOf(manager.objects, owner.gameObject);
                    if (slot < 0) return;
                    restoreFocus.Invoke(manager, new object[] { true });
                    assignDevice.Invoke(manager, new object[] { slot, UInt32.MaxValue });
                    rescanDevice.Invoke(manager, new object[] { (int)index, true });
                    manager.Refresh();
                    if (!owner.Tracking.enabled) owner.Tracking.enabled = true;
                    // HandHolder隐藏的Model不接收层级广播；显式调用原生分配，不激活隐藏模型。
                    if ((uint)owner.Model.index != index) owner.Model.SetDeviceIndex((int)index);
                    break;
                case ControllerFault.TrackingDisabled:
                case ControllerFault.TrackingInvalid:
                    owner.Tracking.enabled = false;
                    owner.Tracking.enabled = true;
                    break;
                case ControllerFault.ToolUnavailable:
                    Watch watch = Find(owner.Model, true);
                    if (watch == null || watch.State.Pending) return;
                    string name = owner.Model.renderModelName;
                    if (String.IsNullOrEmpty(name)) { updateModel.Invoke(owner.Model, null); return; }
                    watch.State = new RecoveryState();
                    watch.State.Begin(name, Time.realtimeSinceStartup, snapshot.DeviceIndex);
                    watch.State.Interrupt();
                    watch.StartedFrame = Time.frameCount;
                    break;
            }
        }

        // 仅自身隐藏、父控制器活动的原生模型需要转移协程宿主；不放行断连/错角色。
        private bool CanHostHiddenModel(SteamVR_RenderModel model)
        {
            if (model == null || !model.enabled || model.gameObject.activeSelf || !IsOwnedModel(model)) return false;
            Controller owner = model.GetComponentInParent<Controller>();
            return owner.gameObject.activeInHierarchy && owner.Tracking != null && owner.Tracking.index == model.index
                && owner.ActiveTool != null && owner.ActiveTool.GetType().FullName == "KK_VR.Controls.GameplayTool";
        }

        private static bool HostHiddenModel(SteamVR_RenderModel __instance)
        {
            if (active == null || !active.CanHostHiddenModel(__instance)) return true;
            try { active.LoadHiddenModel(__instance); }
            catch (Exception error) { Logger.LogError("Hidden model load failed: " + error); }
            return false;
        }

        private void LoadHiddenModel(SteamVR_RenderModel model)
        {
            string blocked = BlockedReason(model);
            if (blocked != null) { Logger.LogWarning("Hidden model waiting: index=" + (int)model.index + " reason=" + blocked); return; }
            var system = OpenVR.System;
            var error = ETrackedPropertyError.TrackedProp_Success;
            uint size = system.GetStringTrackedDeviceProperty((uint)model.index, ETrackedDeviceProperty.Prop_RenderModelName_String, null, 0, ref error);
            if (size <= 1) return;
            var buffer = new System.Text.StringBuilder((int)size);
            system.GetStringTrackedDeviceProperty((uint)model.index, ETrackedDeviceProperty.Prop_RenderModelName_String, buffer, size, ref error);
            if (error != ETrackedPropertyError.TrackedProp_Success || String.IsNullOrEmpty(buffer.ToString())) return;
            string name = buffer.ToString();
            if (model.renderModelName == name) return;
            setName.Invoke(model, new object[] { name });
            // 原IEnumerator仍执行SetModel和原RenderModelLoaded事件；只改变调度者，模型保持隐藏。
            IEnumerator routine = (IEnumerator)loadModel.Invoke(model, new object[] { name });
            StartCoroutine(routine);
            Logger.LogInfo("Hidden model load hosted: index=" + (int)model.index + " model=" + name);
        }

        private void OnDestroy()
        {
            if (harmony != null) harmony.UnpatchSelf();
            if (active == this) active = null;
            watches.Clear();
            if (sessionLog != null)
            {
                BepInEx.Logging.Logger.Listeners.Remove(sessionLog);
                sessionLog.Dispose();
            }
        }
    }
}

namespace KK_VR.Fixes
{
    // 可脱离Unity运行的判定策略；无效角色、实际位姿或输入占用期间只观察。
    internal enum ControllerFault { Healthy, Waiting, Binding, TrackingDisabled, TrackingInvalid, ToolUnavailable }

    internal struct ControllerSnapshot
    {
        internal int DeviceIndex;
        internal bool RoleValid, PoseValid, Active, IndexMatches, TrackingEnabled, TrackingValid;
        internal bool ToolEnabled, ModelPending, InputAvailable, Paused, Locked;
        internal bool Ready { get { return RoleValid && PoseValid && InputAvailable && !Paused && !Locked; } }
        internal ControllerFault Fault
        {
            get
            {
                if (!RoleValid || !PoseValid) return ControllerFault.Waiting;
                if (!Active || !IndexMatches) return ControllerFault.Binding;
                if (!TrackingEnabled) return ControllerFault.TrackingDisabled;
                if (!TrackingValid) return ControllerFault.TrackingInvalid;
                if (ModelPending) return ControllerFault.Waiting;
                return ToolEnabled ? ControllerFault.Healthy : ControllerFault.ToolUnavailable;
            }
        }
    }

    internal sealed class ControllerRecoveryState
    {
        internal int Attempts;
        private int deviceIndex = -1;
        private ControllerFault fault;
        private double faultSince = Double.NaN, healthySince = Double.NaN, nextAttempt;

        internal bool TryRepair(ControllerSnapshot snapshot, double now)
        {
            if (snapshot.RoleValid && snapshot.DeviceIndex > 0 && snapshot.DeviceIndex != deviceIndex)
            {
                deviceIndex = snapshot.DeviceIndex;
                Attempts = 0;
                nextAttempt = 0;
                faultSince = healthySince = Double.NaN;
            }
            if (!snapshot.Ready)
            {
                faultSince = healthySince = Double.NaN;
                return false;
            }
            ControllerFault current = snapshot.Fault;
            if (current == ControllerFault.Healthy)
            {
                faultSince = Double.NaN;
                if (Double.IsNaN(healthySince)) healthySince = now;
                if (now - healthySince >= 5) { Attempts = 0; nextAttempt = 0; }
                return false;
            }
            healthySince = Double.NaN;
            if (current == ControllerFault.Waiting) { faultSince = Double.NaN; return false; }
            if (current != fault || Double.IsNaN(faultSince)) { fault = current; faultSince = now; }
            if (now - faultSince < 2 || now < nextAttempt || Attempts >= 3) return false;
            Attempts++;
            nextAttempt = now + 5;
            return true;
        }
    }

    // 每次启动独立落盘；后台复制游戏日志，主线程不等待大文件IO，也不清理旧记录。
    internal sealed class RecoverySessionLog : BepInEx.Logging.ILogListener
    {
        internal readonly string DirectoryPath;
        private readonly string bepRoot, gameRoot;
        private readonly object sync = new object();
        private StreamWriter writer;
        private float nextSnapshot, startedAt = -1;
        private int copying;

        internal RecoverySessionLog(string bepRoot, string gameRoot, string version)
        {
            this.bepRoot = bepRoot;
            this.gameRoot = gameRoot;
            DirectoryPath = Path.Combine(Path.Combine(bepRoot, "ForceVRRecoverySessions"),
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "Z-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            writer = new StreamWriter(new FileStream(Path.Combine(DirectoryPath, "session.log"), FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite), new System.Text.UTF8Encoding(false));
            writer.AutoFlush = true;
            Write("ForceVR " + version + "; UTC timestamps; full BepInEx events; previous sessions retained.");
        }

        public void LogEvent(object sender, BepInEx.Logging.LogEventArgs args)
        {
            try { Write(args.ToStringLine()); }
            catch { /* 日志序列化失败不传播到游戏的日志调用方。 */ }
        }

        private void Write(string text)
        {
            lock (sync)
            {
                if (writer == null) return;
                try { writer.WriteLine(DateTime.UtcNow.ToString("o") + " " + text); }
                catch { try { writer.Dispose(); } catch { } writer = null; }
            }
        }

        internal void Tick(float now)
        {
            if (now < nextSnapshot || Interlocked.CompareExchange(ref copying, 1, 0) != 0) return;
            if (startedAt < 0) startedAt = now;
            nextSnapshot = now + (now - startedAt < 120 ? 10 : 60);
            try
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { CaptureSnapshots(); }
                    finally { Interlocked.Exchange(ref copying, 0); }
                });
            }
            catch { Interlocked.Exchange(ref copying, 0); }
        }

        internal void CaptureSnapshots()
        {
            Snapshot(Path.Combine(bepRoot, "LogOutput.log"), "LogOutput-latest.log");
            Snapshot(Path.Combine(gameRoot, "output_log.txt"), "output_log-latest.txt");
        }

        private void Snapshot(string source, string name)
        {
            try
            {
                // 固定本次读取长度，防止持续写入的源文件令复制永不结束。
                using (FileStream input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (FileStream output = new FileStream(Path.Combine(DirectoryPath, name), FileMode.Create, FileAccess.Write, FileShare.Read))
                {
                    long remaining = input.Length;
                    byte[] buffer = new byte[65536];
                    while (remaining > 0)
                    {
                        int count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                        if (count == 0) break;
                        output.Write(buffer, 0, count);
                        remaining -= count;
                    }
                    Write("Snapshot " + name + ": bytes=" + output.Position);
                }
            }
            catch (Exception error) { Write("Snapshot " + name + " unavailable: " + error.Message); }
        }

        public void Dispose()
        {
            Write("Session listener stopped; latest game snapshots are periodic, not guaranteed final at process exit.");
            lock (sync)
            {
                if (writer == null) return;
                try { writer.Dispose(); } catch { }
                writer = null;
            }
        }
    }

    internal sealed class RecoveryState
    {
        internal const int MaximumRetries = 3;
        internal const double LoadTimeout = 10.0;
        internal const double RetryGrace = 1.0;
        internal string Name;
        internal int DeviceIndex = -1;
        internal bool Pending;
        internal bool Interrupted;
        internal bool ExhaustionReported;
        internal int Attempts;
        internal double StartedAt;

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
            Interrupted = false;
            StartedAt = now;
        }

        internal void Finish(string name, bool success)
        {
            if (!String.Equals(Name, name, StringComparison.Ordinal)) return;
            Pending = !success;
            Interrupted = !success;
        }

        internal void Interrupt()
        {
            if (Pending) Interrupted = true;
        }

        internal bool CanRetry(double now, bool usable)
        {
            if (!usable || !Pending || Attempts >= MaximumRetries) return false;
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
        private readonly Func<bool> usable;
        private bool disposed;

        internal TrackedRoutine(IEnumerator inner, Action stopped, Action<Exception> failed)
        {
            if (inner == null) throw new ArgumentNullException("inner");
            this.inner = inner;
            this.stopped = stopped;
            this.failed = failed;
        }

        internal TrackedRoutine(IEnumerator inner, Action stopped, Action<Exception> failed, Func<bool> usable)
            : this(inner, stopped, failed) { this.usable = usable; }

        public object Current { get { return inner.Current; } }

        public bool MoveNext()
        {
            try
            {
                // 活跃宿主不应让隐藏模型在父控制器停用/断连后继续完成旧加载。
                if (usable != null && !usable()) { Dispose(); return false; }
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
