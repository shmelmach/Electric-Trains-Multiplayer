using System;
using System.Collections.Generic;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    public class GhostWagonRef : MonoBehaviour
    {
        public int PlayerId;
        public byte TrainSlot;
        public int WagonIndex;
        public GhostTrain Owner;
    }

    public class GhostWagon
    {
        public Transform Container;
        public GameObject VisualGo;
        public Rigidbody Body;
        public TrainCollisionMain CollisionMain;
        public Collider[] Colliders;
        public GameObject LightForward;
        public GameObject LightBackward;
        public GameObject TailForward;
        public GameObject TailBackward;
        public Renderer[] TrainRenderers;
        public Renderer MinimapRenderer;
        public string VisualName = "";

        // Door animation state
        public Transform[] DoorsTrans;
        public Vector3[] DoorStartPos;
        public Vector3[] DoorEndPos;
        public Vector3[] DoorOutsidePos;
        public int[] DoorsSide;
        public float[] DoorMult;
        public byte DoorOpenType;
        public float LastDoorAnim = -1f;
        public Vector3 Velocity;

        // Special train effects (cleaner, grinder, track repair, snowplow, wheels, smoke, crane turret)
        public ParticleSystem[] RailCleanerParticles;
        public float[] RailCleanerParticleRates;
        public ParticleSystem[] GrinderParticles;
        public ParticleSystem[] SnowplowParticles;
        public Animator TrackRepairAnimator;
        public Animator[] SnowplowAnimators;
        public GhostWheelEntry[] Wheels;
        public Bashnya[] CraneTurrets;
        public GhostSmokeEntry[] SmokeEntries;
        public bool HasPrevPos;
    }

    public struct GhostWheelEntry
    {
        public Transform WheelTransform;
        public float Diameter;
    }

    public struct GhostSmokeEntry
    {
        public ParticleSystem Ps;
        public float RateMin;
        public float RateMax;
        public float SpeedMin;
        public float SpeedMax;
        public float SizeMin;
        public float SizeMax;
        public float LifeMin;
        public float LifeMax;
        public float InheritMult;
        public Color32 ColorMin;
        public Color32 ColorMax;
        public bool Active;
    }

    /// <summary>
    /// Visual + physical clone of another player's train.
    /// Uses a timestamped snapshot buffer for smooth interpolation, copies
    /// MaterialPropertyBlocks and livery texture versions, resolves the remote
    /// player's actual wagon models (including M-spawned and coupled trains),
    /// and enables collision colliders once separated from the local player at spawn.
    /// </summary>
    public class GhostTrain
    {
        public readonly int PlayerId;
        public readonly byte TrainSlot;
        public string Name = "";

        private readonly List<GhostWagon> wagons = new List<GhostWagon>();
        private readonly SnapshotBuffer<PlayerSnapshot> buffer = new SnapshotBuffer<PlayerSnapshot>();
        private readonly GameObject root;
        private readonly float interpolationDelay;

        private MainTrain fallbackTemplate;
        private string currentTrainName = "";
        private string[] currentVisualNames = new string[0];
        private bool collidersArmed, suspended;
        private bool hasLightState;
        private bool lastHeadlights;
        private bool lastInsideLights;
        private bool lastReversed;
        private bool lastCollided;
        private bool lastSwitchable;
        private bool lastAccessOpen = true;
        private float lastRepairMode = -1f;
        private byte lastRepairType = 255;
        private bool hasSpecialFxState;
        private bool lastRailCleanerActive;
        private bool lastGrinderActive;
        private bool lastSnowplowActive;
        private float lastSnowplowAnim = -1f;

        private static readonly int StrelaAnimHash = Animator.StringToHash("animValue");
        private static readonly int ReloadAnimHash = Animator.StringToHash("reloadValue");
        private static readonly int SnowplowOpenHash = Animator.StringToHash("OpenCloseValue");

        public uint NetworkId { get; private set; }
        public float CurrentSpeed { get; private set; }
        internal bool FlipMapMarker { get; private set; }
        public bool Collided { get; private set; }
        public bool Switchable { get; private set; }
        public bool AccessOpen { get; private set; } = true;
        public string CurrentTrainName { get { return currentTrainName; } }
        public Transform HeadTransform { get { return wagons.Count > 0 ? wagons[0].Container : null; } }

        internal void SetAccessOpen(bool open)
        {
            if (AccessOpen == open) return;
            AccessOpen = open;
            if (TrainSlot >= 1)
            {
                lastAccessOpen = open;
                UpdateMinimapMarkerColor();
            }
        }

        public void DisarmIfNear(MainTrain local)
        {
            if (!collidersArmed || local == null || local.wagon == null || local.Real_wagon_count <= 0) return;

            int localCount = Mathf.Min(local.Real_wagon_count, local.wagon.Length);
            const float minSqDist = 3.5f * 3.5f;
            bool tooClose = false;
            for (int i = 0; i < wagons.Count && !tooClose; i++)
            {
                if (wagons[i].Container == null) continue;
                Vector3 gPos = wagons[i].Container.position;
                for (int j = 0; j < localCount; j++)
                {
                    Rigidbody lw = local.wagon[j];
                    if (lw == null) continue;
                    if ((lw.transform.position - gPos).sqrMagnitude < minSqDist)
                    {
                        tooClose = true;
                        break;
                    }
                }
            }

            if (tooClose) DisarmColliders();
        }

        private void DisarmColliders()
        {
            collidersArmed = false;
            for (int i = 0; i < wagons.Count; i++)
            {
                if (wagons[i].Container != null)
                {
                    wagons[i].Container.gameObject.layer = Collided ? 0 : 2;
                }
                Collider[] cols = wagons[i].Colliders;
                if (cols == null) continue;
                for (int j = 0; j < cols.Length; j++)
                {
                    if (cols[j] != null)
                    {
                        if (Collided)
                        {
                            cols[j].isTrigger = false;
                            cols[j].enabled = true;
                        }
                        else
                        {
                            cols[j].enabled = false;
                        }
                    }
                }
            }
        }

        public Vector3 GetWagonVelocity(int index)
        {
            if (index >= 0 && index < wagons.Count) return wagons[index].Velocity;
            return Vector3.zero;
        }

        public bool TryGetWagonTransform(int index, out Vector3 pos, out Quaternion rot)
        {
            if (index >= 0 && index < wagons.Count && wagons[index].Container != null)
            {
                pos = wagons[index].Container.position;
                rot = wagons[index].Container.rotation;
                return true;
            }
            pos = Vector3.zero;
            rot = Quaternion.identity;
            return false;
        }

        private static readonly MaterialPropertyBlock SharedPropBlock = new MaterialPropertyBlock();
        private static readonly Quaternion DoorRot = Quaternion.AngleAxis(75f, Vector3.up);
        private static readonly Quaternion DoorRotInverse = Quaternion.AngleAxis(-75f, Vector3.up);
        private static readonly Dictionary<string, Texture> TextureCache = new Dictionary<string, Texture>(StringComparer.Ordinal);
        private static readonly Dictionary<string, GameObject> PrefabCache = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly Dictionary<int, int> TexInstanceIdToVersion = new Dictionary<int, int>();

        private struct SceneWagonCandidate
        {
            public GameObject TcObj;
            public Transform Child;
            public Rigidbody Rb;
            public string RbName;
            public string ChildName;
            public string MeshName;
            public string TexName;
            public int TexVersion;
        }

        private static readonly List<SceneWagonCandidate> SceneCache = new List<SceneWagonCandidate>();
        private static float sceneCacheBuiltAt = -100f;

        public static void ClearStaticCaches()
        {
            SceneCache.Clear();
            sceneCacheBuiltAt = -100f;
            TextureCache.Clear();
            PrefabCache.Clear();
            TexInstanceIdToVersion.Clear();
        }

        public GhostTrain(MainTrain template, int playerId, byte trainSlot, string name, float interpolationDelay)
        {
            this.fallbackTemplate = template;
            PlayerId = playerId;
            TrainSlot = trainSlot;
            Name = string.IsNullOrEmpty(name) ? ("Player " + playerId) : name;
            this.interpolationDelay = Mathf.Max(0f, interpolationDelay);

            root = new GameObject("LAN_Ghost_" + playerId + "_" + trainSlot);
            root.transform.position = Vector3.zero;
            root.transform.rotation = Quaternion.identity;
        }

        public int WagonCount
        {
            get { return wagons.Count; }
        }

        public bool IsAlive
        {
            get { return root != null; }
        }

        public Vector3 NameTagPosition
        {
            get
            {
                if (wagons.Count > 0 && wagons[0].Container != null)
                {
                    return wagons[0].Container.position + Vector3.up * 4.5f;
                }
                return root != null ? root.transform.position + Vector3.up * 4.5f : Vector3.zero;
            }
        }

        public bool TryGetHeadTransform(out Vector3 pos, out Quaternion rot)
        {
            if (wagons.Count > 0 && wagons[0].Container != null)
            {
                pos = wagons[0].Container.position;
                rot = wagons[0].Container.rotation;
                return true;
            }
            pos = Vector3.zero;
            rot = Quaternion.identity;
            return false;
        }

        internal void CollectWagonWorldBounds(List<Vector3> centers, List<float> halfLengths)
        {
            for (int i = 0; i < wagons.Count; i++)
            {
                GhostWagon w = wagons[i];
                if (w.Container == null) continue;
                BoxCollider box = (w.Colliders != null && w.Colliders.Length > 0) ? (w.Colliders[0] as BoxCollider) : null;
                if (box != null)
                {
                    centers.Add(w.Container.TransformPoint(box.center));
                    halfLengths.Add(Mathf.Max(2f, box.size.z * 0.5f));
                }
                else if (w.CollisionMain != null)
                {
                    float totalLen = w.CollisionMain.first_axis + w.CollisionMain.second_axis + w.CollisionMain.third_axis;
                    centers.Add(w.Container.position + w.Container.forward * (w.CollisionMain.second_axis * 0.5f));
                    halfLengths.Add(Mathf.Max(2f, totalLen * 0.5f));
                }
                else
                {
                    centers.Add(w.Container.position);
                    halfLengths.Add(10f);
                }
            }
        }

        public bool TryGetScreenNameTag(Camera camera, out Vector3 screenPoint)
        {
            screenPoint = Vector3.zero;
            if (camera == null) return false;

            Vector3 fallback = Vector3.zero;
            bool hasFallback = false;

            for (int i = 0; i < wagons.Count; i++)
            {
                if (wagons[i].Container == null) continue;
                Vector3 world = wagons[i].Container.position + Vector3.up * 4.5f;
                Vector3 sp = camera.WorldToScreenPoint(world);
                if (sp.z <= 0f) continue;

                if (!hasFallback)
                {
                    fallback = sp;
                    hasFallback = true;
                }

                if (sp.x >= 0f && sp.x <= Screen.width && sp.y >= 0f && sp.y <= Screen.height)
                {
                    screenPoint = sp;
                    return true;
                }
            }

            if (hasFallback)
            {
                screenPoint = fallback;
                return true;
            }
            return false;
        }

        public void SetFallbackTemplate(MainTrain template)
        {
            fallbackTemplate = template;
        }

        internal bool TryGetLatest(out PlayerSnapshot snapshot) => buffer.TryGetLatest(out snapshot);

        internal void Suspend()
        {
            suspended = true;
            CurrentSpeed = 0f;
            foreach (var wagon in wagons) wagon.Velocity = Vector3.zero;
        }

        public void Apply(PlayerSnapshot snapshot)
        {
            if (snapshot == null || snapshot.Wagons == null || snapshot.Wagons.Length == 0)
            {
                ClearWagons();
                return;
            }

            if (suspended)
            {
                suspended = false;
                buffer.Clear();
                DisarmColliders();
            }
            if (NeedsRebuild(snapshot))
            {
                RebuildWagons(snapshot);
                hasLightState = false;
                lastCollided = false;
                lastSwitchable = false;
                lastRepairMode = -1f;
                lastRepairType = 255;
                hasSpecialFxState = false;
                lastRailCleanerActive = false;
                lastGrinderActive = false;
                lastSnowplowActive = false;
                lastSnowplowAnim = -1f;
                if (wagons.Count == 0) return;
            }

            NetworkId = snapshot.NetworkId;
            CurrentSpeed = snapshot.Speed;
            Collided = snapshot.Collided;
            Switchable = snapshot.Switchable;
            AccessOpen = snapshot.AccessOpen;

            if (snapshot.Collided && !lastCollided)
            {
                lastCollided = true;
                EnsureCollidersRaycastableWhileDisarmed();
                TriggerCrashEffects();
            }
            else if (!snapshot.Collided && lastCollided)
            {
                lastCollided = false;
                buffer.Clear();
                ClearCrashEffects();
                if (!collidersArmed)
                {
                    for (int i = 0; i < wagons.Count; i++)
                    {
                        if (wagons[i].Container != null) wagons[i].Container.gameObject.layer = 2;
                        Collider[] cols = wagons[i].Colliders;
                        if (cols == null) continue;
                        for (int j = 0; j < cols.Length; j++)
                        {
                            if (cols[j] != null)
                            {
                                cols[j].isTrigger = false;
                                cols[j].enabled = false;
                            }
                        }
                    }
                }
            }

            if (TrainSlot >= 1 && (lastSwitchable != snapshot.Switchable || lastAccessOpen != snapshot.AccessOpen))
            {
                lastSwitchable = snapshot.Switchable;
                lastAccessOpen = snapshot.AccessOpen;
                UpdateMinimapMarkerColor();
            }

            PlayerSnapshot latest;
            // The game attaches its map arrow to the leading rigidbody, whereas LAN
            // transmits the visual child. Its forward axis may be reversed independently.
            bool reset = !buffer.TryGetLatest(out latest) || latest.Wagons == null ||
                snapshot.Wagons.Length != latest.Wagons.Length || snapshot.Reversed != latest.Reversed ||
                snapshot.ReceivedAt - latest.ReceivedAt > 2f;
            if (!reset)
            {
                var head = snapshot.Wagons[0];
                Vector3 travel = head.Position - latest.Wagons[0].Position;
                float dt = Mathf.Max(0f, snapshot.SenderTime - latest.SenderTime);
                float expected = Mathf.Max(latest.Speed, snapshot.Speed) * dt;
                float maxStep = 12f + expected * 1.5f;
                // A transfer, recovery or a new head at the far end of the consist
                // must not sweep the intervening tracks with interpolated colliders.
                reset = !snapshot.Collided && travel.sqrMagnitude > maxStep * maxStep;
                if (!reset && TrainSlot == 0 && !snapshot.Collided && snapshot.Speed > 0.01f &&
                    dt > 0f && travel.sqrMagnitude > 0.000001f)
                {
                    // Native wagons travel along local -Z. Ignore sideways corrections.
                    float alignment = Vector3.Dot(travel.normalized, head.Rotation * Vector3.forward);
                    if (Mathf.Abs(alignment) > 0.7f) FlipMapMarker = alignment > 0f;
                }
            }
            if (reset)
            {
                buffer.Clear();
                FlipMapMarker = snapshot.Reversed;
                foreach (var wagon in wagons)
                {
                    wagon.HasPrevPos = false;
                    wagon.Velocity = Vector3.zero;
                }
            }
            float now = Time.realtimeSinceStartup;
            float senderTime = snapshot.SenderTime > 0f ? snapshot.SenderTime : now;
            buffer.Push(senderTime, now, snapshot);

            bool effectiveHeadlights = snapshot.Headlights && !snapshot.Collided;
            if (!hasLightState || lastHeadlights != effectiveHeadlights ||
                lastInsideLights != snapshot.InsideLights || lastReversed != snapshot.Reversed)
            {
                hasLightState = true;
                lastHeadlights = effectiveHeadlights;
                lastInsideLights = snapshot.InsideLights;
                lastReversed = snapshot.Reversed;
                ApplyLights(effectiveHeadlights, snapshot.InsideLights, snapshot.Reversed);
            }

            ApplyCraneAnimation(snapshot.RepairMode, snapshot.RepairType, snapshot.Collided);
            ApplySpecialAnimations(snapshot);
        }

        private static void ToggleParticleArray(ParticleSystem[] systems, bool active, float fallbackRate, float[] perSystemRates = null)
        {
            if (systems == null) return;
            for (int i = 0; i < systems.Length; i++)
            {
                ParticleSystem ps = systems[i];
                if (ps == null) continue;
                ParticleSystem.EmissionModule em = ps.emission;
                if (active)
                {
                    if (!ps.gameObject.activeSelf) ps.gameObject.SetActive(true);
                    em.enabled = true;
                    float desiredRate = (perSystemRates != null && i < perSystemRates.Length && perSystemRates[i] > 0f)
                        ? perSystemRates[i]
                        : fallbackRate;
                    if (desiredRate > 0f && em.rateOverTime.constant < desiredRate)
                    {
                        em.rateOverTime = desiredRate;
                    }
                    if (!ps.isPlaying) ps.Play(true);
                }
                else
                {
                    em.enabled = false;
                    if (ps.isPlaying) ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                }
            }
        }

        private void ApplySpecialAnimations(PlayerSnapshot snapshot)
        {
            bool cleanerChanged = !hasSpecialFxState || lastRailCleanerActive != snapshot.RailCleanerActive;
            bool grinderChanged = !hasSpecialFxState || lastGrinderActive != snapshot.GrinderActive;
            bool snowplowFxChanged = !hasSpecialFxState || lastSnowplowActive != snapshot.SnowplowActive;
            bool snowplowAnimChanged = lastSnowplowAnim < 0f ||
                Mathf.Abs(lastSnowplowAnim - snapshot.SnowplowAnim) > 0.004f ||
                snowplowFxChanged;

            hasSpecialFxState = true;
            lastRailCleanerActive = snapshot.RailCleanerActive;
            lastGrinderActive = snapshot.GrinderActive;
            lastSnowplowActive = snapshot.SnowplowActive;
            lastSnowplowAnim = snapshot.SnowplowAnim;

            if (!cleanerChanged && !grinderChanged && !snowplowFxChanged && !snowplowAnimChanged)
            {
                return;
            }

            for (int i = 0; i < wagons.Count; i++)
            {
                GhostWagon w = wagons[i];
                if (cleanerChanged && w.RailCleanerParticles != null)
                {
                    ToggleParticleArray(w.RailCleanerParticles, snapshot.RailCleanerActive, 120f, w.RailCleanerParticleRates);
                }
                if (grinderChanged && w.GrinderParticles != null)
                {
                    ToggleParticleArray(w.GrinderParticles, snapshot.GrinderActive, 35f);
                }
                if (snowplowFxChanged && w.SnowplowParticles != null)
                {
                    ToggleParticleArray(w.SnowplowParticles, snapshot.SnowplowActive, 30f);
                }
                if (snowplowAnimChanged && w.SnowplowAnimators != null)
                {
                    for (int a = 0; a < w.SnowplowAnimators.Length; a++)
                    {
                        Animator spAnim = w.SnowplowAnimators[a];
                        if (spAnim == null) continue;
                        if (!spAnim.enabled) spAnim.enabled = true;
                        spAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                        bool isLowerBlade = (a % 2) == 1;
                        float val = (isLowerBlade && snapshot.SnowplowActive) ? 1f : snapshot.SnowplowAnim;
                        spAnim.SetFloat(SnowplowOpenHash, val);
                    }
                }
            }
        }

        private void EnsureCollidersRaycastableWhileDisarmed()
        {
            if (collidersArmed) return;
            for (int i = 0; i < wagons.Count; i++)
            {
                if (wagons[i].Container != null)
                {
                    wagons[i].Container.gameObject.layer = 0;
                }
                Collider[] cols = wagons[i].Colliders;
                if (cols == null) continue;
                for (int j = 0; j < cols.Length; j++)
                {
                    if (cols[j] != null)
                    {
                        cols[j].isTrigger = false;
                        cols[j].enabled = true;
                    }
                }
            }
        }

        private void ApplyCraneAnimation(float repairMode, byte repairType, bool collided)
        {
            for (int i = 0; i < wagons.Count; i++)
            {
                TrainCollisionMain tc = wagons[i].CollisionMain;
                if (tc != null)
                {
                    tc.repair_mode = repairMode;
                    tc.repair_type = repairType;
                    tc.collided = collided;
                }
            }

            if (lastRepairMode >= 0f && Mathf.Abs(lastRepairMode - repairMode) <= 0.002f && lastRepairType == repairType)
            {
                return;
            }
            lastRepairMode = repairMode;
            lastRepairType = repairType;

            float clampedMode = Mathf.Clamp01(repairMode);
            for (int i = 0; i < wagons.Count; i++)
            {
                GameObject vis = wagons[i].VisualGo;
                if (vis == null) continue;
                Animation[] anims = vis.GetComponentsInChildren<Animation>(true);
                if (anims == null || anims.Length == 0) continue;

                for (int a = 0; a < anims.Length; a++)
                {
                    Animation anim = anims[a];
                    if (anim == null) continue;

                    string clipName = null;
                    if (repairType == 1 && anim.GetClip("edk300_bashnya_low") != null) clipName = "edk300_bashnya_low";
                    else if (anim.GetClip("edk300_bashnya") != null) clipName = "edk300_bashnya";
                    else if (anim.GetClip("kmp65m") != null) clipName = "kmp65m";

                    if (string.IsNullOrEmpty(clipName)) continue;

                    AnimationState st = anim[clipName];
                    if (st == null) continue;

                    if (!anim.enabled) anim.enabled = true;
                    if (clampedMode <= 0.001f)
                    {
                        anim.Rewind(clipName);
                        anim.Play(clipName);
                        st.speed = 0f;
                        st.normalizedTime = 0f;
                        anim.Sample();
                        anim.Stop();
                    }
                    else
                    {
                        anim.Play(clipName);
                        st.enabled = true;
                        st.weight = 1f;
                        st.speed = 0f;
                        st.normalizedTime = clampedMode;
                        anim.Sample();
                    }
                }
            }
        }

        private void TriggerCrashEffects()
        {
            if (wagons.Count == 0 || wagons[0].Container == null) return;
            try
            {
                if (Crash_FX.FX != null)
                {
                    Vector3 pt = wagons[0].Container.position + Vector3.up * 1.5f;
                    Crash_FX.FX.set_to_gamobject(wagons[0].Container.gameObject, pt, 1f);
                }
            }
            catch
            {
            }
            UpdateMinimapMarkerColor();
            TryArmColliders();
        }

        private void UpdateMinimapMarkerColor()
        {
            Color c;
            if (TrainSlot == 0)
            {
                c = PlayerColors.For(PlayerId);
            }
            else if (Collided)
            {
                c = new Color(0.75f, 0.2f, 0.1f, 1f);
            }
            else if (!AccessOpen)
            {
                c = new Color(0.85f, 0.45f, 0.2f, 1f);
            }
            else if (Switchable)
            {
                c = new Color(0.3f, 0.85f, 0.45f, 1f);
            }
            else
            {
                c = new Color(0.55f, 0.55f, 0.65f, 1f);
            }

            ApplyMinimapTint(wagons, c);
        }

        public static void ApplyMinimapTint(List<GhostWagon> targetWagons, Color color)
        {
            if (targetWagons == null) return;
            int colorId = Shader.PropertyToID("_Color");
            for (int i = 0; i < targetWagons.Count; i++)
            {
                Renderer r = targetWagons[i].MinimapRenderer;
                if (r == null) continue;
                SharedPropBlock.Clear();
                r.GetPropertyBlock(SharedPropBlock);
                SharedPropBlock.SetColor(colorId, color);
                r.SetPropertyBlock(SharedPropBlock);
            }
        }

        private void ApplyLights(bool headlights, bool insideLights, bool reversed)
        {
            ApplyLights(wagons, headlights, insideLights, reversed);
        }

        public static void ApplyLights(List<GhostWagon> targetWagons, bool headlights, bool insideLights, bool reversed)
        {
            if (targetWagons == null) return;
            int emissionId = Shader.PropertyToID("_Emission");
            Color emissionColor = insideLights ? new Color(1f, 0.85f, 0.55f, 1f) : Color.black;

            for (int i = 0; i < targetWagons.Count; i++)
            {
                GhostWagon w = targetWagons[i];
                bool isFirst = i == 0;
                bool isLast = i == targetWagons.Count - 1;

                bool showForwardHead = headlights && isFirst && (!reversed || w.LightBackward == null);
                bool showBackwardHead = headlights && isFirst && reversed && w.LightBackward != null;
                SetLightObjectState(w.LightForward, showForwardHead);
                SetLightObjectState(w.LightBackward, showBackwardHead);

                bool showForwardTail = headlights && isLast && (!reversed || w.TailBackward == null);
                bool showBackwardTail = headlights && isLast && reversed && w.TailBackward != null;
                SetLightObjectState(w.TailForward, showForwardTail);
                SetLightObjectState(w.TailBackward, showBackwardTail);

                if (w.TrainRenderers != null)
                {
                    for (int j = 0; j < w.TrainRenderers.Length; j++)
                    {
                        Renderer r = w.TrainRenderers[j];
                        if (r == null) continue;
                        SharedPropBlock.Clear();
                        r.GetPropertyBlock(SharedPropBlock);
                        SharedPropBlock.SetColor(emissionId, emissionColor);
                        r.SetPropertyBlock(SharedPropBlock);
                    }
                }
            }
        }

        private static void SetLightObjectState(GameObject obj, bool active)
        {
            if (obj == null) return;
            obj.SetActive(active);
            Light[] lights = obj.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i] != null) lights[i].enabled = active;
            }
        }

        private static void ApplyWagonState(GhostWagon wagon, WagonTransform a, WagonTransform b, float t)
        {
            if (wagon.VisualGo != null) LanManager.ApplyCargo(wagon.VisualGo.transform, b.Cargo);
            if (wagon.Wheels != null && a.Wheels != null && b.Wheels != null)
            {
                int n = Mathf.Min(wagon.Wheels.Length, Mathf.Min(a.Wheels.Length, b.Wheels.Length));
                for (int j = 0; j < n; j++)
                {
                    Transform wheel = wagon.Wheels[j].WheelTransform;
                    if (wheel != null) wheel.localRotation = Quaternion.Slerp(a.Wheels[j], b.Wheels[j], t);
                }
            }
            Animator animator = wagon.TrackRepairAnimator;
            if (animator != null && animator.isActiveAndEnabled)
            {
                animator.SetFloat(StrelaAnimHash, Mathf.Lerp(a.Boom, b.Boom, t) / 255f);
                animator.SetFloat(ReloadAnimHash, Mathf.Lerp(a.Reload, b.Reload, t) / 255f);
                animator.Update(0f);
            }
        }

        public void Update()
        {
            if (suspended) return;
            PlayerSnapshot from;
            PlayerSnapshot to;
            float t;
            if (!buffer.Sample(Time.realtimeSinceStartup - interpolationDelay, out from, out to, out t))
            {
                return;
            }
            if (from.Wagons == null || to.Wagons == null) return;

            int count = Mathf.Min(wagons.Count, Mathf.Min(from.Wagons.Length, to.Wagons.Length));
            float clampedT = Mathf.Clamp01(t);
            if (Mathf.Abs(to.Speed) <= 0.01f) t = clampedT;
            for (int i = 0; i < count; i++)
            {
                GhostWagon wagon = wagons[i];
                if (wagon.Container == null) continue;

                WagonTransform a = from.Wagons[i];
                WagonTransform b = to.Wagons[i];
                Vector3 position = t > 0f ? Vector3.LerpUnclamped(a.Position, b.Position, t) : a.Position;
                Quaternion rotation = t > 0f ? Quaternion.Slerp(a.Rotation, b.Rotation, clampedT) : a.Rotation;

                Vector3 prevPos = wagon.Container.position;
                float dtFrame = Time.deltaTime;
                if (wagon.HasPrevPos && dtFrame > 0.0001f)
                {
                    wagon.Velocity = (position - prevPos) / dtFrame;
                }
                wagon.Container.SetPositionAndRotation(position, rotation);

                ApplyWagonState(wagon, a, b, clampedT);
                if (wagon.HasPrevPos)
                {
                    Vector3 delta = position - prevPos;
                    if (a.Wheels == null && delta.sqrMagnitude < 25f && wagon.Wheels != null && wagon.Wheels.Length > 0)
                    {
                        float shift = Vector3.Dot(delta, wagon.Container.forward);
                        if (Mathf.Abs(shift) > 0.00001f)
                        {
                            for (int w = 0; w < wagon.Wheels.Length; w++)
                            {
                                GhostWheelEntry we = wagon.Wheels[w];
                                if (we.WheelTransform == null) continue;
                                float circumference = (we.Diameter > 0.01f ? we.Diameter : 1f) * Mathf.PI;
                                we.WheelTransform.Rotate(Vector3.right, (shift / circumference) * 360f);
                            }
                        }
                    }
                }
                else
                {
                    wagon.HasPrevPos = true;
                }

                if (wagon.SmokeEntries != null && wagon.SmokeEntries.Length > 0)
                {
                    bool shouldEmitSmoke = !Collided && (TrainSlot == 0 || Mathf.Abs(CurrentSpeed) > 0.25f);
                    float koef = Mathf.Clamp01(Mathf.Abs(CurrentSpeed) / 22f);
                    UpdateSmokeEntries(ref wagon.SmokeEntries, shouldEmitSmoke, koef, wagon.Velocity);
                }

                if (wagon.DoorsTrans != null && wagon.DoorsTrans.Length > 0)
                {
                    float fromAnim = (from.WagonDoorAnims != null && i < from.WagonDoorAnims.Length)
                        ? (from.WagonDoorAnims[i] / 255f)
                        : from.DoorAnim;
                    float toAnim = (to.WagonDoorAnims != null && i < to.WagonDoorAnims.Length)
                        ? (to.WagonDoorAnims[i] / 255f)
                        : to.DoorAnim;
                    float anim = Mathf.Lerp(fromAnim, toAnim, clampedT);

                    int side = (to.WagonDoorSides != null && i < to.WagonDoorSides.Length)
                        ? to.WagonDoorSides[i]
                        : to.StationSide;
                    if (side == 0 && from.WagonDoorSides != null && i < from.WagonDoorSides.Length)
                    {
                        side = from.WagonDoorSides[i];
                    }
                    bool closing = toAnim < fromAnim || (to.Doors && anim < 0.999f);
                    ApplyDoorAnimation(wagon, anim, side, closing);
                }
            }

            if (!collidersArmed && count > 0)
            {
                TryArmColliders();
            }
        }

        public static void ApplyDoorAnimation(GhostWagon w, float anim, int stationSide, bool closing)
        {
            if (w.LastDoorAnim >= 0f && Mathf.Abs(anim - w.LastDoorAnim) < 0.002f)
            {
                return;
            }

            if (anim <= 0.002f)
            {
                for (int d = 0; d < w.DoorsTrans.Length; d++)
                {
                    if (w.DoorsTrans[d] == null) continue;
                    w.DoorsTrans[d].localPosition = w.DoorStartPos[d];
                    w.DoorsTrans[d].localRotation = Quaternion.identity;
                }
                w.LastDoorAnim = 0f;
                return;
            }

            bool isClosing = closing || (w.LastDoorAnim >= 0f && anim < w.LastDoorAnim);
            w.LastDoorAnim = anim;

            for (int d = 0; d < w.DoorsTrans.Length; d++)
            {
                Transform dt = w.DoorsTrans[d];
                if (dt == null) continue;

                bool shouldMove;
                if (!isClosing)
                {
                    shouldMove = (stationSide == 0 || w.DoorsSide[d] == stationSide);
                }
                else
                {
                    shouldMove = (w.DoorOpenType == 1)
                        ? (dt.localRotation != Quaternion.identity)
                        : (dt.localPosition != w.DoorStartPos[d]);
                    if (!shouldMove && (stationSide == 0 || w.DoorsSide[d] == stationSide))
                    {
                        shouldMove = true;
                    }
                }

                if (!shouldMove) continue;

                switch (w.DoorOpenType)
                {
                    case 0:
                        dt.localPosition = Vector3.Lerp(w.DoorStartPos[d], w.DoorEndPos[d], anim);
                        break;
                    case 1:
                        dt.localRotation = Quaternion.Lerp(Quaternion.identity, w.DoorMult[d] > 0f ? DoorRot : DoorRotInverse, anim);
                        break;
                    case 2:
                        float t1 = Mathf.InverseLerp(0f, 0.33f, anim);
                        float t2 = Mathf.InverseLerp(0.33f, 1f, anim);
                        dt.localPosition = Vector3.Lerp(Vector3.zero, w.DoorOutsidePos[d], t1) +
                                           Vector3.Lerp(w.DoorStartPos[d], w.DoorEndPos[d], t2);
                        break;
                }
            }
        }

        public void Dispose()
        {
            if (root != null)
            {
                UnityEngine.Object.Destroy(root);
            }
            wagons.Clear();
            buffer.Clear();
            currentVisualNames = new string[0];
            currentTrainName = "";
            collidersArmed = false;
        }

        private bool NeedsRebuild(PlayerSnapshot snapshot)
        {
            if (snapshot.Wagons.Length != wagons.Count) return true;

            string incomingTrain = snapshot.TrainName ?? "";
            if (!string.Equals(currentTrainName, incomingTrain, StringComparison.Ordinal)) return true;

            if (snapshot.WagonVisualNames != null)
            {
                if (currentVisualNames == null || currentVisualNames.Length != snapshot.Wagons.Length) return true;
                for (int i = 0; i < snapshot.Wagons.Length; i++)
                {
                    string incoming = i < snapshot.WagonVisualNames.Length ? (snapshot.WagonVisualNames[i] ?? "") : "";
                    if (wagons[i].Container == null ||
                        !string.Equals(currentVisualNames[i], incoming, StringComparison.Ordinal)) return true;
                }
            }
            return false;
        }

        public static void ClearCrashFxFromObject(GameObject obj)
        {
            if (obj == null) return;
            Smoke_Crash[] smokes = obj.GetComponentsInChildren<Smoke_Crash>(true);
            for (int i = 0; i < smokes.Length; i++)
            {
                Smoke_Crash sc = smokes[i];
                if (sc == null) continue;
                ParticleSystem ps = sc.GetComponent<ParticleSystem>();
                if (ps != null)
                {
                    ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                }
                sc.enabled = false;
                sc.gameObject.SetActive(false);
                if (Crash_FX.FX != null)
                {
                    sc.transform.SetParent(Crash_FX.FX.transform, false);
                }
                else
                {
                    sc.transform.SetParent(null, false);
                }
            }
        }

        private void ClearCrashEffects()
        {
            for (int i = 0; i < wagons.Count; i++)
            {
                if (wagons[i].Container != null)
                {
                    ClearCrashFxFromObject(wagons[i].Container.gameObject);
                }
            }
        }

        private void ClearWagons()
        {
            ClearCrashEffects();
            for (int i = 0; i < wagons.Count; i++)
            {
                if (wagons[i].Container != null)
                {
                    UnityEngine.Object.Destroy(wagons[i].Container.gameObject);
                }
            }
            wagons.Clear();
            currentVisualNames = new string[0];
            collidersArmed = false;
        }

        private void RebuildWagons(PlayerSnapshot snapshot)
        {
            ClearWagons();
            buffer.Clear();

            currentTrainName = snapshot.TrainName ?? "";
            int count = snapshot.Wagons.Length;
            currentVisualNames = new string[count];

            string lastValidDescriptor = "";
            for (int i = 0; i < count; i++)
            {
                string descriptor = (snapshot.WagonVisualNames != null && i < snapshot.WagonVisualNames.Length)
                    ? (snapshot.WagonVisualNames[i] ?? "")
                    : "";
                currentVisualNames[i] = descriptor;

                GhostWagon wagon = CreateWagon(i, currentTrainName, descriptor, count, PrefabCache);
                if (wagon == null && !string.IsNullOrEmpty(lastValidDescriptor))
                {
                    wagon = CreateWagon(i, currentTrainName, lastValidDescriptor, count, PrefabCache);
                }
                if (wagon == null)
                {
                    wagon = CreateWagon(i, currentTrainName, "", count, PrefabCache);
                }
                if (wagon == null) continue;
                if (!string.IsNullOrEmpty(descriptor)) lastValidDescriptor = descriptor;
                wagon.Container.SetPositionAndRotation(snapshot.Wagons[i].Position, snapshot.Wagons[i].Rotation);
                wagons.Add(wagon);
            }

            UpdateMinimapMarkerColor();
            TryArmColliders();
        }

        public static GhostWagon CreateAiWagonVisual(
            Transform parentRoot,
            int index,
            string trainName,
            string descriptor,
            int totalCount,
            MainTrain fallbackTemplate,
            DummyTrain ownerAi,
            byte doorOpenType)
        {
            GhostWagon w = CreateWagonInternal(
                parentRoot,
                index,
                trainName,
                descriptor,
                totalCount,
                PrefabCache,
                fallbackTemplate,
                0,
                0,
                null,
                false,
                ownerAi,
                true);
            if (w != null && w.DoorsTrans != null)
            {
                w.DoorOpenType = doorOpenType;
            }
            return w;
        }

        private GhostWagon CreateWagon(
            int index,
            string trainName,
            string descriptor,
            int totalCount,
            Dictionary<string, GameObject> prefabAssets)
        {
            return CreateWagonInternal(
                root.transform,
                index,
                trainName,
                descriptor,
                totalCount,
                prefabAssets,
                fallbackTemplate,
                PlayerId,
                TrainSlot,
                this,
                false,
                null,
                false);
        }

        private static GhostWagon CreateWagonInternal(
            Transform parentRoot,
            int index,
            string trainName,
            string descriptor,
            int totalCount,
            Dictionary<string, GameObject> prefabAssets,
            MainTrain fallbackTemplate,
            int playerId,
            byte trainSlot,
            GhostTrain ownerGhost,
            bool enableCollidersNow,
            DummyTrain ownerAi,
            bool isAiPuppet)
        {
            string rbName;
            string childName;
            string meshName;
            string texName;
            int texVersion;
            string wagonSource;
            Color32? wagonColor;
            ParseWagonDescriptor(descriptor, out rbName, out childName, out meshName, out texName, out texVersion, out wagonSource, out wagonColor);

            string effectiveTrain = !string.IsNullOrEmpty(wagonSource) ? wagonSource : (trainName ?? "");
            if (IsRuntimePoolOrGenericTrainName(effectiveTrain)) effectiveTrain = "";

            Rigidbody sourceRb = null;
            Transform sourceVisual = null;
            bool fromPrefab = false;
            int sceneScore = 0;

            // 1. Search existing wagons in the scene by body mesh / texture / non-generic object name.
            if (!string.IsNullOrEmpty(descriptor))
            {
                sceneScore = FindInScene(rbName, childName, meshName, texName, texVersion, out sourceRb, out sourceVisual);
            }

            // 2. Prefer the exact source prefab asset unless the scene already has a multi-signal match (>= 120).
            GameObject loadedAsset = null;
            int prefabScore = 0;
            bool preferRig = effectiveTrain.IndexOf("s68", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                effectiveTrain.IndexOf("dgku", System.StringComparison.OrdinalIgnoreCase) >= 0;
            if ((preferRig || sceneScore < 120) && !string.IsNullOrEmpty(effectiveTrain))
            {
                loadedAsset = LoadTrainPrefabAsset(effectiveTrain, prefabAssets);
                if (loadedAsset != null)
                {
                    Rigidbody prefabRb;
                    Transform prefabVisual;
                    prefabScore = FindInHierarchy(loadedAsset, rbName, childName, meshName, index, out prefabRb, out prefabVisual);
                    if (prefabVisual != null && (sourceVisual == null || (preferRig && prefabScore >= 30) || prefabScore >= 100 || (prefabScore >= 30 && sceneScore < 100)))
                    {
                        sourceRb = prefabRb;
                        sourceVisual = prefabVisual;
                        fromPrefab = true;
                    }
                }
            }

            // 2b. Secondary texture-only scene lookup when mesh/prefab resolution failed, before falling back to local player's train.
            if (sourceVisual == null && !string.IsNullOrEmpty(texName))
            {
                sceneScore = FindInSceneByTexture(texName, texVersion, out sourceRb, out sourceVisual);
            }

            // 3. Fallback to the local player's train template.
            bool usedFallback = false;
            if (sourceVisual == null && fallbackTemplate != null)
            {
                FindInTemplateInternal(fallbackTemplate, index, totalCount, out sourceRb, out sourceVisual);
                usedFallback = true;
            }

            if ((usedFallback || (LanManager.Instance != null && LanManager.Instance.Verbose)) && LanManager.LogAction != null)
            {
                LanManager.LogAction("[Ghost " + playerId + " s" + trainSlot + "] wagon[" + index + "] train='" + trainName +
                    "' effective='" + effectiveTrain + "' desc='" + descriptor + "' sceneScore=" + sceneScore +
                    " asset=" + (loadedAsset != null) + " prefabScore=" + prefabScore +
                    " fromPrefab=" + fromPrefab + " fallback=" + usedFallback);
            }

            if (sourceVisual == null) return null;

            GameObject container = new GameObject("wagon_" + index);
            container.SetActive(false);
            container.transform.SetParent(parentRoot, false);

            GameObject visual = UnityEngine.Object.Instantiate(sourceVisual.gameObject, container.transform, false);
            visual.name = sourceVisual.gameObject.name;
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale = sourceVisual.localScale;
            visual.SetActive(true);

            GhostWagon wagon = new GhostWagon();
            TrainCollisionMain sourceTc = sourceRb != null ? sourceRb.GetComponent<TrainCollisionMain>() : null;
            CollectSpecialEffectsBeforeStrip(wagon, container, visual, sourceRb, sourceTc);
            StripGameplayComponents(visual);
            if (wagon.SnowplowAnimators != null)
            {
                for (int a = 0; a < wagon.SnowplowAnimators.Length; a++)
                {
                    if (wagon.SnowplowAnimators[a] != null) wagon.SnowplowAnimators[a].enabled = true;
                }
            }
            if (wagon.TrackRepairAnimator != null && !wagon.TrackRepairAnimator.enabled)
            {
                wagon.TrackRepairAnimator.enabled = true;
            }

            if (fromPrefab)
            {
                ApplyFallbackTextures(visual, texName, texVersion, rbName, effectiveTrain, wagonColor);
            }
            else
            {
                CopyMaterialPropertyBlocks(sourceVisual.gameObject, visual);
                int sourceTexVer = GetSourceTextureVersion(sourceRb);
                int visualTexVer = DetectVisualTextureVersion(visual, sourceTexVer);
                string copiedTexName = GetPrimaryTextureName(visual);
                bool versionDiffers = texVersion >= 0 && visualTexVer != texVersion;
                bool texDiffers = !string.IsNullOrEmpty(texName) &&
                    !string.Equals(copiedTexName, texName, StringComparison.Ordinal);

                if (string.IsNullOrEmpty(copiedTexName) || versionDiffers || texDiffers || wagonColor.HasValue)
                {
                    ApplyFallbackTextures(visual, texName, texVersion, rbName, effectiveTrain, wagonColor);
                }
            }

            // Physics & collision setup on container.
            Rigidbody body = container.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.None;
            if (sourceRb != null && sourceRb.mass > 0.01f)
            {
                body.mass = sourceRb.mass;
            }

            // TrainCollisionMain with ftcur = null prevents NullReferenceException in MainTrain.connect_possibility_check().
            TrainCollisionMain tc = container.AddComponent<TrainCollisionMain>();
            tc.enabled = false;
            tc.ftcur = null;
            tc.dt = ownerAi;
            tc.is_dt_train = isAiPuppet;
            tc.is_mt_train = false;
            tc.collision_type = (byte)(isAiPuppet ? 2 : 0);
            tc.index = index;
            if (sourceTc != null)
            {
                tc.first_axis = sourceTc.first_axis;
                tc.second_axis = sourceTc.second_axis;
                tc.third_axis = sourceTc.third_axis;
                tc.mass = sourceTc.mass;
                tc.repair_mode_sign = sourceTc.repair_mode_sign != 0f ? sourceTc.repair_mode_sign : 1f;
            }
            else
            {
                tc.repair_mode_sign = 1f;
            }
            if (wagon.CraneTurrets != null && wagon.CraneTurrets.Length > 0)
            {
                TrainCollisionMain[] checkArr = new TrainCollisionMain[] { tc };
                for (int c = 0; c < wagon.CraneTurrets.Length; c++)
                {
                    Bashnya turret = wagon.CraneTurrets[c];
                    if (turret == null) continue;
                    turret.tc_to_check = checkArr;
                    if (turret.LookTo == null)
                    {
                        turret.enabled = false;
                    }
                    else if (!turret.LookTo.IsChildOf(visual.transform))
                    {
                        Vector3 localOffset = sourceVisual != null
                            ? sourceVisual.InverseTransformPoint(turret.LookTo.position)
                            : turret.LookTo.localPosition;
                        float distSq = (localOffset - turret.transform.localPosition).sqrMagnitude;
                        if (distSq < 1f || distSq > 1600f)
                        {
                            turret.ForceSetRotation();
                            turret.enabled = false;
                        }
                        else
                        {
                            GameObject lookProxy = new GameObject(turret.LookTo.name);
                            lookProxy.transform.SetParent(container.transform, false);
                            lookProxy.transform.localPosition = localOffset;
                            turret.LookTo = lookProxy.transform;
                        }
                    }
                }
            }

            Collider[] colliders = CreateColliders(container, sourceRb, sourceVisual, visual);
            for (int i = 0; i < colliders.Length; i++)
            {
                colliders[i].enabled = enableCollidersNow;
            }

            if (!isAiPuppet && ownerGhost != null)
            {
                GhostWagonRef wagonRef = container.AddComponent<GhostWagonRef>();
                wagonRef.PlayerId = playerId;
                wagonRef.TrainSlot = trainSlot;
                wagonRef.WagonIndex = index;
                wagonRef.Owner = ownerGhost;
            }

            container.layer = isAiPuppet ? 0 : 2; // Layer 2 until armed for player ghosts
            container.SetActive(true);
            // Keep player GhostWagons untagged so horn_helper ignores them; AI wagons keep tag="wagon".
            container.tag = "wagon";

            if (wagon.TrackRepairAnimator != null)
            {
                wagon.TrackRepairAnimator.enabled = true;
                wagon.TrackRepairAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                wagon.TrackRepairAnimator.Rebind();
                wagon.TrackRepairAnimator.Update(0f);
            }

            wagon.Container = container.transform;
            wagon.VisualGo = visual;
            wagon.Body = body;
            wagon.CollisionMain = tc;
            wagon.Colliders = colliders;
            wagon.VisualName = descriptor;

            // Keep and size minimap_cube for ALL ghosts (both active players TrainSlot==0 and parked/AI/added wagons)
            Transform minimapCube = container.transform.Find("minimap_cube(Clone)");
            if (minimapCube == null)
            {
                for (int c = 0; c < container.transform.childCount; c++)
                {
                    Transform ch = container.transform.GetChild(c);
                    if (ch != visual.transform && ch.name.Contains("minimap_cube"))
                    {
                        minimapCube = ch;
                        break;
                    }
                }
            }
            if (minimapCube == null)
            {
                GameObject cubePrefab = Resources.Load<GameObject>("minimap_cube");
                if (cubePrefab != null)
                {
                    GameObject cubeGo = UnityEngine.Object.Instantiate(cubePrefab, container.transform, false);
                    minimapCube = cubeGo.transform;
                }
            }
            if (minimapCube != null)
            {
                if (sourceTc != null && (sourceTc.first_axis + sourceTc.second_axis + sourceTc.third_axis) > 1f)
                {
                    minimapCube.localPosition = new Vector3(0f, 3f, sourceTc.second_axis / 2f);
                    minimapCube.localScale = new Vector3(4f, 5f, Mathf.Max(4f, sourceTc.first_axis + sourceTc.second_axis + sourceTc.third_axis - 0.5f));
                }
                else
                {
                    BoxCollider primaryCol = colliders.Length > 0 ? (colliders[0] as BoxCollider) : null;
                    if (primaryCol != null)
                    {
                        minimapCube.localPosition = new Vector3(primaryCol.center.x, 3f, primaryCol.center.z);
                        minimapCube.localScale = new Vector3(4f, 5f, Mathf.Max(4f, primaryCol.size.z));
                    }
                }
                wagon.MinimapRenderer = minimapCube.GetComponent<Renderer>();
            }

            Light[] allLights = visual.GetComponentsInChildren<Light>(true);
            for (int i = 0; i < allLights.Length; i++)
            {
                if (allLights[i] != null) allLights[i].enabled = false;
            }
            wagon.LightForward = FindChildObject(visual.transform, "Light");
            wagon.LightBackward = FindChildObject(visual.transform, "Light_2");
            wagon.TailBackward = FindChildObject(visual.transform, "Light_Red");
            wagon.TailForward = FindChildObject(visual.transform, "Light_Red_2");
            SetLightObjectState(wagon.LightForward, false);
            SetLightObjectState(wagon.LightBackward, false);
            SetLightObjectState(wagon.TailForward, false);
            SetLightObjectState(wagon.TailBackward, false);

            wagon.TrainRenderers = CollectTrainRenderers(visual);
            ApplyEmissionTextures(wagon.TrainRenderers, texName, rbName);
            SetupDoors(wagon, visual, sourceRb, sourceTc, loadedAsset);
            return wagon;
        }

        private static void CollectSpecialEffectsBeforeStrip(
            GhostWagon wagon,
            GameObject container,
            GameObject visual,
            Rigidbody sourceRb,
            TrainCollisionMain sourceTc)
        {
            if (visual == null) return;

            List<ParticleSystem> cleanerList = null;
            List<float> cleanerRates = null;
            HashSet<ParticleSystem> cleanerSeen = null;

            RailDirtCleaner[] cleaners = visual.GetComponentsInChildren<RailDirtCleaner>(true);
            for (int i = 0; i < cleaners.Length; i++)
            {
                RailDirtCleaner rdc = cleaners[i];
                if (rdc == null) continue;
                ParticleSystem[] pss = rdc.GetComponentsInChildren<ParticleSystem>(true);
                if (pss == null || pss.Length == 0) continue;
                if (cleanerList == null)
                {
                    cleanerList = new List<ParticleSystem>(pss.Length);
                    cleanerRates = new List<float>(pss.Length);
                    cleanerSeen = new HashSet<ParticleSystem>();
                }
                for (int j = 0; j < pss.Length; j++)
                {
                    ParticleSystem ps = pss[j];
                    if (ps == null || !cleanerSeen.Add(ps)) continue;
                    float r = 120f;
                    if (ps.name.Contains("Spray Particle System 1") && rdc.sprayParticles1rate > 0.01f) r = rdc.sprayParticles1rate;
                    else if (ps.name.Contains("Spray Particle System 2") && rdc.sprayParticles2rate > 0.01f) r = rdc.sprayParticles2rate;
                    else if (ps.name.Contains("Foggy") && rdc.foggyParticlesrate > 0.01f) r = rdc.foggyParticlesrate;
                    else if (ps.emission.rateOverTime.constant > 0.01f) r = ps.emission.rateOverTime.constant;
                    cleanerList.Add(ps);
                    cleanerRates.Add(r);
                }
            }

            Snowplow[] snowplows = visual.GetComponentsInChildren<Snowplow>(true);
            List<ParticleSystem> snowplowFxList = null;
            HashSet<ParticleSystem> snowplowSeen = null;
            for (int i = 0; i < snowplows.Length; i++)
            {
                if (snowplows[i] == null) continue;
                ParticleSystem[] pss = snowplows[i].GetComponentsInChildren<ParticleSystem>(true);
                if (pss == null || pss.Length == 0) continue;
                if (snowplowFxList == null)
                {
                    snowplowFxList = new List<ParticleSystem>(pss.Length);
                    snowplowSeen = new HashSet<ParticleSystem>();
                }
                for (int j = 0; j < pss.Length; j++)
                {
                    ParticleSystem ps = pss[j];
                    if (ps != null && snowplowSeen.Add(ps)) snowplowFxList.Add(ps);
                }
            }

            Transform[] transforms = visual.GetComponentsInChildren<Transform>(true);
            List<ParticleSystem> grinderList = null;
            for (int i = 0; i < transforms.Length; i++)
            {
                Transform t = transforms[i];
                if (t == null) continue;
                string tName = t.name;

                if (tName.Contains("Spray Particle System 1") || tName.Contains("Spray Particle System 2") ||
                    (tName.Contains("Foggy Particle System") && t.GetComponentInParent<Snowplow>() == null &&
                     (t.parent == null || !string.Equals(t.parent.name, "Dynamic_System", StringComparison.OrdinalIgnoreCase))))
                {
                    ParticleSystem ps = t.GetComponent<ParticleSystem>();
                    if (ps != null)
                    {
                        if (cleanerList == null)
                        {
                            cleanerList = new List<ParticleSystem>(3);
                            cleanerRates = new List<float>(3);
                            cleanerSeen = new HashSet<ParticleSystem>();
                        }
                        if (cleanerSeen.Add(ps))
                        {
                            float r = ps.emission.rateOverTime.constant > 0.01f
                                ? ps.emission.rateOverTime.constant
                                : (tName.Contains("Foggy") ? 60f : 150f);
                            cleanerList.Add(ps);
                            cleanerRates.Add(r);
                        }
                    }
                }
                else if (tName.Contains("rshp48_telejka_shlifovalka") ||
                         string.Equals(tName, "Sparkles Dust Particle System", StringComparison.OrdinalIgnoreCase))
                {
                    ParticleSystem[] pss = t.GetComponentsInChildren<ParticleSystem>(true);
                    if (pss != null && pss.Length > 0)
                    {
                        if (grinderList == null) grinderList = new List<ParticleSystem>(pss.Length);
                        for (int j = 0; j < pss.Length; j++)
                        {
                            if (pss[j] != null) grinderList.Add(pss[j]);
                        }
                    }
                }
                else if (string.Equals(tName, "Dynamic_System", StringComparison.OrdinalIgnoreCase))
                {
                    ParticleSystem[] pss = t.GetComponentsInChildren<ParticleSystem>(true);
                    if (pss != null && pss.Length > 0)
                    {
                        if (snowplowFxList == null)
                        {
                            snowplowFxList = new List<ParticleSystem>(pss.Length);
                            snowplowSeen = new HashSet<ParticleSystem>();
                        }
                        for (int j = 0; j < pss.Length; j++)
                        {
                            if (pss[j] != null && snowplowSeen.Add(pss[j])) snowplowFxList.Add(pss[j]);
                        }
                    }
                }
            }

            if (cleanerList != null)
            {
                wagon.RailCleanerParticles = cleanerList.ToArray();
                wagon.RailCleanerParticleRates = cleanerRates.ToArray();
            }
            if (grinderList != null) wagon.GrinderParticles = grinderList.ToArray();
            if (snowplowFxList != null) wagon.SnowplowParticles = snowplowFxList.ToArray();

            Transform plug1 = visual.transform.Find("Plug_1");
            Transform plug2 = visual.transform.Find("Plug_2");
            if (plug1 != null || plug2 != null)
            {
                List<Animator> spAnims = new List<Animator>(4);
                string[] paths = { "sdpm2_plug", "sdpm2_plug_niz" };
                Transform[] plugs = { plug1, plug2 };
                for (int p = 0; p < plugs.Length; p++)
                {
                    if (plugs[p] == null) continue;
                    for (int k = 0; k < paths.Length; k++)
                    {
                        Transform sub = plugs[p].Find(paths[k]);
                        Animator a = sub != null ? sub.GetComponent<Animator>() : null;
                        if (a != null)
                        {
                            a.enabled = true;
                            spAnims.Add(a);
                        }
                    }
                }
                if (spAnims.Count > 0) wagon.SnowplowAnimators = spAnims.ToArray();
            }

            if (container != null && sourceRb != null)
            {
                TrainCollisionMain rbTc = sourceTc ?? sourceRb.GetComponent<TrainCollisionMain>();
                if (rbTc != null && rbTc.track_repair_wagon)
                {
                    Animator srcAnim = sourceRb.GetComponent<Animator>();
                    if (srcAnim != null && srcAnim.runtimeAnimatorController != null)
                    {
                        Animator ghostAnim = container.AddComponent<Animator>();
                        ghostAnim.runtimeAnimatorController = srcAnim.runtimeAnimatorController;
                        ghostAnim.avatar = srcAnim.avatar;
                        ghostAnim.enabled = true;
                        wagon.TrackRepairAnimator = ghostAnim;
                    }
                    else
                    {
                        Animator visAnim = visual.GetComponentInChildren<Animator>(true);
                        if (visAnim != null && visAnim.runtimeAnimatorController != null)
                        {
                            visAnim.enabled = true;
                            wagon.TrackRepairAnimator = visAnim;
                        }
                    }
                }
            }

            Train_Wheel[] wheels = visual.GetComponentsInChildren<Train_Wheel>(true);
            if (wheels != null && wheels.Length > 0)
            {
                List<GhostWheelEntry> wheelList = new List<GhostWheelEntry>(wheels.Length);
                for (int i = 0; i < wheels.Length; i++)
                {
                    if (wheels[i] == null) continue;
                    wheelList.Add(new GhostWheelEntry
                    {
                        WheelTransform = wheels[i].transform,
                        Diameter = wheels[i].diameter > 0.01f ? wheels[i].diameter : 1f
                    });
                }
                if (wheelList.Count > 0) wagon.Wheels = wheelList.ToArray();
            }

            Bashnya[] turrets = visual.GetComponentsInChildren<Bashnya>(true);
            if (turrets != null && turrets.Length > 0)
            {
                wagon.CraneTurrets = turrets;
            }

            Smoke_Diesel[] smokes = visual.GetComponentsInChildren<Smoke_Diesel>(true);
            if (smokes != null && smokes.Length > 0)
            {
                List<GhostSmokeEntry> smokeList = new List<GhostSmokeEntry>(smokes.Length);
                for (int i = 0; i < smokes.Length; i++)
                {
                    Smoke_Diesel sd = smokes[i];
                    if (sd == null) continue;
                    ParticleSystem ps = sd.GetComponent<ParticleSystem>();
                    if (ps == null) continue;
                    Color32 cMin = sd.set_color_to_black
                        ? new Color32(0, 0, 0, sd.Color_Min.a)
                        : sd.Color_Min;
                    Color32 cMax = sd.set_color_to_black
                        ? new Color32(0, 0, 0, sd.Color_Max.a)
                        : sd.Color_Max;
                    smokeList.Add(new GhostSmokeEntry
                    {
                        Ps = ps,
                        RateMin = sd.Rate_Min,
                        RateMax = sd.Rate_Max,
                        SpeedMin = sd.Speed_Min,
                        SpeedMax = sd.Speed_Max,
                        SizeMin = sd.Size_Min,
                        SizeMax = sd.Size_Max,
                        LifeMin = sd.Life_Min,
                        LifeMax = sd.Life_Max,
                        InheritMult = sd.inheritMult,
                        ColorMin = cMin,
                        ColorMax = cMax,
                        Active = false
                    });
                }
                if (smokeList.Count > 0) wagon.SmokeEntries = smokeList.ToArray();
            }
        }

        private static void UpdateSmokeEntries(ref GhostSmokeEntry[] entries, bool active, float koef, Vector3 velocity)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                ParticleSystem ps = entries[i].Ps;
                if (ps == null) continue;
                ParticleSystem.EmissionModule em = ps.emission;
                if (active)
                {
                    if (!ps.gameObject.activeSelf) ps.gameObject.SetActive(true);
                    em.enabled = true;
                    em.rateOverTime = Mathf.Lerp(entries[i].RateMin, entries[i].RateMax, koef);
                    ParticleSystem.MainModule main = ps.main;
                    main.startSize = Mathf.Lerp(entries[i].SizeMin, entries[i].SizeMax, koef);
                    main.startLifetime = Mathf.Lerp(entries[i].LifeMin, entries[i].LifeMax, koef);
                    main.startSpeedMultiplier = Mathf.Lerp(entries[i].SpeedMin, entries[i].SpeedMax, koef);
                    main.startColor = Color.Lerp(entries[i].ColorMin, entries[i].ColorMax, koef);
                    ParticleSystem.VelocityOverLifetimeModule vel = ps.velocityOverLifetime;
                    vel.x = velocity.x * entries[i].InheritMult;
                    vel.y = velocity.y * entries[i].InheritMult;
                    vel.z = velocity.z * entries[i].InheritMult;
                    if (!ps.isPlaying) ps.Play(true);
                    entries[i].Active = true;
                }
                else if (entries[i].Active || ps.isPlaying)
                {
                    em.enabled = false;
                    em.rateOverTime = 0f;
                    if (ps.isPlaying) ps.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    entries[i].Active = false;
                }
            }
        }

        private static void SetupDoors(
            GhostWagon wagon,
            GameObject visual,
            Rigidbody sourceRb,
            TrainCollisionMain sourceTc,
            GameObject loadedAsset)
        {
            Transform doorsRoot = visual.transform.Find("doors");
            if (doorsRoot == null) return;

            bool allowDoors = false;
            byte doorOpenType = 0;
            bool doorsSideInvert = false;
            float doorOpenAmpl = 0.45f;
            float doorOpenAmplMult = sourceTc != null ? sourceTc.door_open_ampl_mult : 1f;

            if (loadedAsset != null)
            {
                MainTrain pMt = loadedAsset.GetComponent<MainTrain>();
                FreeTrain pFt = loadedAsset.GetComponent<FreeTrain>();
                DummyTrain pDt = loadedAsset.GetComponent<DummyTrain>();
                if (pMt != null)
                {
                    allowDoors = pMt.allow_door_open;
                    doorOpenType = pMt.door_open_type;
                    doorsSideInvert = pMt.doors_side_invert;
                    doorOpenAmpl = pMt.door_open_ampl;
                }
                else if (pFt != null)
                {
                    allowDoors = pFt.allow_train_door_open;
                    doorOpenType = pFt.door_open_type;
                    doorsSideInvert = pFt.doors_side_invert;
                    doorOpenAmpl = pFt.door_open_ampl;
                }
                else if (pDt != null)
                {
                    allowDoors = true;
                    doorOpenType = pDt.door_open_type;
                    doorsSideInvert = pDt.doors_side_invert;
                    doorOpenAmpl = pDt.door_open_ampl;
                }
            }
            else if (sourceRb != null && sourceRb.transform.parent != null)
            {
                MainTrain sMt = sourceRb.GetComponentInParent<MainTrain>();
                FreeTrain sFt = sourceRb.GetComponentInParent<FreeTrain>();
                DummyTrain sDt = sourceRb.GetComponentInParent<DummyTrain>();
                if (sMt != null && sMt.allow_door_open)
                {
                    allowDoors = true;
                    doorOpenType = sMt.door_open_type;
                    doorsSideInvert = sMt.doors_side_invert;
                    doorOpenAmpl = sMt.door_open_ampl;
                }
                else if (sFt != null && sFt.allow_train_door_open)
                {
                    allowDoors = true;
                    doorOpenType = sFt.door_open_type;
                    doorsSideInvert = sFt.doors_side_invert;
                    doorOpenAmpl = sFt.door_open_ampl;
                }
                else if (sDt != null)
                {
                    allowDoors = true;
                    doorOpenType = sDt.door_open_type;
                    doorsSideInvert = sDt.doors_side_invert;
                    doorOpenAmpl = sDt.door_open_ampl;
                }
            }

            if (sourceTc != null && sourceTc.allow_door_open)
            {
                allowDoors = true;
            }
            if (!allowDoors) return;

            int count = 0;
            for (int i = 1; i <= 16; i++)
            {
                if (doorsRoot.Find("dver0" + i.ToString("D2")) != null) count++;
            }
            if (count == 0) return;

            Transform[] trans = new Transform[count];
            Vector3[] startPos = new Vector3[count];
            Vector3[] endPos = new Vector3[count];
            int[] sides = new int[count];
            Vector3[] outsidePos = new Vector3[count];
            float[] mults = new float[count];

            int totalByChild = 0;
            for (int j = 1; j <= doorsRoot.childCount; j++)
            {
                if (doorsRoot.Find("dver0" + j.ToString("D2")) != null) totalByChild++;
            }

            int idx = 0;
            for (int k = 1; k <= totalByChild && idx < count; k++)
            {
                Transform dt = doorsRoot.Find("dver0" + k.ToString("D2"));
                if (dt == null) continue;

                // Reset to closed start position if cloned from a wagon whose doors were open
                if (sourceTc != null && sourceTc.door_start_pos != null && idx < sourceTc.door_start_pos.Length)
                {
                    dt.localPosition = sourceTc.door_start_pos[idx];
                }
                dt.localRotation = Quaternion.identity;

                sides[idx] = 1;
                float dir = (idx % 2 != 0) ? -1f : 1f;
                if (k > totalByChild / 2)
                {
                    sides[idx] = -1;
                    dir = -dir;
                }
                if (doorsSideInvert)
                {
                    sides[idx] *= -1;
                    dir = -dir;
                }

                trans[idx] = dt;
                startPos[idx] = dt.localPosition;
                endPos[idx] = startPos[idx] + new Vector3(0f, 0f, doorOpenAmpl * dir * doorOpenAmplMult);
                mults[idx] = -dir * sides[idx];
                outsidePos[idx] = (dt.parent.localRotation.eulerAngles.y == 0f)
                    ? new Vector3(-0.1f * sides[idx], 0f, 0f)
                    : new Vector3(0.1f * sides[idx], 0f, 0f);
                idx++;
            }

            wagon.DoorsTrans = trans;
            wagon.DoorStartPos = startPos;
            wagon.DoorEndPos = endPos;
            wagon.DoorsSide = sides;
            wagon.DoorOutsidePos = outsidePos;
            wagon.DoorMult = mults;
            wagon.DoorOpenType = doorOpenType;
            wagon.LastDoorAnim = 0f;
        }

        private static GameObject FindChildObject(Transform root, string childName)
        {
            Transform t = root.Find(childName);
            return t != null ? t.gameObject : null;
        }

        private static Texture LoadCachedResourceTexture(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            Texture cached;
            if (TextureCache.TryGetValue(path, out cached)) return cached;
            Texture loaded = Resources.Load<Texture>(path);
            TextureCache[path] = loaded;
            return loaded;
        }

        private static void ApplyEmissionTextures(Renderer[] renderers, string preferredTexName, string rbName)
        {
            if (renderers == null || renderers.Length == 0) return;
            int illumId = Shader.PropertyToID("_Illum");

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;

                SharedPropBlock.Clear();
                r.GetPropertyBlock(SharedPropBlock);
                if (SharedPropBlock.GetTexture(illumId) != null) continue;

                string partTex = ResolveRendererTextureName(r, preferredTexName, rbName);
                Texture illum = null;
                if (!string.IsNullOrEmpty(partTex))
                {
                    illum = LoadCachedResourceTexture("textures/trains/emission/" + partTex + "_emission");
                }
                if (illum == null && !string.IsNullOrEmpty(preferredTexName))
                {
                    illum = LoadCachedResourceTexture("textures/trains/emission/" + preferredTexName + "_emission");
                }
                if (illum == null && !string.IsNullOrEmpty(rbName))
                {
                    illum = LoadCachedResourceTexture("textures/trains/emission/" + rbName + "_emission");
                }
                if (illum != null)
                {
                    SharedPropBlock.SetTexture(illumId, illum);
                    r.SetPropertyBlock(SharedPropBlock);
                }
            }
        }

        private static Renderer[] CollectTrainRenderers(GameObject visual)
        {
            Renderer[] all = visual.GetComponentsInChildren<Renderer>(true);
            List<Renderer> list = new List<Renderer>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                Renderer r = all[i];
                if (r == null || r.sharedMaterial == null) continue;
                if (!r.sharedMaterial.name.StartsWith("train")) continue;
                if (r.name.Contains("hull") || (r.transform.parent != null && r.transform.parent.name.Contains("hull"))) continue;
                list.Add(r);
            }
            return list.ToArray();
        }

        private static GameObject LoadTrainPrefabAsset(string trainName, Dictionary<string, GameObject> cache)
        {
            if (string.IsNullOrEmpty(trainName)) return null;
            string cleanName = trainName;
            int customIdx = cleanName.IndexOf("_custom_", StringComparison.Ordinal);
            if (customIdx > 0) cleanName = cleanName.Substring(0, customIdx);

            GameObject cached;
            if (cache.TryGetValue(cleanName, out cached)) return cached;

            GameObject asset = Resources.Load<GameObject>("prefab/" + cleanName);
            if (asset == null) asset = Resources.Load<GameObject>(cleanName);
            cache[cleanName] = asset;
            return asset;
        }

        private void TryArmColliders()
        {
            controls ctrl = controls.CTRL;
            MainTrain local = ctrl != null ? ctrl.train : null;
            if (local == null || local.wagon == null || local.Real_wagon_count <= 0) return;

            int localCount = Mathf.Min(local.Real_wagon_count, local.wagon.Length);
            const float minSqDist = 3.5f * 3.5f;

            for (int i = 0; i < wagons.Count; i++)
            {
                if (wagons[i].Container == null) continue;
                Vector3 gPos = wagons[i].Container.position;
                for (int j = 0; j < localCount; j++)
                {
                    Rigidbody lw = local.wagon[j];
                    if (lw == null) continue;
                    if ((lw.transform.position - gPos).sqrMagnitude < minSqDist)
                    {
                        return;
                    }
                }

                Collider[] overlaps = Physics.OverlapBox(
                    gPos + Vector3.up * 1.8f,
                    new Vector3(1.6f, 1.8f, 4f),
                    wagons[i].Container.rotation);
                for (int k = 0; k < overlaps.Length; k++)
                {
                    Collider ov = overlaps[k];
                    if (ov == null || ov.isTrigger) continue;
                    if (root != null && ov.transform.IsChildOf(root.transform)) continue;
                    Rigidbody ovRb = ov.attachedRigidbody;
                    if (ovRb != null)
                    {
                        // A parked train from a save can have a disabled MainTrain
                        // but active FreeTrain physics. Never arm inside its cars.
                        var tc = ovRb.GetComponent<TrainCollisionMain>();
                        if (tc != null && tc.collision_type == 1 && tc.ftcur != null &&
                            tc.ftcur.isActiveAndEnabled) return;
                        for (int j = 0; j < localCount; j++)
                        {
                            if (local.wagon[j] == ovRb)
                            {
                                return;
                            }
                        }
                    }
                }
            }

            collidersArmed = true;
            for (int i = 0; i < wagons.Count; i++)
            {
                if (TrainSlot >= 1 && wagons[i].Container != null)
                {
                    wagons[i].Container.gameObject.layer = 0;
                }
                Collider[] cols = wagons[i].Colliders;
                if (cols == null) continue;
                for (int j = 0; j < cols.Length; j++)
                {
                    if (cols[j] != null)
                    {
                        cols[j].isTrigger = false;
                        cols[j].enabled = true;
                    }
                }
            }
            if (TrainSlot >= 1)
            {
                UpdateMinimapMarkerColor();
            }
        }

        private static void EnsureSceneCache()
        {
            float now = Time.realtimeSinceStartup;
            if (SceneCache.Count > 0 && now - sceneCacheBuiltAt < 5f) return;

            SceneCache.Clear();
            sceneCacheBuiltAt = now;
            TrainCollisionMain[] all = UnityEngine.Object.FindObjectsOfType<TrainCollisionMain>(true);
            for (int i = 0; i < all.Length; i++)
            {
                TrainCollisionMain tc = all[i];
                if (tc == null) continue;
                if (tc.transform.root != null && tc.transform.root.name.StartsWith("LAN_Ghost_")) continue;
                if (tc.transform.childCount == 0) continue;

                Transform child = tc.transform.GetChild(0);
                // Never cache uninitialized/pooled scene trains with no applied texture yet.
                if (GetPrimaryTextureObject(child.gameObject) == null) continue;
                Rigidbody rb = tc.GetComponent<Rigidbody>();
                SceneCache.Add(new SceneWagonCandidate
                {
                    TcObj = tc.gameObject,
                    Child = child,
                    Rb = rb,
                    RbName = CleanWagonName(tc.gameObject.name),
                    ChildName = CleanWagonName(child.name),
                    MeshName = GetPrimaryMeshName(child.gameObject),
                    TexName = GetPrimaryTextureName(child.gameObject),
                    TexVersion = GetSourceTextureVersion(rb)
                });
            }
        }

        // A tow needs a physical wagon with the right axles. Visual similarity
        // alone (e.g. the same texture on another locomotive) is insufficient.
        internal static Rigidbody TowTemplate(string descriptor, Rigidbody preferred)
        {
            ParseWagonDescriptor(descriptor, out var body, out var child, out var mesh, out var tex,
                out var version, out var source, out _);
            bool Matches(Rigidbody rb) => rb != null && rb.transform.childCount > 0 &&
                rb.GetComponent<TrainCollisionMain>() != null && CleanWagonName(rb.name) == body &&
                CleanWagonName(rb.transform.GetChild(0).name) == child &&
                (mesh.Length == 0 || GetPrimaryMeshName(rb.transform.GetChild(0).gameObject) == mesh);
            Rigidbody match = Matches(preferred) ? preferred : null;
            if (match != null && GetPrimaryTextureName(match.transform.GetChild(0).gameObject) == tex &&
                GetSourceTextureVersion(match) == version) return match;
            EnsureSceneCache();
            foreach (var candidate in SceneCache)
            {
                if (candidate.RbName != body || candidate.ChildName != child || !Matches(candidate.Rb)) continue;
                if (candidate.TexName == tex && candidate.TexVersion == version) return candidate.Rb;
                if (match == null) match = candidate.Rb;
            }
            if (match != null) return match;
            var prefab = LoadTrainPrefabAsset(source, PrefabCache);
            if (prefab != null)
                foreach (Transform item in prefab.transform)
                    if (Matches(item.GetComponent<Rigidbody>())) return item.GetComponent<Rigidbody>();
            return null;
        }

        internal static void ApplyTowVisual(Rigidbody template, Rigidbody copy, string descriptor)
        {
            ParseWagonDescriptor(descriptor, out var body, out _, out _, out var tex,
                out var version, out var source, out var color);
            var visual = copy.transform.GetChild(0).gameObject;
            CopyMaterialPropertyBlocks(template.transform.GetChild(0).gameObject, visual);
            copy.GetComponent<TrainCollisionMain>().force_texture_version = version;
            if (GetPrimaryTextureName(visual) != tex || GetSourceTextureVersion(template) != version ||
                color.HasValue || !template.gameObject.scene.IsValid())
                ApplyFallbackTextures(visual, tex, version, body, source, color);
        }

        private static int FindInScene(
            string rbName,
            string childName,
            string meshName,
            string texName,
            int texVersion,
            out Rigidbody sourceRb,
            out Transform sourceVisual)
        {
            sourceRb = null;
            sourceVisual = null;
            int bestScore = 0;

            EnsureSceneCache();
            for (int i = 0; i < SceneCache.Count; i++)
            {
                SceneWagonCandidate cand = SceneCache[i];
                if (cand.TcObj == null || cand.Child == null) continue;

                // Converted AI trains can have generic wagon names. Prefer the
                // actual host body over an unrelated car sharing its paint.
                if (meshName.Length > 0 && cand.MeshName == meshName && cand.RbName == rbName &&
                    cand.ChildName == childName && cand.TexName == texName && cand.TexVersion == texVersion)
                {
                    sourceRb = cand.Rb;
                    sourceVisual = cand.Child;
                    return 205;
                }
                int score = 0;
                if (!string.IsNullOrEmpty(meshName) && !IsGenericMeshName(meshName) &&
                    string.Equals(cand.MeshName, meshName, StringComparison.Ordinal))
                {
                    score += 100;
                }
                if (!string.IsNullOrEmpty(texName) && string.Equals(cand.TexName, texName, StringComparison.Ordinal))
                {
                    score += 20;
                    if (cand.TexVersion == texVersion) score += 40;
                }
                if (!string.IsNullOrEmpty(rbName) && !IsGenericWagonName(rbName) &&
                    string.Equals(cand.RbName, rbName, StringComparison.Ordinal))
                {
                    score += 30;
                }
                if (!string.IsNullOrEmpty(childName) && !IsGenericWagonName(childName) &&
                    string.Equals(cand.ChildName, childName, StringComparison.Ordinal))
                {
                    score += 15;
                }

                if (score > bestScore && score >= 30)
                {
                    bestScore = score;
                    sourceRb = cand.Rb;
                    sourceVisual = cand.Child;
                    if (bestScore >= 205) break;
                }
            }
            return bestScore;
        }

        private static int FindInSceneByTexture(
            string texName,
            int texVersion,
            out Rigidbody sourceRb,
            out Transform sourceVisual)
        {
            sourceRb = null;
            sourceVisual = null;
            if (string.IsNullOrEmpty(texName)) return 0;

            int bestScore = 0;
            EnsureSceneCache();
            for (int i = 0; i < SceneCache.Count; i++)
            {
                SceneWagonCandidate cand = SceneCache[i];
                if (cand.TcObj == null || cand.Child == null) continue;
                if (!string.Equals(cand.TexName, texName, StringComparison.Ordinal)) continue;

                int score = cand.TexVersion == texVersion ? 60 : 20;
                if (score > bestScore)
                {
                    bestScore = score;
                    sourceRb = cand.Rb;
                    sourceVisual = cand.Child;
                    if (bestScore >= 60) break;
                }
            }
            return bestScore;
        }

        private static int FindInHierarchy(
            GameObject prefabRoot,
            string rbName,
            string childName,
            string meshName,
            int index,
            out Rigidbody sourceRb,
            out Transform sourceVisual)
        {
            sourceRb = null;
            sourceVisual = null;
            int bestScore = 0;

            TrainCollisionMain[] all = prefabRoot.GetComponentsInChildren<TrainCollisionMain>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].transform.childCount == 0) continue;
                Transform child = all[i].transform.GetChild(0);
                int score = ScoreCandidate(all[i].gameObject, child, null, rbName, childName, meshName, "", 0);
                if (i == index) score += (all.Length > 1 ? 20 : 1);
                if (score > bestScore)
                {
                    bestScore = score;
                    sourceRb = all[i].GetComponent<Rigidbody>();
                    sourceVisual = child;
                }
            }

            if (sourceVisual == null && all.Length > 0)
            {
                int idx = Mathf.Clamp(index, 0, all.Length - 1);
                if (all[idx].transform.childCount > 0)
                {
                    sourceRb = all[idx].GetComponent<Rigidbody>();
                    sourceVisual = all[idx].transform.GetChild(0);
                    bestScore = 1;
                }
            }
            return bestScore;
        }

        private static int ScoreCandidate(
            GameObject tcObj,
            Transform child,
            Rigidbody rb,
            string rbName,
            string childName,
            string meshName,
            string texName,
            int texVersion)
        {
            int score = 0;
            if (!string.IsNullOrEmpty(meshName) && !IsGenericMeshName(meshName))
            {
                string candidateMesh = GetPrimaryMeshName(child.gameObject);
                if (string.Equals(candidateMesh, meshName, StringComparison.Ordinal))
                {
                    score += 100;
                }
            }

            if (!string.IsNullOrEmpty(texName))
            {
                string candidateTex = GetPrimaryTextureName(child.gameObject);
                if (string.Equals(candidateTex, texName, StringComparison.Ordinal))
                {
                    score += 20;
                    if (GetSourceTextureVersion(rb) == texVersion)
                    {
                        score += 40;
                    }
                }
            }

            if (!string.IsNullOrEmpty(rbName) && !IsGenericWagonName(rbName))
            {
                string candidateRb = CleanWagonName(tcObj.name);
                if (string.Equals(candidateRb, rbName, StringComparison.Ordinal))
                {
                    score += 30;
                }
            }

            if (!string.IsNullOrEmpty(childName) && !IsGenericWagonName(childName))
            {
                string candidateChild = CleanWagonName(child.name);
                if (string.Equals(candidateChild, childName, StringComparison.Ordinal))
                {
                    score += 15;
                }
            }

            if (GetSourceTextureVersion(rb) != texVersion && score > 110)
            {
                score = 110;
            }

            return score;
        }

        private static int GetSourceTextureVersion(Rigidbody rb)
        {
            if (rb == null) return 0;
            int declared = 0;
            TrainCollisionMain tc = rb.GetComponent<TrainCollisionMain>();
            if (tc != null && tc.force_texture_version >= 0)
            {
                declared = tc.force_texture_version;
            }
            else if (rb.transform.parent != null)
            {
                FreeTrain ft = rb.transform.parent.GetComponent<FreeTrain>();
                if (ft != null && ft.texture_version != 0) declared = ft.texture_version;
                else
                {
                    MainTrain mt = rb.transform.parent.GetComponent<MainTrain>();
                    if (mt != null && mt.texture_version != 0) declared = mt.texture_version;
                }
            }
            if (declared == 0 && tc != null && tc.ft != null && tc.ft.texture_version != 0)
            {
                declared = tc.ft.texture_version;
            }
            if (rb.transform.childCount > 0)
            {
                return DetectVisualTextureVersion(rb.transform.GetChild(0).gameObject, declared);
            }
            return declared >= 0 ? declared : 0;
        }

        private static void FindInTemplateInternal(MainTrain fallbackTemplate, int index, int totalCount, out Rigidbody sourceRb, out Transform sourceVisual)
        {
            sourceRb = null;
            sourceVisual = null;

            if (fallbackTemplate == null || fallbackTemplate.wagon == null) return;
            int available = Mathf.Min(fallbackTemplate.Real_wagon_count, fallbackTemplate.wagon.Length);
            if (available <= 0) return;

            int sourceIndex = index;
            if (sourceIndex >= available)
            {
                sourceIndex = available > 1 ? (index % (available - 1)) + 1 : 0;
                if (sourceIndex >= available) sourceIndex = available - 1;
            }

            sourceRb = fallbackTemplate.wagon[sourceIndex];
            if (sourceRb != null && sourceRb.transform.childCount > 0)
            {
                sourceVisual = sourceRb.transform.GetChild(0);
            }
        }

        private static void CopyMaterialPropertyBlocks(GameObject source, GameObject dest)
        {
            Renderer[] srcRenderers = source.GetComponentsInChildren<Renderer>(true);
            Renderer[] dstRenderers = dest.GetComponentsInChildren<Renderer>(true);
            int count = Mathf.Min(srcRenderers.Length, dstRenderers.Length);

            for (int i = 0; i < count; i++)
            {
                Renderer src = srcRenderers[i];
                Renderer dst = dstRenderers[i];
                if (src == null || dst == null) continue;

                SharedPropBlock.Clear();
                src.GetPropertyBlock(SharedPropBlock);
                if (!SharedPropBlock.isEmpty)
                {
                    dst.SetPropertyBlock(SharedPropBlock);
                }
            }
        }

        private static void ApplyFallbackTextures(
            GameObject visual,
            string preferredTexName,
            int texVersion,
            string rbName,
            string effectiveTrain,
            Color32? overrideColor)
        {
            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            Texture preferredTex = LoadTrainTexture(preferredTexName, texVersion);
            Texture rbFallbackTex = LoadTrainTexture(rbName, texVersion);
            Texture visualFallbackTex = LoadTrainTexture(CleanWagonName(visual.name), texVersion);
            Texture trainFallbackTex = LoadTrainTexture(effectiveTrain, texVersion);

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || r.sharedMaterial == null) continue;
                if (!r.sharedMaterial.name.StartsWith("train")) continue;
                if (r.name.Contains("hull") || (r.transform.parent != null && r.transform.parent.name.Contains("hull"))) continue;

                SharedPropBlock.Clear();
                r.GetPropertyBlock(SharedPropBlock);
                Texture existing = SharedPropBlock.GetTexture("_MainTex");
                Color existingColor = SharedPropBlock.GetColor("_Color");

                Texture tex = null;
                if (existing != null && !string.IsNullOrEmpty(existing.name))
                {
                    tex = LoadTrainTexture(existing.name, texVersion);
                }
                if (tex == null)
                {
                    string partTexName = ResolveRendererTextureName(r, preferredTexName, rbName);
                    tex = LoadTrainTexture(partTexName, texVersion);
                    if (tex == null && partTexName.Contains("_telejka"))
                    {
                        tex = LoadTrainTexture(partTexName.Replace("_telejka", ""), texVersion);
                    }
                    if (tex == null && partTexName.Contains("_pantograf"))
                    {
                        tex = LoadTrainTexture(partTexName.Replace("_pantograf", ""), texVersion);
                    }
                    if (tex == null) tex = visualFallbackTex;
                    if (tex == null) tex = rbFallbackTex;
                    if (tex == null) tex = preferredTex;
                    if (tex == null) tex = trainFallbackTex;
                }
                if (tex == null && !overrideColor.HasValue) continue;

                if (tex != null) SharedPropBlock.SetTexture("_MainTex", tex);
                if (overrideColor.HasValue)
                {
                    SharedPropBlock.SetColor("_Color", overrideColor.Value);
                }
                else if (existing == null || existingColor.a <= 0.01f)
                {
                    SharedPropBlock.SetColor("_Color", Color.white);
                }
                r.SetPropertyBlock(SharedPropBlock);
            }
        }

        private static Texture LoadTrainTexture(string texName, int texVersion)
        {
            if (string.IsNullOrEmpty(texName)) return null;
            Texture tex = null;
            if (texVersion > 0)
            {
                tex = LoadCachedResourceTexture("textures/trains/v" + texVersion + "/" + texName);
            }
            if (tex == null)
            {
                tex = LoadCachedResourceTexture("textures/trains/" + texName);
            }
            return tex;
        }

        private static string ResolveRendererTextureName(Renderer r, string preferredTexName, string rbName)
        {
            if (r == null || r.transform.parent == null) return "";
            string name = CleanVisualName(r.transform.parent.name);
            if (name == "sr3low_r2_pantograf" || name == "sr3_r2_pantograf") return "r2_pantograf";
            if (name.Contains("_base")) name = name.Replace("base", "telejka");
            if (name.Contains("d1_telegka")) return "d1_telejka";
            if (name.Contains("2te116_telejka")) return "2te116_telejka";
            if (name.Contains("2te121_telejka")) return "2te121_telejka";
            if (name.Contains("2te10m_telegka")) return "2et10m_telejka";
            if (name.Contains("rshp48_telejka")) return "rshp48_telejka";
            if (name.Contains("chs2t_boxes")) return "chs2t_telejka";
            if (name.Contains("parovoz_s68") && !name.Contains("coal")) return "parovoz_s68";
            if (name.Contains("_podstavka")) name = name.Replace("_podstavka", "_strela");
            if (name.Contains("_bashnya")) name = name.Replace("_bashnya", "");
            if (name.Contains("_cap_parent")) name = name.Replace("_cap_parent", "");
            if (name.Contains("_hook_parent")) name = name.Replace("_hook_parent", "");
            if (name.Contains("sdpm2")) name = name.Replace("_plug_niz", "").Replace("_plug", "");
            if (name.Contains("krishka")) name = name.Replace("_krishka", "");
            if (name.Contains("scepka")) name = name.Replace("_scepka", "");
            if (name.Contains("dgku5")) return "dgku5";

            if (r.transform.name.Contains("dver"))
            {
                string doorHost = "";
                if (r.transform.parent.parent != null && r.transform.parent.parent.parent != null &&
                    r.transform.parent.parent.parent.childCount > 0)
                {
                    doorHost = CleanVisualName(r.transform.parent.parent.parent.GetChild(0).name);
                }
                if (doorHost == "parent" && r.transform.parent.parent != null && r.transform.parent.parent.childCount > 0)
                {
                    doorHost = CleanVisualName(r.transform.parent.parent.GetChild(0).name);
                }
                string hint = doorHost + " " + (rbName ?? "") + " " + (preferredTexName ?? "");
                if (hint.Contains("red")) return "r200_dveri_red";
                if (hint.Contains("r200")) return "r200_dveri";
                if (hint.Contains("d1")) return "d1_golovnoi";
                if (hint.Contains("r2t")) return "r2t_doors";
                if (hint.Contains("r2")) return "r2_doors";
                if (hint.Contains("ed4m")) return "ed4m_doors";
                if (hint.Contains("sr3")) return "sr3_dveri";
                if (hint.Contains("dr1")) return "dr1_pricepnoi";
            }

            if (IsGenericWagonName(name) && r.transform.parent.parent != null)
            {
                string parentParent = CleanVisualName(r.transform.parent.parent.name);
                if (!parentParent.StartsWith("wagon_", StringComparison.Ordinal))
                {
                    name = parentParent;
                }
                else if (!string.IsNullOrEmpty(preferredTexName))
                {
                    return preferredTexName;
                }
            }
            return name;
        }

        private static Collider[] CreateColliders(GameObject container, Rigidbody sourceRb, Transform sourceVisual, GameObject visual)
        {
            List<Collider> result = new List<Collider>();

            if (sourceRb != null)
            {
                BoxCollider[] srcBoxes = sourceRb.GetComponents<BoxCollider>();
                for (int i = 0; i < srcBoxes.Length; i++)
                {
                    BoxCollider src = srcBoxes[i];
                    if (src == null || src.isTrigger) continue;

                    BoxCollider dst = container.AddComponent<BoxCollider>();
                    Vector3 worldCenter = sourceRb.transform.TransformPoint(src.center);
                    dst.center = sourceVisual.InverseTransformPoint(worldCenter);
                    dst.size = src.size;
                    dst.isTrigger = false;
                    result.Add(dst);
                }
            }

            if (result.Count == 0)
            {
                Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
                bool hasBounds = false;
                Bounds combined = new Bounds(Vector3.zero, Vector3.zero);
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] == null) continue;
                    Bounds b = renderers[i].bounds;
                    if (!hasBounds)
                    {
                        combined = b;
                        hasBounds = true;
                    }
                    else
                    {
                        combined.Encapsulate(b);
                    }
                }

                BoxCollider fallback = container.AddComponent<BoxCollider>();
                if (hasBounds && combined.size.sqrMagnitude > 0.1f)
                {
                    fallback.center = container.transform.InverseTransformPoint(combined.center);
                    fallback.size = combined.size;
                }
                else
                {
                    fallback.center = new Vector3(0f, 1.8f, 0f);
                    fallback.size = new Vector3(3.0f, 3.6f, 18.0f);
                }
                fallback.isTrigger = false;
                result.Add(fallback);
            }

            return result.ToArray();
        }

        public static string BuildWagonDescriptor(Rigidbody body, Transform visual, int texVersion, string sourceName)
        {
            string rbName = body != null ? CleanWagonName(body.gameObject.name) : "";
            string childName = visual != null ? CleanWagonName(visual.name) : "";
            string meshName = visual != null ? GetPrimaryMeshName(visual.gameObject) : "";
            string texName = visual != null ? GetPrimaryTextureName(visual.gameObject) : "";
            string safeSource = string.IsNullOrEmpty(sourceName) ? "" : sourceName.Replace("|", "");
            string colorHex = visual != null ? GetPrimaryColorHex(visual.gameObject) : "";
            return rbName + "|" + childName + "|" + meshName + "|" + texName + "|" + texVersion + "|" + safeSource + "|" + colorHex;
        }

        private static string GetPrimaryColorHex(GameObject visual)
        {
            if (visual == null) return "";
            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || r.sharedMaterial == null) continue;
                if (!r.sharedMaterial.name.StartsWith("train")) continue;
                if (r.name.Contains("hull") || (r.transform.parent != null && r.transform.parent.name.Contains("hull"))) continue;
                SharedPropBlock.Clear();
                r.GetPropertyBlock(SharedPropBlock);
                Color c = SharedPropBlock.GetColor("_Color");
                if (c.a <= 0.001f) c = r.sharedMaterial.color;
                Color32 c32 = c;
                if (c32.r == 255 && c32.g == 255 && c32.b == 255 && c32.a == 255) return "";
                return ColorUtility.ToHtmlStringRGBA(c32);
            }
            return "";
        }

        private static void ParseWagonDescriptor(
            string descriptor,
            out string rbName,
            out string childName,
            out string meshName,
            out string texName,
            out int texVersion,
            out string sourceName,
            out Color32? wagonColor)
        {
            rbName = "";
            childName = "";
            meshName = "";
            texName = "";
            texVersion = 0;
            sourceName = "";
            wagonColor = null;
            if (string.IsNullOrEmpty(descriptor)) return;

            string[] parts = descriptor.Split('|');
            if (parts.Length >= 4)
            {
                rbName = parts[0];
                childName = parts[1];
                meshName = parts[2];
                texName = parts[3];
                if (parts.Length >= 5) int.TryParse(parts[4], out texVersion);
                if (parts.Length >= 6) sourceName = parts[5];
                if (parts.Length >= 7 && !string.IsNullOrEmpty(parts[6]))
                {
                    Color parsed;
                    if (ColorUtility.TryParseHtmlString("#" + parts[6], out parsed))
                    {
                        wagonColor = parsed;
                    }
                }
            }
            else
            {
                childName = descriptor;
            }
        }

        private static string GetPrimaryMeshName(GameObject visual)
        {
            if (visual == null) return "";
            MeshFilter[] filters = visual.GetComponentsInChildren<MeshFilter>(true);
            string bestTrainMesh = "";
            float bestTrainSize = -1f;
            string bestAnyMesh = "";
            float bestAnySize = -1f;

            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf == null || mf.sharedMesh == null) continue;
                string objName = mf.name.ToLowerInvariant();
                string parentName = mf.transform.parent != null ? mf.transform.parent.name.ToLowerInvariant() : "";
                if (IsSubPartName(objName) || IsSubPartName(parentName)) continue;

                float size = mf.sharedMesh.bounds.size.sqrMagnitude;
                Renderer r = mf.GetComponent<Renderer>();
                bool isTrainMat = r != null && r.sharedMaterial != null && r.sharedMaterial.name.StartsWith("train");

                if (isTrainMat && size > bestTrainSize)
                {
                    bestTrainSize = size;
                    bestTrainMesh = CleanVisualName(mf.sharedMesh.name);
                }
                if (size > bestAnySize)
                {
                    bestAnySize = size;
                    bestAnyMesh = CleanVisualName(mf.sharedMesh.name);
                }
            }

            if (!string.IsNullOrEmpty(bestTrainMesh)) return bestTrainMesh;
            if (!string.IsNullOrEmpty(bestAnyMesh)) return bestAnyMesh;

            for (int i = 0; i < filters.Length; i++)
            {
                if (filters[i] != null && filters[i].sharedMesh != null)
                {
                    return CleanVisualName(filters[i].sharedMesh.name);
                }
            }
            return "";
        }

        private static bool IsSubPartName(string lower)
        {
            if (string.IsNullOrEmpty(lower)) return false;
            return lower.Contains("hull") || lower.Contains("telejk") || lower.Contains("telegk") ||
                   lower.Contains("koles") || lower.Contains("scep") || lower.Contains("pantograf") ||
                   lower.Contains("dver") || lower.Contains("light") || lower.Contains("shadow");
        }

        private static Texture GetPrimaryTextureObject(GameObject visual)
        {
            if (visual == null) return null;
            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            Texture bestTex = null;
            float bestSize = -1f;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || r.sharedMaterial == null) continue;
                if (!r.sharedMaterial.name.StartsWith("train")) continue;
                string objName = r.name.ToLowerInvariant();
                string parentName = r.transform.parent != null ? r.transform.parent.name.ToLowerInvariant() : "";
                if (IsSubPartName(objName) || IsSubPartName(parentName)) continue;

                SharedPropBlock.Clear();
                r.GetPropertyBlock(SharedPropBlock);
                Texture tex = SharedPropBlock.GetTexture("_MainTex");
                if (tex == null) continue;

                MeshFilter mf = r.GetComponent<MeshFilter>();
                float size = (mf != null && mf.sharedMesh != null) ? mf.sharedMesh.bounds.size.sqrMagnitude : 0f;
                if (size > bestSize)
                {
                    bestSize = size;
                    bestTex = tex;
                }
            }
            return bestTex;
        }

        private static string GetPrimaryTextureName(GameObject visual)
        {
            Texture tex = GetPrimaryTextureObject(visual);
            return tex != null ? tex.name : "";
        }

        public static int DetectVisualTextureVersion(GameObject visual, int fallbackVersion)
        {
            if (fallbackVersion > 1000) return fallbackVersion;
            Texture primary = GetPrimaryTextureObject(visual);
            if (primary != null && !string.IsNullOrEmpty(primary.name))
            {
                int texId = primary.GetInstanceID();
                int cachedVer;
                if (TexInstanceIdToVersion.TryGetValue(texId, out cachedVer))
                {
                    return cachedVer;
                }

                Texture baseTex = LoadCachedResourceTexture("textures/trains/" + primary.name);
                if (baseTex != null && baseTex.GetInstanceID() == texId)
                {
                    TexInstanceIdToVersion[texId] = 0;
                    return 0;
                }
                for (int v = 1; v <= 15; v++)
                {
                    Texture verTex = LoadCachedResourceTexture("textures/trains/v" + v + "/" + primary.name);
                    if (verTex != null && verTex.GetInstanceID() == texId)
                    {
                        TexInstanceIdToVersion[texId] = v;
                        return v;
                    }
                }
            }
            return fallbackVersion >= 0 ? fallbackVersion : 0;
        }

        public static bool IsRuntimePoolOrGenericTrainName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string clean = CleanVisualName(name);
            if (string.IsNullOrEmpty(clean)) return true;
            if (string.Equals(clean, "train", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "FreeTrain", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(clean, "MainTrain", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return clean.StartsWith("Maintrain_pool", StringComparison.OrdinalIgnoreCase) ||
                   clean.StartsWith("Freetrain_pool", StringComparison.OrdinalIgnoreCase) ||
                   clean.StartsWith("LAN_Ghost_", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsGenericWagonName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string lower = name.ToLowerInvariant();
            return lower == "parent" || lower == "model" || lower == "wagon" ||
                   lower == "root" || lower == "gameobject" || lower == "train";
        }

        private static bool IsGenericMeshName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string lower = name.ToLowerInvariant();
            if (IsGenericWagonName(lower)) return true;
            if (lower == "default" || lower == "mesh" || lower == "body" || lower == "hull" ||
                lower == "cube" || lower == "box" || lower == "plane" || lower == "sphere" ||
                lower == "cylinder" || lower == "object" || lower == "vagon")
            {
                return true;
            }
            return lower.StartsWith("box0") || lower.StartsWith("object0") ||
                   lower.StartsWith("line0") || lower.StartsWith("plane0") ||
                   lower.StartsWith("cube0") || lower.StartsWith("cylinder0");
        }

        internal static string CleanWagonName(string raw)
        {
            string s = CleanVisualName(raw);
            int lastUnderscore = s.LastIndexOf('_');
            if (lastUnderscore > 0 && lastUnderscore < s.Length - 1)
            {
                bool allDigits = true;
                for (int i = lastUnderscore + 1; i < s.Length; i++)
                {
                    if (!char.IsDigit(s[i]))
                    {
                        allDigits = false;
                        break;
                    }
                }
                if (allDigits) s = s.Substring(0, lastUnderscore);
            }
            return s;
        }

        public static string CleanVisualName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Replace("(Clone)", "").Replace(" Instance", "").Trim();
            int spaceIdx = s.IndexOf(' ');
            if (spaceIdx > 0) s = s.Substring(0, spaceIdx);
            return s;
        }

        private static void StripGameplayComponents(GameObject visual)
        {
            Collider[] colliders = visual.GetComponentsInChildren<Collider>(true);
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] == null) continue;
                colliders[i].enabled = false;
                UnityEngine.Object.Destroy(colliders[i]);
            }

            Rigidbody[] bodies = visual.GetComponentsInChildren<Rigidbody>(true);
            for (int i = 0; i < bodies.Length; i++)
            {
                if (bodies[i] == null) continue;
                bodies[i].isKinematic = true;
                bodies[i].detectCollisions = false;
                UnityEngine.Object.Destroy(bodies[i]);
            }

            MonoBehaviour[] scripts = visual.GetComponentsInChildren<MonoBehaviour>(true);
            for (int i = 0; i < scripts.Length; i++)
            {
                MonoBehaviour s = scripts[i];
                if (s == null) continue;
                if (s is Train_Simple_IK ||
                    s is Train_Link_Position ||
                    s is Train_Richag_LookAt ||
                    s is Train_Richag_LookAt_saveY ||
                    s is Bashnya)
                {
                    continue;
                }
                s.enabled = false;
                UnityEngine.Object.Destroy(s);
            }

            Behaviour[] behaviours = visual.GetComponentsInChildren<Behaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                Behaviour behaviour = behaviours[i];
                if (behaviour == null || behaviour is Light || behaviour is MonoBehaviour || behaviour is Animation) continue;
                behaviour.enabled = false;
            }

            AudioSource[] audioSources = visual.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < audioSources.Length; i++)
            {
                if (audioSources[i] != null) UnityEngine.Object.Destroy(audioSources[i]);
            }

            Camera[] cameras = visual.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cameras.Length; i++)
            {
                if (cameras[i] != null) UnityEngine.Object.Destroy(cameras[i]);
            }

            Animator[] animators = visual.GetComponentsInChildren<Animator>(true);
            for (int i = 0; i < animators.Length; i++)
            {
                if (animators[i] != null) animators[i].enabled = false;
            }

            ParticleSystem[] particles = visual.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < particles.Length; i++)
            {
                if (particles[i] == null) continue;
                particles[i].Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                ParticleSystem.EmissionModule emission = particles[i].emission;
                emission.enabled = false;
            }
        }
    }
}
