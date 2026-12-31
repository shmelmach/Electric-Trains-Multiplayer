using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using ElectricTrainsLan.Game;
using UnityEngine;
using UnityEngine.UI;

namespace ElectricTrainsLan
{
    [HarmonyPatch]
    internal static class ScenarioEffects
    {
        [HarmonyPrefix, HarmonyPatch(typeof(controls), "Switch_switch")]
        private static bool Switch()
        {
            var lan = LanManager.Instance;
            if (lan == null || PathAnalizer.PA == null || !lan.Jobs.Jammed(PathAnalizer.PA.switch_num)) return true;
            lan.Jobs.Notify("Стрелка неисправна • вызов в J");
            return false;
        }

        private static readonly System.Reflection.FieldInfo Delay = AccessTools.Field(typeof(WaitForSeconds), "m_Seconds");
        [HarmonyPostfix, HarmonyPatch(typeof(DummyTrain), "Station_Stop")]
        private static void Station(ref IEnumerator __result) => __result = AdjustStops(__result);
        private static IEnumerator AdjustStops(IEnumerator original)
        {
            try
            {
                while (original.MoveNext())
                {
                    var step = original.Current;
                    var lan = LanManager.Instance;
                    if (lan != null && lan.Mode == LanManager.LanMode.Host && lan.Jobs.DwellFactor < 1 &&
                        step is WaitForSeconds wait && Delay?.GetValue(wait) is float duration && duration >= 5)
                        yield return new WaitForSeconds(duration * lan.Jobs.DwellFactor);
                    else yield return step;
                }
            }
            finally { (original as System.IDisposable)?.Dispose(); }
        }
    }

    public partial class LanManager
    {
        internal sealed partial class Dispatch
        {
            private readonly ScenarioVisuals visuals = new ScenarioVisuals();
            internal void SceneEffects()
            {
                if (!lan.IsLevelReady || !Scenario || controls.CTRL == null) { visuals.Restore(); return; }
                visuals.Apply(Current == Event.Night, firePosition, spraying, nozzle, waterProgress);
            }
        }

        private sealed class ScenarioVisuals
        {
            private readonly Dictionary<Light, float> sunlight = new Dictionary<Light, float>();
            private readonly Dictionary<Renderer, bool> hints = new Dictionary<Renderer, bool>();
            private readonly Dictionary<Graphic, bool> arrows = new Dictionary<Graphic, bool>();
            private bool night, fog;
            private Color ambient, fogColor;
            private float density, scan;
            private FogMode mode;
            private GameObject flame;
            private Material fireMaterial;
            private Texture2D texture;

            private ParticleSystem jet;
            private ParticleSystem.Particle[] drops;
            private AudioSource hose;
            private AudioClip waterSound;
            private Light fireLight;
            private ParticleSystem flames;

            internal void Apply(bool dark, Vector3 position, bool spraying, Vector3 nozzle, float progress)
            {
                if (!dark && night) Restore();
                if (dark)
                {
                    if (!night)
                    {
                        night = true;
                        fog = RenderSettings.fog;
                        mode = RenderSettings.fogMode;
                        density = RenderSettings.fogDensity;
                        ambient = RenderSettings.ambientLight;
                        fogColor = RenderSettings.fogColor;
                        foreach (var lamp in Object.FindObjectsOfType<Light>())
                            if (lamp.type == LightType.Directional) sunlight[lamp] = lamp.intensity;
                    }
                    if (Time.realtimeSinceStartup >= scan)
                    {
                        scan = Time.realtimeSinceStartup + 1;
                        foreach (var path in Object.FindObjectsOfType<path_highlight>())
                        {
                            var r = path.GetComponent<Renderer>();
                            if (r != null && !hints.ContainsKey(r)) hints[r] = r.enabled;
                        }
                        var marker = Game.LanPatches.LocalMapMarker(controls.CTRL);
                        if (marker != null)
                            foreach (var r in marker.GetComponentsInChildren<Renderer>(true))
                                if (!hints.ContainsKey(r)) hints[r] = r.enabled;
                        var arrow = controls.CTRL.signal_arrow_on_screen;
                        if (arrow != null)
                            foreach (var g in arrow.GetComponentsInChildren<Graphic>(true))
                                if (!arrows.ContainsKey(g)) arrows[g] = g.enabled;
                    }
                    foreach (var pair in arrows) if (pair.Key != null) pair.Key.enabled = false;
                    foreach (var pair in hints) if (pair.Key != null) pair.Key.enabled = false;
                    foreach (var pair in sunlight) if (pair.Key != null) pair.Key.intensity = .045f;
                    RenderSettings.ambientLight = new Color(.065f, .085f, .14f);
                    RenderSettings.fog = true;
                    RenderSettings.fogColor = new Color(.025f, .045f, .085f);
                    RenderSettings.fogMode = FogMode.ExponentialSquared;
                    RenderSettings.fogDensity = .003f;
                }
                if (position == Vector3.zero) { RemoveFire(); return; }
                if (flame == null) CreateFire();
                flame.transform.position = position + Vector3.up * 2;
                if (flames == null) return;
                float strength = spraying ? 1f - .95f * progress : 1f;
                fireLight.intensity = 4 * strength;
                var emission = flames.emission;
                emission.rateOverTime = 55 * strength;
                if (spraying) Spray(nozzle + Vector3.up * 3);
                else if (jet != null && jet.gameObject.activeSelf) jet.gameObject.SetActive(false);
            }

