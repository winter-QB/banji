using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Ai;
using ClassPilot.Core.Duty;
using ClassPilot.Core.Audio;
using ClassPilot.Core.Backup;
using ClassPilot.Core.Grouping;
using ClassPilot.Core.Growth;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Notices;
using ClassPilot.Core.Picker;
using ClassPilot.Core.Rosters;
using ClassPilot.Core.Schedule;
using ClassPilot.Core.Settings;
using ClassPilot.Core.Timers;
using ClassPilot.Core.Timetable;
using ClassPilot.Core.Tray;
using ClassPilot.Core.Updates;
using ClassPilot.Core.Remote;
using ClassPilot.Core.WeekParityEngine;
using ClassPilot.Views;

namespace ClassPilot.Core.Boot;

/// <summary>
/// 应用服务容器 + 窗口注册表。所有窗口/服务通过 AppServices.Current 取用。
/// 本文件由 Lead 维护；队友通过接口调用服务，不要直接 new 服务。
/// </summary>
public sealed class AppServices
{
    private static AppServices? _current;
    public static AppServices Current => _current ?? throw new InvalidOperationException("AppServices 尚未初始化");
    public static bool IsInitialized => _current is not null;

    /// <summary>
    /// 恢复备份成功、但新进程尚未接管时置位：此后禁止任何退出/重启路径把旧内存数据写回磁盘，
    /// 否则会覆盖刚恢复的 settings/rosters/timetable 等文件。
    /// </summary>
    public static bool RestorePending { get; private set; }

    public static void MarkRestorePending() => RestorePending = true;

    public ISettingsService Settings { get; }
    public IRosterService Rosters { get; }
    public IPickService Picker { get; }
    public ITimetableService Timetable { get; }
    public IScheduleService Schedule { get; }
    public IClassClock Clock { get; }
    public ITimerService Timers { get; }
    public IAudioService Audio { get; }
    public INotificationService Notices { get; }
    // 第二轮新增
    public IGroupingService Grouping { get; }
    public IPetGrowthService Growth { get; }
    public IBackupService Backup { get; }
    // v1.2.0：端侧生成式 AI
    public IAiService Ai { get; }
    // v1.4.0：单双周 / 值周·值日
    public IWeekParityService WeekParity { get; }
    public IDutyService Duty { get; }

    public PetWindow? PetWindow { get; private set; }

    /// <summary>v1.7.0：托盘图标（屏幕比例变化后把窗口拉回屏幕的入口）。</summary>
    public TrayService? TrayIcon { get; private set; }

    /// <summary>v1.6.0 班级私有版：每天 12:50 全屏强提醒（默认关闭）。</summary>
    public NapReminderService? NapReminder { get; private set; }

    /// <summary>v1.8.0：手机遥控（校园局域网，默认关闭）。</summary>
    public RemoteControlService? RemoteControl { get; private set; }

    /// <summary>v1.8.0：自动更新检查（强制开启，不可关闭）。</summary>
    public AutoUpdateService? AutoUpdate { get; private set; }

    private readonly List<Window> _windows = new();
    private readonly Dictionary<Window, DateTime> _shownAt = new();
    private readonly Queue<RemoteMessage> _remoteAlertQueue = new();
    private bool _remoteAlertShowing;

    private AppServices(
        ISettingsService settings,
        IRosterService rosters,
        IPickService picker,
        ITimetableService timetable,
        IScheduleService schedule,
        IClassClock clock,
        ITimerService timers,
        IAudioService audio,
        INotificationService notices,
        IGroupingService grouping,
        IPetGrowthService growth,
        IBackupService backup,
        IAiService ai,
        IWeekParityService weekParity,
        IDutyService duty)
    {
        Settings = settings;
        Rosters = rosters;
        Picker = picker;
        Timetable = timetable;
        Schedule = schedule;
        Clock = clock;
        Timers = timers;
        Audio = audio;
        Notices = notices;
        Grouping = grouping;
        Growth = growth;
        Backup = backup;
        Ai = ai;
        WeekParity = weekParity;
        Duty = duty;
        Wire();
    }

