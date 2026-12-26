#!/bin/sh
# 在容器内启动一个仅供本机访问的虚拟 X 桌面，并通过 noVNC 暴露到 6080。
set -eu

: "${DISPLAY:=:99}"
export DISPLAY
export HOME="${HOME:-/home/traetools}"
export XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-/tmp/traetools-runtime}"

mkdir -p "$XDG_RUNTIME_DIR"
chmod 0700 "$XDG_RUNTIME_DIR"

screen="${TRAETOOLS_SCREEN:-1440x900x24}"
case "$screen" in
    *x24|*x16|*x32) ;;
    *) echo "TraeTools: TRAETOOLS_SCREEN 格式应为 宽x高x色深，例如 1440x900x24" >&2; exit 2 ;;
esac

# ---- 虚拟显示 ----
# `docker restart` 不会清空 /tmp：上一次 Xvfb 的 socket / lock 还在。
# 不先清掉的话，下面的就绪检查会被旧 socket 瞬间满足，而新 Xvfb 其实还没起来。
display_num="${DISPLAY#:}"
rm -f "/tmp/.X11-unix/X${display_num}" "/tmp/.X${display_num}-lock" 2>/dev/null || true

Xvfb "$DISPLAY" -screen 0 "$screen" -nolisten tcp -ac -dpi 96 >/tmp/xvfb.log 2>&1 &
XVFB_PID=$!

i=0
while [ ! -S "/tmp/.X11-unix/X${display_num}" ]; do
    if ! kill -0 "$XVFB_PID" 2>/dev/null; then
        echo "TraeTools: Xvfb 启动失败：" >&2
        cat /tmp/xvfb.log >&2 || true
        exit 1
    fi
    i=$((i + 1))
    if [ "$i" -gt 100 ]; then
        echo "TraeTools: 等待 Xvfb 就绪超时" >&2
        exit 1
    fi
    sleep 0.1
done

# 窗口管理器：没有它弹窗/焦点行为会不完整。失败不阻塞。
openbox --sm-disable >/tmp/openbox.log 2>&1 &

# ---- VNC（只监听 container 内 loopback，由 noVNC 的 websockify 转发）----
if [ -n "${TRAETOOLS_VNC_PASSWORD:-}" ]; then
    x11vnc -display "$DISPLAY" -localhost -forever -shared -rfbport 5900 -quiet -noxdamage \
        -passwd "$TRAETOOLS_VNC_PASSWORD" >/tmp/x11vnc.log 2>&1 &
else
    x11vnc -display "$DISPLAY" -localhost -forever -shared -rfbport 5900 -quiet -noxdamage \
        -nopw >/tmp/x11vnc.log 2>&1 &
fi

# ---- noVNC 静态页 + WebSocket → VNC ----
websockify --web=/usr/share/novnc 0.0.0.0:6080 127.0.0.1:5900 >/tmp/websockify.log 2>&1 &

echo "TraeTools Web 桌面: http://localhost:6080/vnc.html?autoconnect=true&resize=scale"
echo "首次启动请先同意用户协议；数据目录: ${TRAETOOLS_DATA_DIR:-/data}"

# 把窗口应用作为前台进程（EXEC 后信号可直达；退出时容器结束，后台 X/VNC 随容器清理）。
exec /app/TraeTools "$@"