            private void CreateFire()
            {
                flame = new GameObject("LAN • Fire");
                var lamp = fireLight = flame.AddComponent<Light>();
                lamp.type = LightType.Point;
                lamp.range = 17;
                lamp.color = new Color(1, .24f, .04f);
                lamp.intensity = 4;
                var shader = Shader.Find("Sprites/Default");
                if (shader == null) return;
                fireMaterial = new Material(shader);
                texture = new Texture2D(32, 32, TextureFormat.RGBA32, false);
                for (int x = 0; x < 32; x++)
                    for (int y = 0; y < 32; y++)
                    {
                        float a = Mathf.Clamp01(1 - new Vector2(x - 15.5f, y - 15.5f).magnitude / 16);
                        texture.SetPixel(x, y, new Color(1, 1, 1, a * a));
                    }
                texture.Apply();
                fireMaterial.mainTexture = texture;
                var ps = flames = flame.AddComponent<ParticleSystem>();
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                ps.transform.rotation = Quaternion.Euler(-90, 0, 0);
                var main = ps.main;
                main.startLifetime = 2.2f;
                main.startSpeed = 5;
                main.startSize = 6;
                var emission = ps.emission;
                emission.rateOverTime = 55;
                var shape = ps.shape;
                shape.shapeType = ParticleSystemShapeType.Cone;
                shape.radius = 1.6f;
                shape.angle = 11;
                var color = ps.colorOverLifetime;
                color.enabled = true;
                var g = new Gradient();
                g.SetKeys(new[]{new GradientColorKey(Color.yellow,0),new GradientColorKey(new Color(1,.15f,0),.3f),
                    new GradientColorKey(new Color(.1f,.1f,.1f),.5f)}, new[]{new GradientAlphaKey(1,0),
                    new GradientAlphaKey(.8f,.55f),new GradientAlphaKey(0,1)});
                color.color = g;
                ps.GetComponent<ParticleSystemRenderer>().sharedMaterial = fireMaterial;
                ps.Play();
            }

            private void Spray(Vector3 start)
            {
                if (jet == null)
                {
                    var go = new GameObject("LAN • Water");
                    go.transform.SetParent(flame.transform, false);
                    jet = go.AddComponent<ParticleSystem>();
                    jet.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    var main = jet.main;
                    main.simulationSpace = ParticleSystemSimulationSpace.World;
                    var emission = jet.emission;
                    emission.enabled = false;
                    jet.GetComponent<ParticleSystemRenderer>().sharedMaterial = fireMaterial;
                    drops = new ParticleSystem.Particle[320];

                    // Filtered noise combines the rush of water with steam hiss.
                    const int rate = 22050;
                    var samples = new float[rate * 2];
                    var rng = new System.Random(712);
                    float low = 0;
                    for (int i = 0; i < samples.Length; i++)
                    {
                        float noise = (float)rng.NextDouble() * 2 - 1;
                        low += .13f * (noise - low);
                        samples[i] = low + .22f * noise;
                    }
                    waterSound = AudioClip.Create("LAN • Hose", samples.Length, 1, rate, false);
                    waterSound.SetData(samples, 0);
                    hose = go.AddComponent<AudioSource>();
                    hose.clip = waterSound;
                    hose.loop = true;
                    hose.spatialBlend = 1;
                    hose.rolloffMode = AudioRolloffMode.Linear;
                    hose.minDistance = 25;
                    hose.maxDistance = 230;
                    hose.volume = .45f;
                }
                if (!jet.gameObject.activeSelf) jet.gameObject.SetActive(true);
                if (!jet.isPlaying) jet.Play();
                if (!hose.isPlaying) hose.Play();
                Vector3 end = flame.transform.position + Vector3.up;
                float lift = Mathf.Clamp(Vector3.Distance(start, end) * .14f, 2, 10);
                float time = Time.time;
                for (int i = 0; i < drops.Length; i++)
                {
                    bool steam = i >= 224;
                    float t = Mathf.Repeat(i * .618034f + time * (steam ? .6f : 1.6f), 1);
                    float angle = i * 2.4f + time;
                    Vector3 radial = new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));
                    ref var drop = ref drops[i];
                    drop.position = steam ? end + radial * (3 * t) + Vector3.up * (6 * t) :
                        Vector3.Lerp(start, end, t) + Vector3.up * (4 * lift * t * (1 - t)) + radial * (.45f * t);
                    drop.startSize = steam ? 2 + 5 * t : 1.4f;
                    drop.startColor = steam ? new Color(.93f, .97f, 1, .6f * (1 - t)) : new Color(.45f, .85f, 1);
                    drop.startLifetime = drop.remainingLifetime = 1;
                }
                jet.SetParticles(drops, drops.Length);
            }

            private void RemoveFire()
            {
                if (waterSound != null) Object.Destroy(waterSound);
                waterSound = null;
                hose = null;
                jet = flames = null;
                drops = null;
                fireLight = null;
                if (flame != null) Object.Destroy(flame);
                if (fireMaterial != null) Object.Destroy(fireMaterial);
                if (texture != null) Object.Destroy(texture);
                flame = null;
                texture = null;
                fireMaterial = null;
            }

            internal void Restore()
            {
                RemoveFire();
                if (!night) return;
                night = false;
                scan = 0;
                foreach (var pair in sunlight) if (pair.Key != null) pair.Key.intensity = pair.Value;
                foreach (var pair in arrows) if (pair.Key != null) pair.Key.enabled = pair.Value;
                foreach (var pair in hints) if (pair.Key != null) pair.Key.enabled = pair.Value;
                sunlight.Clear();
                arrows.Clear();
                hints.Clear();
                RenderSettings.fog = fog;
                RenderSettings.fogMode = mode;
                RenderSettings.fogDensity = density;
                RenderSettings.ambientLight = ambient;
                RenderSettings.fogColor = fogColor;
            }
        }
    }
}
