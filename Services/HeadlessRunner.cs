using System.Runtime.InteropServices;
using System.Text;
using TraeCheckin;
using TraeTools.Services.Login;
using TraeTools.ViewModels;

namespace TraeTools.Services;

/// <summary>
/// Linux / Docker 用的无头入口。不初始化 Avalonia、不需要 DISPLAY：
///   --daemon         常驻，按 AppConfig.AutoCheckinTime 自动签到（与桌面版共用同一套签到逻辑）
///   --checkin-once   立即为所有启用账号签到一次
///   --import-session 从 stdin 读取 Cloud-IDE-Token 或 X-Cloudide-Session 并保存（AES-GCM 加密落盘）
///   --healthcheck    数据目录/配置可读写探测（给 Docker HEALTHCHECK 用）
///
/// 这些命令必须在 Program.Main 里、创建 Avalonia Application 之前分派。
/// 退出码约定：0 成功，1 业务失败，2 参数/配置缺失。
/// </summary>
public static class HeadlessRunner
{
    private static readonly string[] ModeFlags =
    {
        "--daemon", "--checkin-once", "--import-session", "--healthcheck",
    };

    /// <summary>该命令行是否应走无头入口（而不是启动桌面窗口）。</summary>
    public static bool IsHeadlessCommand(string[] args)
        => args.Any(a => a == "--help" || ModeFlags.Contains(a));

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch { /* 某些无控制台宿主不允许设置编码，不影响功能 */ }

        AttachConsoleLog();

        if (args.Contains("--help"))
        {
            PrintHelp();
            return 0;
        }

        var modes = ModeFlags.Where(args.Contains).ToList();
        if (modes.Count != 1)
        {
            Console.Error.WriteLine("一次只能指定一个命令。用 --help 查看用法。");
            return 2;
        }

