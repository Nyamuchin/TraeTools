# 统一账号模型

## 唯一数据源

每日签到、用量统计、账号切换现在共用 **`AppConfig.Accounts`（`List<TraeAccount>`）**：

- `TraeAccount.Id` 是账号唯一主键（`AccountUid` 是平台 uid，用于同手机号判重，不替代 Id）；
- 账号显示名、脱敏手机号、会员/积分、签到凭据、代理等都在同一个 `TraeAccount` 上；
- 切换档案目录改为 `switch/profiles/<Id>`，由 `ProfileIsolation.ProfileDir(accountId)` 计算；
- 切换页不再保存账号列表，只保存客户端路径、进程名、载体指纹等机器级配置。

## 一次升级的迁移（自动、幂等）

`UnifiedAccountMigration.Migrate` 在 `MainViewModel` 构造时运行一次：

1. 读旧 `switch/settings.json` 的 `"Accounts": ["名字A", ...]`（代码里叫 `LegacyAccounts`）；
2. 对每个旧名字，按 `Name → ScreenName → Remark` 忽略大小写找已有 `TraeAccount`；
3. 找不到就补建 `TraeAccount`（`Enabled=false`，不会拿空 Token 去签到）；
4. `switch/profiles/<旧名字>` → `switch/profiles/<账号 Id>`（只移动，不覆盖；两边都有时保留并告警）；
5. 清空旧名单并保存。重复启动时旧名单为空，不再做任何事。

旧的按文件备份 `vault` 方案及其服务已移除，历史 `vault` 目录不删除也不参与切换。

## 增删与登录流程

| 操作 | 入口 | 行为 |
|---|---|---|
| 添加/登录签到 | 设置 → 账号管理 → + 添加 | 写入同一个 `Accounts`，切换页随导航/刷新出现 |
| 登录/建切换档案 | 账号切换 → 选中账号 → 登录 / 建档 | 只建该 Id 的空数据目录并启动 Trae，不新增第二份账号 |
| 切换 | 账号切换 → 切换至此 | 用 Id 找目录；成功后把 `ActiveAccountId` 同步到统一账号 |
| 删除 | 设置或账号切换页的删除 | `AccountStore.Remove` 移除 `TraeAccount` 并清理该 Id 的切换档案 |

切换档案里的 `ModularData\ai-agent` 是指向 `switch/shared/ai-agent` 的 junction；删除档案时通过
`SafeFileSystem.DeleteDirectoryTree` 先移除链接本身，再删其余文件，**不会进入或删除共享聊天数据**。

## 自检

```bash
TraeTools --unified-account-selftest
```

覆盖：旧 JSON 的 `Accounts` 读回 → 映射到已有签到账号 / 补建账号 → 档案迁移到 Id → 切换页读取同一 Id 列表并随增删刷新 → 删除账号级联清理档案（含 junction 共享目录保护）→ 二次迁移幂等。
