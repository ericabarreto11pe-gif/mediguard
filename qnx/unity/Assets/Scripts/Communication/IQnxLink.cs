// MediGuard - common interface for the real QNX link and the standalone
// simulation. The rest of the Unity code never knows which one it talks to.
namespace MediGuard.Communication
{
    public interface IQnxLink
    {
        /// <summary>Short label for the dashboard, e.g. "QNX 192.168.56.101:9090" or "SIMULATION".</summary>
        string Description { get; }

        /// <summary>True while a transport connection is open (does not mean data is fresh).</summary>
        bool IsConnected { get; }

        void Open();
        void Close();

        /// <summary>Thread-safe: queue one JSON line for sending. Never blocks.</summary>
        void Send(string jsonLine);

        /// <summary>Main thread: take the next received JSON line, if any. Never blocks.</summary>
        bool TryReceive(out string jsonLine);

        /// <summary>Demo fault: drop all traffic in both directions for the given time.</summary>
        void SimulateOutage(float seconds);
    }
}
