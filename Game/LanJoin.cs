using System.Collections.Generic;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        // The game saves a parked MainTrain as an enabled FreeTrain under the same
        // object name. Keep the identities from this particular save through scene load.
        private readonly HashSet<(string name, int id)> hostParkedCopies = new HashSet<(string, int)>();

        private List<(string name, int id)> HostParkedCopies()
        {
            var result = new List<(string, int)>();
            foreach (var mt in ownedTrains)
            {
                if (mt == null || mt == controls.CTRL.train || mt.enabled || !IsTrainAlive(mt)) continue;
                var ft = mt.freetrainMirror;
                if (IsFreeTrainAlive(ft)) result.Add((ft.name, ft.train_id));
            }
            return result;
        }

        private void HideHostParkedCopies()
        {
            if (hostParkedCopies.Count == 0) return;
            var active = controls.CTRL.train;
            foreach (var ft in UnityEngine.Object.FindObjectsOfType<FreeTrain>(true))
            {
                if (ft == null || !ft.isActiveAndEnabled || ft == active.freetrainMirror ||
                    !hostParkedCopies.Contains((ft.name, ft.train_id)) || ft.wagon == null) continue;
                var mt = ft.maintrainMirror;
                if (mt == active || (mt != null && mt.enabled)) continue;

                // Only retire cars still attached to this mirror. Coupled cars may
                // already belong to the loaded locomotive or a converted AI.
                ft.StopAllCoroutines();
                ft.enabled = false;
                hiddenSceneFreeTrains.Add(ft);
                dirtySceneFreeTrains.Remove(ft);
                if (mt != null) mt.train_disabled = true;
                for (int i = 0; i < ft.Real_wagon_count && i < ft.wagon.Length; i++)
                {
                    var body = ft.wagon[i];
                    if (body == null || System.Array.IndexOf(active.wagon, body, 0,
                        Mathf.Min(active.Real_wagon_count, active.wagon.Length)) >= 0) continue;
                    var tc = body.GetComponent<TrainCollisionMain>();
                    if (tc != null && (tc.dt != null || (tc.ftcur != null && tc.ftcur != ft))) continue;
                    body.gameObject.SetActive(false);
                }
                ClearTrainIdFromPathAnalizer(PathAnalizer.PA, ft.train_id);
            }
            hostParkedCopies.Clear();
            Physics.SyncTransforms();
        }
    }
}
