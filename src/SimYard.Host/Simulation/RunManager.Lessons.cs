using System.Text.Json;
using Microsoft.EntityFrameworkCore.Storage;
using SimYard.Host.Devices;
using SimYard.Protocols.Abstractions;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.Simulation;

internal sealed class RunConflictException(string message) : InvalidOperationException(message);

public sealed partial class RunManager
{
    /// <summary>每个学生纳入几台共享设备。</summary>
    private const int SharedDeviceLimit = 20;

    // 只保存正在领取的键；启动失败、请求取消和领取成功都要唤醒等待者。
    private readonly Dictionary<(int LessonId, string Student), TaskCompletionSource> _claiming = [];

    // 和 _runs 一样，只能在 _gate 内访问。审计提交前，查询不能看到半成功的课堂实例。
    private bool IsPublished(RunInstance instance) =>
        // 暂停的实例仍然对外可见：暂停只是时钟状态，不是生命周期终态。
        instance.State is RunState.Running or RunState.Paused
        && (instance.LessonId is not int id || !_claiming.ContainsKey((id, instance.OwnerId)));

    internal async Task<(RunInstance Run, bool Reused)> ClaimAsync(
        LessonPublication lesson,
        string student,
        AuditService audit,
        ExperimentLedger ledger,
        DeviceGroupService? deviceGroups,
        string? sourceIp,
        CancellationToken cancellationToken)
    {
        (int, string) key = (lesson.Id, student);
        TaskCompletionSource signal;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task pending;
            lock (_gate)
            {
                if (!_claiming.TryGetValue(key, out TaskCompletionSource? other))
                {
                    RunInstance? current = _runs.Values.FirstOrDefault(run =>
                        run.LessonId == lesson.Id && run.OwnerId == student);
                    if (current is not null)
                    {
                        if (current.State != RunState.Running)
                        {
                            throw new RunConflictException("原实例正在停止，请稍后重新领取。");
                        }

                        return (current, true);
                    }

                    signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _claiming.Add(key, signal);
                    break;
                }

                pending = other.Task;
            }

            // 仅等待同一课次的本人请求；取消一个等待者不会取消其他人的启动。
            await pending.WaitAsync(cancellationToken);
        }

        try
        {
            SceneTemplate template = JsonSerializer.Deserialize<SceneTemplate>(
                lesson.SnapshotJson, SceneTemplateSerializer.Options)
                ?? throw new SceneValidationException("课程快照为空。");

            // 课次发布的是场景；学生领取时把分给自己的设备接上去。
            // 设备不进课次快照：快照是教师冻结的场景，设备是每个学生自己的那几台。
            IReadOnlyList<ModbusPartition> partitions = [];
            IReadOnlyList<RunDeviceGroup> deviceGroupMetadata = [];
            if (deviceGroups is not null)
            {
                IReadOnlyList<AssembledDeviceGroupInput> groups = await deviceGroups.BuildAsync(
                    student, SharedDeviceLimit, null, cancellationToken);
                (template, partitions, deviceGroupMetadata) = DeviceSceneComposer.Compose(template, groups);
            }

            RunInstance run = await StartNewAsync(
                student, lesson.Title, template, lesson, partitions, deviceGroupMetadata, cancellationToken);
            try
            {
                // 一次领取的审计与尝试共用事务。重试复用上面的活动实例，不追加尝试；
                // 停止回收后再领取会分配新 runId，旧证据仍按原 runId 查询。
                await run.CommitAttemptAsync(async () =>
                {
                    await using IDbContextTransaction transaction = await audit.BeginTransactionAsync(cancellationToken);
                    await audit.RecordAsync("run.create", student, "run", run.Id,
                        $"课次 {lesson.Id}，端口 {run.Port}", sourceIp, cancellationToken);
                    await audit.RecordAsync("lesson.claim", student, "lesson", lesson.Id.ToString(),
                        $"实例 {run.Id}，场景 {lesson.SnapshotHash}", sourceIp, cancellationToken);
                    // 每次领取都记一条尝试：课堂总览据此显示谁领了、什么时候结束的。
                    // 证据与复核仍然只对带实验类型的课次开放。
                    await ledger.StartAsync(run.Id, lesson.Id, student, lesson.SnapshotHash, cancellationToken);

                    await transaction.CommitAsync(cancellationToken);
                }, cancellationToken);
                return (run, false);
            }
            catch
            {
                await run.StopAsync();
                throw;
            }
        }
        finally
        {
            lock (_gate)
            {
                _claiming.Remove(key);
            }

            signal.SetResult();
        }
    }
}
