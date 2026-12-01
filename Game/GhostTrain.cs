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
        private bool collidersArmed;
        private bool hasLightState;
        private bool lastHeadlights;
        private bool lastInsideLights;
        private bool lastReversed;
        private bool lastCollided;
        private bool lastSwitchable;

        public float CurrentSpeed { get; private set; }
        public bool Collided { get; private set; }
        public bool Switchable { get; private set; }
        public string CurrentTrainName { get { return currentTrainName; } }
        public Transform HeadTransform { get { return wagons.Count > 0 ? wagons[0].Container : null; } }

        public void DisarmIfNear(MainTrain local)
        {
            if (!collidersArmed || local == null || local.wagon == null || local.Real_wagon_count <= 0) return;

            int localCount = Mathf.Min(local.Real_wagon_count, local.wagon.Length);
            const float minSqDist = 25f * 25f;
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

            if (!tooClose) return;

            collidersArmed = false;
            for (int i = 0; i < wagons.Count; i++)
            {
                if (wagons[i].Container != null)
                {
                    wagons[i].Container.gameObject.layer = 2;
                }
                Collider[] cols = wagons[i].Colliders;
                if (cols == null) continue;
                for (int j = 0; j < cols.Length; j++)
                {
                    if (cols[j] != null) cols[j].enabled = false;
                }
            }
        }

        public Vector3 GetWagonVelocity(int index)
        {
            if (index >= 0 && index < wagons.Count) return wagons[index].Velocity;
            return Vector3.zero;
        }

        private static readonly MaterialPropertyBlock SharedPropBlock = new MaterialPropertyBlock();
        private static readonly Quaternion DoorRot = Quaternion.AngleAxis(75f, Vector3.up);
        private static readonly Quaternion DoorRotInverse = Quaternion.AngleAxis(-75f, Vector3.up);
        private static readonly Dictionary<string, Texture> TextureCache = new Dictionary<string, Texture>(StringComparer.Ordinal);
        private static readonly Dictionary<string, GameObject> PrefabCache = new Dictionary<string, GameObject>(StringComparer.Ordinal);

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

        public void Apply(PlayerSnapshot snapshot)
        {
            if (snapshot == null || snapshot.Wagons == null || snapshot.Wagons.Length == 0)
            {
                ClearWagons();
                return;
            }

            if (NeedsRebuild(snapshot))
            {
                RebuildWagons(snapshot);
                hasLightState = false;
                lastCollided = false;
                lastSwitchable = false;
                if (wagons.Count == 0) return;
            }

            CurrentSpeed = snapshot.Speed;
            Collided = snapshot.Collided;
            Switchable = snapshot.Switchable;

            if (snapshot.Collided && !lastCollided)
            {
                lastCollided = true;
                TriggerCrashEffects();
            }
            else if (!snapshot.Collided && lastCollided)
            {
                lastCollided = false;
            }

            if (TrainSlot >= 1 && lastSwitchable != snapshot.Switchable)
            {
                lastSwitchable = snapshot.Switchable;
                UpdateMinimapMarkerColor();
            }

            PlayerSnapshot latest;
            if (buffer.TryGetLatest(out latest) && latest.Wagons != null &&
                snapshot.Wagons.Length != latest.Wagons.Length)
            {
                buffer.Clear();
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
        }

        private void UpdateMinimapMarkerColor()
        {
            Color c;
            if (TrainSlot == 0)
            {
                c = Collided ? new Color(0.75f, 0.2f, 0.1f, 1f) : new Color(0.15f, 0.9f, 1f, 1f);
            }
            else if (Collided)
            {
                c = new Color(0.75f, 0.2f, 0.1f, 1f);
            }
            else if (Switchable)
            {
                c = new Color(0.15f, 0.75f, 1f, 1f);
            }
            else
            {
                c = new Color(0.25f, 0.35f, 0.85f, 1f);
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

        public void Update()
        {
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
            for (int i = 0; i < count; i++)
            {
                GhostWagon wagon = wagons[i];
                if (wagon.Container == null) continue;

                WagonTransform a = from.Wagons[i];
                WagonTransform b = to.Wagons[i];
                Vector3 position = t > 0f ? Vector3.LerpUnclamped(a.Position, b.Position, t) : a.Position;
                Quaternion rotation = t > 0f ? Quaternion.Slerp(a.Rotation, b.Rotation, clampedT) : a.Rotation;

                float dtFrame = Time.deltaTime;
                if (dtFrame > 0.0001f)
                {
                    wagon.Velocity = (position - wagon.Container.position) / dtFrame;
                }
                wagon.Container.SetPositionAndRotation(position, rotation);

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
                    if (!string.Equals(currentVisualNames[i], incoming, StringComparison.Ordinal)) return true;
                }
            }
            return false;
        }

        private void ClearWagons()
        {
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

            for (int i = 0; i < count; i++)
            {
                string descriptor = (snapshot.WagonVisualNames != null && i < snapshot.WagonVisualNames.Length)
                    ? (snapshot.WagonVisualNames[i] ?? "")
                    : "";
                currentVisualNames[i] = descriptor;

                GhostWagon wagon = CreateWagon(i, currentTrainName, descriptor, count, PrefabCache);
                if (wagon == null) break;
                wagon.Container.SetPositionAndRotation(snapshot.Wagons[i].Position, snapshot.Wagons[i].Rotation);
                wagons.Add(wagon);
            }

            UpdateMinimapMarkerColor();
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
            ParseWagonDescriptor(descriptor, out rbName, out childName, out meshName, out texName, out texVersion, out wagonSource);

            string effectiveTrain = !string.IsNullOrEmpty(wagonSource) ? wagonSource : trainName;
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
            if (sceneScore < 120 && !string.IsNullOrEmpty(effectiveTrain))
            {
                loadedAsset = LoadTrainPrefabAsset(effectiveTrain, prefabAssets);
                if (loadedAsset != null)
                {
                    Rigidbody prefabRb;
                    Transform prefabVisual;
                    prefabScore = FindInHierarchy(loadedAsset, rbName, childName, meshName, index, out prefabRb, out prefabVisual);
                    if (prefabVisual != null && (sourceVisual == null || prefabScore > 0 || sceneScore < 90))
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

            StripGameplayComponents(visual);

            if (fromPrefab)
            {
                ApplyFallbackTextures(visual, texName, texVersion, rbName);
            }
            else
            {
                CopyMaterialPropertyBlocks(sourceVisual.gameObject, visual);
                int sourceTexVer = GetSourceTextureVersion(sourceRb);
                string copiedTexName = GetPrimaryTextureName(visual);
                bool versionDiffers = texVersion != sourceTexVer;
                bool texDiffers = !string.IsNullOrEmpty(texName) &&
                    !string.Equals(copiedTexName, texName, StringComparison.Ordinal);

                if (versionDiffers || texDiffers)
                {
                    ApplyFallbackTextures(visual, texName, texVersion, rbName);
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
            TrainCollisionMain sourceTc = sourceRb != null ? sourceRb.GetComponent<TrainCollisionMain>() : null;
            if (sourceTc != null)
            {
                tc.first_axis = sourceTc.first_axis;
                tc.second_axis = sourceTc.second_axis;
                tc.third_axis = sourceTc.third_axis;
                tc.mass = sourceTc.mass;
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
            container.tag = isAiPuppet ? "wagon" : "Untagged";

            GhostWagon wagon = new GhostWagon();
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
            // Wagons are ~18-22m long; wait until every wagon center is >25m clear before arming.
            const float minSqDist = 25f * 25f;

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

                // Also never arm solid colliders while overlapping any local wagon/train (prevents duplicate/added wagon derailments).
                Collider[] overlaps = Physics.OverlapBox(
                    gPos + Vector3.up * 1.8f,
                    new Vector3(2.2f, 2.2f, 11f),
                    wagons[i].Container.rotation);
                for (int k = 0; k < overlaps.Length; k++)
                {
                    Collider ov = overlaps[k];
                    if (ov == null || ov.isTrigger) continue;
                    if (root != null && ov.transform.IsChildOf(root.transform)) continue;
                    if (ov.CompareTag("wagon") || ov.GetComponent<TrainCollisionMain>() != null)
                    {
                        return;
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
                    if (cols[j] != null) cols[j].enabled = true;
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
            if (SceneCache.Count > 0 && now - sceneCacheBuiltAt < 10f) return;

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
                    if (bestScore >= 160) break;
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
                if (i == index) score += 1;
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

            return score;
        }

        private static int GetSourceTextureVersion(Rigidbody rb)
        {
            if (rb == null) return 0;
            TrainCollisionMain tc = rb.GetComponent<TrainCollisionMain>();
            if (tc != null && tc.force_texture_version >= 0) return tc.force_texture_version;
            if (rb.transform.parent != null)
            {
                FreeTrain ft = rb.transform.parent.GetComponent<FreeTrain>();
                if (ft != null && ft.texture_version != 0) return ft.texture_version;
                MainTrain mt = rb.transform.parent.GetComponent<MainTrain>();
                if (mt != null && mt.texture_version != 0) return mt.texture_version;
            }
            if (tc != null && tc.ft != null && tc.ft.texture_version != 0) return tc.ft.texture_version;
            return 0;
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

        private static void ApplyFallbackTextures(GameObject visual, string preferredTexName, int texVersion, string rbName)
        {
            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            Texture preferredTex = LoadTrainTexture(preferredTexName, texVersion);
            Texture rbFallbackTex = LoadTrainTexture(rbName, texVersion);

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || r.sharedMaterial == null) continue;
                if (!r.sharedMaterial.name.StartsWith("train")) continue;
                if (r.name.Contains("hull") || (r.transform.parent != null && r.transform.parent.name.Contains("hull"))) continue;

                string partTexName = ResolveRendererTextureName(r, preferredTexName, rbName);
                Texture tex = LoadTrainTexture(partTexName, texVersion);
                if (tex == null && partTexName.Contains("_telejka"))
                {
                    tex = LoadTrainTexture(partTexName.Replace("_telejka", ""), texVersion);
                }
                if (tex == null && partTexName.Contains("_pantograf"))
                {
                    tex = LoadTrainTexture(partTexName.Replace("_pantograf", ""), texVersion);
                }
                if (tex == null) tex = rbFallbackTex;
                if (tex == null) tex = preferredTex;
                if (tex == null) continue;

                SharedPropBlock.Clear();
                r.GetPropertyBlock(SharedPropBlock);
                SharedPropBlock.SetTexture("_MainTex", tex);
                SharedPropBlock.SetColor("_Color", Color.white);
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
            return rbName + "|" + childName + "|" + meshName + "|" + texName + "|" + texVersion + "|" + safeSource;
        }

        private static void ParseWagonDescriptor(
            string descriptor,
            out string rbName,
            out string childName,
            out string meshName,
            out string texName,
            out int texVersion,
            out string sourceName)
        {
            rbName = "";
            childName = "";
            meshName = "";
            texName = "";
            texVersion = 0;
            sourceName = "";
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

        private static string GetPrimaryTextureName(GameObject visual)
        {
            if (visual == null) return "";
            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            string bestTex = "";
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
                    bestTex = tex.name;
                }
            }
            return bestTex;
        }

        public static bool IsRuntimePoolOrGenericTrainName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string clean = CleanVisualName(name);
            if (string.IsNullOrEmpty(clean)) return true;
            if (string.Equals(clean, "train", StringComparison.OrdinalIgnoreCase)) return true;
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

        private static string CleanWagonName(string raw)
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
                if (scripts[i] != null)
                {
                    scripts[i].enabled = false;
                    UnityEngine.Object.Destroy(scripts[i]);
                }
            }

            Behaviour[] behaviours = visual.GetComponentsInChildren<Behaviour>(true);
            for (int i = 0; i < behaviours.Length; i++)
            {
                Behaviour behaviour = behaviours[i];
                if (behaviour == null || behaviour is Light || behaviour is MonoBehaviour) continue;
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
