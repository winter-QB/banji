using System.Windows.Threading;
using ClassPilot.Core.Abstractions;
using ClassPilot.Core.Infrastructure;
using ClassPilot.Core.Models;

namespace ClassPilot.Core.Schedule;

/// <summary>
/// 课堂时钟：约 1s 刷一次课表快照，并在跨过（含铃声误差偏移后的）上课 / 下课 / 放学 /
/// 大课间边界时触发一次 <see cref="Transition"/>。
/// <para>
/// 防重复：边界事件只落在 (上次采样时刻, 当前采样时刻] 的开区间里，同一秒不会触发两次。
/// 防积压：系统休眠/挂起恢复导致的超大跳变（&gt; <see cref="MaxReplayGap"/>）只处理最近的一个状态，
/// 不补放积压的上下课提示。
/// </para>
/// </summary>
public sealed class ClassClock : IClassClock
{
    /// <summary>两次采样间隔超过该值视为“挂起恢复”，只处理最近状态。</summary>
    public static readonly TimeSpan MaxReplayGap = TimeSpan.FromSeconds(5);

    private readonly IScheduleService _schedule;
    private readonly Func<DateTime> _nowProvider;

    private DispatcherTimer? _timer;
    private ScheduleSnapshot _current;
    private ScheduleSnapshot? _prevSnapshot;
    private DateTime _prevNow;
    private bool _hasPrev;

    public ClassClock(IScheduleService schedule) : this(schedule, () => DateTime.Now)
    {
    }

    /// <summary>可注入时钟（测试用）。</summary>
    public ClassClock(IScheduleService schedule, Func<DateTime> nowProvider)
    {
        _schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        _nowProvider = nowProvider ?? (() => DateTime.Now);
        _current = ScheduleSnapshot.Empty(_nowProvider());
    }

    public ScheduleSnapshot Current => _current;

    public event EventHandler<ScheduleSnapshot>? Tick;
    public event EventHandler<ClassTransitionEventArgs>? Transition;

    public void Start()
    {
        _timer ??= CreateTimer();
        Sync(_nowProvider(), allowTransitions: false);
        _timer.Start();
    }

    public void Stop() => _timer?.Stop();

    /// <summary>课表/设置变化后立即重算（不补触发过渡事件，避免改设置时误弹提示）。</summary>
    public void Refresh() => Sync(_nowProvider(), allowTransitions: false);

    /// <summary>在指定时刻采样一次（测试 / QA 用；正常运行由 DispatcherTimer 每 1s 调用）。</summary>
    public void PulseAt(DateTime now) => Sync(now, allowTransitions: true);