        try
        {
            return modes[0] switch
            {
                "--daemon" => await RunDaemonAsync(),
                "--checkin-once" => await RunOnceAsync(),
                "--import-session" => await ImportSessionAsync(args),
                "--healthcheck" => HealthCheck(),
                _ => 2,
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"TraeTools: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>
    /// 无头链路离线自检：在临时 TRAETOOLS_DATA_DIR 里验证 Linux 数据目录覆盖、AES 配置落盘往返，
    /// 以及不初始化 Avalonia 也能构造并调用签到 ViewModel。不联网，不碰真实用户数据。
    /// </summary>
    public static int RunSelftest()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "traetools_headless_selftest_" + Guid.NewGuid().ToString("N"));
        var previous = Environment.GetEnvironmentVariable(DataPaths.DataDirEnvVar);
        try
        {
            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
            {
                // 回归：最小容器的 ~/.config 可能不存在，曾导致 GetFolderPath 返回空串、Root 变相对路径。
                Environment.SetEnvironmentVariable(DataPaths.DataDirEnvVar, null);
                var defaultRoot = DataPaths.Root;
                if (!Path.IsPathFullyQualified(defaultRoot))
                    throw new Exception("Linux 默认数据目录不是绝对路径：" + defaultRoot);
            }
            Environment.SetEnvironmentVariable(DataPaths.DataDirEnvVar, tmp);
            DataPaths.Migrate();
            if (DataPaths.Root != Path.GetFullPath(tmp))
                throw new Exception("TRAETOOLS_DATA_DIR 未生效：" + DataPaths.Root);
            if (DataPaths.EulaFlagPath != Path.Combine(DataPaths.Root, "eula_accepted"))
                throw new Exception("EULA 标记未跟随数据根目录：" + DataPaths.EulaFlagPath);

            const string secret = "selftest-token-value-not-real";
            var cfg = AppConfig.Load();
            cfg.AutoCheckinEnabled = false;
            cfg.Accounts.Add(new TraeAccount
            {
                Name = "selftest",
                Enabled = false,
                Token = secret,
                Session = "selftest-session-value",
                DeviceId = "1234567890123456",
            });
            cfg.Save();
            var raw = File.ReadAllText(DataPaths.ConfigPath);
            if (raw.Contains(secret, StringComparison.Ordinal)
                || (!OperatingSystem.IsWindows() && !raw.Contains("aesg:", StringComparison.Ordinal)))
                throw new Exception("配置未按当前平台的加密机制落盘");

            var loaded = AppConfig.Load();
            if (loaded.Accounts.Count != 1 || loaded.Accounts[0].Token != secret)
                throw new Exception("配置加密往返失败");

            MainViewModel.AppConfig = loaded;
            MainViewModel.CheckinApi = new TraeApiClient();
            using var db = new CheckinDatabase();
            MainViewModel.CheckinDb = db;
            var vm = new CheckinViewModel();
            var ran = vm.TryAutoCheckinAsync().GetAwaiter().GetResult();
            if (ran) throw new Exception("已关闭的自动签到不应执行");

            Console.WriteLine($"HEADLESS SELFTEST: PASS (data dir / {(OperatingSystem.IsWindows() ? "DPAPI" : "AES-GCM")} config / headless ViewModel)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("HEADLESS SELFTEST: FAIL " + ex.GetType().Name + ": " + ex.Message);
            return 1;
        }
        finally
        {
            Environment.SetEnvironmentVariable(DataPaths.DataDirEnvVar, previous);
            try { Directory.Delete(tmp, recursive: true); } catch { /* 临时目录残留无害 */ }
        }
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            """
            TraeTools 无头 / Docker 命令

              TraeTools --daemon
                  常驻运行：每 30 秒检查一次，到 AutoCheckinTime 后为所有启用账号签到。
                  适用于 Docker / 服务器；不会启动 Avalonia 窗口。

              TraeTools --checkin-once
                  立即为所有启用账号执行一次签到（不等待 AutoCheckinTime）。

              TraeTools --import-session [--account-name NAME] [--device-id ID] < credential.txt
                  从标准输入读取 Cloud-IDE-Token、X-Cloudide-Session Cookie 或一整段 Cookie 头，
                  校验后作为账号保存。也可以用环境变量 TRAE_SESSION 传入凭证。
                  同一账号（由 JWT 里的 uid 识别）重复导入会更新登录态，不会新建重复账号。

              TraeTools --healthcheck
                  检查数据目录与配置是否可读写；供容器健康检查使用。

              TraeTools --headless-selftest
                  离线自检：临时数据目录、AES 配置往返、无 Avalonia 构造签到 ViewModel。

            环境变量：
              TRAETOOLS_DATA_DIR   数据根目录（镜像默认 /data）
              TZ                   本地时区，决定了 AutoCheckinTime 的“本地时间”（镜像默认 Asia/Shanghai）

            其它已存在的 --*-selftest 命令照旧可用。
            """);
    }

    /// <summary>把 AppLog 的落盘日志同步打到 stdout，让 `docker logs` 能看到签到过程。</summary>
    private static void AttachConsoleLog()
    {
        AppLog.EntryAdded += e =>
        {
            try
            {
                var who = string.IsNullOrEmpty(e.Account) || e.Account == "?" ? "" : $"[{e.Account}] ";
                Console.WriteLine($"{e.Time:yyyy-MM-dd HH:mm:ss} [{e.LevelCode}] {who}{e.Message}");
            }
            catch { /* stdout 关闭时不影响签到 */ }
        };
    }

    /// <summary>加载配置并初始化签到链路所需的静态服务（与 MainViewModel 构造函数里一致）。</summary>
    private static AppConfig InitCore()
    {
        DataPaths.Migrate();
        var cfg = AppConfig.Load();
        MainViewModel.AppConfig = cfg;
        NetProxy.SetGlobal(NetProxy.ProxyAddress(cfg.ProxyEnabled, cfg.ProxyServer));
        MainViewModel.CheckinApi = new TraeApiClient();
        return cfg;
    }

