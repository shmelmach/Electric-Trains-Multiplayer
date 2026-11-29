using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ElectricTrainsLan.Game;

namespace ElectricTrainsLan.Net
{
    /// <summary>
    /// Length-prefixed binary protocol. Every frame is:
    ///   [int32 big-endian length][payload]
    /// Payload starts with a single message-type byte.
    /// </summary>
    public static class Protocol
    {
        public const byte Version = 3;

        public const byte MsgHello = 1;
        public const byte MsgWelcome = 2;
        public const byte MsgSave = 3;
        public const byte MsgReady = 4;
        public const byte MsgPlayerJoined = 5;
        public const byte MsgPlayerLeft = 6;
        public const byte MsgState = 7;
        public const byte MsgChat = 8;
        public const byte MsgPing = 9;
        public const byte MsgPong = 10;
        public const byte MsgError = 11;
        public const byte MsgTimeSync = 12;
        public const byte MsgRemoveSlot = 13;
        public const byte MsgAiTrains = 14;

        public const int MaxMessageSize = 64 * 1024 * 1024;
        public const int MaxWagons = 300;

        // ------------------------------------------------------------------ framing

        public static byte[] Frame(byte[] payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            byte[] frame = new byte[payload.Length + 4];
            int len = payload.Length;
            frame[0] = (byte)(len >> 24);
            frame[1] = (byte)(len >> 16);
            frame[2] = (byte)(len >> 8);
            frame[3] = (byte)len;
            Buffer.BlockCopy(payload, 0, frame, 4, payload.Length);
            return frame;
        }

        public static bool ReadFrame(Stream stream, out byte[] payload)
        {
            payload = null;
            byte[] lenBuf = new byte[4];
            if (!ReadExact(stream, lenBuf, 4)) return false;
            int len = (lenBuf[0] << 24) | (lenBuf[1] << 16) | (lenBuf[2] << 8) | lenBuf[3];
            if (len <= 0 || len > MaxMessageSize) return false;
            byte[] buf = new byte[len];
            if (!ReadExact(stream, buf, len)) return false;
            payload = buf;
            return true;
        }

