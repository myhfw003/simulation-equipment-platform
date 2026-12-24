using System.Text.Json;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Host.Devices;
using SimYard.Host.Scenes;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;
using SimYard.Protocols.Mqtt;
using SimYard.Storage;
using SimYard.Scenes;

namespace SimYard.Host.Api;

/// <summary>
/// 运行实例的 REST 接口。契约见 <c>docs/02-架构设计.md</c> §7.1。
/// </summary>
public static class RunsApi
{
    /// <summary>把运行实例接口挂到应用上。</summary>
    public static void MapRunEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/runs");

        group.MapGet("/", List);
        // 跨节点汇总：按节点登记的其他节点 API 地址拉取实例列表并合并（节点间不共享内存状态）。
        group.MapGet("/cluster", ClusterList);
        group.MapGet("/cluster/remote", ClusterRemoteRuns).AllowAnonymous();
        group.MapGet("/{runId}", Get);
        group.MapGet("/{runId}/connection-info", GetConnectionInfo);
        group.MapGet("/{runId}/endpoints", GetEndpoints);
        group.MapGet("/{runId}/wiring", GetWiring);
        group.MapGet("/{runId}/guide", GetGuide);
        group.MapGet("/{runId}/access", GetAccess);
        group.MapPost("/{runId}/same-subnet", SetSameSubnet);
        group.MapPost("/{runId}/connection-token", IssueConnectionToken);
        group.MapDelete("/{runId}/connection-token", RevokeConnectionToken);
        group.MapPost("/{runId}/stop", Stop);
        group.MapPost("/{runId}/activate", Activate);
        group.MapPost("/{runId}/deactivate", Deactivate);
        group.MapGet("/{runId}/snapshot", GetSnapshot);
        group.MapPost("/{runId}/pause", Pause);
        group.MapPost("/{runId}/resume", Resume);
        group.MapPost("/{runId}/step", Step);
        group.MapPost("/{runId}/speed", SetSpeed);
        group.MapPost("/{runId}/tags/{componentId}/{tagName}/write", WriteTag);
        group.MapPost("/{runId}/faults", InjectFault);
        group.MapDelete("/{runId}/faults/{componentId}/{tagName}", ClearFault);
        // 故障真值只给教师与管理员；学生只看现象。
        group.MapGet("/{runId}/faults", GetFaults);
        // 实例级写开关：关掉时整个实例是只读工位。
        group.MapPost("/{runId}/write-enabled", SetWriteEnabled);
        // 设备档案：教师巡视时看得到每个点位背后是哪台设备。
        group.MapGet("/{runId}/devices", GetDevices);
        // 协议调试：预览一帧 Modbus 读取，与 MQTT 遥测样例。
        group.MapPost("/{runId}/debug/modbus-read", PreviewModbusRead);
        group.MapGet("/{runId}/debug/mqtt-sample", GetMqttSample);
        // 点位历史：每仿真秒一帧，内存保留最近 30 分钟。
        group.MapGet("/{runId}/history", GetHistory);
        group.MapPost("/batch/activate", BatchActivate);
        group.MapPost("/batch/stop", BatchStop);
        group.MapPost("/batch/connection-info", BatchConnectionInfo);
    }

    /// <summary>
    /// 连接指南：地址、站号、点表与可复制的客户端代码。
    /// </summary>
    /// <remarks>
    /// 只给归属者：里面有 MQTT 用户名。示例代码里不含口令，
    /// 口令仍从连接信息接口单独取。
    /// </remarks>
    private static async Task<IResult> GetGuide(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        ConnectionGuideService guides)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!await MayUseAsync(scenes, run, owner))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(guides.Build(run, manager.ModbusPublicHost, manager.MqttPublicHost));
    }

    /// <summary>实例的接入方式：同网段放行开关、令牌状态与受信任网段。</summary>
    private static async Task<IResult> GetAccess(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        return Results.Ok(Access(run, manager));
    }

    /// <summary>开关「同网段放行」。</summary>
    /// <remarks>
    /// 打开这个口子，语义上就是「同网段的学生机可以直接连上来了」，
    /// 所以顺手把端口也打开——不然开关亮着却连不上，比不开还费解。
    /// </remarks>
    private static async Task<IResult> SetSameSubnet(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken,
        SameSubnetRequest? request)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        string? actor = CurrentUserResolver.Resolve(context);
        bool enabled = request?.Enabled ?? false;
        run.SetSameSubnetAllowed(enabled);

        if (enabled)
        {
            try
            {
                await run.EnsureListeningAsync();
            }
            catch (InvalidOperationException exception)
            {
                return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
            }
        }

        await audit.RecordAsync(
            enabled ? "run.samesubnet.enable" : "run.samesubnet.disable",
            actor,
            "run",
            run.Id,
            enabled ? "放行受信任网段" : "收回受信任网段",
            SourceIp(context),
            cancellationToken);

        return Results.Ok(Access(run, manager));
    }

    /// <summary>签发连接令牌。明文只在这里返回一次。</summary>
    /// <remarks>
    /// 服务端只留哈希，所以明文丢了没法找回，只能重新签发。
    /// 审计里只记「签发过」，不记令牌本身。
    /// </remarks>
    private static async Task<IResult> IssueConnectionToken(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        string? actor = CurrentUserResolver.Resolve(context);
        string token = run.IssueConnectionToken();

        await audit.RecordAsync("run.token.issue", actor, "run", run.Id,
            "签发连接令牌", SourceIp(context), cancellationToken);

        return Results.Ok(new ConnectionTokenDto(run.Id, token, run.ConnectionTokenCreatedAt!.Value));
    }

    /// <summary>作废连接令牌。已经换到准入的来源 IP 不受影响。</summary>
    private static async Task<IResult> RevokeConnectionToken(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        string? actor = CurrentUserResolver.Resolve(context);
        bool existed = run.RevokeConnectionToken();

        await audit.RecordAsync("run.token.revoke", actor, "run", run.Id,
            existed ? "作废连接令牌" : "本来就没有令牌", SourceIp(context), cancellationToken);

        return Results.Ok(Access(run, manager));
    }

    private static RunAccessDto Access(RunInstance run, RunManager manager) => new(
        run.Id,
        run.SameSubnetAllowed,
        run.HasConnectionToken,
        run.ConnectionTokenCreatedAt,
        manager.Trusted.Describe(),
        run.Context.WriteAllowed);

    /// <summary>取本人可用���实例；不可见时给出 401 / 404 / 403。</summary>
    /// <remarks>
    /// 「本人可用」= 归属者，或共享实例的参与者。参与者与创建者同权：
    /// 凭据、接线单、写入与时钟都拿得到。教师巡视仍只到状态层，不到凭据层。
    /// </remarks>
    private static async Task<(RunInstance? Run, IResult? Failure)> OwnedRunAsync(
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        string runId)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return (null, Results.Unauthorized());
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return (null, Results.NotFound());
        }

        if (!await MayUseAsync(scenes, run, owner))
        {
            return (null, Results.StatusCode(StatusCodes.Status403Forbidden));
        }

        return (run, null);
    }

    /// <summary>归属者，或者共享实例的参与者。</summary>
    private static async Task<bool> MayUseAsync(
        SceneService scenes,
        RunInstance run,
        string userName)
    {
        if (run.OwnerId.Equals(userName, StringComparison.Ordinal))
        {
            return true;
        }

        return await scenes.IsParticipantAsync(run.Id, userName);
    }

    private static ClockDto Clock(RunInstance run) => new(
        run.Id,
        run.State.ToString(),
        run.Speed,
        run.IsPaused,
        run.ElapsedSeconds,
        run.Engine.StepSeconds,
        run.Engine.SimTime);

    /// <summary>
    /// 取实例快照：点位当前值与质量。
    /// </summary>
    /// <remarks>
    /// 归属者照常取；教师与管理员也能读任意实例——巡视要看到点位值，
    /// 给学生实例注入故障也要先知道组件与点名。这仍然只到只读层：
    /// 写入、时钟、凭据与接线单仍归归属者。
    /// </remarks>
    private static async Task<IResult> GetSnapshot(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        bool mayViewAll = CurrentUserResolver.Role(context) is { } role && LessonAccess.CanViewAllInstances(role);
        if (!await MayUseAsync(scenes, run, owner) && !mayViewAll)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(RunSnapshots.Build(run));
    }

    private static async Task<IResult> Pause(
        string runId, HttpContext context, RunManager manager, SceneService scenes, AuditService audit)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        run.PauseClock();
        _ = audit.RecordAsync("run.pause", CurrentUserResolver.Resolve(context), "run", run.Id,
            $"仿真停在 {run.Engine.SimTime:O}", context.Connection.RemoteIpAddress?.ToString(),
            context.RequestAborted);
        return Results.Ok(Clock(run));
    }

    private static async Task<IResult> Resume(
        string runId, HttpContext context, RunManager manager, SceneService scenes, AuditService audit)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        run.ResumeClock();
        _ = audit.RecordAsync("run.resume", CurrentUserResolver.Resolve(context), "run", run.Id, null,
            context.Connection.RemoteIpAddress?.ToString(), context.RequestAborted);
        return Results.Ok(Clock(run));
    }

    /// <summary>单步推进。请求体可选：带 <c>{steps}</c> 就按指定步数走，不带就走一步。</summary>
    /// <remarks>
    /// 请求体在这里手动读，不用模型绑定：一旦声明了体参数，最小 API 会按 Content-Type
    /// 匹配路由——不带 Content-Type 的 POST 直接判为路由不匹配（404），
    /// 与文档里「{steps} 可选」对不上。
    /// </remarks>
    private static async Task<IResult> Step(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        int steps = 1;
        if (HasBody(context.Request))
        {
            try
            {
                StepRequest? request = await context.Request
                    .ReadFromJsonAsync<StepRequest>(context.RequestAborted);
                steps = request?.Steps ?? 1;
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    detail: "请求体格式不对，应当是 {steps} 的 JSON。");
            }
        }

        if (steps is < 1 or > 1000)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "单步步数需在 1~1000 之间。");
        }

        double before = run.ElapsedSeconds;
        run.StepClock(steps);
        // 单步由推进任务异步执行：等这一步真正走完再回状态，界面上的时钟才是准的。
        for (int attempt = 0; attempt < 50 && run.ElapsedSeconds <= before; attempt++)
        {
            await Task.Delay(10, context.RequestAborted);
        }

        _ = audit.RecordAsync("run.step", CurrentUserResolver.Resolve(context), "run", run.Id, $"推进 {steps} 步",
            context.Connection.RemoteIpAddress?.ToString(), context.RequestAborted);
        return Results.Ok(Clock(run));
    }

    // 有请求体才去读它。空请求体读出来是空串，交给 JSON 解析只会得到一个没意义的错误。
    private static bool HasBody(HttpRequest request) =>
        request.ContentLength is > 0 || request.Headers.ContainsKey("Transfer-Encoding");

    private static async Task<IResult> SetSpeed(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        SpeedRequest? request)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        double speed = request?.Speed ?? 1;
        if (double.IsNaN(speed) || speed is < 0.1 or > 60)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "倍速需在 0.1~60 之间。");
        }

        run.SetClockSpeed(speed);
        _ = audit.RecordAsync("run.speed", CurrentUserResolver.Resolve(context), "run", run.Id, $"倍速 {speed}",
            context.Connection.RemoteIpAddress?.ToString(), context.RequestAborted);
        return Results.Ok(Clock(run));
    }

    private static async Task<IResult> WriteTag(
        string runId,
        string componentId,
        string tagName,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        WriteTagRequest? request,
        CancellationToken cancellationToken)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        // 只读工位：写开关关着时谁都别改设备。
        if (!run.Context.WriteAllowed)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status403Forbidden,
                detail: "该实例当前是只读的：写开关关着，执行器不接受写入。");
        }

        if (request is null || !double.IsFinite(request.Value))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "写入值必须是有限数。");
        }

        if (!run.Engine.TryGetTag(componentId, tagName, out Tag? tag))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "点位不存在。");
        }

        if (tag.Access == TagAccess.Read)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "该点位是只读测量值，不能写入。");
        }

        if (request.Value < tag.Min || request.Value > tag.Max)
        {
            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                detail: $"超出点位量程（{tag.Min}~{tag.Max}{tag.Unit}）。");
        }

        if (!run.Engine.TryWriteBatch([new TagWriteCommand(componentId, tagName, request.Value, "web")]))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "写入被拒绝。");
        }

        await audit.RecordAsync("run.tag.write", CurrentUserResolver.Resolve(context), "run", runId,
            $"{componentId}.{tagName} 写入 {request.Value}", SourceIp(context), cancellationToken);

        return Results.Ok(new TagValueDto(
            componentId, tagName, request.Value, TagQuality.Good.ToString(), run.Engine.SimTime));
    }

    /// <summary>
    /// 故障真值：故障规则清单。只给教师与管理员。
    /// </summary>
    /// <remarks>
    /// 学生看不到教师什么时候动了手脚，才能练出「凭数据判断哪台设备出了问题」的能力。
    /// 学生看到的是现象：质量戳变了、读数不更新了、趋势不对。
    /// </remarks>
    private static async Task<IResult> GetFaults(
        string runId,
        HttpContext context,
        RunManager manager)
    {
        string? viewer = CurrentUserResolver.Resolve(context);
        if (viewer is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (CurrentUserResolver.Role(context) is not { } role || !LessonAccess.CanViewAllInstances(role))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        List<FaultDto> faults = run.Engine.Faults
            .Select(rule => new FaultDto(
                rule.ComponentId,
                rule.TagName,
                rule.Kind.ToString().ToLowerInvariant(),
                rule.StartSeconds,
                rule.EndSeconds,
                rule.Magnitude,
                0))
            .ToList();

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(faults);
    }

    /// <summary>
    /// 实例级写开关。关掉时整个实例变只读工位。
    /// </summary>
    /// <remarks>
    /// 只读工位是教师演示「多组学生共看一份设备、但谁都别动」用的：
    /// 凭据照发，程序照连，但执行器不接受写入。
    /// </remarks>
    private static async Task<IResult> SetWriteEnabled(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken,
        WriteEnabledRequest? request)
    {
        (RunInstance? run, IResult? failure) = await OwnedRunAsync(context, manager, scenes, runId);
        if (run is null)
        {
            return failure!;
        }

        bool enabled = request?.Enabled ?? true;
        manager.SetWriteEnabled(runId, enabled);

        await audit.RecordAsync(
            enabled ? "run.write.enabled" : "run.write.disabled",
            CurrentUserResolver.Resolve(context),
            "run",
            runId,
            enabled ? "允许写入" : "改为只读工位",
            SourceIp(context),
            cancellationToken);

        return Results.Ok(Access(run, manager));
    }

    /// <summary>
    /// 设备档案：实例里有哪些设备，各是什么型号、什么序列号。
    /// </summary>
    /// <remarks>
    /// 教师巡视时要知道每个点位背后是哪台设备。归属者与参与者照常能看。
    /// </remarks>
    private static async Task<IResult> GetDevices(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes)
    {
        string? viewer = CurrentUserResolver.Resolve(context);
        if (viewer is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        bool mayViewAll = CurrentUserResolver.Role(context) is { } role && LessonAccess.CanViewAllInstances(role);
        if (!await MayUseAsync(scenes, run, viewer) && !mayViewAll)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        List<RunDeviceDto> devices = run.DeviceGroups
            .SelectMany(group => group.Devices)
            .Select(device => new RunDeviceDto(
                device.ComponentId,
                device.SerialNumber,
                device.Type,
                device.DisplayName,
                device.Manufacturer,
                device.Model))
            .ToList();

        return Results.Ok(devices);
    }

    /// <summary>
    /// 注入故障：教师现场给某个学生的实例制造故障，学生据此排查。
    /// </summary>
    /// <remarks>
    /// 注入的起点是当前的仿真时刻，所以复现同一堂课时要按记录的仿真秒数重新注入。
    /// 每次注入都记审计，事后能查清是谁在什么时候动了哪台设备。
    /// </remarks>
    private static async Task<IResult> InjectFault(
        string runId,
        HttpContext context,
        RunManager manager,
        AuditService audit,
        FaultInjectionRequest? request,
        CancellationToken cancellationToken)
    {
        string? viewer = CurrentUserResolver.Resolve(context);
        if (viewer is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (CurrentUserResolver.Role(context) is not { } role
            || !LessonAccess.CanInjectFault(role, viewer, run.OwnerId))
        {
            await audit.RecordAsync("run.fault.denied", viewer, "run", runId,
                "无权注入故障", SourceIp(context), cancellationToken);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (request is null
            || string.IsNullOrWhiteSpace(request.ComponentId)
            || string.IsNullOrWhiteSpace(request.TagName)
            || !Enum.TryParse(request.Kind, ignoreCase: true, out FaultKind kind))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "故障种类或点位无效。");
        }

        if (!double.IsFinite(request.Magnitude)
            || (request.DurationSeconds is { } duration && (!double.IsFinite(duration) || duration <= 0)))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "故障幅度或时长无效。");
        }

        double start = run.ElapsedSeconds;
        double end = request.DurationSeconds is { } span ? start + span : double.MaxValue;
        FaultRule rule = new(request.ComponentId, request.TagName, kind, start, end, request.Magnitude, request.Seed);
        try
        {
            run.Engine.AddFault(rule);
        }
        catch (InvalidOperationException exception)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: exception.Message);
        }

        await audit.RecordAsync("run.fault.inject", viewer, "run", runId,
            $"{request.ComponentId}.{request.TagName} {kind.ToString().ToLowerInvariant()}，仿真 {start:F1} 秒起",
            SourceIp(context), cancellationToken);

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new FaultDto(
            request.ComponentId, request.TagName, kind.ToString().ToLowerInvariant(),
            start, end, request.Magnitude, start));
    }

    /// <summary>撤掉某个组件某点位的全部故障。学生本人或教师都能撤。</summary>
    private static async Task<IResult> ClearFault(
        string runId,
        string componentId,
        string tagName,
        HttpContext context,
        RunManager manager,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? viewer = CurrentUserResolver.Resolve(context);
        if (viewer is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (CurrentUserResolver.Role(context) is not { } role
            || !LessonAccess.CanInjectFault(role, viewer, run.OwnerId))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        bool cleared = run.Engine.ClearFaults(componentId, tagName);
        await audit.RecordAsync(cleared ? "run.fault.clear" : "run.fault.clear.miss",
            viewer, "run", runId, $"{componentId}.{tagName}", SourceIp(context), cancellationToken);

        return cleared
            ? Results.Ok(new FaultDto(componentId, tagName, "none", 0, 0, 0, run.ElapsedSeconds))
            : Results.NotFound();
    }

    /// <summary>
    /// 跨节点汇总列表：本节点实例 + 逐个询问其它节点（Cluster:Peers 配置）的 GET /api/runs。
    /// 任一节点不可达时该节点的条目留在 errors 里，不隐藏、不伪造空列表。
    /// </summary>
    private static async Task<IResult> ClusterList(
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        ClusterOptions cluster,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        bool mayViewAll = CurrentUserResolver.Role(context) is { } role && LessonAccess.CanViewAllInstances(role);
        string? ownerFilter = context.Request.Query["owner"].FirstOrDefault();
        string? statusFilter = context.Request.Query["status"].FirstOrDefault();
        List<ClusterRunItem> items = [];
        List<ClusterNodeError> errors = [];

        IEnumerable<RunInstance> local = mayViewAll ? manager.ListAll() : manager.ListFor(owner);
        foreach (RunInstance run in local)
        {
            if (!string.IsNullOrWhiteSpace(ownerFilter) && !run.OwnerId.Equals(ownerFilter, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(statusFilter) && !run.State.ToString().Equals(statusFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            items.Add(new ClusterRunItem(manager.NodeId, manager.PublicApiUrl, run.Id, run.Name, run.OwnerId,
                run.State.ToString(), run.CreatedAt, run.Engine.SimTime.ToString("O")));
        }

        foreach (ClusterPeer peer in cluster.Peers)
        {
            try
            {
                using HttpClient client = new() { BaseAddress = new Uri(peer.Url), Timeout = TimeSpan.FromSeconds(5) };
                if (!string.IsNullOrEmpty(cluster.SharedSecret))
                {
                    // 节点间接口用共享口令签名，避免复制用户 Cookie；未配置口令时只能匿名访问（开发/回环测试）。
                    client.DefaultRequestHeaders.Add("X-SimYard-Cluster", cluster.SharedSecret);
                }

                List<ClusterRemoteRun>? remote = await client.GetFromJsonAsync<List<ClusterRemoteRun>>("/api/runs/cluster/remote", cancellationToken);
                if (remote is null)
                {
                    continue;
                }

                foreach (ClusterRemoteRun run in remote)
                {
                    if (!mayViewAll && !run.OwnerId.Equals(owner, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(ownerFilter) && !run.OwnerId.Equals(ownerFilter, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(statusFilter) && !run.State.Equals(statusFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    items.Add(new ClusterRunItem(peer.NodeId, peer.Url, run.Id, run.Name, run.OwnerId, run.State,
                        run.CreatedAt, run.SimTime));
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                errors.Add(new ClusterNodeError(peer.NodeId, peer.Url, exception.Message));
            }
        }

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new ClusterRunsDto(
            manager.NodeId,
            [.. items.OrderBy(item => item.CreatedAt)],
            errors));
    }

    /// <summary>节点间取数接口：返回本节点全部实例的精简条目。仅限带共享口令的节点调用（或本机无口令配置）。</summary>
    private static async Task<IResult> ClusterRemoteRuns(
        HttpContext context,
        RunManager manager,
        ClusterOptions cluster,
        CancellationToken cancellationToken)
    {
        string? provided = context.Request.Headers["X-SimYard-Cluster"].FirstOrDefault();
        // 定长比较共享口令：普通字符串比较会按字节提前退出，能被时序差推出前缀。
        if (string.IsNullOrEmpty(cluster.SharedSecret) || !SecretComparer.Matches(cluster.SharedSecret, provided))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        List<ClusterRemoteRun> runs = [.. manager.ListAll().Select(run =>
            new ClusterRemoteRun(run.Id, run.Name, run.OwnerId, run.State.ToString(), run.CreatedAt, run.Engine.SimTime.ToString("O")))];
        context.Response.Headers.CacheControl = "private, no-store";
        await Task.CompletedTask;
        return Results.Ok(runs);
    }

    private static async Task<IResult> List(
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        // 学生看自己的实例，加上自己参与了的共享实例；教师与管理员巡视全部实例，
        // 可用 owner 参数按归属筛选。
        bool mayViewAll = CurrentUserResolver.Role(context) is { } role && LessonAccess.CanViewAllInstances(role);
        IReadOnlyList<RunInstance> runs = mayViewAll ? manager.ListAll() : manager.ListFor(owner);
        if (!mayViewAll)
        {
            // 参与者也要看得见共享实例：它不是他开的，但他在里面。
            IReadOnlyList<SceneInstanceDto> instances = await scenes.ListInstancesAsync(owner, cancellationToken);
            foreach (SceneInstanceDto instance in instances)
            {
                if (instance.OwnerId.Equals(owner, StringComparison.Ordinal))
                {
                    continue;
                }

                RunInstance? shared = manager.Find(instance.RunId);
                if (shared is not null && runs.All(run => !run.Id.Equals(shared.Id, StringComparison.Ordinal)))
                {
                    runs = [.. runs, shared];
                }
            }
        }

        if (mayViewAll)
        {
            string? ownerFilter = context.Request.Query["owner"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(ownerFilter))
            {
                runs = runs.Where(run => run.OwnerId.Equals(ownerFilter, StringComparison.Ordinal)).ToList();
            }
        }

        // 筛选：按状态（Running / Paused …）与场景 Id。
        string? statusFilter = context.Request.Query["status"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            runs = runs.Where(run => run.State.ToString().Equals(statusFilter.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        }

        string? sceneFilter = context.Request.Query["sceneId"].FirstOrDefault();
        if (int.TryParse(sceneFilter, out int sceneId))
        {
            HashSet<string> sceneRunIds = [.. await scenes.ListRunIdsBySceneAsync(sceneId, cancellationToken)];
            runs = runs.Where(run => sceneRunIds.Contains(run.Id)).ToList();
        }

        // 分页：带 skip 或 take 参数时返回 {items,total,skip,take}；否则保持旧行为返回数组。
        bool paged = context.Request.Query.ContainsKey("skip") || context.Request.Query.ContainsKey("take");
        int total = runs.Count;
        int skip = 0;
        int take = total;
        if (paged)
        {
            skip = Math.Max(0, int.TryParse(context.Request.Query["skip"].FirstOrDefault(), out int parsedSkip) ? parsedSkip : 0);
            take = int.TryParse(context.Request.Query["take"].FirstOrDefault(), out int parsedTake) ? Math.Clamp(parsedTake, 1, 200) : 50;
            runs = runs.Skip(skip).Take(take).ToList();
        }

        List<RunDetail> details = [];
        foreach (RunInstance run in runs)
        {
            details.Add(ToDetail(run, await MayUseAsync(scenes, run, owner)));
        }

        return paged
            ? Results.Ok(new RunPageDto(details, total, skip, take))
            : Results.Ok(details);
    }

    private static async Task<IResult> Get(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        // 教师与管理员可查看他人实例的状态，用于巡视与排障；凭据与接线单仍只给归属者。
        bool mayViewAll = CurrentUserResolver.Role(context) is { } role && LessonAccess.CanViewAllInstances(role);
        if (!await MayUseAsync(scenes, run, owner) && !mayViewAll)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        return Results.Ok(ToDetail(run, await MayUseAsync(scenes, run, owner)));
    }

    private static async Task<IResult> GetConnectionInfo(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!await MayUseAsync(scenes, run, owner))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        context.Response.Headers.CacheControl = "private, no-store";
        var info = run.Context.ConnectionInfo;
        // 一个实例的主站号以（网关分配的）分区为准，共享端口下各实例的站号不同。
        int unitId = run.Context.ModbusPartitions.Count > 0 ? run.Context.ModbusPartitions[0].UnitId : info.UnitId;

        return Results.Ok(new ConnectionInfoDto(
            manager.ModbusPublicHost,
            info.Port,
            unitId,
            manager.MqttPublicHost,
            info.MqttPort,
            info.MqttUserName,
            info.MqttPassword,
            info.MqttTopicPrefix,
            manager.NodeId));
    }

    /// <summary>
    /// 只给地址与端口，不给凭据。界面展示接线单时用这个接口，
    /// 免得为了显示一行地址就把口令也取回浏览器。
    /// </summary>
    private static async Task<IResult> GetEndpoints(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!await MayUseAsync(scenes, run, owner))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        context.Response.Headers.CacheControl = "private, no-store";
        RunConnectionInfo info = run.Context.ConnectionInfo;
        int unitId = run.Context.ModbusPartitions.Count > 0 ? run.Context.ModbusPartitions[0].UnitId : info.UnitId;
        return Results.Ok(new RunEndpointsDto(
            manager.ModbusPublicHost, info.Port, unitId,
            manager.MqttPublicHost, info.MqttPort, info.MqttTopicPrefix));
    }

    /// <summary>
    /// 协议调试：预览一帧 Modbus 读取。
    /// </summary>
    /// <remarks>
    /// 不连网络、不改任何点位；活用从站的同一套编解码器把请求帧与响应帧拼出来，
    /// 学生拿它对照自己程序发出的字节。
    /// </remarks>
    private static async Task<IResult> PreviewModbusRead(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        ModbusPreviewRequest? request)
    {
        string? viewer = CurrentUserResolver.Resolve(context);
        if (viewer is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!await MayUseAsync(scenes, run, viewer))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Area))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "请指定寄存器区（holding 或 coil）。");
        }

        RegisterArea area;
        try
        {
            area = request.Area.Trim().ToLowerInvariant() switch
            {
                "holding" or "holdingregister" or "4x" or "03" or "3" => RegisterArea.HoldingRegister,
                "coil" or "0x" or "01" or "1" => RegisterArea.Coil,
                _ => throw new ArgumentException(null!),
            };
        }
        catch (ArgumentException)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "寄存器区只能是 holding（保持寄存器）或 coil（线圈）。");
        }

        ModbusPreviewResult result = ModbusPreview.Read(run.Context, area, request.StartAddress, request.Quantity);
        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new ModbusPreviewDto(
            result.Ok,
            result.Error,
            result.FunctionCode,
            result.UnitId,
            result.StartAddress,
            result.Quantity,
            result.TransactionRequestHex,
            result.TransactionResponseHex,
            [.. result.Words.Select(word => (int)word)],
            [.. result.Values.Select(value => new ModbusPreviewValueDto(
                value.ComponentId,
                value.TagName,
                value.DisplayAddress,
                value.DataType,
                value.Unit,
                value.RawValue,
                value.Value,
                value.WordCount,
                value.ByteOrder))]));
    }

    /// <summary>
    /// 协议调试：一台设备的 MQTT 主题与当前遥测载荷样例。
    /// </summary>
    private static async Task<IResult> GetMqttSample(
        string runId,
        string? device,
        HttpContext context,
        RunManager manager,
        SceneService scenes)
    {
        string? viewer = CurrentUserResolver.Resolve(context);
        if (viewer is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!await MayUseAsync(scenes, run, viewer))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (string.IsNullOrWhiteSpace(device))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, detail: "请指定设备标识。");
        }

        MqttDeviceSample? sample = MqttTelemetrySample.Build(run.Context, device.Trim(), DateTimeOffset.UtcNow, run.Engine);
        if (sample is null)
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(new MqttSampleDto(
            sample.ComponentId,
            sample.GroupId,
            sample.Writable,
            sample.TelemetryTopic,
            sample.CommandTopic,
            sample.StatusTopic,
            sample.Payload));
    }

    /// <summary>
    /// 点位历史：每仿真秒一帧，保留最近 30 分钟。只读，不推进时钟、不改任何点位。
    /// </summary>
    /// <remarks>
    /// 权限与快照一致：归属者、共享参与者、教师与管理员可读。
    /// 帧里只含点位值与质量；故障规则（真值）仍只走 <c>GET /{runId}/faults</c>，学生拿不到。
    /// </remarks>
    private static async Task<IResult> GetHistory(
        string runId,
        string? format,
        HttpContext context,
        RunManager manager,
        SceneService scenes)
    {
        string? viewer = CurrentUserResolver.Resolve(context);
        if (viewer is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        bool mayViewAll = CurrentUserResolver.Role(context) is { } role && LessonAccess.CanViewAllInstances(role);
        if (!await MayUseAsync(scenes, run, viewer) && !mayViewAll)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        IReadOnlyList<SimYard.Host.Simulation.HistoryFrame> frames = run.History.Snapshot();
        context.Response.Headers.CacheControl = "private, no-store";
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            // 长表：每个点位、每一帧一行，质量另列；与 json 的帧结构等价。
            return Results.File(
                HistoryCsv.Build(run.Id, run.History.Keys, frames),
                "text/csv; charset=utf-8",
                $"history-{run.Id}.csv");
        }

        IReadOnlyList<string> keys = run.History.Keys;
        return Results.Ok(new RunHistoryDto(
            run.Id,
            run.State.ToString(),
            run.History.CapacitySeconds,
            1,
            [.. frames.Select(frame => new HistoryFrameDto(
                frame.ElapsedSeconds, frame.SimTime, ToDictionary(keys, frame.Values),
                ToDictionary(keys, frame.Qualities)))]));
    }

    private static Dictionary<string, T> ToDictionary<T>(IReadOnlyList<string> keys, T[] values)
    {
        Dictionary<string, T> result = new(keys.Count, StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            result[keys[i]] = values[i];
        }

        return result;
    }

    private static Dictionary<string, string> ToDictionary(IReadOnlyList<string> keys, byte[] qualities)
    {
        Dictionary<string, string> result = new(keys.Count, StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            result[keys[i]] = ((SimYard.Core.TagQuality)qualities[i]).ToString();
        }

        return result;
    }

    private static async Task<IResult> GetWiring(
        string runId,
        string? format,
        HttpContext context,
        RunManager manager,
        SceneService scenes)
    {
        string? user = CurrentUserResolver.Resolve(context);
        if (user is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!await MayUseAsync(scenes, run, user))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        context.Response.Headers.CacheControl = "private, no-store";
        WiringSheet sheet = WiringSheet.From(run.Context);
        return format?.ToLowerInvariant() switch
        {
            null or "json" => Results.Ok(sheet),
            "csv" => Results.File(sheet.ToCsv(), "text/csv; charset=utf-8", $"wiring-{run.Id}.csv"),
            _ => Results.Problem(detail: "点表格式仅支持 json 或 csv。", statusCode: StatusCodes.Status400BadRequest),
        };
    }

    private static async Task<IResult> Stop(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        RunInstance? instance = manager.Find(runId);
        // 参与者与创建者同权：共享实例里谁都能收摊。
        bool participant = instance is not null && await scenes.IsParticipantAsync(runId, owner);
        StopOutcome outcome = await manager.StopAsync(owner, runId, participant);
        switch (outcome)
        {
            case StopOutcome.NotOwned:
                // 对他人实例和从不存在的实例都返回 404，不泄露是否存在。
                await audit.RecordAsync("run.stop.denied", owner, "run", runId,
                    "不是本人的实例", SourceIp(context), cancellationToken);
                return Results.NotFound();
            case StopOutcome.AlreadyStopped:
                // 看门狗先停、领取中的竞态都会走到这里：这是正常操作，不是越权。
                await audit.RecordAsync("run.stop", owner, "run", runId, "实例已停止", SourceIp(context), cancellationToken);
                return Results.NoContent();
        }

        await audit.RecordAsync("run.stop", owner, "run", runId, null, SourceIp(context), cancellationToken);
        return Results.NoContent();
    }

    /// <summary>激活 Modbus 连接：开始监听，并只接受来自调用方 IP 的连接。</summary>
    private static async Task<IResult> Activate(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!await MayUseAsync(scenes, run, owner))
        {
            await audit.RecordAsync("run.activate.denied", owner, "run", runId, null, SourceIp(context), cancellationToken);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        try
        {
            if (!await run.ActivateAsync(SourceIp(context)))
            {
                return Results.NotFound();
            }
        }
        catch (InvalidOperationException exception)
        {
            return Results.Problem(exception.Message, statusCode: StatusCodes.Status409Conflict);
        }

        await audit.RecordAsync(
            "run.activate",
            owner,
            "run",
            runId,
            $"绑定 IP {SourceIp(context)}",
            SourceIp(context),
            cancellationToken);

        int activatedUnit = run.Context.ModbusPartitions.Count > 0 ? run.Context.ModbusPartitions[0].UnitId : run.Context.ConnectionInfo.UnitId;
        return Results.Ok(new ConnectionActivationDto(
            run.Id,
            run.Port,
            run.IsActivated,
            run.AllowedIp,
            activatedUnit,
            manager.NodeId));
    }

    /// <summary>撤销激活：停止监听。</summary>
    private static async Task<IResult> Deactivate(
        string runId,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        var owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        var run = manager.Find(runId);
        if (run is null)
        {
            return Results.NotFound();
        }

        if (!await MayUseAsync(scenes, run, owner))
        {
            await audit.RecordAsync("run.deactivate.denied", owner, "run", runId, null, SourceIp(context), cancellationToken);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        if (await run.DeactivateAsync())
        {
            await audit.RecordAsync("run.deactivate", owner, "run", runId, null, SourceIp(context), cancellationToken);
        }

        return Results.Ok(new ConnectionActivationDto(
            run.Id,
            run.Port,
            run.IsActivated,
            run.AllowedIp));
    }

    // 只使用宿主解析的远端地址，不直接采信客户端提供的转发头。
    /// <summary>批量激活：逐项返回结果，单项失败不影响其他实例。</summary>
    private static async Task<IResult> BatchActivate(
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        BatchRunsRequest? request = await ReadBatchRequestAsync(context, cancellationToken);
        if (request is null || request.RunIds.Count == 0)
        {
            return Results.BadRequest("请提供要激活的实例 Id 列表。");
        }

        if (request.RunIds.Count > MaxBatchSize)
        {
            return Results.BadRequest($"一次最多批量操作 {MaxBatchSize} 个实例。");
        }

        string ip = SourceIp(context);
        List<BatchActivateItem> results = [];
        int succeeded = 0;
        foreach (string runId in request.RunIds.Distinct(StringComparer.Ordinal))
        {
            RunInstance? run = manager.Find(runId);
            if (run is null)
            {
                results.Add(new BatchActivateItem(runId, false, null, null, "实例不存在"));
                continue;
            }

            if (!await MayUseAsync(scenes, run, owner))
            {
                results.Add(new BatchActivateItem(runId, false, null, null, "无权限"));
                continue;
            }

            try
            {
                if (!await run.ActivateAsync(ip))
                {
                    results.Add(new BatchActivateItem(runId, false, null, null, "实例状态不允许激活"));
                    continue;
                }
            }
            catch (InvalidOperationException exception)
            {
                results.Add(new BatchActivateItem(runId, false, null, null, exception.Message));
                continue;
            }

            int unitId = run.Context.ModbusPartitions.Count > 0
                ? run.Context.ModbusPartitions[0].UnitId
                : run.Context.ConnectionInfo.UnitId;
            results.Add(new BatchActivateItem(runId, true, run.Port, unitId, null));
            succeeded++;
        }

        await audit.RecordAsync("run.activate.batch", owner, "run", "batch",
            $"批量激活 {succeeded}/{results.Count}", ip, cancellationToken);
        return Results.Ok(results);
    }

    /// <summary>批量停止：逐项返回结果（已停止算成功）。</summary>
    private static async Task<IResult> BatchStop(
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        BatchRunsRequest? request = await ReadBatchRequestAsync(context, cancellationToken);
        if (request is null || request.RunIds.Count == 0)
        {
            return Results.BadRequest("请提供要停止的实例 Id 列表。");
        }

        if (request.RunIds.Count > MaxBatchSize)
        {
            return Results.BadRequest($"一次最多批量操作 {MaxBatchSize} 个实例。");
        }

        List<BatchStopItem> results = [];
        int succeeded = 0;
        foreach (string runId in request.RunIds.Distinct(StringComparer.Ordinal))
        {
            RunInstance? run = manager.Find(runId);
            bool participant = run is not null && await scenes.IsParticipantAsync(runId, owner);
            StopOutcome outcome = await manager.StopAsync(owner, runId, participant);
            if (outcome is StopOutcome.Stopped or StopOutcome.AlreadyStopped)
            {
                results.Add(new BatchStopItem(runId, true, null));
                succeeded++;
            }
            else
            {
                results.Add(new BatchStopItem(runId, false, "实例不存在或无权限"));
            }
        }

        await audit.RecordAsync("run.stop.batch", owner, "run", "batch",
            $"批量停止 {succeeded}/{results.Count}", SourceIp(context), cancellationToken);
        return Results.Ok(results);
    }

    /// <summary>批量导出连接信息（JSON 或 CSV），含 MQTT 凭据；仅归属者与参与者可导出各自的实例。</summary>
    private static async Task<IResult> BatchConnectionInfo(
        string? format,
        HttpContext context,
        RunManager manager,
        SceneService scenes,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        string? owner = CurrentUserResolver.Resolve(context);
        if (owner is null)
        {
            return Results.Unauthorized();
        }

        BatchRunsRequest? request = await ReadBatchRequestAsync(context, cancellationToken);
        if (request is null || request.RunIds.Count == 0)
        {
            return Results.BadRequest("请提供要导出的实例 Id 列表。");
        }

        if (request.RunIds.Count > MaxBatchSize)
        {
            return Results.BadRequest($"一次最多批量导出 {MaxBatchSize} 个实例。");
        }

        List<BatchConnectionInfoItem> items = [];
        foreach (string runId in request.RunIds.Distinct(StringComparer.Ordinal))
        {
            RunInstance? run = manager.Find(runId);
            if (run is null)
            {
                return Results.NotFound();
            }

            if (!await MayUseAsync(scenes, run, owner) && !(CurrentUserResolver.Role(context) is { } role && LessonAccess.CanViewAllInstances(role)))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var info = run.Context.ConnectionInfo;
            int unitId = run.Context.ModbusPartitions.Count > 0
                ? run.Context.ModbusPartitions[0].UnitId
                : info.UnitId;
            items.Add(new BatchConnectionInfoItem(
                run.Id, run.Name, manager.ModbusPublicHost, info.Port, unitId,
                manager.MqttPublicHost, info.MqttPort, info.MqttUserName, info.MqttPassword,
                info.MqttTopicPrefix));
        }

        await audit.RecordAsync("run.connection-info.batch", owner, "run", "batch",
            $"批量导出连接信息 {items.Count} 个实例", SourceIp(context), cancellationToken);
        context.Response.Headers.CacheControl = "private, no-store";
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            return Results.File(
                BuildConnectionCsv(items),
                "text/csv; charset=utf-8",
                "connections.csv");
        }

        return Results.Ok(items);
    }

    private const int MaxBatchSize = 200;

    private static async Task<BatchRunsRequest?> ReadBatchRequestAsync(HttpContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await context.Request.ReadFromJsonAsync<BatchRunsRequest>(cancellationToken);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static byte[] BuildConnectionCsv(IReadOnlyList<BatchConnectionInfoItem> items)
    {
        using MemoryStream stream = new();
        using (StreamWriter writer = new(stream, new System.Text.UTF8Encoding(true), leaveOpen: true) { NewLine = "\r\n" })
        {
            writer.WriteLine("runId,name,modbusHost,port,unitId,mqttHost,mqttPort,mqttUserName,mqttPassword,mqttTopicPrefix");
            foreach (BatchConnectionInfoItem item in items)
            {
                writer.WriteLine(string.Join(',', new[]
                {
                    item.RunId, item.Name, item.ModbusHost, item.Port.ToString(), item.UnitId.ToString(),
                    item.MqttHost, item.MqttPort.ToString(), item.MqttUserName ?? string.Empty,
                    item.MqttPassword ?? string.Empty, item.MqttTopicPrefix,
                }.Select(CsvCell)));
            }
        }

        return stream.ToArray();
    }

    private static string CsvCell(string text) =>
        text.Contains(',') || text.Contains('"') || text.Contains('\n')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;

    private static string SourceIp(HttpContext context)
    {
        System.Net.IPAddress? address = context.Connection.RemoteIpAddress;
        return address?.IsIPv4MappedToIPv6 == true ? address.MapToIPv4().ToString() : address?.ToString() ?? "127.0.0.1";
    }

    private static RunDetail ToDetail(RunInstance run, bool canOperate = false) => new(
        run.Id,
        run.Name,
        run.State.ToString(),
        run.OwnerId,
        run.CreatedAt,
        run.Engine.Components.Count,
        run.Engine.StepSeconds,
        run.Engine.SimTime,
        run.IsActivated,
        run.AllowedIp,
        canOperate,
        run.NodeId);

}
