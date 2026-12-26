using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace ElectricTrainsLan.Net
{
    public enum ServerEventType
    {
        Disconnected,
        Message
    }

    public class ServerEvent
    {
        public ServerEventType Type;
        public int SocketId;
        public byte[] Payload;
        public string Error;
    }

    public class ClientConnection
    {
        public int Id;
        public string Name = "";
        public bool HelloReceived;
        public int AcceptedAtTicks;

        public TcpClient Tcp;
        public NetworkStream Stream;
        internal readonly FrameSendQueue SendQueue = new FrameSendQueue();
        public Thread ReaderThread;
        public Thread WriterThread;
        public volatile bool Alive = true;
        internal volatile bool Draining;
        public int DisconnectRaised;

        public void Close()
        {
            Alive = false;
            SendQueue.Complete(false);
            try { if (Tcp != null) Tcp.Close(); } catch { }
        }

        public void CloseAfterFlush()
        {
            // Let the writer deliver the rejection before the reader closes the socket.
            Draining = true;
            Alive = false;
            SendQueue.Complete(true);
        }
    }

    /// <summary>
    /// TCP server used by the host. All Unity/game work happens on the main thread;
    /// this class only deals with sockets and byte arrays.
    /// </summary>
    public class NetServer : IDisposable
    {
        private TcpListener listener;
        private Thread acceptThread;
        private volatile bool running;
        private int nextSocketId = 1;

        private readonly ConcurrentDictionary<int, ClientConnection> clients =
            new ConcurrentDictionary<int, ClientConnection>();

        private readonly ConcurrentQueue<ServerEvent> events = new ConcurrentQueue<ServerEvent>();

        public Action<string> Logger;

        public int Port { get; private set; }

        public bool Running
        {
            get { return running; }
        }

        public bool Start(int port, out string error)
        {
            error = null;
            try
            {
                listener = new TcpListener(IPAddress.Any, port);
                listener.ExclusiveAddressUse = true;
                listener.Start();
                Port = port;
                running = true;
                acceptThread = new Thread(AcceptLoop);
                acceptThread.IsBackground = true;
                acceptThread.Name = "ET-LAN-Accept";
                acceptThread.Start();
                Log("Server listening on port " + port);
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                Log("Server start failed: " + ex);
                try { if (listener != null) listener.Stop(); } catch { }
                listener = null;
                return false;
            }
        }

        public void Stop(byte[] goodbye = null)
        {
            if (!running && listener == null) return;
            // Keep the readers alive until the writers have sent the shutdown
            // message. Otherwise a final position update can race the goodbye.
            if (goodbye != null)
            {
                foreach (var c in GetClients())
                {
                    if (!c.Alive || !c.HelloReceived) continue;
                    Send(c.Id, goodbye);
                    c.CloseAfterFlush();
                }
            }
            running = false;
            try { listener?.Stop(); } catch { }
            listener = null;
            try { acceptThread?.Join(500); } catch { }
            var closing = GetClients();
            foreach (var c in closing)
                if (c.Draining) c.WriterThread?.Join(80);
            foreach (ClientConnection c in closing) c.Close();
            foreach (ClientConnection c in closing)
            {
                try { if (c.ReaderThread != null) c.ReaderThread.Join(300); } catch { }
                try { if (c.WriterThread != null) c.WriterThread.Join(300); } catch { }
            }

            clients.Clear();
            acceptThread = null;
            Log("Server stopped");
        }

        public void Dispose()
        {
            Stop();
        }

        public List<ClientConnection> GetClients()
        {
            return new List<ClientConnection>(clients.Values);
        }

        public ClientConnection GetClient(int id)
        {
            ClientConnection c;
            clients.TryGetValue(id, out c);
            return c;
        }

        public void Send(int id, byte[] message)
        {
            ClientConnection c;
            if (!clients.TryGetValue(id, out c) || c == null || !c.Alive) return;
            c.SendQueue.Enqueue(Protocol.Frame(message));
        }

        public void SendFrame(int id, byte[] frame, uint[] aiIds = null)
        {
            if (frame == null) return;
            ClientConnection c;
            if (!clients.TryGetValue(id, out c) || c == null || !c.Alive) return;
            c.SendQueue.Enqueue(frame, aiIds);
        }

        public void Broadcast(byte[] message, int exceptId = -1)
        {
            byte[] frame = Protocol.Frame(message);
            foreach (ClientConnection c in clients.Values)
            {
                if (c == null || !c.Alive || !c.HelloReceived || c.Id == exceptId) continue;
                c.SendQueue.Enqueue(frame);
            }
        }

        public bool TryDequeue(out ServerEvent ev)
        {
            return events.TryDequeue(out ev);
        }

        public void Disconnect(int id, bool flushPending = false)
        {
            ClientConnection c;
            if (clients.TryGetValue(id, out c) && c != null)
            {
                if (flushPending) c.CloseAfterFlush();
                else c.Close();
            }
        }

        // ------------------------------------------------------------------ internals

        private void AcceptLoop()
        {
            while (running)
            {
                TcpClient tcp = null;
                try
                {
                    tcp = listener.AcceptTcpClient();
                }
                catch (Exception ex)
                {
                    if (!running) break;
                    Log("Accept failed: " + ex.Message);
                    continue;
                }

                ClientConnection conn = null;
                try
                {
                    if (!running)
                    {
                        tcp.Close();
                        break;
                    }
                    NetSocketUtils.ConfigureSocket(tcp);

                    int id = Interlocked.Increment(ref nextSocketId) - 1;
                    conn = new ClientConnection();
                    conn.Id = id;
                    conn.Tcp = tcp;
                    conn.Stream = tcp.GetStream();
                    conn.AcceptedAtTicks = Environment.TickCount;

                    clients[id] = conn;

                    conn.ReaderThread = new Thread(() => ReadLoop(conn));
                    conn.ReaderThread.IsBackground = true;
                    conn.ReaderThread.Name = "ET-LAN-Read-" + id;

                    conn.WriterThread = new Thread(() => WriteLoop(conn));
                    conn.WriterThread.IsBackground = true;
                    conn.WriterThread.Name = "ET-LAN-Write-" + id;

                    conn.WriterThread.Start();
                    conn.ReaderThread.Start();
                    Log("Client socket accepted, id=" + id);
                }
                catch (Exception ex)
                {
                    Log("Client setup failed: " + ex);
                    if (conn != null)
                    {
                        conn.Close();
                        RaiseDisconnected(conn);
                    }
                    else try { tcp.Close(); } catch { }
                }
            }
        }

        private void ReadLoop(ClientConnection conn)
        {
            try
            {
                while (running && conn.Alive)
                {
                    byte[] payload;
                    if (!Protocol.ReadFrame(conn.Stream, out payload))
                    {
                        break;
                    }

                    if (!running || !conn.Alive) break;
                    events.Enqueue(new ServerEvent
                    {
                        Type = ServerEventType.Message,
                        SocketId = conn.Id,
                        Payload = payload
                    });
                }
            }
            catch (Exception ex)
            {
                if (conn.Alive) Log("Read error id=" + conn.Id + ": " + ex.Message);
            }

            if (conn.Draining) return;
            conn.Close();
            RaiseDisconnected(conn);
        }

        private void WriteLoop(ClientConnection conn)
        {
            List<byte[]> batch = new List<byte[]>(16);
            try
            {
                bool closeAfter;
                while (conn.SendQueue.DrainBatch(batch, out closeAfter))
                {
                    for (int i = 0; i < batch.Count; i++)
                    {
                        byte[] frame = batch[i];
                        conn.Stream.Write(frame, 0, frame.Length);
                    }
                    conn.Stream.Flush();
                    if (closeAfter) break;
                }
            }
            catch (Exception ex)
            {
                if (conn.Alive) Log("Write error id=" + conn.Id + ": " + ex.Message);
            }

            conn.Alive = false;
            conn.Close();
            RaiseDisconnected(conn);
        }

        private void RaiseDisconnected(ClientConnection conn)
        {
            ClientConnection removed;
            clients.TryRemove(conn.Id, out removed);
            if (Interlocked.Exchange(ref conn.DisconnectRaised, 1) != 0) return;
            events.Enqueue(new ServerEvent
            {
                Type = ServerEventType.Disconnected,
                SocketId = conn.Id
            });
            Log("Client disconnected, id=" + conn.Id);
        }

        private void Log(string message)
        {
            Action<string> log = Logger;
            if (log != null) log(message);
        }
    }
}
