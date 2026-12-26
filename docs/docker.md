# TraeTools Linux / Docker 运行指南

仓库自带两种 Linux 镜像目标，共用同一个数据卷格式：

| 目标 | 用途 | 访问方式 | 体积（amd64，约） |
|---|---|---|---|
| `headless` | 服务器常驻自动签到，无窗口、无 X11 | `docker compose` / `docker logs` | 341 MB |
| `desktop` | 完整 Avalonia 桌面界面，跑在 Xvfb 里 | 浏览器打开 noVNC | 1.1 GB |

两个目标都基于 Ubuntu 24.04 的 .NET 10 运行时，进程以非 root 用户 `10001:10001` 运行。

> 已验证：镜像构建、无头守护进程启动、离线自检（配置加密往返 / 数据目录 / ViewModel / 历史链路）
> 与 noVNC 桌面界面启动；并在一台 fnOS 1.2.1202 虚拟机（KVM，x86_64）里用 `docker compose`
> 构建了两个目标、跑过自检与 noVNC 启动。没有用真实账号在容器内做线上签到。账号切换依赖本机安装的
> TRAE 客户端，Windows WebView2 / macOS WKWebView 登录宿主在 Linux 上也不存在（详见文末「限制」）。

---

## 零、预构建镜像（fnOS 直接用）

GitHub Actions 每次推送 `main` 都会构建并发布到 GitHub Container Registry（公开，可匿名拉取，`linux/amd64`）：

| 镜像 | 说明 |
|---|---|
| `ghcr.io/nyamuchin/traetools:headless` | 无头自动签到（`:headless-1.6.3` 为固定版本） |
| `ghcr.io/nyamuchin/traetools:desktop` / `:latest` | noVNC 完整桌面（`:desktop-1.6.3` 为固定版本） |

fnOS（Docker → Compose → 新增项目）可以直接粘贴 [docker-compose.fnos.yml](../docker-compose.fnos.yml)：
它只引用 `ghcr.io/nyamuchin/traetools:headless` 和一个命名卷，不需要在 NAS 上编译源码。
创建项目后，在项目目录的终端里导入一次凭证并启动：

```bash
docker compose stop traetools
docker compose run --rm -T traetools --import-session --account-name main < session.txt
docker compose up -d traetools
docker compose logs -f traetools
```

要从局域网其他电脑打开 Web 桌面：编辑该 compose，把 `image:` 改成
`ghcr.io/nyamuchin/traetools:desktop`，取消 `ports` 的 `"6080:6080"` 注释，并在
`environment` 里加 `TRAETOOLS_VNC_PASSWORD: '你的密码'`。然后浏览器访问
`http://NAS_IP:6080/vnc.html?autoconnect=true&resize=scale`。

也可以在任意 x86_64 Linux 上直接用 docker/compose 拉取同名镜像：

```bash
docker pull ghcr.io/nyamuchin/traetools:headless
```

---

## 一、无头模式（推荐，服务器常驻）

### 1. 构建并导入账号

> 有 GHCR 预构建镜像时可以直接 `docker compose pull`，不需要本地 `build`；下面保留从源码构建的流程。

先在宿主机浏览器登录 `trae.cn`，从开发者工具里复制以下任意一种凭证：

- `X-Cloudide-Session` Cookie 的值（推荐；程序会用它自动换取/续期 JWT，Cookie 本身约 14 天）；
- 整段 `Cookie: ...` 请求头、整段 `Authorization: ...` 请求头；
- `Cloud-IDE-Token`（JWT，约 8 小时有效，不推荐单独使用）。

把凭证保存到**不纳入 Git 的临时文件** `session.txt`（只放一行凭证），然后：

```bash
docker compose --profile headless build traetools-headless

# 从 stdin 读入凭证；成功会打印账号名和 Token 到期时间，不会打印原文
docker compose --profile headless run --rm -T traetools-headless \
  --import-session --account-name main < session.txt

docker compose --profile headless up -d traetools-headless
docker compose --profile headless logs -f traetools-headless
```

也可以用环境变量传（未使用 stdin 管道时生效）：

```bash
docker compose --profile headless run --rm \
  -e TRAE_SESSION="$TRAE_SESSION" traetools-headless --import-session --account-name main
```

`--import-session` 的行为：