    private DispatcherTimer CreateTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1000)
        };
        timer.Tick += (_, _) =>
        {
            try
            {
                Sync(_nowProvider(), allowTransitions: true);
            }
            catch (Exception ex)
            {
                Log.Error("课堂时钟采样失败", ex);
            }
        };
        return timer;
    }

    private void Sync(DateTime now, bool allowTransitions)
    {
        ScheduleSnapshot snapshot;
        try
        {
            snapshot = _schedule.SnapshotAt(now);
        }
        catch (Exception ex)
        {
            Log.Error("计算课表快照失败", ex);
            return;
        }

        var previous = _prevSnapshot;
        var prevNow = _prevNow;
        var hadPrev = _hasPrev;

        _current = snapshot;
        _prevSnapshot = snapshot;
        _prevNow = now;
        _hasPrev = true;

        if (allowTransitions && hadPrev && previous is not null)
        {
            try
            {
                EmitTransitions(prevNow, previous, now, snapshot);
            }
            catch (Exception ex)
            {
                Log.Error("上下课过渡触发失败", ex);
            }
        }

        try
        {
            Tick?.Invoke(this, snapshot);
        }
        catch (Exception ex)
        {
            Log.Error("课堂时钟 Tick 订阅者异常", ex);
        }
    }

    private void EmitTransitions(DateTime prevNow, ScheduleSnapshot prev, DateTime now, ScheduleSnapshot current)
    {
        var gap = now - prevNow;
        if (gap <= TimeSpan.Zero)
        {
            // 系统时间被往回调：静默重新同步，不触发任何事件。
            return;
        }

        var events = BuildEvents(prevNow, now, prev, current);
        if (gap > MaxReplayGap)
        {
            // 休眠/挂起恢复：只处理“当前时刻最近的一个状态”，不补放积压。
            if (events.Count > 0)
            {
                Raise(events[^1]);
            }
            else
            {
                var single = BuildSingleStateEvent(prev, current, now);
                if (single is not null) Raise(single);
            }
            return;
        }

        foreach (var e in events) Raise(e);
    }

    private void Raise(ClassTransitionEventArgs args)
    {
        try
        {
            Transition?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            Log.Error($"过渡事件处理失败（{args.Kind}）", ex);
        }
    }

    private sealed record PendingEvent(DateTime Time, int Priority, ClassTransitionEventArgs Args);

    /// <summary>一次事件扫描使用的“某一天课次 + 对应快照”（跨午夜时可能同时有前一天与当天）。</summary>
    private sealed record EventDay(IReadOnlyList<CourseOccurrence> Today, ScheduleSnapshot Snapshot);

    /// <summary>
    /// 收集 (prevNow, now] 内跨过的所有边界事件，按时间排序。
    /// v1.15.0：跨午夜时把 prev 快照（前一天）的课次结束边界也纳入窗口，避免 23:59 还在上的最后一节
    /// 在 00:00 的下课/放学事件丢失；事件上下文使用该课次所属那天的快照（放学时间/下一节才正确）。
    /// </summary>
    private static List<ClassTransitionEventArgs> BuildEvents(
        DateTime prevNow, DateTime now, ScheduleSnapshot prev, ScheduleSnapshot current)
    {
        var pending = new List<PendingEvent>();
        var days = new List<EventDay>();
        if (prev.Now.Date != current.Now.Date && prev.Today.Count > 0)
            days.Add(new EventDay(prev.Today, prev));
        if (current.Today.Count > 0)
            days.Add(new EventDay(current.Today, current));

        // 进入休息相位的真实边界：窗口内最近一次“课次结束”（而不是本次采样时刻 now）
        DateTime? breakBoundary = null;
        foreach (var day in days)
            foreach (var occ in day.Today)
                if (occ.End > prevNow && occ.End <= now && (breakBoundary is null || occ.End > breakBoundary.Value))
                    breakBoundary = occ.End;

        foreach (var day in days)
        {
            var today = day.Today;
            var context = day.Snapshot;
            var first = today[0];
            var last = today[^1];
            foreach (var occ in today)
            {
                var isFirst = ReferenceEquals(occ, first);
                var isLast = ReferenceEquals(occ, last);

                if (InWindow(occ.Start, prevNow, now))
                {
                    if (isFirst)
                        pending.Add(new PendingEvent(occ.Start, 1, MakeArgs(ClassTransitionKind.SchoolStarted, occ.Start, occ, context)));
                    pending.Add(new PendingEvent(occ.Start, 3, MakeArgs(ClassTransitionKind.ClassStarted, occ.Start, occ, context)));
                }

                if (InWindow(occ.End, prevNow, now))
                {
                    pending.Add(new PendingEvent(occ.End, 0, MakeArgs(ClassTransitionKind.ClassEnded, occ.End, occ, context)));
                    if (isLast)
                        pending.Add(new PendingEvent(occ.End, 2, MakeArgs(ClassTransitionKind.SchoolEnded, occ.End, occ, context)));
                }
            }
        }

        // 大课间 / 午休：快照里没有单独的时间线，只能在“进入 Break/LunchBreak 相位”时补一个事件。
        // v1.15.0：Time 用实际进入休息的边界时间（上一节结束时刻；找不到边界才退回 now），
        // 这样 1 秒采样抖动或 3 秒内跨秒都不会让午休/大课间提示的时间漂移。
        if (IsBreakPhase(current.Phase) && !IsBreakPhase(prev.Phase))
        {
            var time = breakBoundary ?? prev.Current?.End ?? now;
            pending.Add(new PendingEvent(time, 4, new ClassTransitionEventArgs
            {
                Kind = ClassTransitionKind.BreakStarted,
                Time = time,
                Current = prev.Current,
                Next = current.Next,
                Snapshot = current
            }));
        }

        return pending
            .OrderBy(p => p.Time)
            .ThenBy(p => p.Priority)
            .Select(p => p.Args)
            .ToList();
    }

    private static ClassTransitionEventArgs MakeArgs(
        ClassTransitionKind kind, DateTime time, CourseOccurrence occ, ScheduleSnapshot current)
        => new()
        {
            Kind = kind,
            Time = time,
            Current = occ,
            Next = current.Next,
            Snapshot = current
        };

    /// <summary>跳变窗口里没有可定位的课程边界时，按状态变化补一个“最近”的事件。</summary>
    private static ClassTransitionEventArgs? BuildSingleStateEvent(
        ScheduleSnapshot prev, ScheduleSnapshot current, DateTime now)
    {
        if (current.Current is not null &&
            (prev.Current is null || prev.Current.PeriodIndex != current.Current.PeriodIndex))
        {
            return MakeArgs(ClassTransitionKind.ClassStarted, current.Current.Start, current.Current, current);
        }

        if (prev.Current is not null && current.Current is null)
            return MakeArgs(ClassTransitionKind.ClassEnded, prev.Current.End, prev.Current, current);

        if (IsBreakPhase(current.Phase) && !IsBreakPhase(prev.Phase))
        {
            // v1.15.0：最近一次休息状态也用真实边界时间（刚结束的那节课的 End），不再取采样 now
            return new ClassTransitionEventArgs
            {
                Kind = ClassTransitionKind.BreakStarted,
                Time = prev.Current?.End ?? now,
                Current = prev.Current,
                Next = current.Next,
                Snapshot = current
            };
        }

        if (current.Phase == SchedulePhase.AfterSchool && prev.Phase != SchedulePhase.AfterSchool)
        {
            return new ClassTransitionEventArgs
            {
                Kind = ClassTransitionKind.SchoolEnded,
                Time = current.SchoolEnd ?? now,
                Current = current.Today.Count > 0 ? current.Today[^1] : null,
                Next = null,
                Snapshot = current
            };
        }

        return null;
    }

    private static bool InWindow(DateTime time, DateTime fromExclusive, DateTime toInclusive)
        => time > fromExclusive && time <= toInclusive;

    private static bool IsBreakPhase(SchedulePhase phase)
        => phase is SchedulePhase.Break or SchedulePhase.LunchBreak;
}
