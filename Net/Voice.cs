using System;
using System.IO;
using BepInEx.Configuration;
using ElectricTrainsLan.Net;
using UnityEngine;

namespace ElectricTrainsLan
{
    public partial class LanManager
    {
        internal Voice Radio { get; private set; }

        internal sealed class Voice
        {
            private const int Rate = 16000, Frame = 640, Preview = 8;
            private readonly LanManager lan;
            private readonly ConfigEntry<string> device;
            internal readonly ConfigEntry<int> Gain, Volume, Effect;
            private readonly Channel[] outputs = new Channel[9];
            private readonly float[] last = new float[9], allowance = new float[9], until = new float[9];
            internal readonly int[] Levels = new int[8];
            private readonly LanPlayer[] occupants = new LanPlayer[8];
            private readonly float[] samples = new float[Frame];
            private int cursor, inputFrame;
            private float[] input;
            private AudioClip mic;
            private string activeDevice;
            private float phone, low, high, edge, started;
            private int previousEffect, phase;
            private uint noise = 17;
            private bool failed, previewing;
            internal bool Monitor;
            internal float Peak;
            internal string Error;
            internal string Device => device.Value;
            internal bool Speaking(int id) => id >= 0 && id < 8 && until[id] > Time.realtimeSinceStartup;
            internal Voice(LanManager owner)
            {
                lan = owner;
                var cfg = Plugin.Instance.Config;
                device = cfg.Bind("Voice", "Microphone", "", "Устройство ввода. Пустая строка — системное.");
                ConfigEntry<int> Level(string name, int initial, int max, string text) =>
                    cfg.Bind("Voice", name, initial, new ConfigDescription(text, new AcceptableValueRange<int>(0, max)));
                Gain = Level("Input", 100, 200, "Усиление микрофона, %");
                Volume = Level("Output", 100, 200, "Громкость голосов, %");
                Effect = Level("Effect", 0, 2, "0 — чистый звук, 1 — рация, 2 — телефон");
                Reset();
            }

            // Write short blocks ahead of the hardware playhead. Unlike streaming
            // PCM callbacks, SetData doesn't require a whole mixer buffer at once.
            private sealed class Channel
            {
                private readonly AudioSource source;
                private readonly AudioClip clip;
                private readonly float[] block = new float[Frame];
                private readonly float[] silence = new float[Frame * 18];
                private int tail;
                private float fedAt;
                internal Channel(LanManager owner)
                {
                    source = owner.gameObject.AddComponent<AudioSource>();
                    source.playOnAwake = false;
                    source.loop = true;
                    source.spatialBlend = 0;
                    source.ignoreListenerPause = true;
                    clip = AudioClip.Create("LAN Voice", Rate * 2, 1, Rate, false);
                    source.clip = clip;
                }
                internal void Feed(byte[] packet, float level)
                {
                    if (!source.isPlaying) source.timeSamples = 0;
                    int head = source.timeSamples;
                    int ahead = (tail - head + clip.samples) % clip.samples;
                    bool restart = !source.isPlaying || Time.realtimeSinceStartup - fedAt > .4f;
                    if (restart || ahead > Frame * 9 || ahead < Frame / 2)
                    {
                        tail = (head + Frame * 3) % clip.samples;
                        source.pitch = 1f;
                    }
                    else source.pitch = Mathf.Clamp(1f + (ahead - Frame * 3) * .00001f, .985f, 1.015f);
                    for (int i = 0; i < Frame; i++)
                        block[i] = Mathf.Clamp(Decode[packet[i]] * level, -1, 1);
                    clip.SetData(block, tail);
                    tail = (tail + Frame) % clip.samples;
                    clip.SetData(silence, tail);
                    fedAt = Time.realtimeSinceStartup;
                    if (!source.isPlaying) source.Play();
                }
                internal void Tick()
                {
                    if (source.isPlaying && Time.realtimeSinceStartup - fedAt > .65f)
                    {
                        source.Stop();
                        clip.SetData(silence, 0);
                    }
                }
                internal void Close()
                {
                    if (source != null) { source.Stop(); UnityEngine.Object.Destroy(source); }
                    if (clip != null) UnityEngine.Object.Destroy(clip);
                }
            }

