using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using SimYard.Core.Engine;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;

namespace SimYard.Host.Hubs;

/// <summary>
/// 运行实例的实时推送。
/// </summary>
/// <remarks>
/// <para>
/// 点位变化很密：一个仿真步里十几个点位各变一次，逐条推会把连接打满。
/// 这里先攒进缓冲，按固定间隔合并成一条 <c>TagsChanged</c> 推出去。
/// </para>
/// <para>
/// 只有订阅中的实例才挂引擎事件：没有订阅者时不产生任何推送开销。
/// </para>
/// </remarks>
public sealed class RunBroadcaster : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(150);

    private readonly IHubContext<RunHub> _hub;
    private readonly ILogger<RunBroadcaster> _logger;
    private readonly ConcurrentDictionary<string, Subscription> _subscriptions = new(StringComparer.Ordinal);

    public RunBroadcaster(IHubContext<RunHub> hub, ILogger<RunBroadcaster> logger)
    {
        _hub = hub;
        _logger = logger;
    }

    /// <summary>订阅一个实例：加入分组，并立刻推一份全量快照。</summary>
    public async Task SubscribeAsync(RunInstance run, string connectionId)
    {
        Subscription subscription = _subscriptions.GetOrAdd(run.Id, _ => new Subscription(run, FlushAsync));
        subscription.Add(connectionId);
        await _hub.Groups.AddToGroupAsync(connectionId, Group(run.Id));
        await _hub.Clients.Client(connectionId).SendAsync("Snapshot", RunSnapshots.Build(run));
    }

    /// <summary>取消订阅一个实例。</summary>
    public async Task UnsubscribeAsync(string runId, string connectionId)
    {
        if (!_subscriptions.TryGetValue(runId, out Subscription? subscription))
        {
            return;
        }

        subscription.Remove(connectionId);
        await _hub.Groups.RemoveFromGroupAsync(connectionId, Group(runId));
        if (subscription.IsEmpty)
        {
            _subscriptions.TryRemove(runId, out _);
            subscription.Dispose();
        }
    }

    /// <summary>断开连接时清掉它在所有实例上的订阅。</summary>
    public async Task UnsubscribeConnectionAsync(string connectionId)
    {
        foreach (string runId in _subscriptions.Keys.ToArray())
        {
            await UnsubscribeAsync(runId, connectionId);
        }
    }

    /// <summary>把攒下的变化推给订阅者。</summary>
    private async Task FlushAsync(Subscription subscription)
    {
        try
        {
            IReadOnlyList<TagStateDto> tags = subscription.DrainTags();
            IReadOnlyList<SimulationEvent> events = subscription.DrainEvents();
            if (tags.Count == 0 && events.Count == 0 && !subscription.ClockChanged())
            {
                return;
            }

            string group = Group(subscription.Run.Id);
            if (tags.Count > 0)
            {
                await _hub.Clients.Group(group).SendAsync("TagsChanged",
                    new TagsChangedDto(subscription.Run.Id, subscription.Run.Engine.SimTime,
                        subscription.Run.ElapsedSeconds, tags));
            }

            foreach (SimulationEvent simulationEvent in events)
            {
                await _hub.Clients.Group(group).SendAsync("RunEvent", new RunEventDto(
                    subscription.Run.Id, simulationEvent.EventId, simulationEvent.ComponentId,
                    simulationEvent.TagName, simulationEvent.StepCount, simulationEvent.SimTime));
            }

            RunStateChangedDto state = subscription.BuildState();
            if (subscription.TakeClockChanged())
            {
                await _hub.Clients.Group(group).SendAsync("RunStateChanged", state);
            }

            // 实例停了：补一条终态消息，然后收摊。
            if (subscription.Run.State == RunState.Stopped)
            {
                await _hub.Clients.Group(group).SendAsync("RunStateChanged", state);
                if (_subscriptions.TryRemove(subscription.Run.Id, out Subscription? removed))
                {
                    removed.Dispose();
                }
            }
        }
        catch (Exception exception)
        {
            // 推送失败不该拖垮仿真：记一笔，继续下一轮。
            _logger.LogWarning(exception, "推送实例 {RunId} 的实时数据失败。", subscription.Run.Id);
        }
    }

    private static string Group(string runId) => "run:" + runId;

    public void Dispose()
    {
        foreach (Subscription subscription in _subscriptions.Values)
        {
            subscription.Dispose();
        }

        _subscriptions.Clear();
    }

    /// <summary>一个实例的订阅状态：订阅者、攒下的点位变化与领域事件。</summary>
    private sealed class Subscription : IDisposable
    {
        private readonly RunInstance _run;
        private readonly Func<Subscription, Task> _flush;
        private readonly HashSet<string> _connections = new(StringComparer.Ordinal);
        private readonly object _gate = new();
        private readonly ConcurrentDictionary<string, TagState> _pending = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<SimulationEvent> _events = new();
        private readonly Timer _timer;
        private string _lastClock = "";
        private int _flushing;

        public Subscription(RunInstance run, Func<Subscription, Task> flush)
        {
            _run = run;
            _flush = flush;
            run.Engine.TagChanged += OnTagChanged;
            run.Engine.EventOccurred += OnEventOccurred;
            // 上一轮没推完就不开新一轮，避免推送变慢后越堆越多。
            _timer = new Timer(_ =>
            {
                if (Interlocked.Exchange(ref _flushing, 1) == 1)
                {
                    return;
                }

                _ = _flush(this).ContinueWith(_ => Interlocked.Exchange(ref _flushing, 0));
            }, null, Interval, Interval);
        }

        public RunInstance Run => _run;

        public bool IsEmpty
        {
            get
            {
                lock (_gate)
                {
                    return _connections.Count == 0;
                }
            }
        }

        public void Add(string connectionId)
        {
            lock (_gate)
            {
                _connections.Add(connectionId);
            }
        }

        public void Remove(string connectionId)
        {
            lock (_gate)
            {
                _connections.Remove(connectionId);
            }
        }

        /// <summary>状态或时钟与上次推送时不同。</summary>
        public bool ClockChanged() => Signature() != _lastClock;

        /// <summary>取走「变了」这个事实，下次按新的状态重新记。</summary>
        public bool TakeClockChanged()
        {
            string current = Signature();
            if (current == _lastClock)
            {
                return false;
            }

            _lastClock = current;
            return true;
        }

        public RunStateChangedDto BuildState() => new(
            _run.Id, _run.State.ToString(), _run.Speed, _run.IsPaused,
            _run.Engine.SimTime, _run.ElapsedSeconds);

        public IReadOnlyList<TagStateDto> DrainTags()
        {
            if (_pending.IsEmpty)
            {
                return [];
            }

            List<TagStateDto> result = [];
            foreach (string key in _pending.Keys)
            {
                if (_pending.TryRemove(key, out TagState? state))
                {
                    result.Add(new TagStateDto(
                        state.ComponentId, state.TagName, state.Value, state.Quality.ToString(), state.Timestamp));
                }
            }

            return result;
        }

        public IReadOnlyList<SimulationEvent> DrainEvents()
        {
            if (_events.IsEmpty)
            {
                return [];
            }

            List<SimulationEvent> result = [];
            while (_events.TryDequeue(out SimulationEvent? simulationEvent))
            {
                result.Add(simulationEvent);
            }

            return result;
        }

        private string Signature() => $"{_run.State}|{_run.Speed}|{_run.IsPaused}";

        private void OnTagChanged(TagState state) =>
            _pending[state.ComponentId + "." + state.TagName] = state;

        private void OnEventOccurred(SimulationEvent simulationEvent) => _events.Enqueue(simulationEvent);

        public void Dispose()
        {
            _timer.Dispose();
            _run.Engine.TagChanged -= OnTagChanged;
            _run.Engine.EventOccurred -= OnEventOccurred;
        }
    }
}
