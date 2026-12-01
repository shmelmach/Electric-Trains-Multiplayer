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
        public const byte Version = 6;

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
        public const byte MsgCollision = 15;
        public const byte MsgAiCollision = 16;
        public const byte MsgSwitchSync = 17;
        public const byte MsgSwitchToggle = 18;
        public const byte MsgClaimTrain = 19;
        public const byte MsgTransferTrain = 20;
        public const byte MsgAiSpawn = 21;
        public const byte MsgCreateAi = 22;
        public const byte MsgHorn = 23;
        public const byte MsgRecoverTrain = 24;

        public const int MaxMessageSize = 64 * 1024 * 1024;
        public const int MaxWagons = 300;

        public static bool IsStateFrame(byte[] frame)
        {
            if (frame == null || frame.Length < 5) return false;
            byte t = frame[4];
            return t == MsgState || t == MsgAiTrains;
        }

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
            return Build(MsgState, w => WriteSnapshotBody(w, snapshot));
        }

        private static void WriteSnapshotBody(BinaryWriter w, PlayerSnapshot snapshot)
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
            if (snapshot.Switchable) flags |= 32;
            w.Write(flags);
            w.Write(snapshot.DoorAnim);
            w.Write(snapshot.StationSide);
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
                byte doorAnim = (snapshot.WagonDoorAnims != null && i < snapshot.WagonDoorAnims.Length)
                    ? snapshot.WagonDoorAnims[i]
                    : (byte)0;
                sbyte doorSide = (snapshot.WagonDoorSides != null && i < snapshot.WagonDoorSides.Length)
                    ? snapshot.WagonDoorSides[i]
                    : (sbyte)0;
                w.Write(visualName);
                w.Write(doorAnim);
                w.Write(doorSide);
                w.Write(t.Position.x);
                w.Write(t.Position.y);
                w.Write(t.Position.z);
                w.Write(t.Rotation.x);
                w.Write(t.Rotation.y);
                w.Write(t.Rotation.z);
                w.Write(t.Rotation.w);
            }
        }

        // ------------------------------------------------------------------ parsing

        public static PlayerSnapshot ParseState(BinaryReader r)
        {
            return ReadSnapshotBody(r);
        }

        private static PlayerSnapshot ReadSnapshotBody(BinaryReader r)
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
            s.Switchable = (flags & 32) != 0;
            s.DoorAnim = r.ReadSingle();
            s.StationSide = r.ReadSByte();
            s.TrainName = r.ReadString();
            int count = r.ReadUInt16();
            if (count > MaxWagons) throw new InvalidDataException("wagon count " + count);
            s.WagonVisualNames = new string[count];
            s.WagonDoorAnims = new byte[count];
            s.WagonDoorSides = new sbyte[count];
            s.Wagons = new WagonTransform[count];
            for (int i = 0; i < count; i++)
            {
                s.WagonVisualNames[i] = r.ReadString();
                s.WagonDoorAnims[i] = r.ReadByte();
                s.WagonDoorSides[i] = r.ReadSByte();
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
                    if (s.DoorsStatus) flags |= 16;
                    w.Write(flags);
                    w.Write(s.Speed);
                    w.Write(s.DoorAnim);
                    w.Write(s.StationSide);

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
                s.DoorsStatus = (flags & 16) != 0;
                s.Speed = r.ReadSingle();
                s.DoorAnim = r.ReadByte();
                s.StationSide = r.ReadSByte();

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

        public static byte[] Collision(int targetPlayerId, byte targetSlot, ushort targetWagonIndex, UnityEngine.Vector3 impactPoint)
        {
            return Build(MsgCollision, w =>
            {
                w.Write(targetPlayerId);
                w.Write(targetSlot);
                w.Write(targetWagonIndex);
                w.Write(impactPoint.x);
                w.Write(impactPoint.y);
                w.Write(impactPoint.z);
            });
        }

        public static byte[] AiCollision(string aiTrainName, ushort wagonIndex)
        {
            return Build(MsgAiCollision, w =>
            {
                w.Write(aiTrainName ?? "");
                w.Write(wagonIndex);
            });
        }

        public static byte[] SwitchSync(List<KeyValuePair<ushort, byte>> changes)
        {
            return Build(MsgSwitchSync, w =>
            {
                int count = changes != null ? changes.Count : 0;
                w.Write((ushort)count);
                for (int i = 0; i < count; i++)
                {
                    w.Write(changes[i].Key);
                    w.Write(changes[i].Value);
                }
            });
        }

        public static byte[] SwitchToggle(ushort switchIndex, byte state)
        {
            return Build(MsgSwitchToggle, w =>
            {
                w.Write(switchIndex);
                w.Write(state);
            });
        }

        public static byte[] ClaimTrain(int requesterId, int targetOwnerId, byte targetSlot)
        {
            return Build(MsgClaimTrain, w =>
            {
                w.Write(requesterId);
                w.Write(targetOwnerId);
                w.Write(targetSlot);
            });
        }

        public static byte[] TransferTrain(TrainTransferData data)
        {
            return Build(MsgTransferTrain, w => WriteTransferBody(w, data));
        }

        public static TrainTransferData ParseTransferTrain(BinaryReader r)
        {
            return ReadTransferBody(r);
        }

        private static void WriteTransferBody(BinaryWriter w, TrainTransferData data)
        {
            w.Write(data.TargetPlayerId);
            w.Write(data.SourceOwnerId);
            w.Write(data.SourceSlot);
            w.Write(data.SourceName ?? "");
            w.Write(data.TextureVersion);
            w.Write(data.BornWagonCount);
            w.Write(data.Cur);
            w.Write(data.Increment);
            w.Write(data.Pos.x);
            w.Write(data.Pos.y);
            w.Write(data.Pos.z);
            w.Write(data.PosForReverse.x);
            w.Write(data.PosForReverse.y);
            w.Write(data.PosForReverse.z);
            w.Write(data.Reversed);
            w.Write(data.Headlights);
            w.Write(data.InsideLights);
            w.Write(data.DoorsStatus);
            w.Write(data.DoorAnim);
            w.Write(data.StationSide);
            w.Write(data.LastAxisDistance);
            w.Write(data.PointsPassedCur);

            int ppCount = data.PointsPassed != null ? data.PointsPassed.Length : 0;
            w.Write((ushort)ppCount);
            for (int i = 0; i < ppCount; i++)
            {
                w.Write(data.PointsPassed[i]);
                w.Write(data.PointsPassedIncrement != null && i < data.PointsPassedIncrement.Length ? data.PointsPassedIncrement[i] : 1);
            }

            int wCount = data.WagonReversedInt != null ? data.WagonReversedInt.Length : 0;
            if (wCount > MaxWagons) wCount = MaxWagons;
            w.Write((ushort)wCount);
            for (int i = 0; i < wCount; i++)
            {
                w.Write(data.WagonReversedInt[i]);
                w.Write(data.FirstAxisDistance != null && i < data.FirstAxisDistance.Length ? data.FirstAxisDistance[i] : 0f);
                w.Write(data.SecondAxisDistance != null && i < data.SecondAxisDistance.Length ? data.SecondAxisDistance[i] : 0f);
                w.Write(data.WagonDoorAnims != null && i < data.WagonDoorAnims.Length ? data.WagonDoorAnims[i] : 0f);
                w.Write(data.WagonDoorSides != null && i < data.WagonDoorSides.Length ? data.WagonDoorSides[i] : 0);
            }
        }

        private static TrainTransferData ReadTransferBody(BinaryReader r)
        {
            TrainTransferData d = new TrainTransferData();
            d.TargetPlayerId = r.ReadInt32();
            d.SourceOwnerId = r.ReadInt32();
            d.SourceSlot = r.ReadByte();
            d.SourceName = r.ReadString();
            d.TextureVersion = r.ReadInt32();
            d.BornWagonCount = r.ReadInt32();
            d.Cur = r.ReadInt32();
            d.Increment = r.ReadInt32();
            d.Pos = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            d.PosForReverse = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            d.Reversed = r.ReadBoolean();
            d.Headlights = r.ReadBoolean();
            d.InsideLights = r.ReadBoolean();
            d.DoorsStatus = r.ReadBoolean();
            d.DoorAnim = r.ReadSingle();
            d.StationSide = r.ReadInt32();
            d.LastAxisDistance = r.ReadSingle();
            d.PointsPassedCur = r.ReadInt32();

            int ppCount = r.ReadUInt16();
            if (ppCount > 4096) throw new InvalidDataException("pointsPassed count " + ppCount);
            d.PointsPassed = new int[ppCount];
            d.PointsPassedIncrement = new int[ppCount];
            for (int i = 0; i < ppCount; i++)
            {
                d.PointsPassed[i] = r.ReadInt32();
                d.PointsPassedIncrement[i] = r.ReadInt32();
            }

            int wCount = r.ReadUInt16();
            if (wCount > MaxWagons) throw new InvalidDataException("transfer wagon count " + wCount);
            d.WagonReversedInt = new int[wCount];
            d.FirstAxisDistance = new float[wCount];
            d.SecondAxisDistance = new float[wCount];
            d.WagonDoorAnims = new float[wCount];
            d.WagonDoorSides = new int[wCount];
            for (int i = 0; i < wCount; i++)
            {
                d.WagonReversedInt[i] = r.ReadInt32();
                d.FirstAxisDistance[i] = r.ReadSingle();
                d.SecondAxisDistance[i] = r.ReadSingle();
                d.WagonDoorAnims[i] = r.ReadSingle();
                d.WagonDoorSides[i] = r.ReadInt32();
            }
            return d;
        }

        public static byte[] AiSpawn(AiSpawnData data)
        {
            return Build(MsgAiSpawn, w =>
            {
                w.Write(data.AiName ?? "");
                w.Write(data.StationType);
                w.Write(data.IsElectric);
                w.Write(data.DoorOpenType);
                w.Write(data.SvistokSound ?? "");
                w.Write(data.TifonSound ?? "");
                WriteSnapshotBody(w, data.VisualSnapshot ?? new PlayerSnapshot());
            });
        }

        public static AiSpawnData ParseAiSpawn(BinaryReader r)
        {
            return new AiSpawnData
            {
                AiName = r.ReadString(),
                StationType = r.ReadInt32(),
                IsElectric = r.ReadBoolean(),
                DoorOpenType = r.ReadByte(),
                SvistokSound = r.ReadString(),
                TifonSound = r.ReadString(),
                VisualSnapshot = ReadSnapshotBody(r)
            };
        }

        public static byte[] CreateAi(int stationType, TrainTransferData data)
        {
            return Build(MsgCreateAi, w =>
            {
                w.Write(stationType);
                WriteTransferBody(w, data);
            });
        }

        public static TrainTransferData ParseCreateAi(BinaryReader r, out int stationType)
        {
            stationType = r.ReadInt32();
            return ReadTransferBody(r);
        }

        public static byte[] Horn(HornEventData data)
        {
            return Build(MsgHorn, w =>
            {
                w.Write(data.PlayerId);
                w.Write(data.TrainSlot);
                w.Write(data.HornType);
                w.Write(data.Volume);
                w.Write(data.SoundName ?? "");
                w.Write(data.AiName ?? "");
                w.Write(data.Position.x);
                w.Write(data.Position.y);
                w.Write(data.Position.z);
            });
        }

        public static HornEventData ParseHorn(BinaryReader r)
        {
            return new HornEventData
            {
                PlayerId = r.ReadInt32(),
                TrainSlot = r.ReadByte(),
                HornType = r.ReadByte(),
                Volume = r.ReadSingle(),
                SoundName = r.ReadString(),
                AiName = r.ReadString(),
                Position = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle())
            };
        }

        public static byte[] RecoverTrain(
            int targetPlayerId,
            byte targetSlot,
            int cur,
            int increment,
            UnityEngine.Vector3 pos,
            UnityEngine.Vector3 posForReverse,
            int pointsPassedCur,
            int[] pointsPassed,
            int[] pointsPassedInc)
        {
            return Build(MsgRecoverTrain, w =>
            {
                w.Write(targetPlayerId);
                w.Write(targetSlot);
                w.Write(cur);
                w.Write(increment);
                w.Write(pos.x);
                w.Write(pos.y);
                w.Write(pos.z);
                w.Write(posForReverse.x);
                w.Write(posForReverse.y);
                w.Write(posForReverse.z);
                w.Write(pointsPassedCur);
                int ppLen = pointsPassed != null ? pointsPassed.Length : 0;
                w.Write((ushort)ppLen);
                for (int i = 0; i < ppLen; i++)
                {
                    w.Write(pointsPassed[i]);
                    w.Write(pointsPassedInc != null && i < pointsPassedInc.Length ? pointsPassedInc[i] : 1);
                }
            });
        }

        public static void ParseRecoverTrain(
            BinaryReader r,
            out int targetPlayerId,
            out byte targetSlot,
            out int cur,
            out int increment,
            out UnityEngine.Vector3 pos,
            out UnityEngine.Vector3 posForReverse,
            out int pointsPassedCur,
            out int[] pointsPassed,
            out int[] pointsPassedInc)
        {
            targetPlayerId = r.ReadInt32();
            targetSlot = r.ReadByte();
            cur = r.ReadInt32();
            increment = r.ReadInt32();
            pos = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            posForReverse = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            pointsPassedCur = r.ReadInt32();
            int ppLen = r.ReadUInt16();
            if (ppLen > 4096) throw new InvalidDataException("pointsPassed len " + ppLen);
            pointsPassed = new int[ppLen];
            pointsPassedInc = new int[ppLen];
            for (int i = 0; i < ppLen; i++)
            {
                pointsPassed[i] = r.ReadInt32();
                pointsPassedInc[i] = r.ReadInt32();
            }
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