            private static readonly float[] Decode = MakeTable();
            private static float[] MakeTable()
            {
                var table = new float[256];
                for (int i = 0; i < table.Length; i++)
                {
                    float x = (i - 128) / 127f;
                    table[i] = Mathf.Sign(x) * (Mathf.Pow(256, Mathf.Abs(x)) - 1) / 255;
                }
                return table;
            }

            private void Clear(int i)
            {
                outputs[i]?.Close();
                outputs[i] = null;
                last[i] = until[i] = 0;
                allowance[i] = 6;
                if (i < Preview) Levels[i] = 100;
            }

            internal void Reset()
            {
                Monitor = false;
                StopMic();
                for (int i = 0; i <= Preview; i++) Clear(i);
                Array.Clear(occupants, 0, occupants.Length);
            }

            internal void Select(string name)
            {
                StopMic();
                device.Value = name;
                failed = false;
                Error = null;
            }

            private void StopMic()
            {
                if (mic != null)
                {
                    try { Microphone.End(activeDevice); }
                    catch (Exception e) { LogAction?.Invoke(e.Message); }
                    UnityEngine.Object.Destroy(mic);
                    mic = null;
                }
                cursor = 0;
                low = high = edge = phone = Peak = 0;
                if (previewing) Clear(Preview);
                previewing = false;
            }

            internal void Update()
            {
                foreach (var output in outputs) output?.Tick();
                if (!lan.IsConnected || !lan.IsLevelReady || lan.Reconnecting || !Application.isFocused ||
                    lan.LocalPlayerId < 0 || lan.LocalPlayerId >= 8)
                {
                    Monitor = false;
                    if (mic != null) StopMic();
                    return;
                }
                for (int i = 0; i < 8; i++)
                {
                    var p = lan.FindPlayer(i);
                    if (occupants[i] != p) { Clear(i); occupants[i] = p; }
                }
                bool preview = Monitor && LanUI.Instance != null && LanUI.Instance.VoiceOpen;
                bool send = !preview && LanUI.Instance != null && LanUI.Instance.CanTalk && Input.GetKey(KeyCode.K);
                if (preview != previewing && mic != null) StopMic();
                if (!send && !preview) { if (mic != null) StopMic(); failed = false; return; }
                if (failed) return;
                try
                {
                    if (mic == null)
                    {
                        var devices = Microphone.devices;
                        if (devices.Length == 0 || (Device.Length != 0 && Array.IndexOf(devices, Device) < 0))
                            throw new InvalidOperationException("Микрофон недоступен. Выберите устройство в F8.");
                        activeDevice = Device.Length == 0 ? null : Device;
                        Microphone.GetDeviceCaps(activeDevice, out int min, out int max);
                        int frequency = max > 0 ? Mathf.Clamp(Rate, min, max) : Rate;
                        mic = Microphone.Start(activeDevice, true, 1, frequency);
                        if (mic == null || mic.channels < 1 || mic.frequency < 1000)
                            throw new InvalidOperationException("Не удалось открыть микрофон.");
                        inputFrame = Mathf.RoundToInt(mic.frequency * .04f);
                        int size = inputFrame * mic.channels;
                        if (input == null || input.Length != size) input = new float[size];
                        started = Time.realtimeSinceStartup;
                        previewing = preview;
                        Error = null;
                    }
                    int pos = Microphone.GetPosition(activeDevice);
                    if (pos < 0 || (Time.realtimeSinceStartup - started > 2 && !Microphone.IsRecording(activeDevice)))
                        throw new InvalidOperationException("Нет доступа к микрофону.");
                    int available = (pos - cursor + mic.samples) % mic.samples;
                    if (available > inputFrame * 5) { available = inputFrame * 2; cursor = (pos + mic.samples - available) % mic.samples; }
                    while (available >= inputFrame)
                    {
                        if (!mic.GetData(input, cursor)) break;
                        int channels = mic.channels;
                        for (int i = 0; i < Frame; i++)
                        {
                            int first = i * inputFrame / Frame;
                            int end = Math.Max(first + 1, (i + 1) * inputFrame / Frame);
                            float sum = 0;
                            for (int j = first * channels; j < end * channels; j++) sum += input[j];
                            samples[i] = sum / ((end - first) * channels);
                        }
                        cursor = (cursor + inputFrame) % mic.samples;
                        available -= inputFrame;
                        var packet = Encode();
                        if (preview) Play(Preview, packet);
                        else
                        {
                            until[lan.LocalPlayerId] = Time.realtimeSinceStartup + .15f;
                            if (lan.Mode == LanMode.Host) Relay(0, packet);
                            else lan.client?.Send(Protocol.Build(Protocol.MsgVoice, w =>
                                { w.Write(lan.assignedLoadId); w.Write(packet); }));
                        }
                    }
                }
                catch (Exception e)
                {
                    StopMic();
                    Monitor = false;
                    failed = true;
                    Error = e.Message;
                }
            }

