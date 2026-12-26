#!/bin/sh
# TraeTools 容器入口：默认把参数原样交给无头 CLI；desktop 镜像用 CMD ["web"] 进入桌面入口。
set -eu

umask 077

data_dir="${TRAETOOLS_DATA_DIR:-/data}"
if [ ! -d "$data_dir" ]; then
    mkdir -p "$data_dir" 2>/dev/null || true
fi
if [ ! -d "$data_dir" ] || [ ! -w "$data_dir" ]; then
    echo "TraeTools: 数据目录不可写: $data_dir" >&2
    echo "如使用宿主机目录挂载，请先执行: sudo chown -R 10001:10001 <宿主机目录>" >&2
    exit 1
fi

if [ "${1:-}" = "web" ] || [ "${1:-}" = "desktop" ]; then
    shift
    if [ -x /usr/local/bin/traetools-desktop-start.sh ]; then
        exec /usr/local/bin/traetools-desktop-start.sh "$@"
    fi
    echo "TraeTools: 当前镜像是 headless 版，没有桌面/VNC 组件；请使用 docker build --target desktop。" >&2
    exit 2
fi

exec /app/TraeTools "$@"
