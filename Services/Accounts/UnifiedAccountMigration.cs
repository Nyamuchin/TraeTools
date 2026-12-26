using TraeCheckin;
using TraeSwitch.Services;
using TraeTools.Services.Json;
using TraeTools.ViewModels;

namespace TraeTools.Services.Accounts;

/// <summary>旧版“切换账号名列表”的迁移结果；仅用于日志展示。</summary>
public sealed record UnifiedAccountMigrationResult(
    int AccountsCreated,
    int ProfilesMoved,
    int Warnings,
    bool Changed,
    IReadOnlyList<string> Messages)
{
    public static readonly UnifiedAccountMigrationResult Empty =
        new(0, 0, 0, false, Array.Empty<string>());
}

/// <summary>
/// 把旧版账号切换的“显示名列表”并入统一账号数据（AppConfig.Accounts）。
///
/// 旧版 <c>switch/settings.json</c> 的 Accounts 是一串名字，和每日签到账号是两份数据；
/// 切换档案目录也按名字命名。现在统一以 TraeAccount.Id 为主键：
///   · 旧名字能匹配到签到账号（Name / ScreenName / Remark）→ 直接关联；
///   · 匹配不到 → 补建一个统一 TraeAccount（Enabled=false，不参与签到），避免登录态丢失；
///   · profiles/&lt;旧名字&gt; → profiles/&lt;账号 Id&gt;（只移动，不复制不覆盖）；
///   · 迁移成功后清空旧列表，幂等。
/// 旧 vault 目录不属于这条迁移链，保留不动，由用户自行清理。
/// </summary>
public static class UnifiedAccountMigration
{
    public static UnifiedAccountMigrationResult Migrate(AppConfig cfg, SettingsStore? settings)
    {
        if (settings == null) return UnifiedAccountMigrationResult.Empty;

        var legacy = settings.Data.LegacyAccounts;
        if (legacy.Count == 0) return UnifiedAccountMigrationResult.Empty;

        var messages = new List<string>();
        var remaining = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int created = 0, moved = 0, warnings = 0;
        bool cfgChanged = false;

        foreach (var raw in legacy)
        {
            var name = raw?.Trim() ?? "";
            if (name.Length == 0 || !seen.Add(name)) continue;

            try
            {
                var account = FindByLegacyName(cfg.Accounts, name);
                if (account == null)
                {
                    account = new TraeAccount { Name = name, Enabled = false };
                    cfg.Accounts.Add(account);
                    created++;
                    cfgChanged = true;
                    messages.Add($"旧切换账号「{name}」无对应签到账号，已补建统一账号（默认不参与签到）");
                    // 先持久化新 Id，再移动档案；中途断电时下次启动仍能按同一 Id 找回目录。
                    cfg.Save();
                }
                else if (string.IsNullOrWhiteSpace(account.Name))
                {
                    account.Name = name;
                    cfgChanged = true;
                }

                var legacyDir = ProfileIsolation.LegacyProfileDir(name);
                var targetDir = ProfileIsolation.ProfileDir(account.Id);
                if (Directory.Exists(legacyDir))
                {
                    if (Directory.Exists(targetDir))
                    {
                        if (!string.Equals(Path.GetFullPath(legacyDir), Path.GetFullPath(targetDir),
                                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                        {
                            warnings++;
                            messages.Add($"旧切换档案「{name}」与账号既有档案同时存在，已保留两者，未覆盖");
                        }
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(targetDir)!);
                        Directory.Move(legacyDir, targetDir);
                        moved++;
                        messages.Add($"已迁移旧切换档案「{name}」→ 统一账号 {account.Id}");
                    }
                }
            }
            catch (Exception ex)
            {
                warnings++;
                messages.Add($"迁移旧切换账号「{name}」失败（下次启动重试）：{ex.Message}");
                remaining.Add(raw!);
            }
        }

        settings.Data.LegacyAccounts = remaining;
        try { settings.Save(); }
        catch (Exception ex)
        {
            warnings++;
            messages.Add("清空旧切换账号列表时保存失败：" + ex.Message);
        }
        if (cfgChanged)
        {
            try { cfg.Save(); } catch { /* AppConfig.Save 自吞异常；失败时下次仍按 Id 重试 */ }
        }

        return new UnifiedAccountMigrationResult(created, moved, warnings, true, messages);
    }

    /// <summary>按旧切换名找统一账号：显示名 Name → 平台昵称 ScreenName → 用户备注 Remark，全部忽略大小写。</summary>
    private static TraeAccount? FindByLegacyName(IEnumerable<TraeAccount> accounts, string name)
    {
        var list = accounts as IList<TraeAccount> ?? accounts.ToList();
        return list.FirstOrDefault(a => string.Equals(a.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault(a => string.Equals(a.ScreenName?.Trim(), name, StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault(a => string.Equals(a.Remark?.Trim(), name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 离线自检：旧版 settings.json 的 Accounts 名称列表 → 统一账号、按显示名命名的档案迁移到 Id、幂等、
    /// 以及删除统一账号时同步清理切换档案。全程使用临时 TRAETOOLS_DATA_DIR，不联网、不碰真实数据。
    /// </summary>
    public static int RunSelftest()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "traetools_account_unify_" + Guid.NewGuid().ToString("N"));
        var previous = Environment.GetEnvironmentVariable(DataPaths.DataDirEnvVar);
        try
        {
            Environment.SetEnvironmentVariable(DataPaths.DataDirEnvVar, tmp);
            DataPaths.Migrate();
            var cfg = AppConfig.Load();
            const string mainName = "main-account";
            const string legacyOnlyName = "legacy-only";

            var main = new TraeAccount { Id = "acct-main", Name = mainName, Enabled = false };
            cfg.Accounts.Add(main);
            cfg.ActiveAccountId = main.Id;
            cfg.Save();

            var switchDir = DataPaths.SwitchDir;
            Directory.CreateDirectory(switchDir);
            var fakeClientDir = Path.Combine(tmp, "fake-client");
            Directory.CreateDirectory(fakeClientDir);
            var fakeExe = Path.Combine(tmp, "fake.exe");
            File.WriteAllText(fakeExe, "");
            var oldSettings = new AppSettingsData
            {
                LegacyAccounts = [mainName, legacyOnlyName],
                RootDir = fakeClientDir,
                ClientExe = fakeExe,
                ProcessName = "Trae CN",
                Fingerprint = CarrierDefaults.DetectFingerprint(),
            };
            File.WriteAllText(Path.Combine(switchDir, "settings.json"), AppJsonIndented.Serialize(oldSettings));

            var oldMainDir = ProfileIsolation.LegacyProfileDir(mainName);
            Directory.CreateDirectory(oldMainDir);
            File.WriteAllText(Path.Combine(oldMainDir, "marker.txt"), "main-profile");
            var oldOnlyDir = ProfileIsolation.LegacyProfileDir(legacyOnlyName);
            Directory.CreateDirectory(oldOnlyDir);
            File.WriteAllText(Path.Combine(oldOnlyDir, "marker.txt"), "legacy-only-profile");

            // 关键：真实读回旧 JSON 的 "Accounts"（JsonPropertyName）而不是直接用新对象。
            var settings = new SettingsStore(switchDir);
            if (settings.Data.LegacyAccounts.Count != 2)
                throw new Exception("旧 settings.json 的 Accounts 未读入 LegacyAccounts");

            var result = Migrate(cfg, settings);
            if (result.AccountsCreated != 1 || result.ProfilesMoved != 2 || result.Warnings != 0)
                throw new Exception($"迁移结果异常：created={result.AccountsCreated} moved={result.ProfilesMoved} warnings={result.Warnings}");
            if (cfg.Accounts.Count != 2)
                throw new Exception("统一账号数量不是 2：" + cfg.Accounts.Count);
            var legacyOnly = cfg.Accounts.FirstOrDefault(a => a.Name == legacyOnlyName)
                             ?? throw new Exception("旧切换专属账号未补建为统一账号");
            if (legacyOnly.Enabled) throw new Exception("旧切换专属账号不应默认启用签到");
            if (File.ReadAllText(Path.Combine(ProfileIsolation.ProfileDir(main.Id), "marker.txt")) != "main-profile")
                throw new Exception("原签到账号的切换档案未迁移到 Id 目录");
            if (File.ReadAllText(Path.Combine(ProfileIsolation.ProfileDir(legacyOnly.Id), "marker.txt")) != "legacy-only-profile")
                throw new Exception("旧切换专属账号的档案未迁移到 Id 目录");
            if (Directory.Exists(oldMainDir) || Directory.Exists(oldOnlyDir))
                throw new Exception("迁移后旧显示名目录仍存在");

            var reloaded = new SettingsStore(switchDir);
            if (reloaded.Data.LegacyAccounts.Count != 0)
                throw new Exception("迁移后旧名单未清空落盘");
            if (Migrate(cfg, reloaded).Changed)
                throw new Exception("迁移不幂等：第二次仍报告发生变更");

            // 切换页必须直接消费同一份统一账号（同一 Id），并随 AppConfig 增删自动刷新。
            MainViewModel.AppConfig = cfg;
            MainViewModel.SwitchSettings = reloaded;
            var switchVm = new SwitchViewModel();
            if (switchVm.Accounts.Count != 2
                || !switchVm.Accounts.Any(a => a.Id == main.Id && a.Name == mainName)
                || !switchVm.Accounts.Any(a => a.Id == legacyOnly.Id && a.Name == legacyOnlyName))
                throw new Exception("切换页没有按 Id 读取统一账号");
            var extra = new TraeAccount { Name = "新签到账号", Enabled = false };
            cfg.Accounts.Add(extra);
            switchVm.Reload();
            if (switchVm.Accounts.Count != 3 || switchVm.Accounts.All(a => a.Id != extra.Id))
                throw new Exception("新增统一账号后切换页未自动刷新");
            cfg.Accounts.Remove(extra);

            // 真实切换档案里 ModularData\ai-agent 是指向共享聊天目录的 junction：
            // 删除统一账号必须只移除链接本身，不能误删共享聊天数据，也不能卡在 Access denied。
            var sharedTarget = Path.Combine(tmp, "shared-ai-agent");
            Directory.CreateDirectory(sharedTarget);
            var sharedKeep = Path.Combine(sharedTarget, "keep.txt");
            File.WriteAllText(sharedKeep, "shared-chat-data");
            var profileDir = ProfileIsolation.ProfileDir(legacyOnly.Id);
            Directory.CreateDirectory(Path.Combine(profileDir, "ModularData"));
            var link = Path.Combine(profileDir, "ModularData", "ai-agent");
            if (OperatingSystem.IsWindows())
            {
                var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe",
                    $"/c mklink /J \"{link}\" \"{sharedTarget}\"")
                { UseShellExecute = false, CreateNoWindow = true };
                using var p = System.Diagnostics.Process.Start(psi) ?? throw new Exception("无法启动 mklink");
                p.WaitForExit(5000);
                if (p.ExitCode != 0) throw new Exception("自检创建 junction 失败");
            }
            else
            {
                Directory.CreateSymbolicLink(link, sharedTarget);
            }
            if (!Directory.Exists(link)) throw new Exception("自检 junction 未创建");

            var store = new AccountStore(cfg);
            if (!store.Remove(legacyOnly.Id))
                throw new Exception("统一账号删除失败");
            if (cfg.Accounts.Any(a => a.Id == legacyOnly.Id))
                throw new Exception("统一账号删除后仍在 AppConfig.Accounts 中");
            if (Directory.Exists(ProfileIsolation.ProfileDir(legacyOnly.Id)))
                throw new Exception("删除统一账号未清理切换档案");
            if (Directory.Exists(link)) throw new Exception("删除档案后 junction 未移除");
            if (!File.Exists(sharedKeep)) throw new Exception("删除档案误伤了 junction 指向的共享聊天目录");
            if (cfg.ActiveAccountId != main.Id)
                throw new Exception("删除非激活账号后激活账号被误改");
            switchVm.Reload();
            if (switchVm.Accounts.Count != 1 || switchVm.Accounts[0].Id != main.Id)
                throw new Exception("删除统一账号后切换页仍显示旧账号");

            Console.WriteLine("UNIFIED ACCOUNT SELFTEST: PASS (legacy JSON → unified accounts → id profiles → switch VM → junction-safe cascade delete)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("UNIFIED ACCOUNT SELFTEST: FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
        finally
        {
            Environment.SetEnvironmentVariable(DataPaths.DataDirEnvVar, previous);
            try { Directory.Delete(tmp, recursive: true); } catch { /* 临时目录残留无害 */ }
        }
    }
}
