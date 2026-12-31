using System.Collections.Generic;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    /// <summary>
    /// Owns all visual ghost trains, remote minimap markers, and player name tags.
    /// </summary>
    public class GhostManager
    {
        private readonly Dictionary<int, GhostTrain> ghosts = new Dictionary<int, GhostTrain>();
        private readonly Dictionary<int, GameObject> mapMarkers = new Dictionary<int, GameObject>();
        private MainTrain template;
        private GameObject cachedMainMarker;
        private Camera cachedMinimapCamera;
        private readonly Dictionary<Renderer, MaterialPropertyBlock> localMarkerBlocks =
            new Dictionary<Renderer, MaterialPropertyBlock>();
        private readonly Dictionary<SpriteRenderer, Color> localMarkerColors =
            new Dictionary<SpriteRenderer, Color>();

        public float InterpolationDelay = 0.12f;
        public bool ShowNameTags = true;

        private GUIStyle nameStyle;
        private GUIStyle shadowStyle;
        private static readonly MaterialPropertyBlock SharedPropBlock = new MaterialPropertyBlock();
        private readonly List<Vector3> scanGhostCenters = new List<Vector3>();
        private readonly List<float> scanGhostHalfLens = new List<float>();
        public bool TryGetGhost(int playerId, byte slot, out GhostTrain ghost)
        {
            return ghosts.TryGetValue(playerId * 1000 + slot, out ghost) && ghost != null && ghost.IsAlive;
        }

        /// <summary>
        /// Adds the world positions of every ghost wagon (all players and all slots,
        /// including parked/added trains) within range of the given point.
        /// </summary>
        public void CollectWagonPositions(List<Vector3> positions, Vector3 origin, float maxSqrDist)
        {
            if (positions == null) return;
            foreach (GhostTrain ghost in ghosts.Values)
            {
                if (ghost == null || !ghost.IsAlive) continue;
                int count = ghost.WagonCount;
                for (int i = 0; i < count; i++)
                {
                    Vector3 pos;
                    Quaternion rot;
                    if (!ghost.TryGetWagonTransform(i, out pos, out rot)) continue;
                    if (maxSqrDist > 0f && (pos - origin).sqrMagnitude > maxSqrDist) continue;
                    positions.Add(pos);
                }
            }
        }

        public bool HasAnyPlayerNear(Vector3 pos, float maxSqrDist)
        {
            foreach (GhostTrain ghost in ghosts.Values)
            {
                if (ghost == null || !ghost.IsAlive || ghost.TrainSlot != 0) continue;
                Vector3 headPos;
                Quaternion headRot;
                if (ghost.TryGetHeadTransform(out headPos, out headRot) &&
                    (headPos - pos).sqrMagnitude <= maxSqrDist)
                {
                    return true;
                }
            }
            return false;
        }

        public MainTrain Template
        {
            get { return template; }
        }

        public int Count
        {
            get { return ghosts.Count; }
        }

        public void SetTemplate(MainTrain train)
        {
            if (template == train) return;
            template = train;
            foreach (GhostTrain ghost in ghosts.Values)
            {
                if (ghost != null) ghost.SetFallbackTemplate(train);
            }
        }

        internal IEnumerable<PlayerSnapshot> LatestStates()
        {
            foreach (var ghost in ghosts.Values)
                if (ghost != null && ghost.TryGetLatest(out var state)) yield return state;
        }

        internal void Suspend(int playerId)
        {
            foreach (var ghost in ghosts.Values)
                if (ghost != null && ghost.PlayerId == playerId) ghost.Suspend();
        }

        public void UpdatePlayerName(int playerId, string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            int key = playerId * 1000;
            GhostTrain ghost;
            if (ghosts.TryGetValue(key, out ghost) && ghost != null)
            {
                ghost.Name = name;
            }
        }

        public void SetPlayerAccessOpen(int playerId, bool accessOpen)
        {
            foreach (KeyValuePair<int, GhostTrain> kv in ghosts)
            {
                GhostTrain g = kv.Value;
                if (g == null || g.PlayerId != playerId) continue;
                if (g.TrainSlot <= 15)
                {
                    g.SetAccessOpen(accessOpen);
                }
            }
        }

        public void Apply(PlayerSnapshot snapshot, string playerName)
        {
            if (snapshot == null || snapshot.Wagons == null || snapshot.Wagons.Length == 0) return;
            if (template == null) return;

            int key = snapshot.PlayerId * 1000 + snapshot.TrainSlot;
            GhostTrain ghost;
            if (!ghosts.TryGetValue(key, out ghost) || ghost == null || !ghost.IsAlive)
            {
                ghost = new GhostTrain(template, snapshot.PlayerId, snapshot.TrainSlot, playerName, InterpolationDelay);
                ghosts[key] = ghost;
            }

            if (snapshot.TrainSlot == 0 && !string.IsNullOrEmpty(playerName)) ghost.Name = playerName;
            ghost.Apply(snapshot);

            if (snapshot.TrainSlot == 0 && snapshot.Wagons.Length > 0)
            {
                RemoveOverlappingParkedGhost(snapshot);
            }
        }

        private void RemoveOverlappingParkedGhost(PlayerSnapshot snapshot)
        {
            List<byte> obsolete = null;
            foreach (var g in ghosts.Values)
            {
                if (g == null || g.PlayerId != snapshot.PlayerId || g.TrainSlot == 0) continue;
                if (!LanManager.ContainsCars(snapshot, g.WagonCount, i =>
                    g.TryGetWagonTransform(i, out var pos, out _) ? pos : Vector3.positiveInfinity)) continue;
                if (obsolete == null) obsolete = new List<byte>();
                obsolete.Add(g.TrainSlot);
            }
            if (obsolete != null)
                foreach (byte slot in obsolete) RemoveSlot(snapshot.PlayerId, slot);
        }

        public void DisarmCollidersNear(MainTrain local)
        {
            if (local == null) return;
            foreach (GhostTrain ghost in ghosts.Values)
            {
                if (ghost != null) ghost.DisarmIfNear(local);
            }
        }

        public float GetNearestGhostDistanceAlongTrack(MainTrain local, PathAnalizer pa, float maxScanDist = 1000f)
        {
            if (local == null || pa == null || pa.points == null || pa.points.Length == 0 || ghosts.Count == 0)
            {
                return maxScanDist;
            }

            scanGhostCenters.Clear();
            scanGhostHalfLens.Clear();
            foreach (GhostTrain ghost in ghosts.Values)
            {
                if (ghost != null && ghost.IsAlive)
                {
                    ghost.CollectWagonWorldBounds(scanGhostCenters, scanGhostHalfLens);
                }
            }
            int gCount = scanGhostCenters.Count;
            if (gCount == 0) return maxScanDist;

            float best = maxScanDist;
            const float maxLatSq = 2.4f * 2.4f;

            // Follow only the selected route. A tangent can cross a neighbouring track.
            // 2. Spline-segment scan starting with [local.pos -> pa.points[local.cur]].
            int cur = local.cur;
            int inc = local.increment != 0 ? local.increment : 1;
            Vector3 prevPt = local.pos;
            float accum = 0f;

            for (int step = 0; step < 400 && accum < maxScanDist; step++)
            {
                int targetPoint;
                int nextInc;
                if (step == 0 && cur >= 0 && cur < pa.points.Length)
                {
                    targetPoint = cur;
                    nextInc = inc;
                }
                else
                {
                    pa.get_next_point(cur, inc, out targetPoint, out nextInc);
                    if (targetPoint < 0 || targetPoint >= pa.points.Length || targetPoint == cur) break;
                }

                Vector3 pt = pa.points[targetPoint];
                Vector3 seg = pt - prevPt;
                float segLen = seg.magnitude;
                if (segLen > 0.001f)
                {
                    Vector3 dir = seg / segLen;
                    for (int g = 0; g < gCount; g++)
                    {
                        float halfLen = scanGhostHalfLens[g];
                        Vector3 diff = scanGhostCenters[g] - prevPt;
                        float proj = Vector3.Dot(diff, dir);
                        if (proj < -halfLen || proj > segLen + halfLen) continue;
                        float latSq = (diff - dir * proj).sqrMagnitude;
                        if (latSq <= maxLatSq)
                        {
                            float d = accum + Mathf.Max(0f, proj - halfLen);
                            if (d < best) best = d;
                        }
                    }
                }

                accum += segLen;
                prevPt = pt;
                cur = targetPoint;
                inc = nextInc;
                if (cur == local.next_block_point) break;
            }

            return best;
        }

        public void RemoveSlot(int playerId, byte trainSlot)
        {
            int key = playerId * 1000 + trainSlot;
            GhostTrain ghost;
            if (ghosts.TryGetValue(key, out ghost))
            {
                if (ghost != null)
                {
                    ghost.Dispose();
                }
                ghosts.Remove(key);
            }
            if (trainSlot == 0)
            {
                DestroyMapMarker(playerId);
            }
            else
            {
                DestroyMapMarker(100000 + playerId * 1000 + trainSlot);
            }
        }

        public void Remove(int playerId)
        {
            List<int> toRemove = new List<int>();
            foreach (KeyValuePair<int, GhostTrain> kv in ghosts)
            {
                if (kv.Value != null && kv.Value.PlayerId == playerId)
                {
                    kv.Value.Dispose();
                    toRemove.Add(kv.Key);
                }
            }
            for (int i = 0; i < toRemove.Count; i++)
            {
                ghosts.Remove(toRemove[i]);
            }
            DestroyMapMarker(playerId);
        }

        public void Clear()
        {
            foreach (GhostTrain ghost in ghosts.Values)
            {
                if (ghost != null)
                {
                    ghost.Dispose();
                }
            }
            ghosts.Clear();

            foreach (GameObject marker in mapMarkers.Values)
            {
                if (marker != null) Object.Destroy(marker);
            }
            mapMarkers.Clear();
            foreach (var item in localMarkerBlocks)
                if (item.Key != null) item.Key.SetPropertyBlock(item.Value);
            foreach (var item in localMarkerColors)
                if (item.Key != null) item.Key.color = item.Value;
            localMarkerBlocks.Clear();
            localMarkerColors.Clear();
            cachedMainMarker = null;
            cachedMinimapCamera = null;
            GhostTrain.ClearStaticCaches();
        }

        public void Update()
        {
            if (ghosts.Count > 0)
            {
                foreach (GhostTrain ghost in ghosts.Values)
                {
                    if (ghost != null) ghost.Update();
                }
            }
            UpdateMapMarkers();
        }

        private void UpdateMapMarkers()
        {
            controls ctrl = controls.CTRL;
            bool mapOpen = ctrl != null && ctrl.minimap_enabled &&
                LanManager.Instance?.Jobs.Current != LanManager.Dispatch.Event.Night;

            if (!mapOpen)
            {
                foreach (GameObject marker in mapMarkers.Values)
                {
                    if (marker != null && marker.activeSelf) marker.SetActive(false);
                }
                return;
            }

            if (cachedMainMarker == null)
            {
                cachedMainMarker = GameObject.Find("minimapMainTrain");
                if (cachedMainMarker != null && LanManager.Instance != null)
                {
                    foreach (var renderer in cachedMainMarker.GetComponentsInChildren<Renderer>(true))
                    {
                        var block = new MaterialPropertyBlock();
                        renderer.GetPropertyBlock(block);
                        localMarkerBlocks[renderer] = block;
                        if (renderer is SpriteRenderer sprite) localMarkerColors[sprite] = sprite.color;
                    }
                    TintMapMarker(cachedMainMarker, PlayerColors.For(LanManager.Instance.LocalPlayerId));
                }
            }
            if (cachedMainMarker == null) return;

            HashSet<int> activeMarkers = new HashSet<int>();
            foreach (GhostTrain ghost in ghosts.Values)
            {
                if (ghost == null || !ghost.IsAlive || ghost.TrainSlot != 0) continue;

                Vector3 headPos;
                Quaternion headRot;
                if (!ghost.TryGetHeadTransform(out headPos, out headRot)) continue;

                int markerKey = ghost.PlayerId;
                activeMarkers.Add(markerKey);
                GameObject marker = GetOrCreateMapMarker(markerKey, cachedMainMarker);
                if (marker == null) continue;

                marker.transform.position = new Vector3(headPos.x, headPos.y + 40.5f, headPos.z);
                marker.transform.rotation = ghost.FlipMapMarker ? headRot * Quaternion.Euler(0f, 180f, 0f) : headRot;
                marker.transform.localScale = cachedMainMarker.transform.localScale;
                if (!marker.activeSelf) marker.SetActive(true);
            }

            foreach (KeyValuePair<int, GameObject> kv in mapMarkers)
            {
                if (!activeMarkers.Contains(kv.Key) && kv.Value != null && kv.Value.activeSelf)
                {
                    kv.Value.SetActive(false);
                }
            }
        }

        private GameObject GetOrCreateMapMarker(int playerId, GameObject mainMarker)
        {
            GameObject marker;
            if (mapMarkers.TryGetValue(playerId, out marker) && marker != null)
            {
                return marker;
            }

            marker = Object.Instantiate(mainMarker, mainMarker.transform.parent);
            marker.name = "LAN_MapMarker_" + playerId;
            MainTrainMinimap[] autoTrackers = marker.GetComponentsInChildren<MainTrainMinimap>(true);
            for (int i = 0; i < autoTrackers.Length; i++)
            {
                if (autoTrackers[i] != null)
                {
                    autoTrackers[i].enabled = false;
                    Object.Destroy(autoTrackers[i]);
                }
            }
            TintMapMarker(marker, PlayerColors.For(playerId));
            mapMarkers[playerId] = marker;
            return marker;
        }

        private static void TintMapMarker(GameObject marker, Color color)
        {
            Renderer[] renderers = marker.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                SharedPropBlock.Clear();
                r.GetPropertyBlock(SharedPropBlock);
                SharedPropBlock.SetColor("_Color", color);
                r.SetPropertyBlock(SharedPropBlock);
            }

            SpriteRenderer[] sprites = marker.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < sprites.Length; i++)
            {
                if (sprites[i] != null) sprites[i].color = color;
            }
        }

        private void DestroyMapMarker(int playerId)
        {
            GameObject marker;
            if (mapMarkers.TryGetValue(playerId, out marker))
            {
                if (marker != null) Object.Destroy(marker);
                mapMarkers.Remove(playerId);
            }
        }

        public void DrawNameTags()
        {
            if (!ShowNameTags || ghosts.Count == 0 || LanManager.Instance?.Jobs.Current == LanManager.Dispatch.Event.Night) return;

            controls ctrl = controls.CTRL;
            bool mapOpen = ctrl != null && ctrl.minimap_enabled;

            Camera camera = null;
            if (mapOpen)
            {
                camera = ctrl.Minimapcamera;
                if (camera == null)
                {
                    if (cachedMinimapCamera == null)
                    {
                        GameObject camObj = GameObject.Find("Camera_minimap");
                        if (camObj != null) cachedMinimapCamera = camObj.GetComponent<Camera>();
                    }
                    camera = cachedMinimapCamera;
                }
                if (camera == null || camera.targetTexture != null) return;
            }
            else
            {
                camera = Camera.main;
                if (camera == null)
                {
                    GameObject cameraObject = GameObject.Find("Main Camera");
                    if (cameraObject != null) camera = cameraObject.GetComponent<Camera>();
                }
                if (camera == null) return;
            }

            EnsureStyles();

            foreach (GhostTrain ghost in ghosts.Values)
            {
                if (ghost == null || !ghost.IsAlive || ghost.TrainSlot != 0) continue;

                string displayName = ResolveDisplayName(ghost);
                if (string.IsNullOrEmpty(displayName)) continue;

                Vector3 screen;
                if (mapOpen)
                {
                    GameObject marker;
                    Vector3 headPos;
                    Quaternion headRot;
                    if (mapMarkers.TryGetValue(ghost.PlayerId, out marker) && marker != null)
                    {
                        screen = camera.WorldToScreenPoint(marker.transform.position);
                    }
                    else if (ghost.TryGetHeadTransform(out headPos, out headRot))
                    {
                        screen = camera.WorldToScreenPoint(new Vector3(headPos.x, 0f, headPos.z));
                    }
                    else
                    {
                        continue;
                    }
                    if (screen.z <= 0f) continue;
                    screen.y += 18f;
                }
                else
                {
                    if (!ghost.TryGetScreenNameTag(camera, out screen)) continue;
                }

                float x = screen.x;
                float y = Screen.height - screen.y;
                Rect rect = new Rect(x - 110f, y - 14f, 220f, 28f);

                Color oldColor = GUI.color;
                GUI.color = new Color(0f, 0f, 0f, 0.75f);
                GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), displayName, shadowStyle);
                GUI.color = oldColor;
                nameStyle.normal.textColor = PlayerColors.For(ghost.PlayerId);
                GUI.Label(rect, displayName, nameStyle);
            }
        }

        private static string ResolveDisplayName(GhostTrain ghost)
        {
            LanManager manager = LanManager.Instance;
            if (manager != null)
            {
                for (int i = 0; i < manager.Players.Count; i++)
                {
                    LanPlayer p = manager.Players[i];
                    if (p != null && p.Id == ghost.PlayerId && !string.IsNullOrEmpty(p.Name))
                    {
                        ghost.Name = p.Name;
                        return p.Name;
                    }
                }
            }
            return ghost.Name;
        }

        private void EnsureStyles()
        {
            if (nameStyle != null) return;

            nameStyle = new GUIStyle(GUI.skin.label);
            nameStyle.alignment = TextAnchor.MiddleCenter;
            nameStyle.fontSize = 16;
            nameStyle.fontStyle = FontStyle.Bold;
            nameStyle.richText = false;
            nameStyle.wordWrap = false;

            shadowStyle = new GUIStyle(nameStyle);
            shadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
        }
    }
}