    public static AppServices Create()
    {
        if (_current is not null) return _current;
        var settings = new SettingsService();
        var weekParity = new WeekParityService(settings);
        var timetable = new TimetableService();
        var schedule = new ScheduleService(timetable, settings, weekParity);
        var clock = new ClassClock(schedule);
        var rosters = new RosterService();
        var duty = new DutyService(settings, rosters);
        var picker = new PickService(rosters, settings);
        var timers = new TimerService();
        var audio = new AudioService();
        var notices = new NotificationService();
        var grouping = new GroupingService(rosters);
        var growth = new PetGrowthService();
        var backup = new BackupService();
        var ai = new AiService(settings);
        _current = new AppServices(settings, rosters, picker, timetable, schedule, clock, timers, audio, notices, grouping, growth, backup, ai, weekParity, duty);
        return _current;
    }

    private void Wire()
    {
        // 计时器归零 -> 全屏模糊超时提醒
        Timers.Expired += (_, _) =>
        {
            try { Notices.ShowTimerTimeout(); }
            catch (Exception ex) { Log.Error("计时器超时提醒失败", ex); }
        };

        // 上下课/放学/大课间边界
        Clock.Transition += OnClassTransition;

        // 课表/设置变化 -> 时钟立即重算
        Timetable.Changed += (_, _) => Clock.Refresh();
        Settings.Changed += (_, _) => Clock.Refresh();

        // 花名册变化 -> 若当前激活花名册已被删除，回退到第一份
        Rosters.Changed += (_, _) =>
        {
            try
            {
                if (Rosters.Rosters.Count > 0 && Rosters.Active is null)
                    Rosters.SetActive(Rosters.Rosters[0].Id);
            }
            catch (Exception ex) { Log.Error("花名册回退失败", ex); }
        };

        // 养成统计：抽签计数
        Picker.Picked += (_, _) =>
        {
            try { if (Settings.Current.EnableGrowth) Growth.RecordPick(); }
            catch (Exception ex) { Log.Error("养成统计记录抽签失败", ex); }
        };
    }

