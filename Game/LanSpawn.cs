using System.Collections.Generic;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        private static bool SpawnPointFree(PathAnalizer pa, int point, bool electric, byte powerType, int owner)
        {
            if (point < 0 || point >= pa.points.Length || pa.station_border[point] == -10) return false;
            if (pa.metroOnMap && pa.underground[point] > 0f && (!electric || powerType != 3)) return false;
            if (electric && (pa.electricity_type[point] != powerType || pa.electricity[point] <= 0.05f))
                return false;
            int block = pa.points_block[point];
            int path = pa.points_path[point];
            if (block >= pa.blocks.Length || path >= pa.paths.Length) return false;
            if (block >= 0 && (pa.blocks[block] >= 0 || pa.blocks_reserve[block] >= 0)) return false;
            if (path >= 0 && (pa.paths[path] >= 0 || pa.paths_reserve[path] >= 0)) return false;
            if (pa.entrance_blocker == null || pa.entrance_blocker[point] == byte.MaxValue) return true;
            int blocker = pa.entrance_blocker[point];
            return pa.stationBlockers != null && blocker < pa.stationBlockers.Length &&
                pa.stationBlockers[blocker] != null && !pa.stationBlockers[blocker].CheckBlockerState(owner);
        }

        // Some maps keep simulation points beyond the visible end of the rails.
        // On surface lines check the ground between points as well as at the axles.
        private static bool AboveGround(Vector3 position, Terrain[] terrains, int mask)
        {
            foreach (Terrain terrain in terrains)
            {
                if (terrain == null || terrain.terrainData == null) continue;
                Vector3 origin = terrain.transform.position;
                Vector3 size = terrain.terrainData.size;
                if (position.x < origin.x || position.z < origin.z ||
                    position.x > origin.x + size.x || position.z > origin.z + size.z) continue;
                if (terrain.SampleHeight(position) + origin.y > position.y + 0.6f) return false;
            }
            return mask == 0 || !Physics.Raycast(position + Vector3.up * 512f, Vector3.down, 511.4f,
                mask, QueryTriggerInteraction.Ignore);
        }

        private static bool HasStationExit(PathAnalizer pa, int exit, int inc, bool electric, byte powerType,
            Terrain[] terrains, int terrainMask)
        {
            // A station border has a sign relative to the direction of travel.
            if (pa.station_border[exit] != -inc) return false;
            int cur = exit;
            var visited = new HashSet<int> { exit };
            float distance = 0f;
            for (int i = 0; i < 64 && distance < 60f; i++)
            {
                pa.get_next_point(cur, inc, out int next, out int nextInc);
                if (next < 0 || next >= pa.points.Length || !visited.Add(next) ||
                    pa.station_border[next] == -10 || Mathf.Abs(nextInc) != 1) return false;
                Vector3 delta = pa.points[next] - pa.points[cur];
                if (delta.sqrMagnitude < 0.0001f || Mathf.Abs(delta.y) > delta.magnitude * 0.15f) return false;
                if (electric && (pa.electricity_type[next] != powerType || pa.electricity[next] <= 0.05f))
                    return false;
                bool tunnel = pa.metroOnMap && (pa.underground[cur] > 0f || pa.underground[next] > 0f);
                if (tunnel && (!electric || powerType != 3)) return false;
                if (!tunnel)
                {
                    float span = Mathf.Min(60f - distance, delta.magnitude);
                    for (float d = 0f; d < span; d += 10f)
                        if (!AboveGround(pa.points[cur] + delta.normalized * d, terrains, terrainMask)) return false;
                }
                distance += delta.magnitude;
                cur = next;
                inc = nextInc;
            }
            return distance >= 60f;
        }

        private bool FindFreeSpawnPointForPlayer(LanPlayer player, out int outCur, out int outInc,
            out Vector3 outPos, out Vector3 outPosRev)
        {
            outCur = -1;
            outInc = 1;
            outPos = outPosRev = Vector3.zero;
            PathAnalizer pa = PathAnalizer.PA;
            MainTrain host = controls.CTRL?.train;
            if (pa == null || pa.stations == null || pa.points == null || host == null) return false;
            bool selected = player.SpawnLength > 0;
            bool electric = selected ? player.SpawnElectric : host.is_electric;
            byte powerType = selected ? player.SpawnPowerType : host.electricity_type;
            float required = selected ? player.SpawnLength : Mathf.Max(70f, host.length + 25f);
            int owner = PeerStart(player.Id);
            var positions = new List<Vector3>();
            // Include the tails of long consists and stationary wagons, even when their
            // colliders are asleep or the native block table has not been refreshed yet.
            foreach (var wagon in UnityEngine.Object.FindObjectsOfType<TrainCollisionMain>())
            {
                if (wagon == null || !wagon.gameObject.activeInHierarchy) continue;
                positions.Add(wagon.transform.position + wagon.transform.forward * (wagon.second_axis * 0.5f));
            }
            ghosts?.CollectWagonPositions(positions, Vector3.zero, 0f);
            foreach (var pending in recentAssignedSpawns)
                if (pending.Key != player.Id) positions.Add(pending.Value);

            var terrains = Terrain.activeTerrains;
            int terrainMask = LayerMask.GetMask("Terrain");
            float best = -1f;
            foreach (int[] station in pa.stations)
            {
                if (station == null) continue;
                for (int p = 0; p + 1 < station.Length; p += 2)
                {
                    int low = Mathf.Min(station[p], station[p + 1]);
                    int high = Mathf.Max(station[p], station[p + 1]);
                    if (low < 0 || high >= pa.points.Length || high - low < 2) continue;
                    if (pa.station_border[low] != 1 && pa.station_border[high] != -1) continue;
                    // Stations are contiguous track ranges. Never advance past the other
                    // border to make a short track appear long enough for the train.
                    Vector3 a = pa.points[low], b = pa.points[high];
                    float length = Vector3.Distance(a, b);
                    if (length < required + 20f || Mathf.Abs(a.y - b.y) > 2f) continue;
                    Vector3 axis = (b - a) / length;
                    float clearance = float.MaxValue;
                    foreach (Vector3 pos in positions)
                    {
                        float along = Mathf.Clamp(Vector3.Dot(pos - a, axis), 0f, length);
                        clearance = Mathf.Min(clearance, (pos - (a + along * axis)).sqrMagnitude);
                        if (clearance < 16f) break;
                    }
                    if (clearance < 16f || clearance <= best) continue;

                    bool free = true;
                    bool underground = false;
                    for (int point = low + 1; point < high; point++)
                    {
                        if (pa.metroOnMap && pa.underground[point] > 0f) underground = true;
                        if (!SpawnPointFree(pa, point, electric, powerType, owner) ||
                            pa.prev_point[point] != point - 1 || pa.next_point[point] != point + 1 ||
                            pa.points_block[point] < 0 || pa.is_switch[point] != -10 ||
                            Vector3.Dot(pa.points[point] - pa.points[point - 1], axis) <= 0f)
                        {
                            free = false;
                            break;
                        }
                    }
                    if (!free || !pa.check_path_is_free_between_two_points(a, b)) continue;
                    // Only a designated metro tunnel may legitimately have ground above it.
                    if (!underground)
                    {
                        for (float d = 8f; d < length - 4f; d += 10f)
                        {
                            if (AboveGround(a + axis * d, terrains, terrainMask)) continue;
                            free = false;
                            break;
                        }
                    }
                    if (!free) continue;

                    for (int inc = 1; inc >= -1; inc -= 2)
                    {
                        int start = inc > 0 ? low : high;
                        int exit = inc > 0 ? high : low;
                        if (!HasStationExit(pa, exit, inc, electric, powerType, terrains, terrainMask)) continue;
                        // Place the front between two track points. cur is the NEXT point
                        // along the direction of motion, not necessarily the nose position.
                        float noseDistance = (length + required) * 0.5f;
                        Vector3 direction = axis * inc;
                        Vector3 origin = pa.points[start];
                        int cur = start + inc;
                        while (cur != exit && Vector3.Dot(pa.points[cur] - origin, direction) < noseDistance)
                            cur += inc;
                        if (cur == exit)
                        {
                            cur -= inc;
                            noseDistance = Vector3.Dot(pa.points[cur] - origin, direction);
                            if (noseDistance < required + 5f) continue;
                        }
                        Vector3 previous = pa.points[cur - inc];
                        Vector3 segment = pa.points[cur] - previous;
                        float forward = Vector3.Dot(segment, direction);
                        if (forward < 0.001f) continue;
                        float fraction = (noseDistance - Vector3.Dot(previous - origin, direction)) / forward;
                        Vector3 nose = Vector3.Lerp(previous, pa.points[cur], fraction);
                        if (!underground && !AboveGround(nose, terrains, terrainMask)) continue;
                        outCur = cur;
                        outInc = inc;
                        outPos = nose;
                        outPosRev = previous;
                        best = clearance;
                        break;
                    }
                }
            }
            if (outCur < 0) return false;
            recentAssignedSpawns[player.Id] = outPos;
            return true;
        }
    }
}
