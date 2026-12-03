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

        public float InterpolationDelay = 0.12f;
        public bool ShowNameTags = true;

        private GUIStyle nameStyle;
        private GUIStyle shadowStyle;
        private static readonly MaterialPropertyBlock SharedPropBlock = new MaterialPropertyBlock();
        private readonly Dictionary<int, int> ghostTrackPointHints = new Dictionary<int, int>();
        private readonly List<Vector3> scanGhostCenters = new List<Vector3>();
        private readonly List<float> scanGhostHalfLens = new List<float>();
        private float nextBlockOccupyAt;

        public static int FindNearestTrackPoint(PathAnalizer pa, Vector3 pos, int hint)
        {
            if (pa == null || pa.points == null || pa.points.Length == 0) return -1;
            Vector3[] pts = pa.points;
            int len = pts.Length;

            if (hint >= 0 && hint < len)
            {
                int start = Mathf.Max(0, hint - 30);
                int end = Mathf.Min(len - 1, hint + 30);
                int bestLocal = -1;
                float bestLocalSq = 900f; // 30m
                for (int i = start; i <= end; i++)
                {
                    float sq = (pts[i] - pos).sqrMagnitude;
                    if (sq < bestLocalSq)
                    {
                        bestLocalSq = sq;
                        bestLocal = i;
                    }
                }
                if (bestLocal >= 0) return bestLocal;
            }

            int best = -1;
            float bestSq = float.MaxValue;
            for (int i = 0; i < len; i++)
            {
                float sq = (pts[i] - pos).sqrMagnitude;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    best = i;
                }
            }
            return bestSq <= 400f ? best : -1;
        }

        public static void ClearVirtualTrainBlocks(int trainId)
        {
            PathAnalizer pa = PathAnalizer.PA;
            if (pa == null) return;
            if (pa.blocks != null)
            {
                for (int i = 0; i < pa.blocks.Length; i++)
                {
                    if (pa.blocks[i] == trainId) pa.blocks[i] = -1;
                }
            }
            if (pa.blocks_reserve != null)
            {
                for (int i = 0; i < pa.blocks_reserve.Length; i++)
                {
                    if (pa.blocks_reserve[i] == trainId) pa.blocks_reserve[i] = -1;
                }
            }
            if (pa.paths != null)
            {
                for (int i = 0; i < pa.paths.Length; i++)
                {
                    if (pa.paths[i] == trainId) pa.paths[i] = -1;
                }
            }
            if (pa.paths_reserve != null)
            {
                for (int i = 0; i < pa.paths_reserve.Length; i++)
                {
                    if (pa.paths_reserve[i] == trainId) pa.paths_reserve[i] = -1;
                }
            }
        }

        public void UpdateHostBlockOccupation()
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextBlockOccupyAt) return;
            nextBlockOccupyAt = now + 0.2f;

            PathAnalizer pa = PathAnalizer.PA;
            if (pa == null || pa.points == null || pa.points.Length == 0) return;

            foreach (KeyValuePair<int, GhostTrain> kv in ghosts)
            {
                GhostTrain g = kv.Value;
                if (g == null || !g.IsAlive) continue;
                Vector3 headPos;
                Quaternion headRot;
                if (!g.TryGetHeadTransform(out headPos, out headRot)) continue;

                int virtualId = 20000 + g.PlayerId * 100 + g.TrainSlot;
                OccupyPointForGhost(pa, virtualId, headPos, 0);

                Vector3 tailPos;
                Quaternion tailRot;
                if (g.WagonCount > 1 && g.TryGetWagonTransform(g.WagonCount - 1, out tailPos, out tailRot))
                {
                    OccupyPointForGhost(pa, virtualId, tailPos, 1);
                    if (g.WagonCount > 3)
                    {
                        Vector3 midPos;
                        Quaternion midRot;
                        if (g.TryGetWagonTransform(g.WagonCount / 2, out midPos, out midRot))
                        {
                            OccupyPointForGhost(pa, virtualId, midPos, 2);
                        }
                    }
                }
            }
        }

        private void OccupyPointForGhost(PathAnalizer pa, int virtualId, Vector3 pos, int subSlot)
        {
            int key = virtualId * 4 + subSlot;
            int hint;
            if (!ghostTrackPointHints.TryGetValue(key, out hint)) hint = -1;
            int cur = FindNearestTrackPoint(pa, pos, hint);
            if (cur < 0) return;

            if (hint >= 0 && hint != cur && pa.points_block != null &&
                hint < pa.points_block.Length && cur < pa.points_block.Length &&
                pa.points_block[hint] != pa.points_block[cur])
            {
                try { pa.deoccupy(hint, virtualId); } catch { }
            }
            ghostTrackPointHints[key] = cur;
            try { pa.occupy(cur, virtualId); } catch { }
        }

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
                RemoveOverlappingParkedGhost(snapshot.PlayerId, snapshot.Wagons[0].Position, snapshot.TrainName, snapshot.Wagons.Length);
            }
        }

        private void RemoveOverlappingParkedGhost(int playerId, Vector3 headPos, string trainName, int wagonCount)
        {
            List<int> toRemove = null;
            foreach (KeyValuePair<int, GhostTrain> kv in ghosts)
            {
                GhostTrain g = kv.Value;
                if (g == null || g.PlayerId != playerId) continue;
                if (g.TrainSlot < 1) continue;
                if (g.WagonCount != wagonCount) continue;
                if (!string.IsNullOrEmpty(trainName) && !string.IsNullOrEmpty(g.CurrentTrainName) &&
                    !string.Equals(g.CurrentTrainName, trainName, System.StringComparison.Ordinal))
                {
                    continue;
                }
                Vector3 gPos;
                Quaternion gRot;
                if (g.TryGetHeadTransform(out gPos, out gRot) && (gPos - headPos).sqrMagnitude < 4f)
                {
                    if (toRemove == null) toRemove = new List<int>();
                    g.Dispose();
                    toRemove.Add(kv.Key);
                }
            }
            if (toRemove != null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    ghosts.Remove(toRemove[i]);
                }
            }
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

            // 1. Straight-ahead ray check matching CheckPathFreeDistanceByRay orientation.
            if (local.wagon_pos != null && local.wagon_pos_2 != null &&
                local.wagon_pos.Length > 0 && local.wagon_pos_2.Length > 0)
            {
                Vector3 rayOrigin = local.wagon_pos[0];
                Vector3 rayVec = local.wagon_pos[0] - local.wagon_pos_2[0];
                float rayVecLen = rayVec.magnitude;
                if (rayVecLen > 0.001f)
                {
                    Vector3 rayDir = rayVec / rayVecLen;
                    float firstAxis = (local.first_axis_distance != null && local.first_axis_distance.Length > 0)
                        ? local.first_axis_distance[0]
                        : 0f;
                    for (int g = 0; g < gCount; g++)
                    {
                        float halfLen = scanGhostHalfLens[g];
                        Vector3 diff = scanGhostCenters[g] - rayOrigin;
                        float proj = Vector3.Dot(diff, rayDir);
                        if (proj < -halfLen || proj > maxScanDist + halfLen) continue;
                        float latSq = (diff - rayDir * proj).sqrMagnitude;
                        if (latSq <= maxLatSq)
                        {
                            float d = Mathf.Max(0f, proj - halfLen - firstAxis);
                            if (d < best) best = d;
                        }
                    }
                }
            }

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
                    ClearVirtualTrainBlocks(20000 + playerId * 100 + trainSlot);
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
                    ClearVirtualTrainBlocks(20000 + kv.Value.PlayerId * 100 + kv.Value.TrainSlot);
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
                    ClearVirtualTrainBlocks(20000 + ghost.PlayerId * 100 + ghost.TrainSlot);
                    ghost.Dispose();
                }
            }
            ghosts.Clear();
            ghostTrackPointHints.Clear();
            nextBlockOccupyAt = 0f;

            foreach (GameObject marker in mapMarkers.Values)
            {
                if (marker != null) Object.Destroy(marker);
            }
            mapMarkers.Clear();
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
            bool mapOpen = ctrl != null && ctrl.minimap_enabled;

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

                TintMapMarker(marker, new Color(0.15f, 0.9f, 1f, 1f));
                marker.transform.position = new Vector3(headPos.x, headPos.y + 40.5f, headPos.z);
                marker.transform.rotation = headRot;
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
            TintMapMarker(marker, new Color(0.15f, 0.9f, 1f, 1f));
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
                if (r.material != null) r.material.color = color;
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
            if (!ShowNameTags || ghosts.Count == 0) return;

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
            nameStyle.normal.textColor = new Color(1f, 0.92f, 0.55f);
            nameStyle.wordWrap = false;

            shadowStyle = new GUIStyle(nameStyle);
            shadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
        }
    }
}
