using System;
using System.Collections.Generic;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    public class GhostWagon
    {
        public Transform Container;
        public Rigidbody Body;
        public Collider[] Colliders;
        public GameObject LightForward;
        public GameObject LightBackward;
        public GameObject TailForward;
        public GameObject TailBackward;
        public Renderer[] TrainRenderers;
        public string VisualName = "";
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
                if (wagons.Count == 0) return;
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

            if (!hasLightState || lastHeadlights != snapshot.Headlights ||
                lastInsideLights != snapshot.InsideLights || lastReversed != snapshot.Reversed)
            {
                hasLightState = true;
                lastHeadlights = snapshot.Headlights;
                lastInsideLights = snapshot.InsideLights;
                lastReversed = snapshot.Reversed;
                ApplyLights(snapshot.Headlights, snapshot.InsideLights, snapshot.Reversed);
            }
        }

        private void ApplyLights(bool headlights, bool insideLights, bool reversed)
        {
            int emissionId = Shader.PropertyToID("_Emission");
            Color emissionColor = insideLights ? new Color(1f, 0.85f, 0.55f, 1f) : Color.black;
            MaterialPropertyBlock block = new MaterialPropertyBlock();

            for (int i = 0; i < wagons.Count; i++)
            {
                GhostWagon w = wagons[i];
                bool isFirst = i == 0;
                bool isLast = i == wagons.Count - 1;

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
                        block.Clear();
                        r.GetPropertyBlock(block);
                        block.SetColor(emissionId, emissionColor);
                        r.SetPropertyBlock(block);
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
            for (int i = 0; i < count; i++)
            {
                GhostWagon wagon = wagons[i];
                if (wagon.Container == null) continue;

                WagonTransform a = from.Wagons[i];
                WagonTransform b = to.Wagons[i];
                Vector3 position = t > 0f ? Vector3.LerpUnclamped(a.Position, b.Position, t) : a.Position;
                Quaternion rotation = t > 0f ? Quaternion.Slerp(a.Rotation, b.Rotation, Mathf.Clamp01(t)) : a.Rotation;

                wagon.Container.SetPositionAndRotation(position, rotation);
            }

            if (!collidersArmed && count > 0)
            {
                TryArmColliders();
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

            Dictionary<string, GameObject> prefabAssets = new Dictionary<string, GameObject>(StringComparer.Ordinal);

            for (int i = 0; i < count; i++)
            {
                string descriptor = (snapshot.WagonVisualNames != null && i < snapshot.WagonVisualNames.Length)
                    ? (snapshot.WagonVisualNames[i] ?? "")
                    : "";
                currentVisualNames[i] = descriptor;

                GhostWagon wagon = CreateWagon(i, currentTrainName, descriptor, count, prefabAssets);
                if (wagon == null) break;
                wagon.Container.SetPositionAndRotation(snapshot.Wagons[i].Position, snapshot.Wagons[i].Rotation);
                wagons.Add(wagon);
            }
        }

        private GhostWagon CreateWagon(
            int index,
            string trainName,
            string descriptor,
            int totalCount,
            Dictionary<string, GameObject> prefabAssets)
        {
            string rbName;
            string childName;
            string meshName;
            string texName;
            int texVersion;
            string wagonSource;
            ParseWagonDescriptor(descriptor, out rbName, out childName, out meshName, out texName, out texVersion, out wagonSource);

            string effectiveTrain = !string.IsNullOrEmpty(wagonSource) ? wagonSource : trainName;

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

            // 3. Fallback to the local player's train template.
            bool usedFallback = false;
            if (sourceVisual == null)
            {
                FindInTemplate(index, totalCount, out sourceRb, out sourceVisual);
                usedFallback = true;
            }

            if ((usedFallback || (LanManager.Instance != null && LanManager.Instance.Verbose)) && LanManager.LogAction != null)
            {
                LanManager.LogAction("[Ghost " + PlayerId + " s" + TrainSlot + "] wagon[" + index + "] train='" + trainName +
                    "' effective='" + effectiveTrain + "' desc='" + descriptor + "' sceneScore=" + sceneScore +
                    " asset=" + (loadedAsset != null) + " prefabScore=" + prefabScore +
                    " fromPrefab=" + fromPrefab + " fallback=" + usedFallback);
            }

            if (sourceVisual == null) return null;

            GameObject container = new GameObject("wagon_" + index);
            container.SetActive(false);
            container.transform.SetParent(root.transform, false);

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

            // Physics & collision setup on container (arms once separated from local train).
            Rigidbody body = container.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.None;

            // TrainCollisionMain with ftcur = null prevents NullReferenceException in MainTrain.connect_possibility_check().
            TrainCollisionMain tc = container.AddComponent<TrainCollisionMain>();
            tc.enabled = false;
            tc.ftcur = null;

            Collider[] colliders = CreateColliders(container, sourceRb, sourceVisual, visual);
            for (int i = 0; i < colliders.Length; i++)
            {
                colliders[i].enabled = false;
            }

            container.layer = 2; // Ignore Raycast so ghosts never block clicking local trains to delete/switch
            container.SetActive(true);

            GhostWagon wagon = new GhostWagon();
            wagon.Container = container.transform;
            wagon.Body = body;
            wagon.Colliders = colliders;
            wagon.VisualName = descriptor;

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
            return wagon;
        }

        private static GameObject FindChildObject(Transform root, string childName)
        {
            Transform t = root.Find(childName);
            return t != null ? t.gameObject : null;
        }

        private static void ApplyEmissionTextures(Renderer[] renderers, string preferredTexName, string rbName)
        {
            if (renderers == null || renderers.Length == 0) return;
            int illumId = Shader.PropertyToID("_Illum");
            MaterialPropertyBlock block = new MaterialPropertyBlock();

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;

                block.Clear();
                r.GetPropertyBlock(block);
                if (block.GetTexture(illumId) != null) continue;

                string partTex = ResolveRendererTextureName(r, preferredTexName, rbName);
                Texture illum = null;
                if (!string.IsNullOrEmpty(partTex))
                {
                    illum = Resources.Load<Texture>("textures/trains/emission/" + partTex + "_emission");
                }
                if (illum == null && !string.IsNullOrEmpty(preferredTexName))
                {
                    illum = Resources.Load<Texture>("textures/trains/emission/" + preferredTexName + "_emission");
                }
                if (illum == null && !string.IsNullOrEmpty(rbName))
                {
                    illum = Resources.Load<Texture>("textures/trains/emission/" + rbName + "_emission");
                }
                if (illum != null)
                {
                    block.SetTexture(illumId, illum);
                    r.SetPropertyBlock(block);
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
            }

            collidersArmed = true;
            for (int i = 0; i < wagons.Count; i++)
            {
                Collider[] cols = wagons[i].Colliders;
                if (cols == null) continue;
                for (int j = 0; j < cols.Length; j++)
                {
                    if (cols[j] != null) cols[j].enabled = true;
                }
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

            TrainCollisionMain[] all = UnityEngine.Object.FindObjectsOfType<TrainCollisionMain>(true);
            for (int i = 0; i < all.Length; i++)
            {
                TrainCollisionMain tc = all[i];
                if (tc == null) continue;
                if (tc.transform.root != null && tc.transform.root.name.StartsWith("LAN_Ghost_")) continue;
                if (tc.transform.childCount == 0) continue;

                Transform child = tc.transform.GetChild(0);
                Rigidbody rb = tc.GetComponent<Rigidbody>();
                int score = ScoreCandidate(tc.gameObject, child, rb, rbName, childName, meshName, texName, texVersion);
                if (score > bestScore && score >= 30)
                {
                    bestScore = score;
                    sourceRb = rb;
                    sourceVisual = child;
                    if (bestScore >= 160) break;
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

        private void FindInTemplate(int index, int totalCount, out Rigidbody sourceRb, out Transform sourceVisual)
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
            MaterialPropertyBlock block = new MaterialPropertyBlock();

            for (int i = 0; i < count; i++)
            {
                Renderer src = srcRenderers[i];
                Renderer dst = dstRenderers[i];
                if (src == null || dst == null) continue;

                block.Clear();
                src.GetPropertyBlock(block);
                if (!block.isEmpty)
                {
                    dst.SetPropertyBlock(block);
                }
            }
        }

        private static void ApplyFallbackTextures(GameObject visual, string preferredTexName, int texVersion, string rbName)
        {
            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            MaterialPropertyBlock block = new MaterialPropertyBlock();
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

                block.Clear();
                r.GetPropertyBlock(block);
                block.SetTexture("_MainTex", tex);
                block.SetColor("_Color", Color.white);
                r.SetPropertyBlock(block);
            }
        }

        private static Texture LoadTrainTexture(string texName, int texVersion)
        {
            if (string.IsNullOrEmpty(texName)) return null;
            Texture tex = null;
            if (texVersion > 0)
            {
                tex = Resources.Load<Texture>("textures/trains/v" + texVersion + "/" + texName);
            }
            if (tex == null)
            {
                tex = Resources.Load<Texture>("textures/trains/" + texName);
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
            MaterialPropertyBlock block = new MaterialPropertyBlock();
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

                block.Clear();
                r.GetPropertyBlock(block);
                Texture tex = block.GetTexture("_MainTex");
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
