using UnityEngine;

namespace ElectricTrainsLan.Game
{
    public struct WagonTransform
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public byte Cargo;
        public byte Boom, Reload;
        public Quaternion[] Wheels;
    }

    /// <summary>
    /// One network snapshot of a player's train.
    /// </summary>
    public class PlayerSnapshot
    {
        internal CabReport Cab;
        internal int DieselPoint = -1;
        public uint NetworkId;
        public int PlayerId;
        public byte TrainSlot;
        public float SenderTime;
        public float Speed;
        public bool Headlights;
        public bool InsideLights;
        public bool Doors;
        public bool Collided;
        public bool Reversed;
        public bool Switchable;
        public bool AccessOpen = true;
        public float RepairMode;
        public byte RepairType;
        public bool RailCleanerActive;
        public bool GrinderActive;
        public bool SnowplowActive;
        public float SnowplowAnim;
        public float DoorAnim;
        public sbyte StationSide;
        public string TrainName = "";
        public string[] WagonVisualNames;
        public byte[] WagonDoorAnims;
        public sbyte[] WagonDoorSides;
        public WagonTransform[] Wagons;

        /// <summary>Local time (Time.realtimeSinceStartup) when this snapshot was received.</summary>
        public float ReceivedAt;
    }

    /// <summary>
    /// Full track/state payload used to transfer ownership of a spawned or parked train to another player.
    /// </summary>
    public class TrainTransferData
    {
        public int TargetPlayerId;
        public int SourceOwnerId;
        public byte SourceSlot;
        public string SourceName = "";
        public int TextureVersion;
        public int BornWagonCount;
        public string[] WagonSourceNames;
        public int[] WagonTextureVersions;
        public byte[] WagonCargo;
        public int Cur;
        public int Increment;
        public Vector3 Pos;
        public Vector3 PosForReverse;
        public bool Reversed;
        public bool Headlights;
        public bool InsideLights;
        public bool DoorsStatus;
        public float DoorAnim;
        public int StationSide;
        public float LastAxisDistance;
        public int PointsPassedCur;
        public int[] PointsPassed;
        public int[] PointsPassedIncrement;
        public int[] WagonReversedInt;
        public float[] FirstAxisDistance;
        public float[] SecondAxisDistance;
        public float[] WagonDoorAnims;
        public int[] WagonDoorSides;
    }

    /// <summary>
    /// Host -> client descriptor for instantiating a newly created AI train puppet.
    /// </summary>
    public class AiSpawnData
    {
        public string AiName = "";
        public int StationType;
        public bool IsElectric;
        public byte DoorOpenType;
        public string SvistokSound = "";
        public string TifonSound = "";
        public PlayerSnapshot VisualSnapshot;
    }

    /// <summary>
    /// Synchronized tifon/svistok horn event for a player or AI train.
    /// </summary>
    public class HornEventData
    {
        public int PlayerId;
        public byte TrainSlot;
        public byte HornType;
        public float Volume;
        public string SoundName = "";
        public string AiName = "";
        public Vector3 Position;
    }
}
