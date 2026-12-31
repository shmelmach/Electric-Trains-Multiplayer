using System.Collections.Generic;
using UnityEngine;

namespace ElectricTrainsLan.Game
{
    internal sealed partial class MissionRoutes
    {
        internal sealed class Journey
        {
            internal float[] Distance;
            internal int[] Previous;
            internal int Start;
            internal float To(Stop stop) => Distance[(stop.Low + stop.High) / 2];
            internal int[] Path(int point)
            {
                var path = new List<int>();
                while (point >= 0)
                {
                    path.Add(point);
                    if (point == Start) { path.Reverse(); return path.ToArray(); }
                    point = Previous[point];
                }
                return System.Array.Empty<int>();
            }
        }

        // Label-correcting shortest paths over both possible switch settings.
        // Reversing is allowed. Only keep trees used by the current planning pass.
        private readonly Dictionary<(int, byte), Journey> journeys = new Dictionary<(int, byte), Journey>();
        internal void ClearJourneys() => journeys.Clear();
        internal Journey From(CabReport cab, int start = -1)
        {
            if (start < 0) start = cab.Point;
            if (journeys.TryGetValue((start, cab.Power), out var tree)) return tree;
            int n = pa.points.Length;
            tree = new Journey { Distance = new float[n], Previous = new int[n], Start = start };
            System.Array.Fill(tree.Distance, float.PositiveInfinity);
            System.Array.Fill(tree.Previous, -1);
            if (start < 0 || start >= n || cab.Power > 3) return tree;
            var map = Network(cab.Power);
            if (map[start] < 0) return tree;
            var pending = new Queue<int>();
            var queued = new bool[n];
            tree.Distance[start] = 0;
            pending.Enqueue(start);
            while (pending.Count > 0)
            {
                int i = pending.Dequeue();
                queued[i] = false;
                for (int dir = -1; dir <= 1; dir += 2)
                    for (int branch = 0; branch < (pa.is_switch[i] >= 0 ? 2 : 1); branch++)
                    {
                        pa.get_next_point_with_defined_switch_state(i, dir, branch != 0, out _, out int next, out _);
                        if (next < 0 || next >= n || map[next] < 0) continue;
                        float cost = tree.Distance[i] + Vector3.Distance(pa.points[i], pa.points[next]);
                        if (cost >= tree.Distance[next]) continue;
                        tree.Distance[next] = cost;
                        tree.Previous[next] = i;
                        if (queued[next]) continue;
                        pending.Enqueue(next);
                        queued[next] = true;
                    }
            }
            if (journeys.Count >= 12) journeys.Clear();
            journeys[(start, cab.Power)] = tree;
            return tree;
        }

        internal List<Stop> Local(CabReport c, bool? passenger = null, bool wired = false)
        {
            var list = Choices(c, passenger, wired);
            var tree = From(c);
            list.RemoveAll(s => float.IsInfinity(tree.To(s)));
            // Keep the random station draw within each travel-time band.
            var result = new List<Stop>();
            foreach (float radius in new[] { 6000f, 16000f, float.MaxValue })
                foreach (var s in list)
                    if (tree.To(s) <= radius && !result.Contains(s)) result.Add(s);
            return result;
        }

        internal Stop District(int point)
        {
            Stop nearest = null;
            float best = float.MaxValue;
            foreach (var s in stops)
            {
                float distance = (pa.points[point] - s.Target).sqrMagnitude;
                if (distance < best) { best = distance; nearest = s; }
            }
            return nearest;
        }

        internal static int Mid(Stop s) => (s.Low + s.High) / 2;
        internal Stop Site(int point) => new Stop { Low = point, High = point, Target = pa.points[point], Repair = true };
    }
}
