using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ElectricTrainsLan.Game
{
    /// <summary>
    /// Serializes the current world exactly like DataPersistenceManager.Save does,
    /// and applies a received snapshot without touching the load/save UI.
    /// </summary>
    public static class SaveSync
    {
        private const BindingFlags PrivateInstance =
            BindingFlags.Instance | BindingFlags.NonPublic;

        public static byte[] Build(out string level, out string error)
        {
            string json = BuildJson(out level, out error);
            if (json == null) return null;
            return Compress(json);
        }

        public static string BuildJson(out string level, out string error)
        {
            level = null;
            error = null;

            try
            {
                DataPersistenceManager dpm = DataPersistenceManager.DPM;
                if (dpm == null)
                {
                    error = "Менеджер сохранений игры не найден";
                    return null;
                }

                ref GameData data = ref dpm.GetData();
                if (data == null || string.IsNullOrEmpty(data.level))
                {
                    error = "Игра ещё не загрузила мир";
                    return null;
                }

                if (data.level.Contains("mission"))
                {
                    error = "Миссии не поддерживаются. Хост должен играть во фриплее";
                    return null;
                }

                data.ItitArrays();
                if (DataSettings.DS != null)
                {
                    data.Max_wagon_count = DataSettings.DS.Max_wagon_count;
                }

                if (rotation_switch.RS != null)
                {
                    rotation_switch.RS.SaveData(ref data);
                }

                var objects = UnityEngine.Object.FindObjectsOfType<MonoBehaviour>()
                    .OfType<IDataPersistence>();
                foreach (IDataPersistence persistence in objects)
                {
                    try
                    {
                        persistence.SaveData(ref data);
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning("[ET-LAN] SaveData failed on " +
                            persistence.GetType().Name + ": " + ex.Message);
                    }
                }

                if (PathAnalizer.PA != null)
                {
                    PathAnalizer.PA.SaveData(ref data);
                }
                if (RoadPaths.RP != null)
                {
                    RoadPaths.RP.SaveData(ref data);
                }

                level = data.level;
                JsonSerializerSettings settings = new JsonSerializerSettings
                {
                    Formatting = Formatting.None,
                    ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                    Converters =
                    {
                        new QuaternionConverter(),
                        new Vector3Converter()
                    }
                };
                return JsonConvert.SerializeObject(data, settings);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Debug.LogError("[ET-LAN] Build save failed: " + ex);
                return null;
            }
        }

        public static byte[] CompressJson(string json)
        {
            return Compress(json);
        }

        public static bool Apply(byte[] gzipJson, out string level, out string error)
        {
            level = null;
            error = null;

            try
            {
                if (gzipJson == null || gzipJson.Length == 0)
                {
                    error = "Пустой сейв";
                    return false;
                }

                string json = Decompress(gzipJson);

                DataPersistenceManager dpm = DataPersistenceManager.DPM;
                if (dpm == null)
                {
                    GameObject dpmObject = GameObject.Find("DataPersistenceManager");
                    if (dpmObject != null) dpm = dpmObject.GetComponent<DataPersistenceManager>();
                }
                if (dpm == null)
                {
                    DataPersistenceManager[] all = Resources.FindObjectsOfTypeAll<DataPersistenceManager>();
                    for (int i = 0; i < all.Length; i++)
                    {
                        if (all[i] == null || !all[i].gameObject.scene.IsValid()) continue;
                        all[i].gameObject.SetActive(true);
                        dpm = all[i];
                        break;
                    }
                }
                if (dpm == null)
                {
                    GameObject dpmObject = new GameObject("DataPersistenceManager");
                    dpm = dpmObject.AddComponent<DataPersistenceManager>();
                }
                if (dpm == null)
                {
                    error = "Менеджер сохранений игры не найден";
                    return false;
                }

                JsonSerializerSettings settings = new JsonSerializerSettings
                {
                    ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                    Converters =
                    {
                        new QuaternionConverter(),
                        new Vector3Converter()
                    }
                };
                GameData data = JsonConvert.DeserializeObject<GameData>(json, settings);
                if (data == null || string.IsNullOrEmpty(data.level))
                {
                    error = "Повреждённый сейв";
                    return false;
                }
                if (data.level.Contains("mission"))
                {
                    error = "Хост играет миссию, а миссии не поддерживаются";
                    return false;
                }
                if (!Application.CanStreamedLevelBeLoaded(data.level))
                {
                    error = "Карта хоста недоступна в этой версии игры: " + data.level;
                    return false;
                }

                FieldInfo dataField = typeof(DataPersistenceManager).GetField("gameData", PrivateInstance);
                if (dataField == null)
                {
                    error = "Не удалось получить доступ к данным игры";
                    return false;
                }

                GameObject linkObject = FindFreeplayLink();
                if (linkObject == null)
                {
                    linkObject = new GameObject("Freeplay_link");
                    linkObject.AddComponent<Freeplay_link>();
                }

                Freeplay_link link = linkObject.GetComponent<Freeplay_link>();
                if (link == null)
                {
                    link = linkObject.AddComponent<Freeplay_link>();
                }

                if (!linkObject.activeSelf) linkObject.SetActive(true);

                link.task = data.task;
                link.train = data.train;
                link.train_color_version = data.train_color_version;
                link.train_power_type = data.train_power_type;
                link.difficulty = data.difficulty;
                link.season = data.season;
                link.time_of_day = data.time_of_day;
                link.sediment = data.sediment;
                link.loadFromFile = "LAN_session.ets";

                if (DataSettings.DS != null)
                {
                    DataSettings.DS.SetWagonCount(data.Max_wagon_count);
                }

                dpm.transform.SetParent(null, false);
                linkObject.transform.SetParent(null, false);
                UnityEngine.Object.DontDestroyOnLoad(dpm.gameObject);
                UnityEngine.Object.DontDestroyOnLoad(linkObject);

                dataField.SetValue(dpm, data);

                FieldInfo loadedField = typeof(DataPersistenceManager).GetField("loadedFromFile", PrivateInstance);
                if (loadedField != null)
                {
                    loadedField.SetValue(dpm, true);
                }

                dpm.loadPointsReferenceRequired =
                    data.level == "fp_level_7" && data.version < 0.907f;

                level = data.level;
                Time.timeScale = 1f;
                AudioListener.pause = false;
                SceneManager.LoadScene(data.level);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Debug.LogError("[ET-LAN] Apply save failed: " + ex);
                return false;
            }
        }

        private static GameObject FindFreeplayLink()
        {
            GameObject found = GameObject.Find("Freeplay_link");
            if (found != null) return found;

            Freeplay_link[] all = Resources.FindObjectsOfTypeAll<Freeplay_link>();
            for (int i = 0; i < all.Length; i++)
            {
                Freeplay_link link = all[i];
                if (link == null) continue;
                GameObject go = link.gameObject;
                if (!go.scene.IsValid()) continue; // prefab/asset, not a scene object
                if (!go.activeInHierarchy) continue; // inactive objects are not found by the game later
                return go;
            }
            return null;
        }

        private static byte[] Compress(string text)
        {
            byte[] raw = Encoding.UTF8.GetBytes(text);
            using (MemoryStream output = new MemoryStream())
            {
                using (GZipStream gzip = new GZipStream(output, CompressionMode.Compress, true))
                {
                    gzip.Write(raw, 0, raw.Length);
                }
                return output.ToArray();
            }
        }

        private static string Decompress(byte[] compressed)
        {
            using (MemoryStream input = new MemoryStream(compressed))
            {
                using (GZipStream gzip = new GZipStream(input, CompressionMode.Decompress))
                {
                    using (MemoryStream output = new MemoryStream())
                    {
                        byte[] buffer = new byte[81920];
                        int read;
                        while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                        }
                        return Encoding.UTF8.GetString(output.ToArray());
                    }
                }
            }
        }
    }
}