        private static bool ReadExact(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read;
                try
                {
                    read = stream.Read(buffer, offset, count - offset);
                }
                catch
                {
                    return false;
                }
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        // ------------------------------------------------------------------ building

        public static byte[] Build(byte type, Action<BinaryWriter> body)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(type);
                    if (body != null) body(w);
                    w.Flush();
                }
                return ms.ToArray();
            }
        }

        public static BinaryReader Open(byte[] payload)
        {
            MemoryStream ms = new MemoryStream(payload, 1, payload.Length - 1, false);
            return new BinaryReader(ms, Encoding.UTF8);
        }

        public static byte TypeOf(byte[] payload)
        {
            return (payload != null && payload.Length > 0) ? payload[0] : (byte)0;
        }

        public static byte[] Hello(string name)
        {
            return Build(MsgHello, w =>
            {
                w.Write(Version);
                w.Write(SafeName(name));
            });
        }

        public static byte[] Welcome(int playerId, string hostName)
        {
            return Build(MsgWelcome, w =>
            {
                w.Write(playerId);
                w.Write(SafeName(hostName));
                w.Write(Version);
            });
        }

        public static byte[] Save(byte[] gzipJson)
        {
            return Build(MsgSave, w => w.Write(gzipJson));
        }

        public static byte[] Ready()
        {
            return Build(MsgReady, null);
        }

        public static byte[] PlayerJoined(int playerId, string name, bool isHost)
        {
            return Build(MsgPlayerJoined, w =>
            {
                w.Write(playerId);
                w.Write(SafeName(name));
                w.Write(isHost);
            });
        }

        public static byte[] PlayerLeft(int playerId)
        {
            return Build(MsgPlayerLeft, w => w.Write(playerId));
        }

        public static byte[] Chat(int playerId, string name, string text)
        {
            return Build(MsgChat, w =>
            {
                w.Write(playerId);
                w.Write(SafeName(name));
                w.Write(SafeChat(text));
            });
        }

        public static byte[] Ping(int sequence)
        {
            return Build(MsgPing, w => w.Write(sequence));
        }

        public static byte[] Pong(int sequence)
        {
            return Build(MsgPong, w => w.Write(sequence));
        }

        public static byte[] Error(string text)
        {
            return Build(MsgError, w => w.Write(SafeChat(text)));
        }

        public static byte[] TimeSync(float timer, float timeOfDay)
        {
            return Build(MsgTimeSync, w =>
            {
                w.Write(timer);
                w.Write(timeOfDay);
            });
        }

        public static byte[] RemoveSlot(int playerId, byte trainSlot)
        {
            return Build(MsgRemoveSlot, w =>
            {
                w.Write(playerId);
                w.Write(trainSlot);
            });
        }

        public static byte[] State(PlayerSnapshot snapshot)
        {
            return Build(MsgState, w =>
            {
                w.Write(snapshot.PlayerId);
                w.Write(snapshot.TrainSlot);
                w.Write(snapshot.SenderTime);
                w.Write(snapshot.Speed);
                byte flags = 0;
                if (snapshot.Headlights) flags |= 1;
                if (snapshot.InsideLights) flags |= 2;
                if (snapshot.Doors) flags |= 4;
                if (snapshot.Collided) flags |= 8;
                if (snapshot.Reversed) flags |= 16;
                w.Write(flags);
                int count = snapshot.Wagons != null ? snapshot.Wagons.Length : 0;
                if (count > MaxWagons) count = MaxWagons;
                w.Write(snapshot.TrainName ?? "");
                w.Write((ushort)count);
                for (int i = 0; i < count; i++)
                {
                    WagonTransform t = snapshot.Wagons[i];
                    string visualName = (snapshot.WagonVisualNames != null && i < snapshot.WagonVisualNames.Length)
                        ? (snapshot.WagonVisualNames[i] ?? "")
                        : "";
                    w.Write(visualName);
                    w.Write(t.Position.x);
                    w.Write(t.Position.y);
                    w.Write(t.Position.z);
                    w.Write(t.Rotation.x);
                    w.Write(t.Rotation.y);
                    w.Write(t.Rotation.z);
                    w.Write(t.Rotation.w);
                }
            });
        }

        // ------------------------------------------------------------------ parsing

        public static PlayerSnapshot ParseState(BinaryReader r)
        {
            PlayerSnapshot s = new PlayerSnapshot();
            s.PlayerId = r.ReadInt32();
            s.TrainSlot = r.ReadByte();
            s.SenderTime = r.ReadSingle();
            s.Speed = r.ReadSingle();
            byte flags = r.ReadByte();
            s.Headlights = (flags & 1) != 0;
            s.InsideLights = (flags & 2) != 0;
            s.Doors = (flags & 4) != 0;
            s.Collided = (flags & 8) != 0;
            s.Reversed = (flags & 16) != 0;
            s.TrainName = r.ReadString();
            int count = r.ReadUInt16();
            if (count > MaxWagons) throw new InvalidDataException("wagon count " + count);
            s.WagonVisualNames = new string[count];
            s.Wagons = new WagonTransform[count];
            for (int i = 0; i < count; i++)
            {
                s.WagonVisualNames[i] = r.ReadString();
                WagonTransform t = new WagonTransform();
                t.Position = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                t.Rotation = new UnityEngine.Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                s.Wagons[i] = t;
            }
            return s;
        }

        public static byte[] AiTrains(float senderTime, List<AiTrainSample> trains)
        {
            return Build(MsgAiTrains, w =>
            {
                w.Write(senderTime);
                int trainCount = trains != null ? trains.Count : 0;
                w.Write((ushort)trainCount);
                for (int t = 0; t < trainCount; t++)
                {
                    AiTrainSample s = trains[t];
                    w.Write(s.Name ?? "");
                    byte flags = 0;
                    if (s.Active) flags |= 1;
                    if (s.Collided) flags |= 2;
                    if (s.Headlights) flags |= 4;
                    if (s.InsideLights) flags |= 8;
                    w.Write(flags);
                    w.Write(s.Speed);

                    int wCount = (s.Active && s.Wagons != null) ? s.Wagons.Length : 0;
                    if (wCount > MaxWagons) wCount = MaxWagons;
                    w.Write((ushort)wCount);
                    for (int i = 0; i < wCount; i++)
                    {
                        bool wagonCollided = s.WagonCollided != null && i < s.WagonCollided.Length && s.WagonCollided[i];
                        w.Write(wagonCollided);
                        WagonTransform wt = s.Wagons[i];
                        w.Write(wt.Position.x);
                        w.Write(wt.Position.y);
                        w.Write(wt.Position.z);
                        w.Write(wt.Rotation.x);
                        w.Write(wt.Rotation.y);
                        w.Write(wt.Rotation.z);
                        w.Write(wt.Rotation.w);
                    }
                }
            });
        }

        public static List<AiTrainSample> ParseAiTrains(BinaryReader r, out float senderTime)
        {
            senderTime = r.ReadSingle();
            int trainCount = r.ReadUInt16();
            if (trainCount > 256) throw new InvalidDataException("ai train count " + trainCount);
            List<AiTrainSample> list = new List<AiTrainSample>(trainCount);
            for (int t = 0; t < trainCount; t++)
            {
                AiTrainSample s = new AiTrainSample();
                s.Name = r.ReadString();
                byte flags = r.ReadByte();
                s.Active = (flags & 1) != 0;
                s.Collided = (flags & 2) != 0;
                s.Headlights = (flags & 4) != 0;
                s.InsideLights = (flags & 8) != 0;
                s.Speed = r.ReadSingle();

                int wCount = r.ReadUInt16();
                if (wCount > MaxWagons) throw new InvalidDataException("ai wagon count " + wCount);
                s.WagonCollided = new bool[wCount];
                s.Wagons = new WagonTransform[wCount];
                for (int i = 0; i < wCount; i++)
                {
                    s.WagonCollided[i] = r.ReadBoolean();
                    WagonTransform wt = new WagonTransform();
                    wt.Position = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    wt.Rotation = new UnityEngine.Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    s.Wagons[i] = wt;
                }
                list.Add(s);
            }
            return list;
        }

        public static string SafeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "Player";
            name = name.Trim();
            if (name.Length > 24) name = name.Substring(0, 24);
            return name;
        }

        public static string SafeChat(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            text = text.Replace("\r", " ").Replace("\n", " ");
            if (text.Length > 400) text = text.Substring(0, 400);
            return text;
        }
    }
}
