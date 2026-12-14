# MediGuard - construction
#
#   make sim                    simulation Linux/macOS  -> build/sim/
#   make qnx                    QNX 8.0 x86_64 (QEMU/VM) -> build/qnx-x86_64/
#   make qnx ARCH=aarch64le     QNX 8.0 Raspberry Pi 4   -> build/qnx-aarch64le/
#   make qnx HAM=0              sans libham (repli supervision interne)
#   make codelab / codelab-qnx  exemple du codelab (docs/CODELAB.md)
#   make test                   tests unitaires du validateur (hôte)
#   make clean
#
# Pour QNX : sourcer d'abord l'environnement du SDP, par exemple
#   source ~/qnx800/qnxsdp-env.sh

PROGS   = mg_monitor mg_controller mg_robot mg_gateway
COMMON  = common/mg_common.c common/mg_ipc_posix.c common/mg_ipc_qnx.c
CFLAGS_COMMON = -std=gnu11 -O2 -Wall -Wextra -Wno-unused-parameter -Icommon -Icontroller -Igateway

ARCH ?= x86_64
HAM  ?= 1

ifneq ($(filter qnx codelab-qnx,$(MAKECMDGOALS)),)
  CC      = qcc -Vgcc_nto$(ARCH)
  OUT     = build/qnx-$(ARCH)
  CFLAGS  = $(CFLAGS_COMMON) -DMG_QNX -D_QNX_SOURCE
  NETLIBS = -lsocket
  ifeq ($(HAM),1)
    CFLAGS  += -DMG_HAVE_HAM
    HAMLIBS  = -lham
  endif
  MLIBS   = -lm
else
  CC     ?= cc
  OUT     = build/sim
  CFLAGS  = $(CFLAGS_COMMON)
  NETLIBS =
  HAMLIBS =
  MLIBS   = -lm -lpthread
endif

.PHONY: all sim qnx test clean codelab codelab-qnx

all: sim

sim qnx: $(addprefix $(OUT)/,$(PROGS))
	@echo "==> binaries in $(OUT)/"

$(OUT):
	mkdir -p $@

$(OUT)/mg_monitor: monitor/monitor.c $(COMMON) | $(OUT)
	$(CC) $(CFLAGS) -o $@ $^ $(MLIBS)

$(OUT)/mg_robot: robot/robot.c $(COMMON) | $(OUT)
	$(CC) $(CFLAGS) -o $@ $^ $(MLIBS)

$(OUT)/mg_controller: controller/controller.c controller/validator.c controller/supervisor.c $(COMMON) | $(OUT)
	$(CC) $(CFLAGS) -o $@ $^ $(HAMLIBS) $(MLIBS)

$(OUT)/mg_gateway: gateway/gateway.c gateway/unity_link.c controller/validator.c $(COMMON) | $(OUT)
	$(CC) $(CFLAGS) -o $@ $^ $(NETLIBS) $(MLIBS)

# Codelab (docs/CODELAB.md): make codelab (simulation) / make codelab-qnx
codelab codelab-qnx: $(OUT)/hello_server $(OUT)/hello_client
	@echo "==> codelab binaries in $(OUT)/"

$(OUT)/hello_%: codelab/hello_%.c $(COMMON) | $(OUT)
	$(CC) $(CFLAGS) -Icodelab -o $@ $^ $(MLIBS)

test: build/test_validator
	./build/test_validator

build/test_validator: tests/test_validator.c controller/validator.c
	mkdir -p build
	cc $(CFLAGS_COMMON) -o $@ $^ -lm

clean:
	rm -rf build
