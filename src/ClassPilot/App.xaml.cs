using System.Windows;
using System.Windows.Threading;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Backup;
using ClassPilot.Core.Boot;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;
using ClassPilot.Core.Settings;

namespace ClassPilot;

public partial class App : Application
{
    private Mutex? _instanceMutex;
    private IpcServer? _ipc;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 开发/QA：CLASSPILOT_INSTANCE_SUFFIX 环境变量可隔离出独立实例（独立 mutex/管道），
        // 用于机器上存在无法结束的旧实例时做发布版验证。正式使用不设置该变量。
        var instanceSuffix = Environment.GetEnvironmentVariable("CLASSPILOT_INSTANCE_SUFFIX");
        if (!string.IsNullOrWhiteSpace(instanceSuffix))
        {
            var safeSuffix = new string(instanceSuffix.Where(char.IsLetterOrDigit).ToArray());
            if (safeSuffix.Length == 0) safeSuffix = "qa";
            IpcServer.PipeName = "ClassPilot.Ipc." + safeSuffix;
            Environment.SetEnvironmentVariable("CLASSPILOT_INSTANCE_SUFFIX", safeSuffix);
        }

        var mutexName = @"Local\ClassPilot.SingleInstance" +
                        (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLASSPILOT_INSTANCE_SUFFIX"))
                            ? ""
                            : "." + Environment.GetEnvironmentVariable("CLASSPILOT_INSTANCE_SUFFIX"));
        _instanceMutex = new Mutex(initiallyOwned: true, mutexName, out var createdNew);
        if (!createdNew)
        {
            // 已有实例：把参数转发过去（无参数则只是“显示/唤起”）。
            // v1.15（S16）：主实例启动慢时管道尚未就绪——先重试总计约 8 秒，仍失败再等 10 秒；
            // 仍转发失败必须提示用户，不能静默当作成功退出。
            var forwardArgs = e.Args.Length == 0 ? new[] { "--cmd", "show" } : e.Args;
            var sent = IpcServer.TrySendCommand(forwardArgs);
            if (!sent) sent = IpcServer.TrySendCommand(forwardArgs, 10000);
            if (!sent)
            {
                Log.Warn("第二实例转发命令失败：主实例仍在启动或管道不可用，已提示用户稍后重试");
                MessageBox.Show("主实例仍在启动或管道不可用，请稍后重试。", "ClassPilot",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                // 注意：在 OnStartup 里调用 Application.Shutdown() 可能引发未处理异常导致进程不退出，
                // 这里直接 Environment.Exit 保证第二实例立刻退出；失败用非 0 退出码。
                Environment.Exit(1);
                return;
            }
            Environment.Exit(0);
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            Log.Error("未处理异常(AppDomain)", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("未处理异常(Task)", args.Exception);
            args.SetObserved();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("未处理异常(UI)", args.Exception);
            args.Handled = true;
        };

        try
        {
            Log.Info("=== ClassPilot启动 ===");
            AppServices.Create();
            AppServices.Current.Start();
            _ipc = new IpcServer(HandleCommand);
            _ipc.Start();
            Dispatcher.BeginInvoke(new Action(ShowSetupWizardIfNeeded), DispatcherPriority.ApplicationIdle);
        }
        catch (Exception ex)
        {
            Log.Error("启动失败", ex);
            MessageBox.Show($"ClassPilot启动失败：{ex.Message}\n\n详情见 {AppPaths.LogsDir}", "ClassPilot",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Environment.Exit(1);
        }
    }

    /// <summary>IPC 命令（第二实例 / QA 自动化调用）。</summary>
    private static void ShowSetupWizardIfNeeded()
    {
        try
        {
            if (!AppServices.IsInitialized) return;
            if (string.Equals(Environment.GetEnvironmentVariable("CLASSPILOT_SETUP_NO_AUTO"), "1", StringComparison.Ordinal)) return;
            var s = AppServices.Current.Settings.Current;
            if (s.SetupWizardCompleted || s.SetupWizardNeverRemind) return;
            var welcome = new ClassPilot.Views.WizardChoiceWindow("欢迎使用 ClassPilot",
                "看起来这是这台设备第一次启动 ClassPilot。\n\n接下来可以用配置向导把课表与时间段、抽签、值日、宠物、提醒、AI 模型、倒计时等全部设置过一遍；也可以先跳过，以后在设置里再改。",
                "开始配置（共 13 项）", "跳过，以后再配置");
            if (welcome.ShowDialog() != true) return;
            if (welcome.SelectedIndex == 0)
            {
                OpenSetupWizard(s.SetupWizardResumeStep);
                return;
            }
            var skip = new ClassPilot.Views.WizardChoiceWindow("跳过首次配置",
                "以后还要在启动时提醒你配置 ClassPilot 吗？", "以后不再提醒", "下次启动提醒我");
            if (skip.ShowDialog() != true) return;
            if (skip.SelectedIndex == 0)
            {
                AppServices.Current.Settings.Update(x =>
                {
                    x.SetupWizardCompleted = true;
                    x.SetupWizardNeverRemind = true;
                    x.SetupWizardResumeStep = 0;
                });
            }
            else
            {
                AppServices.Current.Settings.Update(x =>
                {
                    x.SetupWizardCompleted = false;
                    x.SetupWizardNeverRemind = false;
                    x.SetupWizardResumeStep = 0;
                });
            }
            AppServices.Current.Settings.Save();
        }
        catch (Exception ex)
        {
            Log.Error("显示首次配置向导失败", ex);
        }
    }

    private static void OpenSetupWizard(int step)
    {
        var wizard = new ClassPilot.Views.SettingsWindow { WizardMode = true, WizardStartStep = step };
        wizard.ShowDialog();
    }

    /// <summary>IPC 命令（第二实例 / QA 自动化调用）。</summary>
    private void HandleCommand(string[] args)
    {
        AppServices.RunOnUi(() =>
        {
            try
            {
                DispatchCommand(args);
            }
            catch (Exception ex)
            {
                Log.Error($"命令执行失败: {string.Join(' ', args)}", ex);
            }
        });
    }

    private static void DispatchCommand(string[] args)
    {
        if (args.Length == 0) return;
        var svc = AppServices.Current;
        var cmd = args[0].TrimStart('-').ToLowerInvariant();
        if (cmd == "cmd" && args.Length > 1)
        {
            cmd = args[1].ToLowerInvariant();
            args = args[1..];
        }

        switch (cmd)
        {
            case "show":
                svc.PetWindow?.Show();
                svc.PetWindow?.Activate();
                break;
            case "pick":
                svc.Picker.Pick();
                break;
            case "pat":
                svc.PetWindow?.TestPat();
                break;
            case "quip":
                svc.PetWindow?.ShowTestQuip(args.Length > 1 ? string.Join(' ', args[1..]) : null);
                break;
            case "settings":
            {
                var w = svc.ShowSettings();
                if (args.Length > 1 && !args[1].StartsWith("--")) w.InitialSection = args[1];
                break;
            }
            case "wizard":
                OpenSetupWizard(Math.Max(0, svc.Settings.Current.SetupWizardResumeStep));
                break;
            case "egg":
                svc.PetWindow?.TriggerCountdownEggForQa();
                break;
            case "welcome":
                ShowSetupWizardIfNeeded();
                break;
            case "dashboard":
                svc.ShowDashboard();
                break;
            case "rosters":
                svc.ShowRosterManager();
                break;
            case "timetable":
                svc.ShowTimetableEditor();
                break;
            case "periods":
                svc.ShowPeriodSettings();
                break;
            case "grouping":
                svc.ShowGroupingWindow();
                break;
            case "ring-calibration":
                svc.ShowRingCalibrationWindow();
                break;
            case "dismiss-notices":
                svc.Notices.DismissAll();
                Log.Info("QA：已关闭所有提醒（全屏+气泡）");
                break;
            case "collapse-pet":
                svc.PetWindow?.CollapseToEdge();
                Log.Info("QA：宠物已收进侧边");
                break;
            case "expand-pet":
                svc.PetWindow?.ExpandFromEdge();
                Log.Info("QA：宠物已展开");
                break;
            case "fold-timetable":
                svc.PetWindow?.FoldTimetable();
                Log.Info("QA：课表已折叠");
                break;
            case "unfold-timetable":
                svc.PetWindow?.UnfoldTimetable();
                Log.Info("QA：课表已展开");
                break;
            case "functions":
                svc.PetWindow?.ToggleFunctions();
                Log.Info("QA：已切换功能区展开状态");
                break;
            case "focus-mode":
                Log.Info($"QA：课堂专注模式 = {svc.PetWindow?.IsClassFocusActive}，功能区展开 = {svc.PetWindow?.IsFunctionsExpanded}");
                break;
            case "focus-note":
            {
                var s = svc.Settings.Current;
                Log.Info($"QA：专注便签 placement={s.FocusNotePlacement} len={s.FocusNoteLengthPercent}% dim={s.FocusNoteDimPercent}% blur={s.FocusNoteBlurRadius} free=({s.FocusNoteFreeLeft?.ToString() ?? "-"}, {s.FocusNoteFreeTop?.ToString() ?? "-"}) panel=({s.PanelWindowLeft?.ToString() ?? "-"}, {s.PanelWindowTop?.ToString() ?? "-"})");
                break;
            }
            case "focus-note-free":
                if (args.Length > 2 && double.TryParse(args[1], out var freeX) && double.TryParse(args[2], out var freeY))
                {
                    AppServices.RunOnUi(() => svc.Settings.Update(x =>
                    {
                        x.FocusNoteFreeLeft = freeX;
                        x.FocusNoteFreeTop = freeY;
                    }));
                    Log.Info($"QA：便签自由位置 = ({freeX}, {freeY})");
                }
                break;
            case "day-periods":
                AppServices.RunOnUi(() => svc.ShowDayPeriodsWindow());
                Log.Info("QA：已打开临时时间表窗口");
                break;
            case "remote-window":
                AppServices.RunOnUi(() => svc.ShowRemoteControlWindow());
                Log.Info("QA：已打开手机遥控窗口");
                break;
            case "messages":
                AppServices.RunOnUi(() => svc.ShowRemoteMessagesWindow());
                break;
            case "relay-room-test":
            {
                var room = ClassPilot.Core.Remote.RelayUrls.NewRoomId();
                var secret = ClassPilot.Core.Remote.RelayUrls.NewSecret();
                var baseUrl = "ws://127.0.0.1:8090";
                var ok = svc.RemoteControl?.StartRelay(ClassPilot.Core.Remote.RelayUrls.RoomAgentUrl(baseUrl, room), secret, "secret") == true;
                Log.Info($"QA：房间中转 start={ok} room={room} phone={ClassPilot.Core.Remote.RelayUrls.RoomPhoneUrl(baseUrl, room)}");
                break;
            }
            case "donate":
                svc.ShowDonateWindow();
                Log.Info("QA：已打开支持页面");
                break;
            case "relay-test":
                var relayOk = svc.RemoteControl?.StartRelay("ws://127.0.0.1:8090/banji/agent", "classpilot-relay-test") == true;
                Log.Info($"QA：远程中转启动={relayOk}");
                break;
            case "relay-stop":
                svc.RemoteControl?.StopRelay();
                Log.Info("QA：远程中转已停止");
                break;
            case "relay":
                Log.Info($"QA：远程中转 status={svc.RemoteControl?.RelayStatus}");
                break;
            case "remote-perm-test":
            {
                var perm = svc.RemoteControl?.PermanentKeys.Create("测试老师", "数学", true);
                Log.Info($"QA：永久密码 owner={perm?.OwnerName} subject={perm?.Subject} code={perm?.Code} id={perm?.Id} classTeacher={perm?.IsClassTeacher}");
                break;
            }
            case "remote-perm-list":
                foreach (var k in svc.RemoteControl?.PermanentKeys.Snapshot() ?? Array.Empty<ClassPilot.Core.Remote.PermanentAccessKey>())
                    Log.Info($"QA：永久密码 {k.OwnerName} / {k.Subject} / 班主任={k.IsClassTeacher} / id={k.Id}");
                break;
            case "remote":
                Log.Info($"QA：手机遥控 running={svc.RemoteControl?.IsRunning} url={svc.RemoteControl?.Url} sessions={svc.RemoteControl?.Sessions().Count}");
                break;
            case "remote-start":
            {
                AppServices.RunOnUi(() => svc.Settings.Update(s => s.RemoteControlEnabled = true));
                var remoteStarted = svc.RemoteControl?.Start(svc.Settings.Current.RemoteControlPort) == true;
                Log.Info($"QA：手机遥控启动={remoteStarted} url={svc.RemoteControl?.Url}");
                break;
            }
            case "remote-stop":
                svc.RemoteControl?.Stop();
                AppServices.RunOnUi(() => svc.Settings.Update(s => s.RemoteControlEnabled = false));
                Log.Info("QA：手机遥控已停止");
                break;
            case "remote-pair":
            {
                var pair = svc.RemoteControl?.GeneratePairCode(ClassPilot.Core.Remote.RemoteRole.Manager);
                Log.Info($"QA：手机遥控管理配对码 = {pair?.Code}（{pair?.ExpiresAt:HH:mm} 过期）");
                break;
            }
            case "fullbackup":
            {
                var backupPath = Path.Combine(Path.GetTempPath(), FullBackupService.SuggestFileName());
                Log.Info($"QA：开始完整备份 -> {backupPath}");
                Task.Run(() =>
                {
                    try
                    {
                        var size = new FullBackupService().Export(backupPath, false, false);
                        Log.Info($"QA：完整备份完成 {backupPath}（{size / 1024 / 1024}MB）");
                    }
                    catch (Exception ex)
                    {
                        Log.Error("QA：完整备份失败", ex);
                    }
                });
                break;
            }
            case "nap":
                svc.NapReminder?.TriggerNow();
                Log.Info("QA：已触发午间 12:50 全屏强提醒");
                break;
            case "decree-demo":
                new ClassPilot.Views.RemoteDecreeWindow("请各位同学把数学作业交到讲台。\n\n—— 班主任\n致：全班", 12).Show();
                Log.Info("QA：已触发全屏传旨演示");
                break;
            case "volume-max":
                Log.Info($"QA：系统音量设为 100% 结果 = {ClassPilot.Core.Infrastructure.SystemVolume.SetToMaximum()}");
                break;
            case "tray":
                Log.Info($"QA：托盘图标 = {(svc.TrayIcon is null ? "未创建" : "已创建")}，宠物窗口 = {(svc.PetWindow is null ? "无" : $"{svc.PetWindow.Left:0},{svc.PetWindow.Top:0}")}");
                break;
            case "bring-back":
                svc.PetWindow?.BringWindowsBackToScreen();
                Log.Info("QA：已把宠物/课表拉回屏幕");
                break;
            case "duty":
                svc.ShowDutyWindow();
                break;
            case "seat":
                svc.ShowSeatChartWindow();
                break;
            case "seat-export":
            {
                var roster = svc.Rosters.Active ?? svc.Rosters.Rosters.FirstOrDefault();
                if (roster is not null)
                {
                    var cfg = svc.Settings.Current.SeatChart.Clone();
                    cfg.RosterId = roster.Id;
                    if (cfg.Seats.Count == 0) cfg.Seats = new List<ClassPilot.Core.Seating.SeatAssignment>();
                    if (cfg.Seats.Count == 0)
                        ClassPilot.Core.Seating.SeatChartLogic.FillFromRoster(cfg, roster.SortedStudents().Select(s => (s.Key, s.DisplayName)).ToList());
                    var path = Path.Combine(Path.GetTempPath(), "classpilot-seat-qa.xlsx");
                    ClassPilot.Core.Seating.SeatChartExporter.Export(cfg, path);
                    Log.Info("QA：座位表已导出 " + path);
                }
                break;
            }
            case "seat-demo":
            {
                var roster = svc.Rosters.Active ?? svc.Rosters.Rosters.FirstOrDefault();
                if (roster is not null)
                {
                    var cfg = svc.Settings.Current.SeatChart.Clone();
                    cfg.RosterId = roster.Id;
                    if (cfg.Seats.Count == 0)
                        ClassPilot.Core.Seating.SeatChartLogic.FillFromRoster(cfg, roster.SortedStudents().Select(s => (s.Key, s.DisplayName)).ToList());
                    cfg.ReminderEnabled = true;
                    cfg.ReminderMode = ClassPilot.Core.Seating.SeatReminderMode.EveryWeek;
                    cfg.ReminderDay = DateTime.Today.DayOfWeek;
                    cfg.ReminderAnchorDate = ClassPilot.Core.Seating.SeatChartLogic.WeekMonday(DateOnly.FromDateTime(DateTime.Today));
                    cfg.LastRotationDate = null;
                    svc.Settings.Update(s => s.SeatChart = cfg);
                    svc.Settings.Save();
                    Log.Info("QA：座位表提醒已开启");
                }
                break;
            }
            case "aicmd":
                svc.ShowAiCommandWindow();
                break;
            case "ai-plan":
            {
                var prompt = string.Join(" ", args.Skip(1));
                _ = Task.Run(async () =>
                {
                    try
                    {
                        var plan = await new ClassPilot.Core.Ai.AiCommandService(svc).PlanAsync(prompt);
                        Log.Info($"AI-PLAN|{plan.Action}|{plan.Summary}|{plan.Reply}|RAW={plan.Raw}");
                    }
                    catch (Exception ex) { Log.Error("AI-PLAN 失败", ex); }
                });
                break;
            }
            case "ai-bench":
            {
                _ = Task.Run(async () =>
                {
                    var cmd = new ClassPilot.Core.Ai.AiCommandService(svc);
                    var cases = new[]
                    {
                        ("rotate", "把座位表整体向右移一列，然后前三排和后四排都向后轮换"),
                        ("bigpick", "打开大屏抽签"),
                        ("timer", "开始一个10分钟倒计时"),
                        ("reminder", "把换座位提醒改成单周周一"),
                        ("course", "把周四第3节改成自习"),
                        ("points", "给张雨桐加2分"),
                        ("duty", "今日值日打卡"),
                        ("notice", "通知：请交数学作业"),
                        ("roster", "打开花名册"),
                        ("unknown", "我今天有点累")
                    };
                    Log.Info($"AI-BENCH|MODEL={svc.Ai.LoadedModelName ?? "NONE"}|START");
                    foreach (var (id, prompt) in cases)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        try
                        {
                            var plan = await cmd.PlanAsync(prompt);
                            sw.Stop();
                            Log.Info($"AI-BENCH|{id}|{sw.ElapsedMilliseconds}ms|{plan.Action}|{plan.Summary}|{plan.Reply}|RAW={plan.Raw}");
                        }
                        catch (Exception ex)
                        {
                            sw.Stop();
                            Log.Error($"AI-BENCH|{id}|FAILED|{ex.Message}", ex);
                        }
                    }
                    Log.Info("AI-BENCH|DONE");
                });
                break;
            }
            case "bigpick":
                svc.ShowBigPickWindow();
                break;
            case "groupscore":
                svc.ShowGroupScoreWindow();
                break;
            case "endday":
                svc.ShowEndOfDayWindow();
                break;
            case "parity":
                Log.Info($"单双周：enabled={svc.Settings.Current.EnableWeekParity} anchor={svc.WeekParity.AnchorMonday?.ToString("yyyy-MM-dd") ?? "-"} 本周=第{svc.WeekParity.GetWeekNumber(DateOnly.FromDateTime(DateTime.Now))}周/{svc.WeekParity.CurrentParity} override={svc.Settings.Current.WeekParityOverride}");
                break;
            case "duty-today":
            {
                var day = DateOnly.FromDateTime(DateTime.Now);
                var sched = svc.Duty.GetSchedule(day);
                Log.Info($"值日/值周：mode={sched.Mode} group={sched.GroupName ?? "-"} paused={sched.IsPaused} tasks={sched.Tasks.Count} needsSetup={svc.Duty.NeedsFirstTimeSetup}");
                foreach (var line in svc.Duty.GetPetPanelLines(day)) Log.Info("  面板行: " + line);
                break;
            }
            case "set-date":
                if (args.Length > 2 && DateOnly.TryParse(args[2], out var dateValue))
                {
                    var key = args[1].ToLowerInvariant();
                    AppServices.RunOnUi(() => svc.Settings.Update(x =>
                    {
                        if (key == "semester") x.SemesterFirstWeekMonday = dateValue;
                        else if (key == "parityanchor") x.WeekParityAnchorDate = dateValue;
                    }));
                    Log.Info($"QA：设置 {key} 日期 = {dateValue:yyyy-MM-dd}");
                }
                break;            case "toast":
                // QA：--cmd toast "标题" "内容"（测试气泡提醒）
                if (args.Length > 1)
                {
                    svc.Notices.ShowToast(new NoticeToast
                    {
                        Title = args[1],
                        Message = args.Length > 2 ? string.Join(' ', args[2..]) : "",
                        Kind = NoticeToastKind.Generic,
                        HoldMilliseconds = svc.Settings.Current.NoticeBubbleHoldSeconds * 1000
                    });
                    Log.Info("QA：已发送气泡提醒");
                }
                break;
            case "chat":
                svc.ShowChatWindow();
                break;
            case "ai-models":
                svc.ShowAiModelManager();
                break;
            case "ai-status":
                Log.Info($"AI 状态: {svc.Ai.Status} loaded={svc.Ai.IsModelLoaded} model={svc.Ai.LoadedModelName ?? "-"} path={svc.Ai.LoadedModelPath ?? "-"} dir={svc.Ai.ModelDirectory}");
                break;
            case "ai-download":
                if (args.Length > 1)
                {
                    var modelId = args[1];
                    var option = svc.Ai.ModelOptions.FirstOrDefault(m => m.Id.Equals(modelId, StringComparison.OrdinalIgnoreCase));
                    if (option is null) { Log.Warn($"未知模型: {modelId}"); break; }
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        try
                        {
                            svc.Ai.DownloadProgress += (_, p) => Log.Info($"AI 下载 {p.Phase} {p.Percent:0.0}% ({p.BytesReceived}/{p.TotalBytes})");
                            var ok = await svc.Ai.DownloadModelAsync(option);
                            Log.Info($"AI 下载结果: {ok}，状态={svc.Ai.Status}");
                        }
                        catch (Exception ex) { Log.Error("AI 下载失败", ex); }
                    });
                }
                break;
            case "ai-load":
                if (args.Length > 1)
                {
                    var modelPath = string.Join(' ', args[1..]);
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        try
                        {
                            var ok = await svc.Ai.LoadModelAsync(modelPath);
                            if (ok)
                            {
                                svc.Settings.Update(x =>
                                {
                                    x.Ai.ModelPath = modelPath;
                                    x.Ai.ModelName = System.IO.Path.GetFileNameWithoutExtension(modelPath);
                                });
                            }
                            Log.Info($"AI 加载结果: {ok}，状态={svc.Ai.Status}，模型={svc.Ai.LoadedModelName ?? "-"}");
                        }
                        catch (Exception ex) { Log.Error("AI 加载失败", ex); }
                    });
                }
                break;
            case "ai-quip":
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        var quip = await svc.Ai.TryGenerateQuipAsync();
                        Log.Info("AI 台词: " + (quip ?? "<null>"));
                    }
                    catch (Exception ex) { Log.Error("AI 台词失败", ex); }
                });
                break;
            case "ai-say":
                if (args.Length > 1)
                {
                    var prompt = string.Join(' ', args[1..]);
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        try
                        {
                            var msgs = new List<AiChatMessage> { new() { Role = AiChatRole.User, Content = prompt } };
                            var reply = await svc.Ai.GenerateChatReplyAsync(msgs, null);
                            Log.Info("AI 回复: " + (reply ?? "<null>"));
                        }
                        catch (Exception ex) { Log.Error("AI 生成失败", ex); }
                    });
                }
                break;
            case "backup-export":
                if (args.Length > 1)
                {
                    var size = svc.Backup.ExportTo(args[1]);
                    Log.Info($"备份已导出: {args[1]} ({size} bytes)");
                }
                break;
            case "backup-inspect":
                if (args.Length > 1)
                {
                    var info = svc.Backup.Inspect(args[1]);
                    Log.Info($"备份信息: 创建={info.CreatedAt:yyyy-MM-dd HH:mm} 版本={info.AppVersion} 名单={info.RosterCount} 学生={info.StudentCount} 文件={string.Join(',', info.Files)}");
                }
                break;
            case "backup-import":
                if (args.Length > 1)
                {
                    svc.Backup.RestoreFrom(args[1]);
                    Log.Info("备份已恢复（重启后生效）");
                }
                break;
            case "restart":
                svc.RestartApplication();
                break;
            case "set-notice-duration":
                if (args.Length > 1 && int.TryParse(args[1], out var noticeSecs))
                    svc.Settings.Update(x => x.NoticeDurationSeconds = noticeSecs);
                break;
            case "set":
                // QA：--cmd set petscale 1.6 / panelscale 0.8 / panelx 80 / panely -40 / uiscale 1.2
                //     --cmd set hidepet 1 / petidle 10 / tableidle 10 / noticehold 7
                if (args.Length > 2 && double.TryParse(args[2], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var settingValue))
                {
                    var key = args[1].ToLowerInvariant();
                    AppServices.RunOnUi(() =>
                    {
                        svc.Settings.Update(x =>
                        {
                            switch (key)
                            {
                                case "petscale": x.PetScale = settingValue; break;
                                case "panelscale": x.PanelScale = settingValue; break;
                                case "panelx": x.PanelWindowLeft = settingValue; break;
                                case "panely": x.PanelWindowTop = settingValue; break;
                                case "uiscale": x.UiScale = settingValue; break;
                                case "focusnote": x.FocusNotePlacement = (FocusNotePlacement)Math.Clamp((int)settingValue, 0, 8); break;
                                case "focusnotelen": x.FocusNoteLengthPercent = (int)settingValue; break;
                                case "focusnotedim": x.FocusNoteDimPercent = (int)settingValue; break;
                                case "focusnoteblur": x.FocusNoteBlurRadius = (int)settingValue; break;
                                case "hidepet": x.HidePet = settingValue > 0.5; break;
                                case "hidetable": x.ShowTimetablePanel = settingValue <= 0.5; break;
                                case "petidle": x.PetIdleCollapseMinutes = (int)settingValue; break;
                                case "tableidle": x.TimetableIdleFoldMinutes = (int)settingValue; break;
                                case "noticehold": x.NoticeBubbleHoldSeconds = (int)settingValue; break;
                                case "weekparity": x.EnableWeekParity = settingValue > 0.5; break;
                                case "firstweekodd": x.FirstWeekIsOdd = settingValue > 0.5; break;
                                case "shownum": x.ShowWeekNumberOnPet = settingValue > 0.5; break;
                                case "noticeparity": x.NoticeIncludeWeekParity = settingValue > 0.5; break;
                                case "dutyonpet": x.ShowDutyOnPet = settingValue > 0.5; break;
                                case "autohidepet": x.AutoHidePetDuringClass = settingValue > 0.5; break;
                                case "autosimplify": x.AutoSimplifyTimetableDuringClass = settingValue > 0.5; break;
                                case "napreminder": x.NapReminderEnabled = settingValue > 0.5; break;
                            }
                        });
                        svc.Clock.Refresh();
                    });
                    Log.Info($"QA：设置 {key} = {settingValue}");
                }
                break;
            case "exam-demo":
            {
                // QA：写入演示考试倒计时（高考/期末/校运会），方便截图与验证 D-Day
                var today = DateOnly.FromDateTime(DateTime.Now);
                svc.Settings.Update(x =>
                {
                    x.CountdownEvents = new List<CountdownEventItem>
                    {
                        new() { Name = "高考", Date = new DateOnly(2027, 6, 7), Enabled = true, Color = "#FF6B6B" },
                        new() { Name = "期末考试", Date = today.AddDays(45), Enabled = true, Color = "#FF9F1C" },
                        new() { Name = "校运动会", Date = today.AddDays(12), Enabled = true, Color = "#22C55E" }
                    };
                    x.ShowCountdownOnPet = true;
                });
                svc.Clock.Refresh();
                Log.Info("QA：已写入演示考试倒计时");
                break;
            }
            case "import-roster":
                svc.ShowRosterImport(args.Length > 1 && !args[1].StartsWith("--") ? args[1] : null);
                break;
            case "import-timetable":
                svc.ShowTimetableImport(args.Length > 1 && !args[1].StartsWith("--") ? args[1] : null);
                break;
            case "timer":
            {
                var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "";
                switch (sub)
                {
                    case "countdown":
                        var secs = args.Length > 2 && int.TryParse(args[2], out var s) ? s : 300;
                        svc.Timers.StartCountdown(TimeSpan.FromSeconds(secs));
                        break;
                    case "stopwatch":
                        svc.Timers.StartStopwatch();
                        break;
                    case "cancel":
                        svc.Timers.Cancel();
                        break;
                    default:
                        svc.ShowTimerDialog(TimerKind.Countdown);
                        break;
                }
                break;
            }
            case "notice":
            {
                var sub = args.Length > 1 ? args[1].ToLowerInvariant() : "";
                if (sub == "start") svc.PreviewClassStartNotice();
                else if (sub == "end") svc.PreviewClassEndNotice();
                else if (sub == "timeout") svc.PreviewTimerTimeout();
                break;
            }
            case "expand":
                svc.Settings.Update(x => x.TimetableExpanded = args.Length > 1 && args[1].Equals("true", StringComparison.OrdinalIgnoreCase));
                svc.Clock.Refresh();
                break;
            case "scale":
                if (args.Length > 1 && double.TryParse(args[1], out var scale))
                    svc.Settings.Update(x => x.UiScale = scale);
                break;
            case "qa-transition-demo":
                QaTransitionDemo(svc);
                break;
            case "qa-transition-restore":
                QaTransitionRestore(svc);
                break;
            case "seed-demo":
                var report = DevSeed.Run();
                Log.Info($"演示数据: {report}");
                break;
            case "font-check":
                var fontReport = FontCheck.Run();
                Log.Info(fontReport);
                break;
            case "menu":
                svc.ShowMenuFlyout();
                break;
            case "roster-picker":
                svc.ShowRosterPicker();
                break;
            case "close-windows":
                svc.CloseAuxiliaryWindows();
                break;
            case "exit":
            case "quit":
                svc.Shutdown();
                break;
            default:
                Log.Warn($"未知命令: {string.Join(' ', args)}");
                break;
        }
    }

    // =========================================================================
    // QA：上下课过渡实测（临时把课表改成“当前时刻附近有课”，验证自动全屏提示/下课超时行）
    // =========================================================================
    private static WeekTimetable? _qaTimetableBackup;

    private static void QaTransitionDemo(AppServices svc)
    {
        if (_qaTimetableBackup is null)
            _qaTimetableBackup = svc.Timetable.Current.Clone();

        var now = DateTime.Now;
        var demo = new WeekTimetable
        {
            SourceFile = "QA",
            UpdatedAt = now,
            Periods = new List<ClassPeriod>
            {
                new() { Index = 1, Name = "当前课", Start = (now - TimeSpan.FromMinutes(5)).TimeOfDay, End = (now + TimeSpan.FromSeconds(8)).TimeOfDay },
                new() { Index = 2, Name = "下一节", Start = (now + TimeSpan.FromSeconds(20)).TimeOfDay, End = (now + TimeSpan.FromMinutes(2)).TimeOfDay }
            },
            Breaks = new List<BreakSegment>()
        };
        demo.Days[now.DayOfWeek] = new List<TimetableEntry>
        {
            new() { PeriodIndex = 1, Course = "语文" },
            new() { PeriodIndex = 2, Course = "数学" }
        };
        svc.Timetable.SetTimetable(demo);
        Log.Info("QA：已切换到上下课过渡演示课表（8 秒后下课，20 秒后上课）");
    }

    private static void QaTransitionRestore(AppServices svc)
    {
        if (_qaTimetableBackup is null) { Log.Warn("QA：没有可恢复的课表备份"); return; }
        svc.Timetable.SetTimetable(_qaTimetableBackup);
        _qaTimetableBackup = null;
        Log.Info("QA：已恢复原课表");
    }

    /// <summary>重启时先释放单实例互斥量，避免新进程启动过快误判“已有实例”而立即退出。</summary>
    public void ReleaseSingleInstance()
    {
        try { _instanceMutex?.ReleaseMutex(); } catch { /* ignore */ }
        try { _instanceMutex?.Dispose(); } catch { /* ignore */ }
        _instanceMutex = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // v1.15（S6）：兜底释放设置服务——若退出路径没走 AppServices.Shutdown，先把防抖中的设置落盘，再停止计时器。
        try
        {
            if (AppServices.IsInitialized)
            {
                var settings = AppServices.Current.Settings;
                if (!AppServices.RestorePending) settings.Save();
                (settings as SettingsService)?.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"退出时释放设置服务失败：{ex.Message}");
        }
        _ipc?.Dispose();
        ReleaseSingleInstance();
        base.OnExit(e);
    }
}
