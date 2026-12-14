# MediGuard - build the QNX 8.0 x86_64 binaries on Windows (no make/bash needed)
#   powershell -ExecutionPolicy Bypass -File windows\build_qnx.ps1
# Output: build\qnx-x86_64\mg_monitor, mg_robot, mg_controller, mg_gateway,
#         and the codelab examples hello_server, hello_client (docs/CODELAB.md)
# HAM headers are not shipped with this SDP, so the controller is built without
# MG_HAVE_HAM and uses its internal supervision (waitpid + restart).
param([string]$Sdp = "$env:USERPROFILE\qnx800")

$ErrorActionPreference = "Stop"
$env:QNX_HOST   = "$Sdp\host\win64\x86_64"
$env:QNX_TARGET = "$Sdp\target\qnx"
$env:PATH       = "$env:QNX_HOST\usr\bin;$env:PATH"

Set-Location (Split-Path $PSScriptRoot -Parent)
$out = "build\qnx-x86_64"
New-Item -ItemType Directory -Force $out | Out-Null

$f = @('-Vgcc_ntox86_64', '-std=gnu11', '-O2', '-Wall', '-Wno-unused-parameter',
       '-Icommon', '-Icontroller', '-Igateway', '-DMG_QNX', '-D_QNX_SOURCE')
$c = @('common/mg_common.c', 'common/mg_ipc_posix.c', 'common/mg_ipc_qnx.c')

function Invoke-Qcc([string]$name, [string[]]$srcs, [string[]]$libs) {
    & qcc @f -o "$out/$name" @srcs @c @libs
    if ($LASTEXITCODE -ne 0) { throw "qcc failed for $name" }
    Write-Host "built $out/$name"
}

Invoke-Qcc mg_monitor    @('monitor/monitor.c') @('-lm')
Invoke-Qcc mg_robot      @('robot/robot.c') @('-lm')
Invoke-Qcc mg_controller @('controller/controller.c', 'controller/validator.c', 'controller/supervisor.c') @('-lm')
Invoke-Qcc mg_gateway    @('gateway/gateway.c', 'gateway/unity_link.c', 'controller/validator.c') @('-lsocket', '-lm')

# Codelab examples (docs/CODELAB.md)
$f += '-Icodelab'
Invoke-Qcc hello_server  @('codelab/hello_server.c') @('-lm')
Invoke-Qcc hello_client  @('codelab/hello_client.c') @('-lm')
