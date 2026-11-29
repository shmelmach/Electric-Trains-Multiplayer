using UnityEngine;

namespace ElectricTrainsLan.Game
{
    public struct WagonTransform
    {
        public Vector3 Position;
        public Quaternion Rotation;
    }

    /// <summary>
    /// One network snapshot of a player's train.
    /// </summary>
    public class PlayerSnapshot
    {
        public int PlayerId;
        public byte TrainSlot;
        public float SenderTime;
        public float Speed;
        public bool Headlights;
        public bool InsideLights;
        public bool Doors;
        public bool Collided;
        public bool Reversed;
        public string TrainName = "";
        public string[] WagonVisualNames;
        public WagonTransform[] Wagons;

        /// <summary>Local time (Time.realtimeSinceStartup) when this snapshot was received.</summary>
        public float ReceivedAt;
    }
}
