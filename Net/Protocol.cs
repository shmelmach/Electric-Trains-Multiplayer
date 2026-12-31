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
        public const byte Version = 22;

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
        public const byte MsgWorldReset = 25;
        public const byte MsgRequestRestart = 26;
        public const byte MsgAssignSpawn = 27;
        public const byte MsgRecoverAi = 28;
        public const byte MsgTrainAccess = 29;
        public const byte MsgRemoveSceneTrain = 30;
        public const byte MsgTargetsSync = 31;
        public const byte MsgRoadEventsSync = 32;
        public const byte MsgRoadEventAction = 33;
        public const byte MsgTurntable = 34;
        public const byte MsgRoughnessWork = 35;
        public const byte MsgSceneCargo = 36;
        public const byte MsgCoupled = 37;
        public const byte MsgTraffic = 38;
        public const byte MsgAiCommand = 39;

        public const byte MsgLeave = 40;
        public const byte MsgAway = 41;
        public const byte MsgAudit = 42;
        public const byte MsgResync = 43;
        public const byte MsgAiAudit = 44;
        public const byte MsgSessionEnd = 45;

        public const byte MsgRepairState = 46;
        public const byte MsgDispatch = 47;
        public const byte MsgDutyRequest = 48;
        public const byte MsgDutyNotice = 49;
        public const byte MsgCabFault = 50;
        public const byte MsgVoice = 51;

        public const int MaxMessageSize = 64 * 1024 * 1024;
        public const int MaxWagons = 300;
        public const int MaxAiPerBatch = 256;

        // Frames start with a four-byte length and the message type. A player state
        // then contains network ID, owner ID and slot. Other trains are independent.
        public static bool SamePlayerState(byte[] a, byte[] b)
        {
            if (a.Length < 14 || b.Length < 14 || a[4] != MsgState || b[4] != MsgState) return false;
            for (int i = 5; i <= 13; i++)
                if (a[i] != b[i]) return false;
            return true;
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

        public static byte[] Hello(string name, ushort spawnLength, bool electric, byte powerType,
            string resumeKey = "", int loadId = 0)
        {
            return Build(MsgHello, w =>
            {
                w.Write(Version);
                w.Write(SafeName(name));
                w.Write(spawnLength);
                w.Write(electric);
                w.Write(powerType);
                w.Write(resumeKey);
                w.Write(loadId);
            });
        }

        public static byte[] Welcome(int playerId, string hostName, string resumeKey, bool resumed, bool disableEvents)
        {
            return Build(MsgWelcome, w =>
            {
                w.Write(playerId);
                w.Write(SafeName(hostName));
                w.Write(Version);
                w.Write(resumeKey);
                w.Write(resumed);
                w.Write(disableEvents);
            });
        }

        public static byte[] Save(byte[] gzipJson)
        {
            return Build(MsgSave, w => w.Write(gzipJson));
        }

        public static byte[] Ready(int loadId) => Build(MsgReady, w => w.Write(loadId));

        public static byte[] Away(int playerId) => Build(MsgAway, w => w.Write(playerId));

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

        public static byte[] Ping(int sequence, List<LanPlayer> players = null)
        {
            return Build(MsgPing, w =>
            {
                w.Write(sequence);
                if (players == null) return;
                w.Write((byte)players.Count);
                foreach (var player in players)
                {
                    w.Write((byte)player.Id);
                    w.Write(player.PingMs);
                }
            });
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

        public static byte[] RepairState(PlayerSnapshot snapshot) =>
            Build(MsgRepairState, w => WriteSnapshotBody(w, snapshot));

        // Compare the same sender tick, never a delayed render transform. A short
        // gap is normal when the send queue combines movement updates.
        internal readonly struct TrainCheck
        {
            private readonly float stamp;
            private readonly int count, signature;

            internal TrainCheck(BinaryReader reader)
            {
                stamp = reader.ReadSingle();
                count = reader.ReadUInt16();
                signature = reader.ReadInt32();
                if (count < 1 || count > MaxWagons) throw new InvalidDataException("Audit wagon count");
            }

            internal bool Matches(PlayerSnapshot state, int renderedCount)
            {
                if (state.Wagons.Length != count || renderedCount != count) return false;
                if (state.SenderTime != stamp) return stamp - state.SenderTime < 1.5f;
                return Signature(state, count) == signature;
            }
        }

        private static int Signature(PlayerSnapshot state, int count)
        {
            unchecked
            {
                int value = (state.Collided ? 1 : 0) | (state.Reversed ? 2 : 0);
                foreach (char ch in state.TrainName ?? "") value = value * 31 + ch;
                for (int i = 0; i < count; i++)
                {
                    if (state.WagonVisualNames != null && i < state.WagonVisualNames.Length)
                        foreach (char ch in state.WagonVisualNames[i] ?? "") value = value * 31 + ch;
                    var car = state.Wagons[i];
                    value = value * 31 + car.Cargo;
                    value = value * 31 + (int)(car.Position.x * 10);
                    value = value * 31 + (int)(car.Position.y * 10);
                    value = value * 31 + (int)(car.Position.z * 10);
                }
                return value;
            }
        }

        internal static byte[] Audit(int owner, ICollection<PlayerSnapshot> states) =>
            Build(MsgAudit, w =>
            {
                w.Write(owner);
                w.Write((ushort)states.Count);
                foreach (var state in states)
                {
                    int count = Math.Min(MaxWagons, state.Wagons.Length);
                    w.Write(state.TrainSlot);
                    w.Write(state.SenderTime);
                    w.Write((ushort)count);
                    w.Write(Signature(state, count));
                }
            });

        internal static Dictionary<byte, TrainCheck> ReadAudit(BinaryReader reader)
        {
            int count = reader.ReadUInt16();
            if (count > 251) throw new InvalidDataException("Audit slot count");
            var result = new Dictionary<byte, TrainCheck>(count);
            for (int i = 0; i < count; i++)
            {
                byte slot = reader.ReadByte();
                if (slot > 250 || result.ContainsKey(slot)) throw new InvalidDataException("Audit slot");
                result.Add(slot, new TrainCheck(reader));
            }
            if (!result.ContainsKey(0)) throw new InvalidDataException("Missing active train");
            return result;
        }

        private static void WriteSnapshotBody(BinaryWriter w, PlayerSnapshot snapshot)
        {
            w.Write(snapshot.NetworkId);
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
            if (snapshot.AccessOpen) flags |= 64;
            w.Write(flags);
            w.Write((byte)UnityEngine.Mathf.Clamp(UnityEngine.Mathf.RoundToInt(snapshot.RepairMode * 255f), 0, 255));
            w.Write(snapshot.RepairType);
            byte fxFlags = 0;
            if (snapshot.RailCleanerActive) fxFlags |= 1;
            if (snapshot.GrinderActive) fxFlags |= 2;
            if (snapshot.SnowplowActive) fxFlags |= 4;
            w.Write(fxFlags);
            w.Write((byte)UnityEngine.Mathf.Clamp(UnityEngine.Mathf.RoundToInt(snapshot.SnowplowAnim * 255f), 0, 255));
            w.Write(snapshot.DoorAnim);
            w.Write(snapshot.StationSide);
            if (snapshot.TrainSlot == 0) snapshot.Cab.Write(w);
            else w.Write(snapshot.DieselPoint);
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
                w.Write(t.Cargo);
                w.Write(t.Boom);
                w.Write(t.Reload);
                int wheels = Math.Min(64, t.Wheels?.Length ?? 0);
                w.Write((byte)wheels);
                for (int j = 0; j < wheels; j++)
                {
                    var q = t.Wheels[j];
                    w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w);
                }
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
            s.NetworkId = r.ReadUInt32();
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
            s.AccessOpen = (flags & 64) != 0;
            s.RepairMode = r.ReadByte() / 255f;
            s.RepairType = r.ReadByte();
            byte fxFlags = r.ReadByte();
            s.RailCleanerActive = (fxFlags & 1) != 0;
            s.GrinderActive = (fxFlags & 2) != 0;
            s.SnowplowActive = (fxFlags & 4) != 0;
            s.SnowplowAnim = r.ReadByte() / 255f;
            s.DoorAnim = r.ReadSingle();
            s.StationSide = r.ReadSByte();
            if (s.TrainSlot == 0) s.Cab = new CabReport(r);
            else s.DieselPoint = r.ReadInt32();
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
                t.Cargo = r.ReadByte();
                t.Boom = r.ReadByte();
                t.Reload = r.ReadByte();
                int wheels = r.ReadByte();
                if (wheels > 64) throw new InvalidDataException("Wheel count");
                if (wheels > 0) t.Wheels = new UnityEngine.Quaternion[wheels];
                for (int j = 0; j < wheels; j++)
                    t.Wheels[j] = new UnityEngine.Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                t.Position = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                t.Rotation = new UnityEngine.Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                s.Wagons[i] = t;
            }
            return s;
        }

        public static byte[] AiTrains(float senderTime, List<AiTrainSample> trains, int offset)
        {
            return Build(MsgAiTrains, w =>
            {
                w.Write(senderTime);
                int trainCount = Math.Min(MaxAiPerBatch, trains.Count - offset);
                w.Write((ushort)trainCount);
                for (int t = offset; t < offset + trainCount; t++)
                {
                    AiTrainSample s = trains[t];
                    w.Write(s.NetworkId);
                    w.Write(s.Name ?? "");
                    byte flags = 0;
                    if (s.Active) flags |= 1;
                    if (s.Collided) flags |= 2;
                    if (s.Headlights) flags |= 4;
                    if (s.InsideLights) flags |= 8;
                    if (s.DoorsStatus) flags |= 16;
                    if (s.Reversed) flags |= 32;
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
                        bool flipped = s.WagonFlipped != null && i < s.WagonFlipped.Length && s.WagonFlipped[i];
                        w.Write((byte)((wagonCollided ? 1 : 0) | (flipped ? 2 : 0)));
                        WagonTransform wt = s.Wagons[i];
                        w.Write(wt.Cargo);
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
            if (trainCount > MaxAiPerBatch) throw new InvalidDataException("ai train count " + trainCount);
            List<AiTrainSample> list = new List<AiTrainSample>(trainCount);
            for (int t = 0; t < trainCount; t++)
            {
                AiTrainSample s = new AiTrainSample();
                s.NetworkId = r.ReadUInt32();
                s.Name = r.ReadString();
                byte flags = r.ReadByte();
                s.Active = (flags & 1) != 0;
                s.Collided = (flags & 2) != 0;
                s.Headlights = (flags & 4) != 0;
                s.InsideLights = (flags & 8) != 0;
                s.DoorsStatus = (flags & 16) != 0;
                s.Reversed = (flags & 32) != 0;
                s.Speed = r.ReadSingle();
                s.DoorAnim = r.ReadByte();
                s.StationSide = r.ReadSByte();

                int wCount = r.ReadUInt16();
                if (wCount > MaxWagons) throw new InvalidDataException("ai wagon count " + wCount);
                s.WagonCollided = new bool[wCount];
                s.WagonFlipped = new bool[wCount];
                s.Wagons = new WagonTransform[wCount];
                for (int i = 0; i < wCount; i++)
                {
                    byte wagonFlags = r.ReadByte();
                    s.WagonCollided[i] = (wagonFlags & 1) != 0;
                    s.WagonFlipped[i] = (wagonFlags & 2) != 0;
                    WagonTransform wt = new WagonTransform();
                    wt.Cargo = r.ReadByte();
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

        public static byte[] AiCommand(string name, uint networkId, bool reverse)
        {
            return Build(MsgAiCommand, w =>
            {
                w.Write(name);
                w.Write(networkId);
                w.Write(reverse);
            });
        }

        public static byte[] AiCollision(string aiTrainName, ushort wagonIndex, bool reversed)
        {
            return Build(MsgAiCollision, w =>
            {
                w.Write(aiTrainName ?? "");
                w.Write(wagonIndex);
                w.Write(reversed);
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

            int wsCount = data.WagonSourceNames != null ? Math.Min(data.WagonSourceNames.Length, MaxWagons) : 0;
            w.Write((ushort)wsCount);
            for (int i = 0; i < wsCount; i++)
            {
                w.Write(data.WagonSourceNames[i] ?? "");
                w.Write(data.WagonCargo != null && i < data.WagonCargo.Length ? data.WagonCargo[i] : (byte)0);
                w.Write(data.WagonTextureVersions != null && i < data.WagonTextureVersions.Length ? data.WagonTextureVersions[i] : 0);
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

            int wsCount = r.ReadUInt16();
            if (wsCount > MaxWagons) throw new InvalidDataException("transfer wagon source count " + wsCount);
            d.WagonSourceNames = new string[wsCount];
            d.WagonTextureVersions = new int[wsCount];
            d.WagonCargo = new byte[wsCount];
            for (int i = 0; i < wsCount; i++)
            {
                d.WagonSourceNames[i] = r.ReadString();
                d.WagonCargo[i] = r.ReadByte();
                d.WagonTextureVersions[i] = r.ReadInt32();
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

        public static byte[] WorldReset()
        {
            return Build(MsgWorldReset, null);
        }

        public static byte[] RequestRestart()
        {
            return Build(MsgRequestRestart, null);
        }

        public static byte[] AssignSpawn(int cur, int increment, UnityEngine.Vector3 pos, UnityEngine.Vector3 posForReverse,
            int loadId, List<(string name, int id)> parked)
        {
            return Build(MsgAssignSpawn, w =>
            {
                w.Write(cur);
                w.Write(increment);
                w.Write(pos.x);
                w.Write(pos.y);
                w.Write(pos.z);
                w.Write(posForReverse.x);
                w.Write(posForReverse.y);
                w.Write(posForReverse.z);
                w.Write(loadId);
                w.Write((byte)parked.Count);
                foreach (var item in parked)
                {
                    w.Write(item.name);
                    w.Write(item.id);
                }
            });
        }

        public static void ParseAssignSpawn(BinaryReader r, out int cur, out int increment, out UnityEngine.Vector3 pos, out UnityEngine.Vector3 posForReverse)
        {
            cur = r.ReadInt32();
            increment = r.ReadInt32();
            pos = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            posForReverse = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        }

        public static byte[] RecoverAi(string aiName)
        {
            return Build(MsgRecoverAi, w => w.Write(aiName ?? ""));
        }

        public static byte[] TrainAccess(int playerId, bool accessOpen)
        {
            return Build(MsgTrainAccess, w =>
            {
                w.Write(playerId);
                w.Write(accessOpen);
            });
        }

        public static byte[] RemoveSceneTrain(string trainName, UnityEngine.Vector3 pos)
        {
            return Build(MsgRemoveSceneTrain, w =>
            {
                w.Write(trainName ?? "");
                w.Write(pos.x);
                w.Write(pos.y);
                w.Write(pos.z);
            });
        }

        public static void ParseRemoveSceneTrain(BinaryReader r, out string trainName, out UnityEngine.Vector3 pos)
        {
            trainName = r.ReadString();
            pos = new UnityEngine.Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        }

        public static byte[] TargetsSync(int currentTarget, Targets[] targets)
        {
            return Build(MsgTargetsSync, w =>
            {
                w.Write(currentTarget);
                int len = targets != null ? targets.Length : 0;
                if (len > 64) len = 64;
                w.Write((ushort)len);
                for (int i = 0; i < len; i++)
                {
                    Targets t = targets[i];
                    // The client treats -100 as an empty slot and reads no further fields.
                    if (t == null || t.type == -100)
                    {
                        w.Write(-100);
                        continue;
                    }
                    w.Write(t.type);
                    w.Write(t.station);
                    w.Write(t.path);
                    w.Write(t.direction);
                    w.Write(t.start);
                    w.Write(t.end);
                    w.Write(t.targetString ?? "none");
                    w.Write(t.completeTime);
                    w.Write(t.timeLimit);
                }
            });
        }

        public static byte[] RoadEventsSync(Action<BinaryWriter> writeBody)
        {
            return Build(MsgRoadEventsSync, writeBody);
        }

        public static byte[] RoadEventAction(byte kind, ushort index)
        {
            return Build(MsgRoadEventAction, w =>
            {
                w.Write(kind);
                w.Write(index);
            });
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