- 用凭证调一次只读 `status` 接口校验，通过后才保存；
- 同一账号（JWT 中的 uid 相同）重复导入只会更新登录态，不会生成重复账号；
- 新账号默认启用；可用 `--account-name 名字` 指定备注名，`--device-id 16位数字` 指定设备号；
- 多账号：换一份凭证，用不同 `--account-name` 再执行一次 `--import-session`；
- 保存后由 `SecretProtector` 用 AES-256-GCM 加密，密钥是本卷的 `/data/machine.key`。

想立即签一次（先停守护进程，避免两个进程同时写同一份数据）：

```bash
docker compose --profile headless stop traetools-headless
docker compose --profile headless run --rm traetools-headless --checkin-once
docker compose --profile headless up -d traetools-headless
```

### 2. 自动签到

守护进程启动后每 30 秒检查一次，到了配置里的 `AutoCheckinTime` 且今天还没签，就为所有
`Enabled` 的账号执行一次签到——和桌面版 `MainWindow` 里的 30 秒定时器走同一个
`CheckinViewModel.TryAutoCheckinAsync` 方法。

- 首次启动的默认值：`AutoCheckinEnabled=true`、`AutoCheckinTime=08:00`；
- **时间按容器本地时区解释**。镜像默认 `TZ=Asia/Shanghai`，可在 `.env` 或命令行覆盖，例如
  `TZ=America/Los_Angeles docker compose --profile headless up -d traetools-headless`；
- 要改签到时间/推送渠道等设置，可以暂时用下面的 Web 桌面模式打开界面修改（同一个数据卷），
  保存后停掉桌面服务再启动 headless；
- 签到日志同时写 `/data/logs/`（可在「运行日志」页看）和容器 stdout（`docker logs` 可看）。

### 3. 数据与重置

- Compose 使用命名卷 `traetools-data`（实际名字通常带项目前缀）挂到容器 `/data`；
- `/data/config.json` 是账号与设置，`/data/machine.key` 是解密密钥；**两者要一起备份**，
  只拷 `config.json` 到别的机器/卷解不开；`/data/data` 是 SQLite 签到库与历史，
  `/data/logs` 是运行日志；
- 切勿把 `/data`、`session.txt` 提交到 Git（仓库 `.gitignore` 已排除 `data/`、`.env`）；
- 彻底重置（不可恢复）：`docker compose --profile headless down -v`。这会删掉包含凭据的卷。

Windows/macOS 桌面版的 `config.json` 使用各自平台的加密（DPAPI / 本机 AES 密钥），
**不能直接拷进容器解密**；请在容器里用 `--import-session` 重新导入会话。

---

## 二、Web 桌面模式（noVNC，浏览器里用完整界面）

### 启动

```bash
docker compose up -d --build traetools
```

浏览器打开：

<http://localhost:6080/vnc.html?autoconnect=true&resize=scale>

首次启动会先弹 TRAE 用户协议窗口，勾选并同意后进入主界面。

登录账号的步骤：左侧「设置」→「账号管理」→「+ 添加」→ 在弹出的登录窗口里：

1. 在宿主机浏览器登录 `trae.cn`，复制 `X-Cloudide-Session` Cookie 的值（或整段 Cookie 头）；
2. 点 noVNC 页面左侧边缘的「剪贴板」按钮，把内容粘贴进去并发送到远程剪贴板；
3. 点「从剪贴板识别」——程序会识别为会话 Cookie，自动换取 Token 并同时保存 Session。

也可以直接在登录窗口手动粘贴 `Cloud-IDE-Token` 后点保存，但单个 JWT 约 8 小时过期，
没有 Session 就无法自动续期，不建议作为长期方案。

### 安全

- 默认端口映射是 `127.0.0.1:6080:6080`，只有本机能访问；
- 远程服务器请用 SSH 隧道，不要把 noVNC 直接暴露公网：

  ```bash
  ssh -L 6080:127.0.0.1:6080 user@your-server
  ```

- 需要在局域网直接访问时，可设置 VNC 密码（VNC 传统认证较弱，仍建议加 HTTPS 反向代理）：

  ```bash
  TRAETOOLS_VNC_PASSWORD='一个密码' docker compose up -d traetools
  ```

  并自行调整 `docker-compose.yml` 的端口绑定地址；
- noVNC 只提供 HTTP/WS，没有内置 TLS。

### 界面相关

