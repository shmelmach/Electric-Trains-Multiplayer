using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;

namespace ElectricTrainsLan.Net
{
    internal static class NetSocketUtils
    {
        public static void ConfigureSocket(TcpClient tcp)
        {
            if (tcp == null) return;
            tcp.NoDelay = true;
            tcp.SendBufferSize = 262144;
            tcp.ReceiveBufferSize = 262144;
            tcp.SendTimeout = 0;
            tcp.ReceiveTimeout = 0;

            try
            {
                tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                // Windows SIO_KEEPALIVE_VALS: [on=1 (uint32), time=10000ms (uint32), interval=2000ms (uint32)]
                byte[] inOptionValues = new byte[12];
                BitConverter.GetBytes((uint)1).CopyTo(inOptionValues, 0);
                BitConverter.GetBytes((uint)10000).CopyTo(inOptionValues, 4);
                BitConverter.GetBytes((uint)2000).CopyTo(inOptionValues, 8);
                tcp.Client.IOControl(IOControlCode.KeepAliveValues, inOptionValues, null);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Thread-safe send queue that batches bursts and drops stale state snapshots
    /// when congested without ever dropping reliable control/gameplay messages.
    /// </summary>
    internal class FrameSendQueue
    {
        private const int StateTrimThreshold = 48;

        private readonly object sync = new object();
        private readonly LinkedList<(byte[] frame, uint[] aiIds)> queue = new LinkedList<(byte[], uint[])>();
        private LinkedListNode<(byte[] frame, uint[] aiIds)> traffic;
        private LinkedListNode<(byte[] frame, uint[] aiIds)> clock;
        private bool completed;
        private bool closeAfterDrain;

        private static bool SameAiBatch(uint[] a, uint[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        public void Enqueue(byte[] frame, uint[] aiIds = null)
        {
            if (frame == null || frame.Length < 5) return;
            bool isState = frame[4] == Protocol.MsgState || aiIds != null;
            lock (sync)
            {
                if (completed) return;

                // These are complete snapshots. Keep the latest one at the end so a
                // backlog cannot replay old red signals or rewind the session clock.
                byte type = frame[4];
                if (type == Protocol.MsgTraffic && traffic != null) queue.Remove(traffic);
                if (type == Protocol.MsgTimeSync && clock != null) queue.Remove(clock);
                if (isState && queue.Count >= StateTrimThreshold)
                {
                    bool replaced = false;
                    for (var node = queue.First; node != null; node = node.Next)
                    {
                        if (aiIds != null ? !SameAiBatch(node.Value.aiIds, aiIds)
                            : !Protocol.SamePlayerState(node.Value.frame, frame)) continue;
                        queue.Remove(node);
                        replaced = true;
                        break;
                    }
                    if (!replaced && queue.Count >= StateTrimThreshold * 2) return;
                }
                var queued = queue.AddLast((frame, aiIds));
                if (type == Protocol.MsgTraffic) traffic = queued;
                if (type == Protocol.MsgTimeSync) clock = queued;
                Monitor.Pulse(sync);
            }
        }

        public void Complete(bool drainPending = false)
        {
            lock (sync)
            {
                completed = true;
                closeAfterDrain = drainPending;
                if (!drainPending)
                {
                    queue.Clear();
                    clock = traffic = null;
                }
                Monitor.PulseAll(sync);
            }
        }

        public bool DrainBatch(List<byte[]> batch, out bool shouldCloseAfter)
        {
            batch.Clear();
            lock (sync)
            {
                while (queue.Count == 0 && !completed)
                {
                    Monitor.Wait(sync);
                }

                if (queue.Count == 0 && completed)
                {
                    shouldCloseAfter = closeAfterDrain;
                    return false;
                }

                while (queue.Count > 0)
                {
                    batch.Add(queue.First.Value.frame);
                    queue.RemoveFirst();
                }
                clock = traffic = null;
                shouldCloseAfter = completed && closeAfterDrain;
                return true;
            }
        }
    }
}