            private byte[] Encode()
            {
                int fx = Effect.Value;
                if (fx != previousEffect) { low = high = edge = 0; previousEffect = fx; }
                float gain = Gain.Value / 100f;
                var packet = new byte[Frame];
                Peak *= .7f;
                for (int i = 0; i < Frame; i++)
                {
                    float x = samples[i] * gain;
                    if (fx != 0)
                    {
                        low += (x - low) * (fx == 1 ? .19f : .115f);
                        high += (x - low - high) * (fx == 1 ? .52f : .72f);
                        edge += (high - edge) * (fx == 1 ? .52f : .72f);
                        if (fx == 1)
                        {
                            noise = unchecked(noise * 1664525u + 1013904223u);
                            float hiss = ((noise >> 16) / 32768f - 1) * .008f;
                            x = Mathf.Round(Mathf.Clamp(edge * 5f, -.5f, .5f) * 64f) / 64f + hiss;
                        }
                        else
                        {
                            if ((phase++ & 1) == 0) phone = Mathf.Clamp(edge * 2.7f, -.78f, .78f);
                            x = phone;
                        }
                    }
                    float a = Mathf.Clamp01(Mathf.Abs(x));
                    Peak = Mathf.Max(Peak, a);
                    packet[i] = (byte)(128 + Mathf.RoundToInt(Mathf.Sign(x) * 127f * Mathf.Log(1 + 255 * a, 256)));
                }
                return packet;
            }

            private void Relay(int id, byte[] bytes) => lan.BroadcastToReady(Protocol.Build(Protocol.MsgVoice,
                w => { w.Write((byte)id); w.Write(bytes); }), id);

            internal void Receive(int id, BinaryReader r)
            {
                if (id < 0 || id >= 8 || id == lan.LocalPlayerId || lan.Reconnecting ||
                    r.BaseStream.Length - r.BaseStream.Position != Frame) return;
                var p = lan.FindPlayer(id);
                if (p == null || p.Away) return;
                float now = Time.realtimeSinceStartup;
                allowance[id] = Mathf.Min(8, allowance[id] + (now - last[id]) * 26);
                last[id] = now;
                if (allowance[id] < 1) return;
                allowance[id]--;
                var bytes = r.ReadBytes(Frame);
                if (lan.Mode == LanMode.Host) Relay(id, bytes);
                until[id] = now + .28f;
                Play(id, bytes);
            }

            private void Play(int id, byte[] bytes)
            {
                float level = Volume.Value * (id == Preview ? 100 : Levels[id]) / 10000f;
                if (level <= 0) return;
                try { (outputs[id] ??= new Channel(lan)).Feed(bytes, level); }
                catch (Exception e) { Error = "Воспроизведение • " + e.Message; }
            }
        }
    }
}