- 分辨率可改：`TRAETOOLS_SCREEN=1600x1000x24 docker compose up -d traetools`；
- 容器里禁用了系统托盘（`TRAETOOLS_DISABLE_TRAY=1`），点窗口关闭按钮会走「确认退出」，
  不会像桌面版那样隐藏到一个你在浏览器里点不到的托盘；进程退出后 Compose 的
  `restart: unless-stopped` 会把它重新拉起来。要停服务用 `docker compose stop traetools`；
- 镜像里已装文泉驿微米黑 / DejaVu 字体，中文界面可正常显示；
- 常用诊断：`docker compose logs traetools`、`docker compose exec traetools sh -lc 'cat /tmp/xvfb.log'`。

---

## 三、用宿主机目录存数据

默认用命名卷最省事。如果希望直接看到 `./data`，把 compose 里的
`- traetools-data:/data` 改成 `- ./data:/data`，并先给目录正确属主：

```bash
mkdir -p ./data
sudo chown -R 10001:10001 ./data
chmod 700 ./data
```

容器内进程是 uid/gid `10001:10001`，数据目录不可写时入口脚本会给出明确提示并退出。

---

## 四、直接使用 docker（不用 compose）

```bash
docker build --target headless -t traetools:headless .
docker build --target desktop  -t traetools:desktop  .

# 无头
docker volume create traetools-data
docker run --rm -i -v traetools-data:/data traetools:headless \
  --import-session --account-name main < session.txt
docker run -d --name traetools --restart unless-stopped \
  -v traetools-data:/data traetools:headless
docker logs -f traetools

# Web 桌面（只绑本机）
docker run -d --name traetools-web --restart unless-stopped \
  -p 127.0.0.1:6080:6080 -v traetools-data:/data traetools:desktop
```

> 账号导入要在守护进程启动前完成（或先 `docker stop traetools` 再导入）：守护进程只在启动时
> 读取一次配置，运行中改配置后需要重启才会生效。

镜像健康检查：`docker run --rm traetools:headless --healthcheck`。

---

## 五、构建说明

- `Dockerfile` 是多阶段构建：`build`（.NET 10 SDK）→ `headless`（本体）→ `desktop`（加 Xvfb + x11vnc + noVNC + openbox + 中文字体）；
- 默认构建最终 `desktop` 目标；Compose 的 headless 服务用 `target: headless`；
- `.github/workflows/docker.yml` 在 `main` 上构建+冒烟后推送五个 GHCR tag（`headless`、`headless-<版本>`、`desktop`、`desktop-<版本>`、`latest`）；
- 构建参数 `TARGETARCH` 自动映射：`amd64→linux-x64`、`arm64→linux-arm64`
  （arm64 需用 BuildKit / `docker buildx` 构建，本仓库在 amd64 上做过实际构建与冒烟）；
- Linux 版禁用了应用内更新与开机自启：前者用重建/拉取镜像代替，后者用 Docker 的
  `restart` 策略代替；
- 构建后的容器内（headless）可以直接重跑仓库自带自检：

  ```bash
  docker run --rm traetools:headless --crypto-selftest
  docker run --rm traetools:headless --headless-selftest
  docker run --rm traetools:headless --unified-account-selftest
  docker run --rm traetools:headless --log-selftest
  docker run --rm traetools:headless --diagnose-selftest
  docker run --rm traetools:headless --switch-path-selftest
  docker run --rm traetools:headless --profile-selftest
  docker run --rm traetools:headless --keepalive-selftest
  ```

---

## 六、限制

| 功能 | 容器里是否可用 | 说明 |
|---|---|---|
| 每日签到 / 自动签到 / 多账号 | ✅ | headless、desktop 均可用 |
| noVNC 桌面界面 | ✅ | desktop 目标 |
| 用量统计 / 历史 / 推送设置 | ✅（界面可打开；推送依赖账号配置） | 未逐一做线上端到端验证 |
| 内嵌浏览器登录 | ❌ | Windows WebView2 / macOS WKWebView 宿主不适用于 Linux，用剪贴板会话导入或手动 Token |
| 账号切换 | ❌ | 依赖本机安装的 TRAE 客户端与独立数据目录，容器内没有桌面客户端 |
| 系统托盘 | ❌ | 容器里没有状态栏；需要看界面请用浏览器访问 noVNC |
| 应用内自动更新 | ❌ | 更新源码后重新构建镜像 |
| 开机自启 | ❌ | 由 Docker `restart: unless-stopped` 代替 |

另外，容器内的 `AutoCheckinTime` 使用容器时区而不是宿主机时区，请确认 `TZ` 设置。