    private static async Task<int> RunDaemonAsync()
    {
        var cfg = InitCore();
        using var db = new CheckinDatabase();
        MainViewModel.CheckinDb = db;

        var enabled = cfg.Accounts.Count(a => a.Enabled);
        AppLog.Info("docker", "",
            $"无头守护进程已启动：数据目录 {DataPaths.Root}，时区 {TimeZoneInfo.Local.Id}，"
            + $"当前 {DateTime.Now:yyyy-MM-dd HH:mm:ss}，{enabled}/{cfg.Accounts.Count} 个启用账号，"
            + $"自动签到 {(cfg.AutoCheckinEnabled ? cfg.AutoCheckinTime : "已关闭")}");

        if (enabled == 0)
            AppLog.Warn("docker", "", "还没有启用的账号。可用 --import-session 导入，再重启容器。");

        // CheckinViewModel 在无 Avalonia 初始化时只会构造 ObservableCollection / 几何对象，
        // 绘制路径在 try/catch 内，签到本身不依赖 UI。Docker 构建的容器冒烟已验证。
        var vm = new CheckinViewModel();

        using var cts = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, e) =>
        {
            e.Cancel = true;
            try { cts.Cancel(); } catch { /* 已释放 */ }
        };
        Console.CancelKeyPress += cancelHandler;
        using var sigTerm = OperatingSystem.IsWindows()
            ? null
            : PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
            {
                ctx.Cancel = true;
                try { cts.Cancel(); } catch { /* 已释放 */ }
            });
        using var sigInt = OperatingSystem.IsWindows()
            ? null
            : PosixSignalRegistration.Create(PosixSignal.SIGINT, ctx =>
            {
                ctx.Cancel = true;
                try { cts.Cancel(); } catch { /* 已释放 */ }
            });

        try
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    // 与桌面版 MainWindow 的 30 秒 DispatcherTimer 完全同一条路径。
                    await vm.TryAutoCheckinAsync();
                    await vm.CheckMissedCheckinAsync();
                }
                catch (Exception ex)
                {
                    AppLog.Error("docker", "", "本轮自动签到异常：" + ex.Message);
                }

                if (cts.IsCancellationRequested) break;
                try { await Task.Delay(TimeSpan.FromSeconds(30), cts.Token); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }

        AppLog.Info("docker", "", "无头守护进程已停止");
        return 0;
    }

    private static async Task<int> RunOnceAsync()
    {
        var cfg = InitCore();
        using var db = new CheckinDatabase();
        MainViewModel.CheckinDb = db;

        var enabled = cfg.Accounts.Where(a => a.Enabled).ToList();
        if (enabled.Count == 0)
        {
            Console.Error.WriteLine("没有启用的账号。先用 --import-session 导入登录凭证。");
            return 2;
        }
        var missing = enabled.Where(a => string.IsNullOrEmpty(a.Token)).ToList();
        if (missing.Count > 0)
        {
            Console.Error.WriteLine($"有 {missing.Count} 个启用账号没有 Token，请先导入登录凭证；未发起签到。");
            return 2;
        }

        var vm = new CheckinViewModel();
        var (any, ok, total, gained, summary) = await vm.RunBatchCheckinAsync();
        Console.WriteLine("签到结果：" + summary);
        // 全部成功（含“今日已签”的跳过项）才算成功；只要有一个失败就返回非零。
        return total > 0 && ok == total ? 0 : 1;
    }

    private static async Task<int> ImportSessionAsync(string[] args)
    {
        var cfg = InitCore();
        using var db = new CheckinDatabase();
        MainViewModel.CheckinDb = db;
        var api = MainViewModel.CheckinApi!;

        var raw = Console.IsInputRedirected ? await Console.In.ReadToEndAsync() : "";
        // stdin 为空也回退到环境变量，便于 `docker compose run -e TRAE_SESSION=...` 的用法。
        if (string.IsNullOrWhiteSpace(raw))
            raw = Environment.GetEnvironmentVariable("TRAE_SESSION") ?? "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            Console.Error.WriteLine("没有收到凭证：请用 stdin 管道或环境变量 TRAE_SESSION 提供 Cloud-IDE-Token / X-Cloudide-Session。");
            return 2;
        }

        var imported = await CredentialImporter.ImportAsync(raw, api);
        if (!imported.Ok || string.IsNullOrEmpty(imported.Token))
        {
            Console.Error.WriteLine("导入失败：" + imported.Message);
            return 1;
        }

        var token = imported.Token;
        var uid = TokenUtils.ParseAccountUid(token);
        var account = !string.IsNullOrEmpty(uid)
            ? cfg.Accounts.FirstOrDefault(a => a.AccountUid == uid)
            : cfg.Accounts.FirstOrDefault(a => a.Token == token);

        // --account-name / --device-id 同时支持空格传值和 --opt=value 两种写法。
        var name = GetOption(args, "--account-name") ?? GetOption(args, "--name");
        var suppliedDevice = GetOption(args, "--device-id") ?? Environment.GetEnvironmentVariable("TRAE_DEVICE_ID");
        name = name?.Trim();
        if (!string.IsNullOrEmpty(name) && name.Length > 40) name = name[..40];

        var isNew = account == null;
        account ??= new TraeAccount();
        if (isNew)
        {
            account.Name = string.IsNullOrEmpty(name) ? $"账号 {cfg.Accounts.Count + 1}" : name;
            cfg.Accounts.Add(account);
        }
        else if (!string.IsNullOrEmpty(name))
        {
            account.Name = name;
        }
        account.Token = token;
        account.TokenUpdatedAt = DateTime.Now;
        if (!string.IsNullOrEmpty(imported.Session))
        {
            account.Session = imported.Session;
            account.SessionUpdatedAt = DateTime.Now;
        }
        if (!string.IsNullOrEmpty(uid)) account.AccountUid = uid;
        account.Enabled = true;

        suppliedDevice = suppliedDevice?.Trim();
        if (!string.IsNullOrEmpty(suppliedDevice) && suppliedDevice.Length == 16 && suppliedDevice.All(char.IsDigit))
            account.DeviceId = suppliedDevice;
        AccountHelpers.EnsureDeviceId(account);
        if (string.IsNullOrEmpty(cfg.ActiveAccountId)) cfg.ActiveAccountId = account.Id;

        // 用 Token 调一次只读 status：确认凭证真正可用，避免把一段过期会话存进去还以为成功。
        var checkApi = new TraeApiClient(AccountHelpers.ResolveProxy(account));
        var status = await checkApi.GetStatusAsync(account.Token, account.DeviceId);
        if (status == null || status.code != 0)
        {
            var why = string.IsNullOrEmpty(checkApi.LastError) ? $"code={status?.code ?? -1}" : checkApi.LastError;
            Console.Error.WriteLine("导入失败：凭证校验未通过（" + why + "）。未保存。");
            return 1;
        }

        cfg.Save();
        var reloaded = AppConfig.Load();
        var saved = reloaded.Accounts.FirstOrDefault(a => a.Id == account.Id);
        if (saved == null || saved.Token != token)
        {
            Console.Error.WriteLine("导入失败：配置未能成功写入 " + DataPaths.ConfigPath);
            return 1;
        }

        var expiry = TokenUtils.TryGetExpiry(token);
        Console.WriteLine($"导入成功：{saved.Name ?? saved.Id}（{(isNew ? "新账号" : "更新已有账号")}，共 {reloaded.Accounts.Count} 个账号）");
        if (expiry.HasValue) Console.WriteLine($"Token 到期时间（本地时区）：{expiry:yyyy-MM-dd HH:mm:ss}");
        Console.WriteLine($"下一次自动签到：{reloaded.AutoCheckinTime}（{TimeZoneInfo.Local.Id}）");
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == name && i + 1 < args.Length) return args[i + 1];
            if (args[i].StartsWith(name + "=", StringComparison.Ordinal)) return args[i][(name.Length + 1)..];
        }
        return null;
    }

    private static int HealthCheck()
    {
        try
        {
            var root = DataPaths.Root;
            Directory.CreateDirectory(root);
            var probe = Path.Combine(root, $".healthcheck-{Environment.ProcessId}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            var cfg = AppConfig.Load();
            Console.WriteLine($"healthy: data={root} accounts={cfg.Accounts.Count}");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("unhealthy: " + ex.Message);
            return 1;
        }
    }
}
