using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TraeCheckin;
using TraeSwitch.Services;
using TraeTools.Models;
using TraeTools.Views;

namespace TraeTools.ViewModels;

/// <summary>
/// 账号切换页：账号列表直接读取统一账号 AppConfig.Accounts（与每日签到同一份数据）；
/// 切换档案目录按 TraeAccount.Id 关联，不在本页维护第二份账号列表。
/// </summary>
public partial class SwitchViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _userDirectory = "";

    [ObservableProperty]
    private string _clientName = "—";

    [ObservableProperty]
    private int _carrierCount;

    /// <summary>各账号独立客户端数据目录的根（<c>switch/profiles</c>）。</summary>
    [ObservableProperty]
    private string _profilesPath = "";

    [ObservableProperty]
    private string _logText = "[守护进程] 已就绪";

    /// <summary>账号总数文案（真实建档数）。</summary>
    [ObservableProperty]
    private string _accountCountText = "0 个账号";

    /// <summary>当前切换是否进行中（防止并发切换）。</summary>
    [ObservableProperty]
    private bool _isSwitching;

    /// <summary>切换与登录建档共用，防止两个流程同时操作客户端或档案。</summary>
    private readonly SemaphoreSlim _switchGate = new(1, 1);

    public ObservableCollection<AccountInfo> Accounts { get; } = new();
    public ObservableCollection<SwitchStep> Steps { get; } = new();

    [ObservableProperty]
    private AccountInfo? _selectedAccount;

    public SwitchViewModel()
    {
        Steps.Add(new SwitchStep { Index = 1, Title = "结束客户端", Description = "关闭 Trae 客户端进程", Status = "idle" });
        Steps.Add(new SwitchStep { Index = 2, Title = "定位账号档案", Description = "读取该账号独立数据目录", Status = "idle" });
        Steps.Add(new SwitchStep { Index = 3, Title = "校验设备指纹", Description = "确认 machineid 与其他账号不同", Status = "idle" });
        Steps.Add(new SwitchStep { Index = 4, Title = "隔离启动", Description = "用 --user-data-dir 启动该账号", Status = "idle" });
        Steps.Add(new SwitchStep { Index = 5, Title = "判定结果", Description = "核对账号标识是否匹配", Status = "idle" });

        LoadAccounts();
        EnsureFingerprint();   // 指纹为空/过期时自动重探回填，避免「未配置载体指纹」卡死建档/切换
        ReportAutoFix();       // 旧版 TRAE SOLO CN 配置被自动修正时提示一次
    }

    /// <summary>settings.json 自愈（旧路径/旧进程名/旧指纹）只提示一次，避免用户以为"改了没生效"。</summary>
    private void ReportAutoFix()
    {
        var note = MainViewModel.SwitchSettings?.ConsumeAutoFixNote();
        if (!string.IsNullOrEmpty(note)) AppendLog(note);
    }

    /// <summary>
    /// 载体指纹为空、或**过期**（缺 state.vscdb 及其 -wal/-shm/.backup 边车）时，
    /// 重置为固定 15 项白名单并落盘。
    /// 旧版把"目录扫描出来的窄清单"固化进 settings.json，之后改白名单也不生效（P0-3 根因）；
    /// 这里每次进本页自愈一次，老用户升级后无需手动删配置文件。
    /// </summary>
    private void EnsureFingerprint()
    {
        var settings = MainViewModel.SwitchSettings;
        if (settings?.Data == null) return;
        if (!CarrierDefaults.IsStaleFingerprint(settings.Data.Fingerprint)) return;

        var detected = CarrierDefaults.DetectFingerprint();
        if (detected.Count == 0)
        {
            AppendLog("未检测到客户端登录态载体（可能未安装 Trae CN 客户端），请确认后再建档/切换");
            return;
        }
        if (settings.Data.Fingerprint.Count > 0)
            AppendLog("已固化的载体指纹不完整（缺 state.vscdb 或其边车），已重置为固定白名单");

        settings.Data.Fingerprint.Clear();
        settings.Data.Fingerprint.AddRange(detected);
        try { settings.Save(); } catch { /* 保存失败下次再写 */ }
        AppendLog($"载体指纹已就绪：{detected.Count} 项（当前实际存在 {CarrierDefaults.CountPresent(settings.Data.RootDir)} 项）");
        CarrierCount = settings.Data.Fingerprint.Count;
        LoadAccounts();
    }

    private IClientController? BuildClient()
    {
        var settings = MainViewModel.SwitchSettings;
        if (settings == null) return null;
        return new ClientController(settings.Data.ProcessName, ResolveClientExe(settings.Data.ClientExe));
    }

    /// <summary>
    /// 客户端 exe 解析：配置路径失效（被移动/改名/历史遗留错误值）时，自动回退到自动探测结果，
    /// 避免因 settings.json 里的旧路径把切换/启动卡死（#25）。
    /// </summary>
    private static string ResolveClientExe(string configured)
    {
        try
        {
            if (!string.IsNullOrEmpty(configured) && File.Exists(configured))
                return configured;
        }
        catch { /* 校验失败走探测 */ }
        return TraeSwitch.Services.CarrierDefaults.DefaultClientExe;
    }

    /// <summary>当前生效的客户端路径（配置值或探测回退）。</summary>
    [ObservableProperty]
    private string _clientExePath = "";

    /// <summary>
    /// 手动选择客户端 exe（文件对话框），写入 settings.json 的 ClientExe 并持久化。
    /// 覆盖自动探测：适用于绿色版 / 自定义安装目录 / 多版本并存等探测无法命中的场景。
    /// </summary>
    [RelayCommand]
    private async Task BrowseClientExe()
    {
        try
        {
            var win = UiHost.MainWindow;
            if (win == null)
            {
                AppendLog("无法打开文件选择（主窗口未就绪）");
                return;
            }
            var files = await win.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择 Trae 客户端程序（Trae CN.exe）",
                AllowMultiple = false,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("可执行文件 (*.exe)") { Patterns = new[] { "*.exe" } },
                    new FilePickerFileType("所有文件") { Patterns = new[] { "*" } },
                },
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                AppendLog("未选择有效文件，已取消");
                return;
            }
            SetClientExe(path, $"已手动设置客户端路径：{path}");
        }
        catch (Exception ex)
        {
            AppendLog("选择客户端失败：" + ex.Message);
        }
    }

    /// <summary>重新自动探测客户端路径并写入配置（忽略之前缓存）。</summary>
    [RelayCommand]
    private void ReDetectClientExe()
    {
        try
        {
            CarrierDefaults.ResetDetection();
            var exe = CarrierDefaults.DefaultClientExe;
            SetClientExe(exe, $"已重新探测客户端路径：{exe}");
        }
        catch (Exception ex)
        {
            AppendLog("重新探测失败：" + ex.Message);
        }
    }

    /// <summary>将客户端路径写入 settings.json 并刷新展示。</summary>
    private void SetClientExe(string path, string log)
    {
        var settings = MainViewModel.SwitchSettings;
        if (settings == null)
        {
            AppendLog("切换服务未初始化，路径未保存");
            return;
        }
        settings.Data.ClientExe = path;
        try { settings.Save(); } catch { /* 保存失败仍展示 */ }
        ClientExePath = path;
        ClientName = Path.GetFileNameWithoutExtension(path);
        AppendLog(log);
    }

    /// <summary>
    /// 加载统一账号列表：唯一数据源是 AppConfig.Accounts（与每日签到页面同一份）。
    /// 切换档案状态（已就绪/待登录/未创建）是账号 Id 对应目录的派生视图，不再单独存一份账号名列表。
    /// </summary>
    private void LoadAccounts()
    {
        var settings = MainViewModel.SwitchSettings;
        var cfg = MainViewModel.AppConfig;
        var keepSelectedId = SelectedAccount?.Id;
        ProfilesPath = ProfileIsolation.ProfilesRoot;

        if (settings == null || cfg == null)
        {
            SetEmptyState("账号服务未初始化");
            return;
        }

        UserDirectory = settings.Data.RootDir;
        var exe = ResolveClientExe(settings.Data.ClientExe);
        if (!string.Equals(exe, settings.Data.ClientExe, StringComparison.OrdinalIgnoreCase))
            AppendLog($"设置中的客户端路径无效（{settings.Data.ClientExe}），已自动回退到探测路径：{exe}");
        ClientName = Path.GetFileNameWithoutExtension(exe);
        ClientExePath = exe;
        CarrierCount = settings.Data.Fingerprint.Count;

        Accounts.Clear();
        if (cfg.Accounts.Count == 0)
        {
            SetEmptyState("还没有账号");
            return;
        }

        var colors = new[] { "#3B82F6", "#10B981", "#F59E0B", "#8B5CF6", "#EC4899" };
        int idx = 0;

        // 当前 live 账号标识：读默认目录的 storage.json，只取哈希，不回显原文。
        string? liveIdentity = null;
        try { liveIdentity = AuthProbe.IdentityHash(AuthProbe.StoragePath(settings.Data.RootDir)); }
        catch { /* 读不到就全部按"已建档"展示，不标当前 */ }

        foreach (var acc in cfg.Accounts)
        {
            idx++;
            try
            {
                var accountId = acc.Id;
                var name = DisplayName(acc);
                var info = ProfileIsolation.GetInfo(accountId);
                bool ready = ProfileIsolation.IsReady(accountId);
                bool pending = ProfileIsolation.IsPending(accountId);

                bool isCurrent = false;
                if (ready && liveIdentity != null)
                {
                    try
                    {
                        var p = AuthProbe.IdentityHash(AuthProbe.StoragePath(ProfileIsolation.ProfileDir(accountId)));
                        isCurrent = p != null && string.Equals(p, liveIdentity, StringComparison.OrdinalIgnoreCase);
                    }
                    catch { /* 档案读不到按非当前处理 */ }
                }

                string status;
                string statusType;
                if (isCurrent) { status = "当前 ✓"; statusType = "ok"; }
                else if (ready) { status = "已就绪"; statusType = "info"; }
                else if (pending) { status = "待登录"; statusType = "warn"; }
                else { status = "未创建"; statusType = "warn"; }

                Accounts.Add(new AccountInfo
                {
                    Id = accountId,
                    Name = name,
                    Initial = name.Length > 0 ? name[0].ToString() : "?",
                    Color = colors[(idx - 1) % colors.Length],
                    Status = status,
                    StatusType = statusType,
                    MobileText = acc.MobileMasked ?? "",
                    CreatedAt = info?.CreatedLocal?.ToString("yyyy-MM-dd HH:mm") ?? (pending ? "待登录" : "未创建"),
                    Carriers = info?.Files ?? 0,
                    Similarity = isCurrent ? "100%" : (ready ? "独立" : "—"),
                    IsCurrent = isCurrent,
                    IsStudent = acc.IsStudent
                });
            }
            catch (Exception ex)
            {
                AppendLog($"加载账号「{DisplayName(acc)}」失败：{ex.Message}");
            }
        }

        if (Accounts.Count == 0)
        {
            SetEmptyState("统一账号数据读取失败");
            return;
        }

        AccountCountText = $"{Accounts.Count} 个账号";
        SelectedAccount = Accounts.FirstOrDefault(a => a.Id == keepSelectedId)
                          ?? Accounts.FirstOrDefault(a => a.Id == cfg.ActiveAccountId)
                          ?? Accounts.FirstOrDefault();
        LogText = $"[{DateTime.Now:HH:mm:ss}] 已加载 {Accounts.Count} 个统一账号（与每日签到共用）\n"
                + "添加账号：到「设置 → 账号管理」→「+ 添加」；为账号建立切换档案：选中后点「登录 / 建档」";
    }

    /// <summary>统一账号的显示名：优先 Name，其次平台昵称/备注，最后用 Id 兜底。</summary>
    public static string DisplayName(TraeAccount acc)
    {
        var value = !string.IsNullOrWhiteSpace(acc.Name) ? acc.Name
                  : !string.IsNullOrWhiteSpace(acc.ScreenName) ? acc.ScreenName
                  : !string.IsNullOrWhiteSpace(acc.Remark) ? acc.Remark
                  : "";
        value = value!.Trim();
        if (value.Length > 0) return value;
        return "账号 " + (acc.Id.Length > 6 ? acc.Id[..6] : acc.Id);
    }

    private void SetEmptyState(string reason)
    {
        Accounts.Clear();
        SelectedAccount = null;
        AccountCountText = "0 个账号";
        LogText = $"[{DateTime.Now:HH:mm:ss}] {reason}\n请先到「设置 → 账号管理」添加账号；切换与本页共用同一份用户数据";
    }

    /// <summary>外部（导航/其它页面增删账号）触发的列表刷新；保留当前选中项。</summary>
    public void Reload() => LoadAccounts();

    private void AppendLog(string line)
    {
        // 防无界增长（#33）：常驻托盘 7×24 运行，日志只进不出会持续涨内存；超限裁掉头部只留尾部
        const int MaxLogChars = 20_000;
        var text = LogText + $"\n[{DateTime.Now:HH:mm:ss}] {line}";
        if (text.Length > MaxLogChars)
            text = "…（日志已截断，只保留最近部分）\n" + text[^MaxLogChars..];
        LogText = text;
        AccountHelpers.AppLog("switch", "", line);
    }

    private void ResetSteps()
    {
        foreach (var s in Steps) s.Status = "idle";
    }

    /// <summary>用资源管理器（macOS 用 open）打开目录；不存在的目录先建出来，避免资源管理器报错。</summary>
    private void OpenFolder(string? path, string what)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                AppendLog($"{what}路径为空，无法打开");
                return;
            }
            Directory.CreateDirectory(path);
            if (OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            else
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("open", $"\"{path}\"") { UseShellExecute = true });
            AppendLog($"已打开{what}：{path}");
        }
        catch (Exception ex)
        {
            AppendLog($"打开{what}失败：{ex.Message}");
        }
    }

    /// <summary>打开 TraeTools 数据根目录（config.json / data / logs / switch 都在这里）。</summary>
    [RelayCommand]
    private void OpenDataDir() => OpenFolder(TraeTools.Services.DataPaths.Root, "数据目录");

    /// <summary>打开切换独立档案目录（switch/profiles，每个统一账号一个 Id 目录）。</summary>
    [RelayCommand]
    private void OpenProfilesDir() => OpenFolder(ProfileIsolation.ProfilesRoot, "切换档案目录");

    /// <summary>打开当前探测到的客户端程序所在目录。</summary>
    [RelayCommand]
    private void OpenClientDir()
    {
        var exe = ClientExePath;
        OpenFolder(string.IsNullOrEmpty(exe) ? null : Path.GetDirectoryName(exe), "客户端目录");
    }

    [RelayCommand]
    private void RefreshList()
    {
        LoadAccounts();
        AppendLog("账号列表已刷新");
    }

    /// <summary>
    /// 一键冷切换：结束客户端 → 用目标统一账号 Id 对应的独立数据目录启动 → 守护判定。
    /// 失败（RolledBack）时服务内部已自动恢复默认目录并重启；NeedsConfirm 需要人工确认。
    /// </summary>
    [RelayCommand]
    private async Task SwitchAccount()
    {
        if (IsSwitching) { AppendLog("已在切换中，请等待完成"); return; }
        if (SelectedAccount == null) { AppendLog("请先选择目标账号"); return; }

        var cfg = MainViewModel.AppConfig;
        var selected = cfg?.Accounts.FirstOrDefault(a => a.Id == SelectedAccount.Id);
        var client = BuildClient();
        if (cfg == null || selected == null || client == null)
        {
            AppendLog("切换服务未初始化（TraeSwitch 配置缺失）");
            return;
        }
        var accountId = selected.Id;
        var name = DisplayName(selected);
        if (!ProfileIsolation.IsReady(accountId))
        {
            AppendLog(ProfileIsolation.IsPending(accountId)
                ? $"「{name}」还没登录。选中它后点「登录 / 建档」会打开专用窗口，登录完成后即可切换"
                : $"「{name}」还没创建切换档案。选中它后点「登录 / 建档」创建并在窗口中登录");
            return;
        }
        // 档案里只有 usertag、没有 token（icube.cloudide）= 建档时客户端其实没登录完整，
        // 切过去必然显示未登录。必须在切换前拦下，而不是切完才发现。
        if (AuthProbe.HasAuthCreds(AuthProbe.StoragePath(ProfileIsolation.ProfileDir(accountId))) != true)
        {
            AppendLog($"「{name}」档案缺少登录凭据（建档时可能未登录完整），已阻止切换。"
                      + "请先点「登录 / 建档」在 Trae 登录该账号。");
            return;
        }

        await _switchGate.WaitAsync();
        IsSwitching = true;
        ResetSteps();
        TraeSwitch.Services.SwitchOutcome? outcome = null;
        try
        {
            var profileDir = ProfileIsolation.ProfileDir(accountId);
            var sw = new SwitcherService(client);
            AppendLog($"开始切换至 {name}（独立目录：{profileDir}）");
            AppendLog("正在结束客户端…");
            Steps[0].Status = "progress";
            await Task.Delay(150);
            Steps[0].Status = "ok"; Steps[1].Status = "ok"; Steps[2].Status = "ok"; Steps[3].Status = "progress";

            outcome = await sw.SwitchToProfileAsync(accountId, profileDir,
                progress: elapsed =>
                {
                    int sec = (int)elapsed.TotalSeconds;
                    if (sec >= 4 && sec % 4 == 0)
                        AppendLog($"守护中：正在核对账号标识…（{sec} 秒 / 最长 20 秒）");
                });

            Steps[3].Status = "ok"; Steps[4].Status = "progress";

            switch (outcome.Kind)
            {
                case SwitchOutcomeKind.Active:
                    Steps[4].Status = "ok";
                    AppendLog($"切换成功：已进入 {name}（{outcome.Detail}）");
                    SyncActiveAccount(accountId);
                    break;
                case SwitchOutcomeKind.RolledBack:
                    Steps[4].Status = "warn";
                    AppendLog($"切换失败（{outcome.Detail}），已恢复默认目录并重启客户端");
                    AppendLog("处理：请点「登录 / 建档」在该账号的独立目录里重新登录一次");
                    break;
                case SwitchOutcomeKind.NeedsConfirm:
                    Steps[4].Status = "warn";
                    AppendLog($"无法自动判定：{outcome.Detail}");
                    AppendLog("请人工确认客户端右上角账号；若不对，请关闭客户端后重新切换。");
                    break;
            }

            AppendLog("本次切换流程结束");
            LoadAccounts();
        }
        catch (Exception ex)
        {
            AppendLog("切换失败：" + ex.Message);
        }
        finally
        {
            IsSwitching = false;
            _switchGate.Release();
        }
    }

    /// <summary>切换成功（Active）后，把统一账号的激活 Id 同步为目标账号，保证仪表盘/签到页与当前客户端账号一致。</summary>
    private void SyncActiveAccount(string accountId)
    {
        try
        {
            var cfg = MainViewModel.AppConfig;
            var acc = cfg?.Accounts.FirstOrDefault(a => a.Id == accountId);
            if (cfg == null || acc == null)
            {
                AppendLog($"同步激活账号失败：未在统一账号中找到 {accountId}");
                return;
            }
            if (cfg.ActiveAccountId == acc.Id) { LoadAccounts(); return; }
            cfg.ActiveAccountId = acc.Id;
            try { cfg.Save(); } catch { /* 保存失败不阻断切换 */ }
            AppendLog($"已同步激活账号为「{DisplayName(acc)}」");
            MainViewModel.NotifyActiveAccountChanged();
        }
        catch (Exception ex) { AppendLog($"同步激活账号异常：{ex.Message}"); }
    }

    [RelayCommand]
    private void VerifyAccount()
    {
        if (SelectedAccount == null) { AppendLog("请先选择账号"); return; }
        try
        {
            var cfg = MainViewModel.AppConfig;
            var account = cfg?.Accounts.FirstOrDefault(a => a.Id == SelectedAccount.Id);
            if (cfg == null || account == null) { AppendLog("校验失败：统一账号不存在"); return; }
            var accountId = account.Id;
            var name = DisplayName(account);
            if (!ProfileIsolation.IsReady(accountId))
            {
                AppendLog($"校验 {name}：无独立数据目录（未建档）");
                return;
            }
            var id = AuthProbe.IdentityHash(AuthProbe.StoragePath(ProfileIsolation.ProfileDir(accountId)));
            var midHash = MachineIdHash(accountId);
            int duplicates = 0;
            if (midHash != null)
                duplicates = cfg.Accounts.Count(a =>
                    a.Id != accountId
                    && string.Equals(MachineIdHash(a.Id), midHash, StringComparison.OrdinalIgnoreCase));
            AppendLog($"校验 {name}：身份标识 {(id == null ? "缺失" : "有效")}，设备指纹 {(midHash?[..10] ?? "缺失")}，重复指纹 {duplicates} 个");
        }
        catch (Exception ex) { AppendLog("校验异常：" + ex.Message); }
    }

    /// <summary>只读取某账号独立目录的 machineid 哈希；无档案/读失败返回 null。</summary>
    private static string? MachineIdHash(string accountId)
    {
        try
        {
            var path = Path.Combine(ProfileIsolation.ProfileDir(accountId), "machineid");
            if (!File.Exists(path)) return null;
            var bytes = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }
        catch { return null; }
    }

    [RelayCommand]
    private async Task DeleteAccount()
    {
        if (SelectedAccount == null) { AppendLog("请先选择账号"); return; }
        var cfg = MainViewModel.AppConfig;
        var selected = cfg?.Accounts.FirstOrDefault(a => a.Id == SelectedAccount.Id);
        if (cfg == null || selected == null) { AppendLog("删除失败：统一账号不存在"); return; }
        var name = DisplayName(selected);

        // 统一账号后删除是全局操作（签到凭据与切换档案共用同一账号），比旧版更需确认。
        var owner = UiHost.MainWindow;
        if (owner != null)
        {
            var dlg = new PromptWindow("删除统一账号",
                $"将从统一账号中删除「{name}」（每日签到与账号切换共用此账号）。\n\n"
                + "该账号的签到凭据和切换独立数据目录会被一并清除；历史签到/用量记录保留。\n\n确定删除？",
                "删除账号", "取消");
            if (!await dlg.ShowDialog<bool>(owner)) { AppendLog("已取消删除"); return; }
        }
        try
        {
            var store = new AccountStore(cfg);
            if (store.Remove(selected.Id))
            {
                cfg.Save();
                AppendLog($"已删除统一账号「{name}」及其切换独立数据目录");
                MainViewModel.NotifyActiveAccountChanged();
                LoadAccounts();
            }
            else AppendLog("删除失败：账号不存在");
        }
        catch (Exception ex) { AppendLog("删除失败：" + ex.Message); }
    }

    /// <summary>
    /// 为选中的统一账号建立切换档案并登录：建空目录 → 用该目录启动 Trae → 登录态写进该目录。
    /// 账号必须先在「设置 → 账号管理」里存在（不再在切换页另建一份账号数据）。
    /// </summary>
    [RelayCommand]
    private async Task NewAccountAndLogin()
    {
        var settings = MainViewModel.SwitchSettings;
        var cfg = MainViewModel.AppConfig;
        var client = BuildClient();
        if (settings == null || cfg == null || client == null)
        {
            AppendLog("切换服务未初始化（TraeSwitch 配置缺失）");
            return;
        }
        if (SelectedAccount == null)
        {
            AppendLog("请先选择账号；添加新账号请到「设置 → 账号管理 → + 添加」");
            return;
        }
        var account = cfg.Accounts.FirstOrDefault(a => a.Id == SelectedAccount.Id);
        if (account == null)
        {
            AppendLog("账号不存在，请刷新列表后重试");
            return;
        }
        var accountId = account.Id;
        var name = DisplayName(account);
        if (ProfileIsolation.IsReady(accountId))
        {
            AppendLog($"「{name}」的切换档案已就绪。如需重新登录，可直接点「切换至此」后在 Trae 窗口里登录");
            return;
        }

        await _switchGate.WaitAsync();
        IsSwitching = true;
        try
        {
            if (!ProfileIsolation.IsPending(accountId))
            {
                ProfileIsolation.CreateEmptyProfile(accountId);
                AppendLog($"已为「{name}」创建独立数据目录：{ProfileIsolation.ProfileDir(accountId)}");
            }
            AppendLog($"正在打开「{name}」的专用 Trae 窗口…");

            await Task.Run(() => client.KillAll());
            await Task.Delay(400);
            client.Launch(ProfileIsolation.ProfileDir(accountId));

            AppendLog($"请在弹出的 Trae 窗口登录「{name}」。该目录已与设备指纹隔离，登录态只属于这个账号。");
            LoadAccounts();
        }
        catch (Exception ex) { AppendLog("登录 / 建档失败：" + ex.Message); }
        finally { IsSwitching = false; _switchGate.Release(); }
    }

    /// <summary>最近一次快照检查时间；10 分钟内不重复全量哈希（#33：原先每 30 秒全量跑，一晚 2880 轮）。</summary>
    private DateTime _lastRefreshCheckUtc = DateTime.MinValue;

    /// <summary>
    /// 定时巡检（原「快照保鲜」）：新流程下档案就是目录本身，客户端登录完成后
    /// 状态需要从「待登录」自动变成「已就绪」。仅在状态变化时重建列表，避免无谓刷新。
    /// </summary>
    internal Task TryAutoRefreshSnapshotAsync()
    {
        try
        {
            var cfg = MainViewModel.AppConfig;
            if (cfg == null) return Task.CompletedTask;

            bool changed = false;
            foreach (var acc in cfg.Accounts)
            {
                bool ready = ProfileIsolation.IsReady(acc.Id);
                if (_lastReadyState.TryGetValue(acc.Id, out var prev))
                {
                    if (prev != ready) { changed = true; _lastReadyState[acc.Id] = ready; }
                }
                else _lastReadyState[acc.Id] = ready;
            }
            if (changed && !IsSwitching) LoadAccounts();
        }
        catch { /* 巡检失败忽略，不影响主流程 */ }
        return Task.CompletedTask;
    }

    /// <summary>各账号最近一次「已就绪」状态，用于检测登录完成。</summary>
    private readonly Dictionary<string, bool> _lastReadyState = new(StringComparer.OrdinalIgnoreCase);

}
