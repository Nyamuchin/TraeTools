# TraeTools

Trae 多账号管理工具：每日签到、云端托管签到、账号切换、用量统计。

[![Docker](https://github.com/Nyamuchin/TraeTools/actions/workflows/docker.yml/badge.svg)](https://github.com/Nyamuchin/TraeTools/actions/workflows/docker.yml)
另有 Linux Docker / fnOS 容器版：无头自动签到，或通过 noVNC 在浏览器里使用完整桌面界面。

> 基于 [star620/TraeTools](https://github.com/star620/TraeTools) 二次开发，持续修 Bug、补功能。
> 觉得有用就点个 **Star ⭐**，这是最直接的鼓励。

---

## 下载

最新版本见 [Releases](https://github.com/YYY2579/TraeTools/releases)。

| 平台 | 文件 | 说明 |
|---|---|---|
| Windows x64 | `TraeTools-win-x64.msi` | **推荐**。安装到 Program Files，带开始菜单/桌面快捷方式与卸载项 |
| Windows x64 | `TraeTools-win-x64.zip` | 免安装整包。应用内更新用它，一般无需手动下载 |
| macOS Apple Silicon | `TraeTools-macos-arm64.dmg` | M1 / M2 / M3 / M4 |
| macOS Intel | `TraeTools-macos-x64.dmg` | x86_64 机型 |
| macOS 菜单栏版 | `TraeBar-macos-arm64.dmg` / `-x64.dmg` | 轻量版，无窗口，只在菜单栏做自动签到 |
| Linux Docker / fnOS | `ghcr.io/nyamuchin/traetools:headless` / `:desktop` | `linux/amd64` 容器镜像，无头签到 / noVNC 桌面 |

**macOS 有两个程序，别装错**：`TraeTools-*` 是完整窗口版（功能与 Windows 对齐，**含账号切换**），`TraeBar-*` 是菜单栏轻量版（约 0.2 MB，只做自动签到，**无账号切换**）。要切换账号请装完整版。芯片不确定就点  →「关于本机」看「芯片」那一行。

### 安装

- **Windows**：双击 MSI，需要管理员权限；已装旧版会直接覆盖升级。免安装用户解压 zip 双击 `TraeTools.exe`，无需 .NET 运行时。
- **macOS**：打开 dmg，把 App 拖进「应用程序」（**别在 dmg 里直接双击**，那样关掉就没了）。未做 Apple 公证，首次启动需放行一次：

  ```bash
  xattr -cr /Applications/TraeTools.app
  ```

  或在「系统设置 → 隐私与安全性」底部点「仍要打开」。放行只需一次。

账号数据在用户目录（Windows `%APPDATA%\TraeTools`，macOS `~/Library/Application Support/TraeTools`），卸载不删除。

---

## 功能

- **每日签到**：多账号管理，一键签到全部启用账号；可设时间自动签到
- **云端签到**：一键部署到自己的 GitHub fork，由 Actions 定时运行，不用开机；运行时间可自定义
- **失败告警**：过了签到时间 10 分钟仍有账号未签，自动推送告警（含逐账号状态与处理建议）
- **账号切换**：与每日签到共用统一账号，一键冷切换 Trae 客户端登录态，失败自动恢复；每个账号的数据独立隔离（独立目录 + 独立设备指纹）
- **用量统计**：按会话展示模型 / Token / 缓存命中 / 积分消耗，含积分快过期提醒与过期日志
- **推送渠道**：飞书、钉钉、企业微信、Telegram、自定义 Webhook、邮件，另支持系统通知
- **网络代理**：全局代理，可按账号覆盖，便于多账号分流降风控
- **主题 / 更新**：明暗跟随系统；内置检查更新与静默替换（失败回滚）
- **安全检查**：一键核对凭据是否加密落盘、有无明文残留

## 平台差异

| 功能 | Windows | macOS |
|---|---|---|
| 签到 / 用量 / 云端签到 / 推送 / 自动更新 | ✅ | ✅ |
| 账号切换 | ✅ | ✅（需装 Trae CN 客户端到「应用程序」或「~/Applications」） |
| 网络代理 | 全局 + 每账号，含登录浏览器 | 签到 / 用量 / GitHub 生效，登录浏览器不支持 |
| 凭据存储 | Windows DPAPI | AES-256-GCM + 本机密钥文件 |

两端都只在本机可解：把配置目录拷到另一台电脑会解不开，表现为需重新登录（属预期）。

### 账号切换和每日签到是同一份账号吗？

**是同一份统一账号（`config.json` → `Accounts`），两套独立凭据**。账号列表、添加删除和激活状态在每日签到与账号切换页面共用；
切换档案目录用不可变的账号 `Id` 关联（`switch/profiles/<账号Id>`），改名不会丢档案。详见
[docs/account-model.md](docs/account-model.md)。

- **签到密钥**：给「每日签到 / 云端签到」用的 Session/API 凭据，在签到页登录后保存，与客户端无关。
- **客户端切换登录态**：给账号切换用的 **Trae 客户端**（Trae CN）独立数据目录。切换 = 结束客户端进程 + 用该账号的 `--user-data-dir` 启动（machineid 独立）。

统一账号创建后，在「账号切换」页选中它并点**登录 / 建档**，程序会用该账号的独立数据目录启动 Trae 客户端；
在那个窗口里登录后即可切换。**这个登录不读取、也不写入签到页的密钥**。所以：

- 切换了客户端账号，签到照常用原密钥跑，不受影响
- 签到页重新登录，也不会改变客户端切换档案里的登录态
- 每个账号首次建档登录一次即可，此后切换免登录
- 删除统一账号会同时删除签到凭据和切换档案（签到/用量历史保留）；任一页面的增删都会同步到另一页

### 切换后工作区列表和聊天记录去哪了？

账号切换 = 每个账号一份独立数据目录，所以 **IDE 状态天然按账号隔离**：

- **工作区列表（最近打开的项目）**：跟随数据目录。新建的档案是空白工作区——在 Trae 里「文件 → 打开文件夹」重新选中项目即可；切回原账号时，原工作区列表原样恢复。
- **你的项目源码永远不在 Trae 数据目录里**，切换不会碰磁盘上的工程文件，代码零风险。
- **AI 聊天记录 / 会话数据**（`ModularData\ai-agent`）：与登录态无关，TraeTools 已将其设为**全部账号共享**（目录联接，零额外占用）——任何账号、包括不经过 TraeTools 直接打开 Trae，聊天记录都是同一份，不再有割裂。
- 平台偶发会为同一手机号**更换用户 uid**（登录后提示"账号身份不符"即是），在弹窗里点「采用新 uid 继续」即可，聊天与凭据不受影响。

> 提示：共享的是本机数据；聊天记录能否跨设备同步由 Trae 平台决定，与本工具无关。

---

## Docker / Linux / fnOS

已发布公开的预构建镜像（`linux/amd64`，可匿名拉取），镜像页：[GHCR traetools](https://github.com/Nyamuchin/TraeTools/pkgs/container/traetools)。

| 镜像 | 用途 |
|---|---|
| `ghcr.io/nyamuchin/traetools:headless` | 无头自动签到，服务器 / NAS 常驻（固定版本 `:headless-1.6.3`） |
| `ghcr.io/nyamuchin/traetools:desktop` / `:latest` | 浏览器 noVNC 里的完整 Avalonia 桌面（固定版本 `:desktop-1.6.3`） |

镜像由 [Docker workflow](.github/workflows/docker.yml) 在推送 `main` 时自动构建、跑自检并发布；
已在 **fnOS 1.2.1202 x86_64 虚拟机**中实际完成 `docker compose` 构建、自检、noVNC 启动和 GHCR 拉取验证。
容器支持签到、自动签到、用量、日志和各推送渠道；账号切换依赖 Trae 桌面客户端，内嵌浏览器登录宿主也不适用于 Linux，
请用会话文件导入凭证。

### fnOS 直接部署（推荐无头版）

1. 打开 fnOS 的 **Docker → Compose → 新增项目**，粘贴 [docker-compose.fnos.yml](docker-compose.fnos.yml)
   的内容（只引用 `ghcr.io/nyamuchin/traetools:headless`，不需要源码、不需要构建）。
2. 在项目目录的终端导入一次凭证并启动：

   ```bash
   docker compose stop traetools
   docker compose run --rm -T traetools --import-session --account-name main < session.txt
   docker compose up -d traetools
   ```

3. `session.txt` 里放浏览器复制的 `X-Cloudide-Session` Cookie 值（或整段 Cookie 头 / `Cloud-IDE-Token`）。
   导入会先调用 `status` 校验，再加密保存到 `/data` 卷；同一账号（JWT uid 相同）重复导入只更新，不会重复创建。
   日志：`docker compose logs -f traetools`；自动签到默认 `08:00`（容器时区默认 `Asia/Shanghai`）。

要用完整桌面：把 [docker-compose.fnos.yml](docker-compose.fnos.yml) 的 `image:` 换成
`ghcr.io/nyamuchin/traetools:desktop`，取消 `ports` 的 `"6080:6080"` 注释并设置 `TRAETOOLS_VNC_PASSWORD`，
浏览器打开 `http://NAS_IP:6080/vnc.html?autoconnect=true&resize=scale`。

### 本地构建 / 其他 Linux 服务器

也可以从源码构建（与 GHCR 镜像相同的 `Dockerfile` 和 `docker-compose.yml`）：

```bash
git clone https://github.com/Nyamuchin/TraeTools.git
cd TraeTools

# 无头模式：构建 → 导入会话 → 常驻自动签到
docker compose --profile headless build traetools-headless
docker compose --profile headless run --rm -T traetools-headless \
  --import-session --account-name main < session.txt
docker compose --profile headless up -d traetools-headless

# 或者 Web 桌面：浏览器打开 http://localhost:6080/vnc.html?autoconnect=true&resize=scale
docker compose up -d --build traetools
```

数据统一持久化在 `/data` 卷，`TRAETOOLS_DATA_DIR` 可覆盖路径。
完整说明（凭证导入、数据备份、安全、限制和排障）见 [docs/docker.md](docs/docker.md)。

---

## 从源码运行

需要 .NET 10 SDK。

```bash
git clone https://github.com/Nyamuchin/TraeTools.git
cd TraeTools
dotnet build && dotnet run
```

打包：

```bash
# Windows 免安装整包（应用内更新器用的就是它）
dotnet publish TraeTools.csproj -c Release -r win-x64 --self-contained true -p:EnableAot=true -o publish_aot

# Windows 安装包（先装 WiX：dotnet tool install --global wix --version 5.0.2）
# 注意 PublishDir 必须是绝对路径：WiX v4+ 把相对路径按 .wxs 所在目录解析，会静默产出空壳 MSI
wix build installer/TraeTools.wxs -arch x64 -d "PublishDir=%CD%\publish_aot" -d ProductVersion=1.6.0 -o TraeTools-win-x64.msi

# macOS 按架构编译
dotnet publish TraeTools.csproj -c Release -r osx-arm64 --self-contained true   # Apple Silicon
dotnet publish TraeTools.csproj -c Release -r osx-x64   --self-contained true   # Intel
```

### 无界面自检

不启动窗口也能验证关键链路，本地和 CI 都能跑：

```bash
TraeTools --crypto-selftest        # 凭据加解密往返
TraeTools --log-selftest           # 日志：内存缓冲 / 落盘 / 回填去重
TraeTools --diagnose-selftest      # 云端失败原因归类
TraeTools --switch-path-selftest   # 切换模块路径解析
TraeTools --profile-selftest       # 账号独立目录：machineid 唯一 / aha 清空 / 启动参数
TraeTools --keepalive-selftest     # 保活请求体字段与模型默认值
TraeTools --unified-account-selftest # 统一账号：旧切换账号迁移 / 档案按 Id / 删除级联
TraeTools --autostart-selftest     # 开机自启读写
TraeTools --net-selftest           # TLS 信任链
```

`--notify-selftest` 会用环境变量里的 SMTP 配置真实发一封告警邮件（凭据不落盘、不进仓库），变量：`TTSMTP_HOST` / `TTSMTP_PORT` / `TTSMTP_SEC` / `TTSMTP_USER` / `TTSMTP_PASS` / `TTSMTP_TO`。

---

## 常见问题

**签到报 9074「参与用户太多」**
设备号被风控。设置页「更换设备号」后重试；云端签到需重新部署。

**签到报「会话失效」**
Session 约 14 天过期。重新登录 Trae；云端还需再点一次「重新部署」把新 Session 写回 Secret。

**云端定时任务没跑或失败**
到 fork 仓库的 Actions 页看日志。常见原因是 Session 过期或整点高峰风控，可错开时间、减少云端账号数。

**为什么没收到失败通知**
检查设置页各渠道开关。失败告警不受「签到完成后推送」总开关限制，但需要至少启用一个渠道（或打开系统通知）。

**macOS 提示「已损坏，无法打开」**
未公证导致，按上面的 `xattr -cr` 放行即可，文件没坏。

---

## 开发者

- 技术栈：Avalonia 12 / .NET 10 / CommunityToolkit.Mvvm / Sodium.Core
- 登录宿主按平台各一个独立进程：Windows 用 WebView2（`TraeTools.LoginHost/`，C#），macOS 用 WKWebView（`macos-loginhost/`，Swift）。两者只通过「命令行参数 + `--out` 回写 JSON」与主程序通信
- 目录：`ViewModels/` 页面逻辑 · `Services/` 网络与领域服务 · `Services/Accounts/` 统一账号迁移 · `Views/` 界面 · `Models/` 数据模型 · `installer/` Windows MSI 定义
- Windows 与 macOS 共用同一份代码、按 RID 编译，平台差异用 `OperatingSystem.IsWindows()` 分支
- Linux：`Dockerfile` 多阶段构建 `headless` / `desktop` 两个目标，`docker-compose.yml` 供源码构建与通用部署，
  `docker-compose.fnos.yml` 供 fnOS 直接粘贴；`docker.yml` 自动构建并推送 GHCR
- 菜单栏轻量版 TraeBar 为 Swift/AppKit，在 `macos` 分支，与主项目独立发布
- 发布：`release.yml` 出三平台产物（Windows MSI + zip、macOS 双架构 dmg、TraeBar），macOS 另跑契约验收（登录宿主协议、加密往返、自启、账号独立目录、保活请求体、更新换包回滚、TLS）
- 打 tag 前 CI 已有门禁：macOS 桌面版双架构编译 + 原生架构自检、Windows AOT 产物自检、MSI 尺寸防呆（空壳直接失败）、tag 与 version.json 一致性

---

## 免责声明

- 个人开源项目，与 ByteDance / Trae 官方无关
- 使用签到、账号切换等功能请遵守 Trae 服务条款，风险自负
- 请勿出售、外借或用于非法用途；凭证只保存在你自己的电脑与 GitHub Secret 中

---

## 关于作者

**我不懂代码，这个项目是我和 AI 一起做的** —— 我提需求、描述现象，代码由 AI 写。

所以：**欢迎自己 fork 下来喂给 AI 二开**。普通 C#/.NET + Avalonia，AI 改起来没什么障碍；仓库里留了自检脚本与验收脚本，改完能自己验证。GPL v3，改完记得开源。

用不了、报错了 → 提 [Issue](https://github.com/YYY2579/TraeTools/issues)，带上「运行日志」页的相关条目和左下角版本号。加了觉得好用的功能 → 欢迎提 PR，哪怕是你和 AI 一起弄的。

谢谢 [star620](https://github.com/star620) 开源前身项目，谢谢 TRAE-Checkin、Trea-Switch 的作者，也谢谢每一个提 Issue、提 PR、帮我纠错的人。

## 许可证

GPL v3，见 [LICENSE](LICENSE)。
