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
        private readonly LinkedList<byte[]> queue = new LinkedList<byte[]>();
        private bool completed;
        private bool closeAfterDrain;

        public void Enqueue(byte[] frame)
        {
            if (frame == null) return;
            bool isState = Protocol.IsStateFrame(frame);
            lock (sync)
            {
                if (completed) return;

                if (queue.Count >= StateTrimThreshold)
                {
                    if (isState)
                    {
                        // Drop oldest queued state frame to prevent bufferbloat.
                        LinkedListNode<byte[]> node = queue.First;
                        while (node != null)
                        {
                            LinkedListNode<byte[]> next = node.Next;
                            if (Protocol.IsStateFrame(node.Value))
                            {
                                queue.Remove(node);
                                break;
                            }
                            node = next;
                        }
                        if (queue.Count >= StateTrimThreshold * 2)
                        {
                            return;
                        }
                    }
                }

                queue.AddLast(frame);
                Monitor.Pulse(sync);
            }
        }

        public void Complete(bool drainPending = false)
        {
            lock (sync)
            {
                completed = true;
                closeAfterDrain = drainPending;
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
                    batch.Add(queue.First.Value);
                    queue.RemoveFirst();
                }
                shouldCloseAfter = completed && closeAfterDrain;
                return true;
            }
        }
    }
}
