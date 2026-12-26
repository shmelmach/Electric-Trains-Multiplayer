using System;
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading;

namespace ElectricTrainsLan.Net
{
    public enum ClientEventType
    {
        Message,
        Disconnected
    }

    public class ClientEvent
    {
        public ClientEventType Type;
        public byte[] Payload;
        public string Error;
    }

    /// <summary>
    /// TCP client used by joining players. Sockets only; all game work is done by the caller
    /// on the Unity main thread.
    /// </summary>
    public class NetClient : IDisposable
    {
        private TcpClient tcp;
        private NetworkStream stream;
        private Thread readerThread;
        private Thread writerThread;
        private volatile bool running;
        private volatile bool userStopped;
        private int disconnectRaised;

        private readonly FrameSendQueue sendQueue = new FrameSendQueue();
        private readonly ConcurrentQueue<ClientEvent> events = new ConcurrentQueue<ClientEvent>();

        public Action<string> Logger;

        public bool Connected
        {
            get { return running && tcp != null && tcp.Connected; }
        }

        public bool Connect(string host, int port, int timeoutMs, out string error)
        {
            error = null;
            try
            {
                tcp = new TcpClient();
                tcp.NoDelay = true;

                System.Threading.Tasks.Task task = tcp.ConnectAsync(host, port);
                if (!task.Wait(timeoutMs))
                {
                    error = "Таймаут подключения к " + host + ":" + port;
                    try { tcp.Close(); } catch { }
                    tcp = null;
                    return false;
                }

                if (task.IsFaulted)
                {
                    Exception inner = task.Exception != null ? task.Exception.GetBaseException() : null;
                    error = inner != null ? inner.Message : "Ошибка подключения";
                    try { tcp.Close(); } catch { }
                    tcp = null;
                    return false;
                }

                stream = tcp.GetStream();
                NetSocketUtils.ConfigureSocket(tcp);

                running = true;
                userStopped = false;
                disconnectRaised = 0;

                readerThread = new Thread(ReadLoop);
                readerThread.IsBackground = true;
                readerThread.Name = "ET-LAN-ClientRead";
                readerThread.Start();

                writerThread = new Thread(WriteLoop);
                writerThread.IsBackground = true;
                writerThread.Name = "ET-LAN-ClientWrite";
                writerThread.Start();

                Log("Connected to " + host + ":" + port);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log("Connect failed: " + ex);
                try { if (tcp != null) tcp.Close(); } catch { }
                tcp = null;
                return false;
            }
        }

        public void Send(byte[] message)
        {
            if (!running) return;
            sendQueue.Enqueue(Protocol.Frame(message));
        }

        public bool TryDequeue(out ClientEvent ev)
        {
            return events.TryDequeue(out ev);
        }

        public void Stop(byte[] goodbye = null)
        {
            userStopped = true;
            if (!running && tcp == null) return;
            if (running && goodbye != null)
            {
                Send(goodbye);
                sendQueue.Complete(true);
                writerThread?.Join(120);
            }
            running = false;
            sendQueue.Complete(false);
            try { if (tcp != null) tcp.Close(); } catch { }
            try { if (readerThread != null) readerThread.Join(300); } catch { }
            try { if (writerThread != null) writerThread.Join(300); } catch { }
            readerThread = null;
            writerThread = null;
            stream = null;
            tcp = null;
            Log("Client stopped");
        }

        public void Dispose()
        {
            Stop();
        }

        private void ReadLoop()
        {
            try
            {
                while (running)
                {
                    byte[] payload;
                    if (!Protocol.ReadFrame(stream, out payload))
                    {
                        break;
                    }

                    events.Enqueue(new ClientEvent
                    {
                        Type = ClientEventType.Message,
                        Payload = payload
                    });
                }
            }
            catch (Exception ex)
            {
                if (running) Log("Read error: " + ex.Message);
            }

            bool wasRunning = running;
            running = false;
            sendQueue.Complete(false);
            try { if (tcp != null) tcp.Close(); } catch { }

            if (wasRunning && !userStopped)
            {
                RaiseDisconnected();
            }
        }

        private void WriteLoop()
        {
            System.Collections.Generic.List<byte[]> batch = new System.Collections.Generic.List<byte[]>(16);
            try
            {
                bool closeAfter;
                while (running && sendQueue.DrainBatch(batch, out closeAfter))
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        byte[] frame = batch[i];
                        stream.Write(frame, 0, frame.Length);
                    }
                    stream.Flush();
                    if (closeAfter) break;
                }
            }
            catch (Exception ex)
            {
                if (running) Log("Write error: " + ex.Message);
                bool wasRunning = running;
                running = false;
                sendQueue.Complete(false);
                try { if (tcp != null) tcp.Close(); } catch { }
                if (wasRunning && !userStopped)
                {
                    RaiseDisconnected();
                }
            }
        }

        private void RaiseDisconnected()
        {
            if (Interlocked.Exchange(ref disconnectRaised, 1) != 0) return;
            events.Enqueue(new ClientEvent
            {
                Type = ClientEventType.Disconnected,
                Error = "Соединение с хостом потеряно"
            });
        }

        private void Log(string message)
        {
            Action<string> log = Logger;
            if (log != null) log(message);
        }
    }
}
