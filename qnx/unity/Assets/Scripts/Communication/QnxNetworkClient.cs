// MediGuard - TCP client to the QNX safety controller (or the Node.js bridge).
//
// Newline-delimited JSON over TCP. All socket work happens on two background
// threads (reader + writer); the Unity main thread only touches two
// ConcurrentQueues, so the network can never block a frame.
// The client reconnects automatically with a capped back-off.
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace MediGuard.Communication
{
    public class QnxNetworkClient : MonoBehaviour, IQnxLink
    {
        [Header("QNX endpoint (gateway or Node.js bridge)")]
        public string host = "192.168.56.101";
        public int port = 9090;

        [Header("Connection")]
        [Tooltip("TCP connect timeout in milliseconds.")]
        public int connectTimeoutMs = 1500;
        [Tooltip("Maximum delay between two reconnection attempts, in seconds.")]
        public float maxReconnectDelay = 3f;
        [Tooltip("Received lines kept when the main thread falls behind (oldest dropped).")]
        public int maxQueuedLines = 2000;

        private readonly ConcurrentQueue<string> _inbox = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> _outbox = new ConcurrentQueue<string>();
        private readonly AutoResetEvent _outboxSignal = new AutoResetEvent(false);

        private Thread _reader;
        private volatile bool _running;
        private volatile bool _connected;
        private volatile TcpClient _client;
        private long _outageUntilMs;

        public string Description => $"QNX {host}:{port}";
        public bool IsConnected => _connected;

        /// <summary>Last connection error (written by the background threads, read by the UI).</summary>
        public string LastError { get; private set; } = "";

        public void Open()
        {
            if (_running) return;
            ApplyOverrides();
            Debug.Log($"[MediGuard] Connecting to QNX gateway at {host}:{port} ...");
            _running = true;
            _reader = new Thread(ReaderLoop) { IsBackground = true, Name = "MediGuard-QNX-Reader" };
            _reader.Start();
            var writer = new Thread(WriterLoop) { IsBackground = true, Name = "MediGuard-QNX-Writer" };
            writer.Start();
        }

        // Lets you change the QNX address without touching the scene:
        //   environment variable  MEDIGUARD_QNX_HOST=192.168.56.101  (and MEDIGUARD_QNX_PORT=9090)
        //   or, for a built player, command line  -qnxHost 192.168.56.101 -qnxPort 9090
        private void ApplyOverrides()
        {
            string h = Environment.GetEnvironmentVariable("MEDIGUARD_QNX_HOST");
            string p = Environment.GetEnvironmentVariable("MEDIGUARD_QNX_PORT");
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (args[i] == "-qnxHost") h = args[i + 1];
                else if (args[i] == "-qnxPort") p = args[i + 1];
            }
            if (!string.IsNullOrWhiteSpace(h)) host = h.Trim();
            if (!string.IsNullOrWhiteSpace(p) && int.TryParse(p.Trim(), out int v) && v > 0 && v < 65536) port = v;
        }

        public void Close()
        {
            _running = false;
            _outboxSignal.Set();
            try { _client?.Close(); } catch { /* ignored */ }
            _connected = false;
        }

        public void Send(string jsonLine)
        {
            if (!_connected || InOutage()) return; // nothing is buffered while offline: stale commands are worthless
            _outbox.Enqueue(jsonLine);
            _outboxSignal.Set();
        }

        public bool TryReceive(out string jsonLine) => _inbox.TryDequeue(out jsonLine);

        public void SimulateOutage(float seconds)
        {
            Interlocked.Exchange(ref _outageUntilMs, QnxMessage.NowMs() + (long)(seconds * 1000));
        }

        private bool InOutage() => QnxMessage.NowMs() < Interlocked.Read(ref _outageUntilMs);

        // ------------------------------------------------------------ threads
        private void ReaderLoop()
        {
            float delay = 0.25f;
            while (_running)
            {
                TcpClient c = null;
                try
                {
                    c = new TcpClient { NoDelay = true };
                    var ar = c.BeginConnect(host, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(connectTimeoutMs))
                        throw new TimeoutException($"connect timeout ({connectTimeoutMs} ms)");
                    c.EndConnect(ar);
                    _client = c;
                    _connected = true;
                    LastError = "";
                    Debug.Log($"[MediGuard] Connected to QNX gateway {host}:{port}");
                    delay = 0.25f;

                    // Say hello first, so QNX knows who is connected.
                    _outbox.Enqueue(QnxMessage.Create(Protocol.Hello)
                        .With("client", "unity").With("version", Protocol.Version).ToJson());
                    _outboxSignal.Set();

                    using (var reader = new StreamReader(c.GetStream(), new UTF8Encoding(false)))
                    {
                        while (_running)
                        {
                            string line = reader.ReadLine(); // blocking, but on this thread only
                            if (line == null) throw new IOException("connection closed by peer");
                            if (line.Length == 0 || InOutage()) continue;
                            _inbox.Enqueue(line);
                            while (_inbox.Count > maxQueuedLines && _inbox.TryDequeue(out _)) { }
                        }
                    }
                }
                catch (Exception e)
                {
                    if (_running)
                    {
                        if (e.Message != LastError)
                            Debug.LogWarning($"[MediGuard] QNX gateway {host}:{port} not reachable: {e.Message} (retrying)");
                        LastError = e.Message;
                    }
                }
                finally
                {
                    _connected = false;
                    _client = null;
                    try { c?.Close(); } catch { /* ignored */ }
                }

                if (!_running) break;
                Thread.Sleep((int)(delay * 1000));
                delay = Mathf.Min(delay * 2f, maxReconnectDelay);
            }
        }

        private void WriterLoop()
        {
            while (_running)
            {
                _outboxSignal.WaitOne(200);
                var c = _client;
                if (c == null || !_connected)
                {
                    while (_outbox.TryDequeue(out _)) { } // drop: never replay old commands after a reconnect
                    continue;
                }
                try
                {
                    var stream = c.GetStream();
                    while (_outbox.TryDequeue(out var line))
                    {
                        byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
                        stream.Write(bytes, 0, bytes.Length);
                    }
                }
                catch (Exception e)
                {
                    LastError = e.Message;
                    try { c.Close(); } catch { /* reader thread will reconnect */ }
                }
            }
        }

        private void OnDestroy() => Close();
        private void OnApplicationQuit() => Close();
    }
}