    private void OnClassTransition(object? sender, ClassTransitionEventArgs e)
    {
        try
        {
            switch (e.Kind)
            {
                case ClassTransitionKind.ClassStarted:
                    if (Settings.Current.ResetPickSessionOnClassStart)
                        Picker.ResetSession();
                    if (Settings.Current.ShowClassStartNotice)
                    {
                        Notices.ShowClassStart(e);
                        if (Settings.Current.EnableGrowth) Growth.RecordNotice();
                    }
                    break;
                case ClassTransitionKind.ClassEnded:
                    if (Settings.Current.ShowClassEndNotice)
                    {
                        Notices.ShowClassEnd(e);
                        if (Settings.Current.EnableGrowth) Growth.RecordNotice();
                    }
                    break;
                case ClassTransitionKind.SchoolEnded:
                    // 放学暂不弹全屏提示（文档只要求课堂上下课提示）
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("处理上下课转换失败", ex);
        }
    }

    // =========================================================================
    // 生命周期
    // =========================================================================

    public void Start()
    {
        try
        {
            if (Settings.Current.EnableGrowth) Growth.RecordSessionStart();
        }
        catch (Exception ex) { Log.Error("养成统计记录启动失败", ex); }

        PetWindow = new PetWindow();
        Register(PetWindow);
        PetWindow.Show();
        try
        {
            TrayIcon = new TrayService();
        }
        catch (Exception ex)
        {
            Log.Error("创建托盘图标失败", ex);
        }
        Clock.Start();
        try
        {
            NapReminder = new NapReminderService();
            NapReminder.Start();
        }
        catch (Exception ex) { Log.Error("启动午间强提醒服务失败", ex); }
        try
        {
            RemoteControl = new RemoteControlService();
            RemoteControl.Messages.SetHistoryLimit(Settings.Current.RemoteMessageHistoryLimit);
            RemoteControl.Messages.MessageAdded += (_, m) =>
            {
                if (!string.Equals(m.Direction, "in", StringComparison.Ordinal)) return;
                try
                {
                    RunOnUi(() =>
                    {
                        _remoteAlertQueue.Enqueue(m);
                        ShowNextRemoteAlert();
                    });
                }
                catch { /* ignore */ }
            };
            if (Settings.Current.RemoteControlEnabled)
            {
                RemoteControl.Start(Settings.Current.RemoteControlPort);
                if (Settings.Current.RemoteRelayEnabled)
                {
                    var relay = Settings.Current;
                    if (RelayUrls.IsValidRoom(relay.RemoteRelayRoom)
                        && !string.IsNullOrWhiteSpace(relay.RemoteRelaySecret))
                    {
                        RemoteControl.StartRelay(
                            RelayUrls.RoomAgentUrl(relay.RemoteRelayUrl, relay.RemoteRelayRoom),
                            relay.RemoteRelaySecret,
                            "secret",
                            relay.RemoteRelayAgentKey);
                    }
                    else if (!string.IsNullOrWhiteSpace(relay.RemoteRelayToken))
                    {
                        RemoteControl.StartRelay(relay.RemoteRelayUrl, relay.RemoteRelayToken, "token", relay.RemoteRelayAgentKey);
                    }
                }
            }
        }
        catch (Exception ex) { Log.Error("启动手机遥控服务失败", ex); }
        try { Ai.TryAutoLoad(); }
        catch (Exception ex) { Log.Error("AI 自动加载失败", ex); }

        try
        {
            AutoUpdate = new AutoUpdateService();
            if (Environment.GetEnvironmentVariable("CLASSPILOT_NO_UPDATE_CHECK") != "1")
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(6));
                        var info = await AutoUpdate.CheckAsync();
                        if (info is null) return;
                        if (!AutoUpdateService.ShouldPrompt(info, Settings.Current, DateOnly.FromDateTime(DateTime.Now))) return;
                        Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { new UpdateWindow(info).ShowDialog(); }
                            catch (Exception ex) { Log.Error("显示更新窗口失败", ex); }
                        }));
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"自动更新检查失败：{ex.Message}");
                    }
                });
            }
        }
        catch (Exception ex) { Log.Error("初始化自动更新失败", ex); }

        Log.Info("ClassPilot已启动");
    }

    /// <summary>重启应用（恢复备份 / 应用需要重启的设置后使用）。</summary>
    public void RestartApplication()
    {
        try
        {
            Clock.Stop();
            if (!RestorePending)
            {
                Settings.Save();
                Rosters.Save();
                Timetable.Save();
            }
            // 先释放单实例互斥量：否则新进程可能在旧进程退出前抢跑，误判已有实例而把自己关掉。
            try { (Application.Current as ClassPilot.App)?.ReleaseSingleInstance(); } catch { /* ignore */ }
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("重启应用失败", ex);
        }
        Shutdown();
    }

    /// <summary>
    /// 重启应用。恢复备份后请用 <c>RestartApplication(saveBeforeRestart: false)</c>，
    /// 否则内存里的旧数据会在退出时覆盖刚恢复的备份文件。
    /// </summary>
    public void RestartApplication(bool saveBeforeRestart = true)
    {
        try
        {
            Clock.Stop();
            if (saveBeforeRestart && !RestorePending)
            {
                Settings.Save();
                Rosters.Save();
                Timetable.Save();
            }
            try { (Application.Current as ClassPilot.App)?.ReleaseSingleInstance(); } catch { /* ignore */ }
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe))
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("重启应用失败", ex);
        }
        Shutdown(saveBeforeRestart);
    }

    public void Shutdown(bool saveData = true)
    {
        try
        {
            TrayIcon?.Dispose();
            TrayIcon = null;
            NapReminder?.Dispose();
            NapReminder = null;
            RemoteControl?.Dispose();
            RemoteControl = null;
            AutoUpdate?.Dispose();
            AutoUpdate = null;
        }
        catch (Exception ex)
        {
            Log.Warn($"释放托盘图标失败：{ex.Message}");
        }

        try
        {
            Clock.Stop();
            if (saveData && !RestorePending)
            {
                Settings.Save();
                Rosters.Save();
                Timetable.Save();
            }
        }
        catch (Exception ex)
        {
            Log.Error("退出保存失败", ex);
        }

        foreach (var w in _windows.ToArray())
        {
            try { w.Close(); } catch { /* ignore */ }
        }
        _windows.Clear();
        // v1.15（S6）：保存与窗口关闭都完成后，再释放设置服务（停止防抖计时器，不再触发保存），放在关进程前最后一步。
        try { (Settings as SettingsService)?.Dispose(); }
        catch (Exception ex) { Log.Warn($"释放设置服务失败：{ex.Message}"); }
        Log.Info("ClassPilot已退出");
        Application.Current?.Shutdown();
    }

    // =========================================================================
    // 窗口管理
    // =========================================================================

    public T ShowWindow<T>(Func<T> factory) where T : Window
    {
        var existing = _windows.OfType<T>().FirstOrDefault(w => w.IsVisible);
        if (existing is not null)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return existing;
        }
        var window = factory();
        Register(window);
        window.Show();
        // 打开辅助窗口时聚焦一次（用户点击体验更好；宠物窗不经过这里）
        try { window.Activate(); } catch { /* ignore */ }
        return window;
    }

    private void Register(Window window)
    {
        _windows.Add(window);
        _shownAt[window] = DateTime.Now;
        window.Closed += (_, _) =>
        {
            _windows.Remove(window);
            _shownAt.Remove(window);
        };
    }

    public void CloseAuxiliaryWindows()
    {
        foreach (var w in _windows.Where(w => w is not ClassPilot.Views.PetWindow).ToArray())
        {
            try { w.Close(); } catch { /* ignore */ }
        }
    }

    // =========================================================================
    // 打开各窗口（UI 线程调用）
    // =========================================================================

    public SettingsWindow ShowSettings()
    {
        var w = ShowWindow(() => new SettingsWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public DashboardWindow ShowDashboard() => ShowWindow(() => new DashboardWindow());

    public RosterWindow ShowRosterManager() => ShowWindow(() => new RosterWindow());

    public TimetableWindow ShowTimetableEditor() => ShowWindow(() => new TimetableWindow());

    public PeriodSettingsWindow ShowPeriodSettings() => ShowWindow(() => new PeriodSettingsWindow());

    public RosterPickerFlyout ShowRosterPicker() => ShowWindow(() => new RosterPickerFlyout());

    public MenuFlyout ShowMenuFlyout() => ShowWindow(() => new MenuFlyout());

    // ---- 第二轮新增窗口 ----
    public GroupingWindow ShowGroupingWindow()
    {
        var w = ShowWindow(() => new GroupingWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public RingCalibrationWindow ShowRingCalibrationWindow()
    {
        var w = ShowWindow(() => new RingCalibrationWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    // ---- v1.2.0 端侧 AI 窗口 ----
    public ChatWindow ShowChatWindow()
    {
        var w = ShowWindow(() => new ChatWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public AiCommandWindow ShowAiCommandWindow()
    {
        var w = ShowWindow(() => new AiCommandWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public DutyWindow ShowDutyWindow() => ShowWindow(() => new DutyWindow());

    /// <summary>v1.10.0：座位表窗口。</summary>
    public SeatChartWindow ShowSeatChartWindow()
    {
        var w = ShowWindow(() => new SeatChartWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public BigPickWindow ShowBigPickWindow()
    {
        var w = ShowWindow(() => new BigPickWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public GroupScoreWindow ShowGroupScoreWindow()
    {
        var w = ShowWindow(() => new GroupScoreWindow());
        w.ShowInTaskbar = true;
        return w;
    }

    public EndOfDayWindow ShowEndOfDayWindow() => ShowWindow(() => new EndOfDayWindow());

    /// <summary>v1.8.0：手机遥控管理窗口。</summary>
    public RemoteControlWindow ShowRemoteControlWindow() => ShowWindow(() => new RemoteControlWindow());
    public RemoteMessagesWindow ShowRemoteMessagesWindow() => ShowWindow(() => new RemoteMessagesWindow());

    /// <summary>v1.13.0：收到学生/远端来信时按“传旨”规格全屏强提醒；多个提醒排队，不覆盖。</summary>
    private void ShowNextRemoteAlert()
    {
        if (_remoteAlertShowing || _remoteAlertQueue.Count == 0) return;
        _remoteAlertShowing = true;
        var msg = _remoteAlertQueue.Dequeue();
        try
        {
            Func<string?>? confirm = string.IsNullOrEmpty(msg.AttachmentId)
                ? null
                : () => SaveIncomingRemoteAttachment(msg);
            var window = new RemoteDecreeWindow(msg.Text, 15, msg.Sender, msg.AttachmentName, msg.AttachmentSize, confirm);
            window.Closed += (_, _) =>
            {
                _remoteAlertShowing = false;
                ShowNextRemoteAlert();
            };
            window.Show();
        }
        catch (Exception ex)
        {
            _remoteAlertShowing = false;
            Log.Warn("显示远端传旨提醒失败：" + ex.Message);
        }
    }

    private string? SaveIncomingRemoteAttachment(RemoteMessage msg)
    {
        var store = RemoteControl?.Messages;
        if (store is null) return null;
        var name = string.IsNullOrWhiteSpace(msg.AttachmentName) ? "attachment.bin" : Path.GetFileName(msg.AttachmentName);
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        if (name.Length == 0) name = "attachment.bin";
        var dlg = new SaveFileDialog
        {
            Title = "确认接收文件 - ClassPilot",
            FileName = name,
            Filter = "所有文件|*.*",
            OverwritePrompt = true
        };
        if (dlg.ShowDialog() != true) return null;
        try
        {
            if (!store.TryCopyAttachmentTo(msg.AttachmentId, dlg.FileName))
            {
                MessageBox.Show("接收失败：附件可能已被清理或不存在。", "确认接收文件", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            return dlg.FileName;
        }
        catch (Exception ex)
        {
            MessageBox.Show("接收失败：" + ex.Message, "确认接收文件", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    /// <summary>v1.9.5：自愿捐赠页（不主动弹窗）。</summary>
    public DonateWindow ShowDonateWindow() => ShowWindow(() => new DonateWindow());

    /// <summary>v1.7.0：临时修改当天时间表（提前放学 / 缩短课时）。</summary>
    public DayPeriodsWindow ShowDayPeriodsWindow() => ShowWindow(() => new DayPeriodsWindow());

    public AiModelDialog ShowAiModelManager()
    {
        var w = ShowWindow(() => new AiModelDialog());
        w.ShowInTaskbar = true;
        return w;
    }

    public TimerDialog ShowTimerDialog(TimerKind kind)
    {
        var existing = _windows.OfType<TimerDialog>().FirstOrDefault(w => w.IsVisible);
        if (existing is not null)
        {
            existing.InitialKind = kind;
            existing.Activate();
            return existing;
        }
        var dialog = new TimerDialog { InitialKind = kind };
        Register(dialog);
        dialog.Show();
        return dialog;
    }

    public RosterImportWindow ShowRosterImport(string? filePath = null)
    {
        var w = ShowWindow(() => new RosterImportWindow());
        if (!string.IsNullOrWhiteSpace(filePath)) w.InitialFilePath = filePath;
        return w;
    }

    public TimetableImportWindow ShowTimetableImport(string? filePath = null)
    {
        var w = ShowWindow(() => new TimetableImportWindow());
        if (!string.IsNullOrWhiteSpace(filePath)) w.InitialFilePath = filePath;
        return w;
    }

    public ManualRosterDialog ShowManualRosterDialog() => ShowWindow(() => new ManualRosterDialog());

    // =========================================================================
    // 预览（设置窗口/QA 使用）
    // =========================================================================

    public void PreviewClassStartNotice()
    {
        var snapshot = Clock.Current;
        var target = snapshot.Next ?? snapshot.Current;
        Notices.ShowClassStart(new ClassTransitionEventArgs
        {
            Kind = ClassTransitionKind.ClassStarted,
            Time = DateTime.Now,
            Current = target,
            Next = target,
            Snapshot = snapshot
        });
    }

    public void PreviewClassEndNotice()
    {
        var snapshot = Clock.Current;
        Notices.ShowClassEnd(new ClassTransitionEventArgs
        {
            Kind = ClassTransitionKind.ClassEnded,
            Time = DateTime.Now,
            Current = snapshot.Current,
            Next = snapshot.Next,
            Snapshot = snapshot
        });
    }

    public void PreviewTimerTimeout() => Notices.ShowTimerTimeout();

    // =========================================================================
    // 线程辅助
    // =========================================================================

    public static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            action();
        else
            dispatcher.BeginInvoke(action, DispatcherPriority.Normal);
    }
}
