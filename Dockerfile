# TraeTools 的 Linux 容器镜像。
#
# 两个可运行目标：
#   headless  —— 无图形界面的常驻签到守护进程（体积小，适合服务器）
#   desktop   —— 内置 Xvfb + x11vnc + noVNC，用浏览器访问完整的 Avalonia 界面
#
# 示例：
#   docker build --target headless -t traetools:headless .
#   docker build --target desktop  -t traetools:desktop  .

ARG DOTNET_SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0-noble
ARG DOTNET_RUNTIME_IMAGE=mcr.microsoft.com/dotnet/runtime-deps:10.0-noble

# ---------------------------------------------------------------------------
# 1) Build：发布自包含的 linux-x64 / linux-arm64 目录版
# ---------------------------------------------------------------------------
FROM ${DOTNET_SDK_IMAGE} AS build
ARG TARGETARCH=amd64

WORKDIR /src
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    NUGET_XMLDOC_MODE=skip

# 先还原依赖，利用 Docker 层缓存（源码变了不需要重新还原 NuGet）。
COPY TraeTools.csproj version.json app.manifest ./
RUN set -eu; \
    case "${TARGETARCH}" in \
      amd64|x86_64) rid=linux-x64 ;; \
      arm64|aarch64) rid=linux-arm64 ;; \
      *) echo "Unsupported TARGETARCH: ${TARGETARCH}" >&2; exit 1 ;; \
    esac; \
    dotnet restore TraeTools.csproj -r "$rid"

COPY . .
RUN set -eu; \
    case "${TARGETARCH}" in \
      amd64|x86_64) rid=linux-x64 ;; \
      arm64|aarch64) rid=linux-arm64 ;; \
      *) echo "Unsupported TARGETARCH: ${TARGETARCH}" >&2; exit 1 ;; \
    esac; \
    dotnet publish TraeTools.csproj -c Release -r "$rid" \
      --self-contained true --no-restore \
      -p:PublishSingleFile=false -p:PublishTrimmed=false -p:EnableAot=false \
      -p:EnableCompressionInSingleFile=false -p:DebugType=None -p:DebugSymbols=false \
      -o /out; \
    chmod 0755 /out/TraeTools

# ---------------------------------------------------------------------------
# 2) headless：仅 .NET 运行时依赖 + 数据目录。没有 X11 / 浏览器，服务器首选。
# ---------------------------------------------------------------------------
FROM ${DOTNET_RUNTIME_IMAGE} AS headless

ENV TZ=Asia/Shanghai \
    TRAETOOLS_DATA_DIR=/data \
    HOME=/home/traetools \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_EnableDiagnostics=0

RUN set -eu; \
    apt-get update; \
    DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends ca-certificates tzdata; \
    rm -rf /var/lib/apt/lists/*; \
    groupadd --gid 10001 traetools; \
    useradd --uid 10001 --gid 10001 --create-home --home-dir /home/traetools --shell /usr/sbin/nologin traetools; \
    install -d -o traetools -g traetools -m 0755 /data

WORKDIR /app
COPY --from=build /out/ ./
COPY docker/entrypoint.sh /usr/local/bin/traetools-entrypoint.sh
RUN chmod 0755 /usr/local/bin/traetools-entrypoint.sh

USER traetools
VOLUME ["/data"]
HEALTHCHECK --interval=60s --timeout=15s --start-period=20s --retries=3 \
    CMD ["/app/TraeTools", "--healthcheck"]
ENTRYPOINT ["/usr/local/bin/traetools-entrypoint.sh"]
CMD ["--daemon"]

# ---------------------------------------------------------------------------
# 3) desktop：headless + 虚拟显示 + VNC + noVNC。默认最终 stage。
#    浏览器打开 http://localhost:6080/vnc.html?autoconnect=true&resize=scale
# ---------------------------------------------------------------------------
FROM headless AS desktop
USER root

# Avalonia/X11 渲染、中文界面字体、Xvfb、VNC 与 noVNC。
RUN set -eu; \
    apt-get update; \
    DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      xvfb x11vnc novnc websockify openbox dbus-x11 \
      fonts-wqy-microhei fonts-dejavu-core \
      libx11-6 libice6 libsm6 libxext6 libxrender1 libxrandr2 libxi6 libxcursor1 \
      libxinerama1 libxxf86vm1 libxfixes3 libxcomposite1 libxdamage1 libxtst6 \
      libxkbcommon0 libxkbcommon-x11-0 libfontconfig1 libfreetype6 \
      libgl1 libegl1 libgles2; \
    rm -rf /var/lib/apt/lists/*; \
    install -d -o traetools -g traetools -m 0700 /home/traetools

COPY docker/desktop-start.sh /usr/local/bin/traetools-desktop-start.sh
RUN chmod 0755 /usr/local/bin/traetools-desktop-start.sh

USER traetools
EXPOSE 6080
# 容器里没有可用的系统托盘：关闭窗口走“确认退出”，而不是隐藏后再也找不回来。
ENV TRAETOOLS_DISABLE_TRAY=1
CMD ["web"]
