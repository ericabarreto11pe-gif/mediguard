# Connecting Unity (Windows PC) to MediGuard (QNX VM)

Important: **Unity connects to QNX**, not the other way round.
The QNX gateway listens on TCP port 9090; Unity (QnxNetworkClient) connects to it.
So in Unity you must enter the IP of the **QNX VM** (192.168.56.101), not the PC's.

> This page covers Unity running on the same Windows PC as the VM. For Unity on a Mac
> reaching the VM through the PC, see [`windows/README.md`](windows/README.md) (port proxy).

## 1. On QNX: start MediGuard
    cd /data/home/root/mediguard
    ./run_qnx.sh
At start-up, the gateway prints the IP to enter in Unity:
    gateway Unity link:   192.168.56.101  (interface ...), Port 9090

## 2. On Windows: check that the port is reachable (PowerShell)
    ping 192.168.56.101
    Test-NetConnection 192.168.56.101 -Port 9090
You must see `TcpTestSucceeded : True`. Otherwise: the VM is not on the VirtualBox
"Host-Only" adapter, or mg_gateway is not running.
No Windows firewall rule is needed: the connection starts from the PC (outbound).

## 3. In Unity
- Object with **MessageDispatcher**: Mode = **Qnx**
- **QnxNetworkClient** component: Host = **192.168.56.101**, Port = **9090**
- Edit > Project Settings > Player > Resolution and Presentation:
  tick **Run In Background** (otherwise Unity freezes when you click in the VM,
  and QNX goes into SAFE_HOLD, rule C1).
- Press **Play**. The Unity console must show
  `[MediGuard] Connected to QNX gateway 192.168.56.101:9090`.
  On the QNX side: `Unity connection from 192.168.56.1` then `Unity connected`.

Option without touching the scene: Windows environment variable
`MEDIGUARD_QNX_HOST=192.168.56.101` (restart Unity Hub after setting it),
or for a build: `MediGuard.exe -qnxHost 192.168.56.101 -qnxPort 9090`.

## Disconnection messages
- `Unity disconnected (closed by Unity: Play stopped or Unity closed)`:
  normal when Play is stopped.
- `Unity disconnected (Unity closed the connection (Play stopped?) ...)`: same.
- `Unity disconnected (Unity stopped reading for 200 ms ...)`: Unity is frozen
  (editor paused, Run In Background unticked).
Unity reconnects by itself as soon as Play is started again.
