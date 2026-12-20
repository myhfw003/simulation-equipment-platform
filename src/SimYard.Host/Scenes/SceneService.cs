using System.Text.Json;
using SimYard.Core;
using SimYard.Host.Contracts;
using SimYard.Host.Devices;
using SimYard.Host.Simulation;
using SimYard.Protocols.Abstractions;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.Scenes;

/// <summary>场景相关的错误。消息是给人看的，直接可以显示给用户。</summary>
public class SceneException(string message) : Exception(message);

/// <summary>场景不存在，或者不属于当前使用者。两种情况对外面表现一致，不泄露场景是否存在。</summary>
public sealed class SceneNotFoundException(string message) : SceneException(message);

/// <summary>
/// 场景：一个过程底座加若干种设备，各有不同数量。
/// </summary>
/// <remarks>
/// <para>
/// 场景本身是清单，不含具体设备。展开成实例时按清单生成设备：每台有自己的序列号、
/// 校准偏差与噪声种子，再按端子表接到过程对象上，最后排好寄存器地址。
/// </para>
/// <para>
/// 站号是设备在这次运行里的座位号，每次展开重新分配，不跟着设备走。
/// </para>
/// </remarks>
public sealed class SceneService(
    SceneRepository repository,
    DeviceRepository devices,
    DeviceLibraryService library,
    RunManager manager,
    AccountService accounts,
    RunDeclarationStore? declarations = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>一个场景里最多多少台设备。</summary>
    public const int MaxSceneDevices = 200;

    /// <summary>可用的过程底座。</summary>
    public static IReadOnlyList<string> ProcessTypes { get; } = ["GreenhouseProcess"];

    /// <summary>列出可见的场景：公开的场景库，加上自己私有的。</summary>
    public async Task<IReadOnlyList<SceneDto>> ListAsync(string ownerId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SceneRow> rows = await repository.ListVisibleAsync(ownerId, cancellationToken);
        return rows.Select(ToDto).ToList();
    }

    /// <summary>按 Id 读场景。公开的场景谁都能读。</summary>
    public async Task<SceneDto> GetAsync(int id, string ownerId, CancellationToken cancellationToken = default)
    {
        SceneRow row = await FindVisibleAsync(id, ownerId, cancellationToken);
        return ToDto(row);
    }

    /// <summary>
    /// 导出全部场景（含私有），供备份与迁移。返回的每项与 <see cref="SceneSaveRequest"/> 同形，
    /// 去掉 Id / OwnerId / 时间戳这些由服务端决定的字段，导入时直接提交即可。
    /// </summary>
    public async Task<SceneExport> ExportAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SceneRow> rows = await repository.ListAllAsync(cancellationToken);
        List<SceneExportItem> scenes = rows.Select(row =>
        {
            SceneDto dto = ToDto(row);
            return new SceneExportItem(
                dto.Name,
                dto.Description,
                dto.IsPublic,
                dto.ProcessType,
                dto.ProcessParameters,
                dto.Devices,
                dto.StartTime,
                dto.StepSeconds,
                dto.Outdoor,
                dto.Faults);
        }).ToList();
        return new SceneExport(SceneExport.CurrentSchemaVersion, DateTimeOffset.UtcNow, scenes);
    }

    /// <summary>保存场景：id 为空是新建，否则改。</summary>
    public async Task<SceneDto> SaveAsync(
        string ownerId,
        int? id,
        SceneSaveRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new SceneException("场景要有名字。");
        }

        string processType = string.IsNullOrWhiteSpace(request.ProcessType)
            ? ProcessTypes[0]
            : request.ProcessType.Trim();
        if (!ProcessTypes.Contains(processType, StringComparer.Ordinal))
        {
            throw new SceneException($"没有这个过程底座：{processType}。");
        }

        IReadOnlyList<SceneDeviceItemDto> items = Normalize(request.Devices ?? []);
        SceneOutdoorDto outdoor = NormalizeOutdoor(request.Outdoor);
        // 剧本故障引用「第几组第几台」，所以要对着设备清单校验：引用错了当场拦下，
        // 免得展开时才炸。
        IReadOnlyList<SceneFaultDto> faults = NormalizeFaults(request.Faults ?? [], items);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        SceneRow row;
        if (id is null)
        {
            row = new SceneRow
            {
                Name = request.Name.Trim(),
                Description = request.Description?.Trim() ?? string.Empty,
                OwnerId = ownerId,
                IsPublic = request.IsPublic ?? false,
                ProcessType = processType,
                ProcessJson = JsonSerializer.Serialize(request.ProcessParameters ?? Empty, JsonOptions),
                DevicesJson = JsonSerializer.Serialize(items, JsonOptions),
                OutdoorJson = JsonSerializer.Serialize(outdoor, JsonOptions),
                FaultsJson = JsonSerializer.Serialize(faults, JsonOptions),
                StartTime = request.StartTime?.Trim() ?? "08:00:00",
                StepSeconds = request.StepSeconds is > 0 ? request.StepSeconds.Value : 0.1,
                CreatedAt = now,
                UpdatedAt = now,
            };
            await repository.CreateAsync(row, cancellationToken);
        }
        else
        {
            // 只有作者能改：公开场景别人可以拿去用，但改不动。
            row = await FindOwnAsync(id.Value, ownerId, cancellationToken);
            row.Name = request.Name.Trim();
            row.Description = request.Description?.Trim() ?? string.Empty;
            if (request.IsPublic is not null)
            {
                row.IsPublic = request.IsPublic.Value;
            }
            row.ProcessType = processType;
            row.ProcessJson = JsonSerializer.Serialize(request.ProcessParameters ?? Empty, JsonOptions);
            row.DevicesJson = JsonSerializer.Serialize(items, JsonOptions);
            row.OutdoorJson = JsonSerializer.Serialize(outdoor, JsonOptions);
            row.FaultsJson = JsonSerializer.Serialize(faults, JsonOptions);
            row.StartTime = request.StartTime?.Trim() ?? row.StartTime;
            row.StepSeconds = request.StepSeconds is > 0 ? request.StepSeconds.Value : row.StepSeconds;
            row.UpdatedAt = now;
            await repository.UpdateAsync(row, cancellationToken);
        }

        return ToDto(row);
    }

    /// <summary>删除场景。</summary>
    public async Task<bool> DeleteAsync(int id, string ownerId, CancellationToken cancellationToken = default)
    {
        SceneRow row = await FindOwnAsync(id, ownerId, cancellationToken);
        bool deleted = await repository.DeleteAsync(row.Id, cancellationToken);
        if (deleted && declarations is not null)
        {
            // 场景没了，重启后没法再展开：同步删掉它的声明记录。
            await declarations.RemoveBySceneAsync(row.Id, cancellationToken);
        }

        return deleted;
    }

    /// <summary>
    /// 把场景展开成一个运行实例：生成设备、接线、排地址、起仿真。
    /// </summary>
    /// <param name="ownerId">使用者登录名。</param>
    /// <param name="sceneId">场景 Id。</param>
    /// <param name="request">实例名称、使用方式与是否保留展开明细。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<SceneInstanceDto> InstantiateAsync(
        string ownerId,
        int sceneId,
        InstantiateSceneRequest request,
        CancellationToken cancellationToken = default,
        int? historyCapacitySeconds = null)
    {
        string name = request.Name ?? string.Empty;
        SceneInstanceDto dto = await InstantiateCoreAsync(
            ownerId, sceneId, request with { Name = name, Count = 1 }, historyCapacitySeconds, null, cancellationToken);
        return dto;
    }

    /// <summary>一次批量展开的上限。</summary>
    public const int MaxBulkCount = 50;

    /// <summary>
    /// 展开一个或多个运行实例。<c>Count &gt; 1</c> 时名称按「名称-01、名称-02…」编号，
    /// 设备与实例行在同一个数据库事务里写，历史保留秒数取批量默认值（300 秒）。
    /// </summary>
    public async Task<IReadOnlyList<SceneInstanceDto>> InstantiateManyAsync(
        string ownerId,
        int sceneId,
        InstantiateSceneRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        int count = request.Count < 1 ? 1 : request.Count;
        if (count > MaxBulkCount)
        {
            throw new SceneException($"一次最多展开 {MaxBulkCount} 个实例。");
        }

        if (count == 1)
        {
            return [await InstantiateAsync(ownerId, sceneId, request, cancellationToken)];
        }

        // 先整体预检配额与网关容量，避免开一半才发现不够。
        SceneRow scene = await FindVisibleAsync(sceneId, ownerId, cancellationToken);
        string baseName = string.IsNullOrWhiteSpace(request.Name) ? scene.Name : request.Name.Trim();
        manager.EnsureCanCreate(ownerId, count, await manager.EffectiveQuotaAsync(ownerId, cancellationToken));

        List<RunInstance> started = [];
        try
        {
            List<SceneInstanceDto> results = [];
            for (int i = 1; i <= count; i++)
            {
                SceneInstanceDto dto = await InstantiateCoreAsync(
                    ownerId,
                    sceneId,
                    request with { Name = $"{baseName}-{i:00}", Count = 1 },
                    RunHistory.BulkCapacitySeconds,
                    started,
                    cancellationToken);
                results.Add(dto);
            }

            return results;
        }
        catch
        {
            // 中途失败：把已经起的实例停掉，不留半截。
            await Task.WhenAll(started.Select(run => run.StopAsync()));
            throw;
        }
    }

    private async Task<SceneInstanceDto> InstantiateCoreAsync(
        string ownerId,
        int sceneId,
        InstantiateSceneRequest request,
        int? historyCapacitySeconds,
        List<RunInstance>? started,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        // 展开公开的场景不需要是它的作者：场景库的意义就在这儿。
        SceneRow scene = await FindVisibleAsync(sceneId, ownerId, cancellationToken);
        InstantiateCoreResult result = await InstantiateCoreAsync(
            ownerId, scene, request, historyCapacitySeconds, started, null, null, cancellationToken);
        return await ToInstanceDtoAsync(result.Row, true, cancellationToken);
    }

    private async Task<InstantiateCoreResult> InstantiateCoreAsync(
        string ownerId,
        SceneRow scene,
        InstantiateSceneRequest request,
        int? historyCapacitySeconds,
        List<RunInstance>? started,
        long? declarationId,
        DateTimeOffset? createdAt,
        CancellationToken cancellationToken)
    {

        string mode = string.IsNullOrWhiteSpace(request.Mode)
            ? SceneInstanceMode.Independent
            : request.Mode.Trim();
        if (mode is not (SceneInstanceMode.Independent or SceneInstanceMode.Shared))
        {
            throw new SceneException("使用方式只能是独立副本或共享一份。");
        }

        // 共享实例一律保留展开明细：参与者要照着明细接线，少了就得重新展开。
        bool persist = request.Persist || mode == SceneInstanceMode.Shared;

        IReadOnlyList<SceneDeviceItemDto> manifest = DeserializeItems(scene.DevicesJson);
        IReadOnlyList<SceneFaultDto> faults = DeserializeFaults(scene.FaultsJson);

        // 逐组展开设备，并记住「第几组第几台」到组件 Id 的对应：剧本故障靠它落到具体设备上。
        Dictionary<(int Group, int Device), string> componentIds = [];
        Dictionary<string, int> typeCounters = [];
        List<DeviceInstanceRow> created = [];
        List<DeviceAssemblyItem> assembly = [];

        for (int groupIndex = 0; groupIndex < manifest.Count; groupIndex++)
        {
            SceneDeviceItemDto item = manifest[groupIndex];
            IReadOnlyList<DeviceInstanceRow> groupDevices;
            try
            {
                if (item.Source == SceneDeviceSource.Stock)
                {
                    // 取自库存：个体特征照抄母本，逐台参数覆盖不适用（母本的特征就是它的特征）。
                    groupDevices = await library.CreateFromStockAsync(
                        ownerId, item.Type, item.Count, item.DisplayNames, cancellationToken);
                }
                else
                {
                    groupDevices = await library.CreateBatchAsync(
                        ownerId,
                        [new DeviceBatchItem(item.Type, item.Count, item.Parameters, item.PerDevice, item.DisplayNames)],
                        cancellationToken: cancellationToken);
                }
            }
            catch (DeviceLibraryException error)
            {
                // 缺货、类型不对这类问题要说得让人能改，而不是甩一个内部异常。
                throw new SceneException(error.Message);
            }

            created.AddRange(groupDevices);
            IReadOnlyList<DeviceAssemblyItem> items = DeviceGroupService.ToItemsByShortName(
                groupDevices, typeCounters, groupIndex);
            for (int index = 0; index < items.Count; index++)
            {
                componentIds[(groupIndex, index)] = items[index].ComponentId;
            }

            assembly.AddRange(items);
        }

        await devices.MarkStateAsync(
            created.Select(row => row.Id).ToList(),
            DeviceInstanceState.Assigned,
            cancellationToken);

        // 过程底座 + 设备清单。执行器也在清单里，由端子表自动接到过程对象上。
        DeviceSceneSpec spec = BuildSpec(scene);
        DeviceGroupInput group = new(DeviceGroupService.PersonalUnitId, true, assembly);
        AssembledScene assembled = DeviceSceneAssembler.Assemble(
            spec, [group], DeviceLibraryService.Types);

        // 剧本故障落到具体设备上：场景里写的是「第几组第几台」，这里换成组件 Id。
        foreach (SceneFaultDto fault in faults)
        {
            if (!componentIds.TryGetValue((fault.GroupIndex, fault.DeviceIndex), out string? componentId))
            {
                continue;
            }

            assembled.Template.Faults.Add(new FaultTemplate
            {
                Component = componentId,
                Tag = fault.TagName,
                Kind = fault.Kind,
                StartSeconds = fault.StartSeconds,
                EndSeconds = fault.EndSeconds,
                Magnitude = fault.Magnitude,
            });
        }

        List<ModbusPartition> partitions = assembled.Groups
            .Select(item => new ModbusPartition
            {
                UnitId = item.UnitId,
                Bindings = item.Bindings,
                Writable = item.Writable,
            })
            .ToList();

        // 组件 Id 要与装配时用的那一份一致，连接指南按它把点表和设备对上。
        Dictionary<string, DeviceInstanceRow> bySerial = created.ToDictionary(
            row => row.SerialNumber, StringComparer.Ordinal);
        List<RunDevice> runDevices = assembly
            .Select(item => new RunDevice(
                item.ComponentId,
                item.SerialNumber,
                bySerial.TryGetValue(item.SerialNumber, out DeviceInstanceRow? row)
                    ? row.DisplayName
                    : item.ComponentId,
                item.Type,
                bySerial.TryGetValue(item.SerialNumber, out DeviceInstanceRow? detail)
                    ? detail.Manufacturer
                    : string.Empty,
                bySerial.TryGetValue(item.SerialNumber, out DeviceInstanceRow? model)
                    ? model.Model
                    : string.Empty))
            .ToList();

        string name = string.IsNullOrWhiteSpace(request.Name) ? scene.Name : request.Name.Trim();
        // 场景展开的实例落一条声明：宿主重启后按它从同一场景重新展开（历史与仿真进度不恢复）。
        // 恢复路径带着声明 Id 进来，不重复落声明。
        RunInstance run = await manager.CreateFromSceneAsync(
            ownerId, name, assembled.Template, partitions, [new RunDeviceGroup(
                DeviceGroupService.PersonalUnitId, true, runDevices)], scene.Id, mode, cancellationToken, historyCapacitySeconds,
            declarationId, createdAt);
        started?.Add(run);

        IReadOnlyList<SceneInstanceDeviceDetailDto> detail = BuildDetail(assembly, assembled.Groups, bySerial);

        SceneInstanceRow instance = await repository.AddInstanceAsync(new SceneInstanceRow
        {
            SceneId = scene.Id,
            Name = name,
            OwnerId = ownerId,
            Mode = mode,
            RunId = run.Id,
            DevicesJson = JsonSerializer.Serialize(
                created.Select(row => new SceneInstanceDeviceDto(
                    row.SerialNumber, row.Type, row.DisplayName)).ToList(),
                JsonOptions),
            PersistExpansion = persist,
            ExpansionJson = persist ? JsonSerializer.Serialize(detail, JsonOptions) : "[]",
            CreatedAt = DateTimeOffset.UtcNow,
        }, cancellationToken);

        return new InstantiateCoreResult(run, instance);
    }

    /// <summary>
    /// 声明式恢复：按声明记录从原场景重新展开一个实例（名称、归属、使用方式照旧；仿真从起点重跑，历史不恢复）。
    /// 场景已不存在时抛 <see cref="SceneNotFoundException"/>，由恢复循环移除该声明。
    /// </summary>
    public async Task<RunInstance> RestoreFromDeclarationAsync(RunDeclarationRow declaration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        SceneRow scene = await repository.FindAsync(declaration.SceneId, cancellationToken)
            ?? throw new SceneNotFoundException($"场景 {declaration.SceneId} 已不存在，跳过恢复。");
        string mode = string.IsNullOrWhiteSpace(declaration.Mode) ? SceneInstanceMode.Independent : declaration.Mode;

        InstantiateSceneRequest request = new(declaration.Name, mode, Persist: true);
        InstantiateCoreResult result = await InstantiateCoreAsync(
            declaration.OwnerId,
            scene,
            request,
            RunHistory.BulkCapacitySeconds,
            started: null,
            declarationId: declaration.Id,
            createdAt: declaration.CreatedAt,
            cancellationToken);
        return result.Run;
    }

    /// <summary>展开结果：运行实例与落库的场景实例行。</summary>
    private readonly record struct InstantiateCoreResult(RunInstance Run, SceneInstanceRow Row);

    /// <summary>
    /// 生成或轮换共享实例的邀请码。
    /// </summary>
    /// <remarks>
    /// 邀请码明文只在这一次返回，库里只留哈希——丢了就重新生成一个。
    /// </remarks>
    public async Task<SceneInviteDto> InviteAsync(
        string ownerId,
        int instanceId,
        CancellationToken cancellationToken = default)
    {
        SceneInstanceRow row = await FindOwnInstanceAsync(instanceId, ownerId, cancellationToken);
        if (row.Mode != SceneInstanceMode.Shared)
        {
            throw new SceneException("只有共享实例才需要邀请码。");
        }

        string code = NewInviteCode();
        row.InviteCodeHash = HashCode(code);
        await repository.SaveInstanceAsync(row, cancellationToken);
        return new SceneInviteDto(row.Id, code, DeserializeParticipants(row.ParticipantsJson).Count);
    }

    /// <summary>凭邀请码加入共享实例。</summary>
    public async Task<SceneInstanceDto> JoinAsync(
        string userName,
        int instanceId,
        string code,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        SceneInstanceRow row = await repository.FindInstanceAsync(instanceId, cancellationToken)
            ?? throw new SceneNotFoundException("没有这个场景实例。");
        if (row.Mode != SceneInstanceMode.Shared)
        {
            throw new SceneException("这个实例不是共享的。");
        }

        if (!row.OwnerId.Equals(userName, StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(row.InviteCodeHash)
                || !string.Equals(HashCode(code.Trim()), row.InviteCodeHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new SceneException("邀请码不对。");
            }

            List<string> participants = DeserializeParticipants(row.ParticipantsJson);
            if (!participants.Contains(userName, StringComparer.Ordinal))
            {
                participants.Add(userName);
                row.ParticipantsJson = JsonSerializer.Serialize(participants, JsonOptions);
                await repository.SaveInstanceAsync(row, cancellationToken);
            }
        }

        return await ToInstanceDtoAsync(row, manager.Find(row.RunId) is not null, cancellationToken);
    }

    /// <summary>只凭邀请码加入共享实例。用户不必先知道实例号。</summary>
    public async Task<SceneInstanceDto> JoinByCodeAsync(
        string userName,
        string code,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        string trimmed = code.Trim();
        if (trimmed.Length == 0)
        {
            throw new SceneException("请填写邀请码。");
        }

        string hash = HashCode(trimmed);
        IReadOnlyList<SceneInstanceRow> shared = await repository.ListSharedAsync(cancellationToken);
        SceneInstanceRow? match = shared.FirstOrDefault(instance =>
            !string.IsNullOrEmpty(instance.InviteCodeHash)
            && string.Equals(instance.InviteCodeHash, hash, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            throw new SceneException("邀请码不对。");
        }

        return await JoinAsync(userName, match.Id, trimmed, cancellationToken);
    }

    /// <summary>列出共享实例的参与者。</summary>
    public async Task<IReadOnlyList<SceneParticipantDto>> ListParticipantsAsync(
        int instanceId,
        string userName,
        CancellationToken cancellationToken = default)
    {
        SceneInstanceRow row = await repository.FindInstanceAsync(instanceId, cancellationToken)
            ?? throw new SceneNotFoundException("没有这个场景实例。");
        if (!row.OwnerId.Equals(userName, StringComparison.Ordinal) && !IsParticipant(row, userName))
        {
            throw new SceneNotFoundException("没有这个场景实例。");
        }

        return await DescribeParticipantsAsync(row, cancellationToken);
    }

    /// <summary>
    /// 这个人是不是这个运行实例的参与者。
    /// </summary>
    /// <remarks>
    /// 运行实例的接口要判「归属者或参与者」，参与者名单在数据库里，所以要查一次。
    /// </remarks>
    public async Task<bool> IsParticipantAsync(
        string runId,
        string userName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(userName))
        {
            return false;
        }

        SceneInstanceRow? row = await repository.FindInstanceByRunAsync(runId, cancellationToken);
        return row is not null && IsParticipant(row, userName);
    }

    /// <summary>列出某人的场景实例。</summary>
    public async Task<IReadOnlyList<SceneInstanceDto>> ListInstancesAsync(
        string ownerId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SceneInstanceRow> rows = await repository.ListAllInstancesAsync(cancellationToken);
        List<SceneInstanceDto> result = [];
        foreach (SceneInstanceRow row in rows)
        {
            // 归属者与参与者都能看见这个实例。
            if (!row.OwnerId.Equals(ownerId, StringComparison.Ordinal) && !IsParticipant(row, ownerId))
            {
                continue;
            }

            result.Add(await ToInstanceDtoAsync(row, manager.Find(row.RunId) is not null, cancellationToken));
        }

        return result;
    }

    /// <summary>某个场景下展开过的实例 RunId（供实例列表按场景筛选；可见性仍由调用方按实例判断）。</summary>
    public async Task<IReadOnlyList<string>> ListRunIdsBySceneAsync(int sceneId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SceneInstanceRow> rows = await repository.ListAllInstancesAsync(cancellationToken);
        return rows.Where(row => row.SceneId == sceneId)
            .Select(row => row.RunId)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>按 Id 读场景实例。归属者与参与者都能读。</summary>
    public async Task<SceneInstanceDto> GetInstanceAsync(
        int id,
        string ownerId,
        CancellationToken cancellationToken = default)
    {
        SceneInstanceRow row = await repository.FindInstanceAsync(id, cancellationToken)
            ?? throw new SceneNotFoundException("没有这个场景实例。");
        if (!row.OwnerId.Equals(ownerId, StringComparison.Ordinal) && !IsParticipant(row, ownerId))
        {
            throw new SceneNotFoundException("这个场景实例不属于你。");
        }

        return await ToInstanceDtoAsync(row, manager.Find(row.RunId) is not null, cancellationToken);
    }

    /// <summary>场景的过程底座：温室骨架，加上场景里覆盖的过程参数、室外条件与起始时刻。</summary>
    private static DeviceSceneSpec BuildSpec(SceneRow scene)
    {
        DeviceSceneSpec spec = GreenhouseDeviceScene.Create(scene.Name);
        Dictionary<string, double> parameters = spec.ProcessParameters.ToDictionary(
            pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        foreach ((string name, double value) in DeserializeParameters(scene.ProcessJson))
        {
            parameters[name] = value;
        }

        return new DeviceSceneSpec
        {
            Name = scene.Name,
            StepSeconds = scene.StepSeconds,
            StartTime = scene.StartTime,
            Outdoor = ToOutdoor(spec.Outdoor, DeserializeOutdoor(scene.OutdoorJson)),
            ProcessType = scene.ProcessType,
            ProcessParameters = parameters,
            // 执行器由场景的设备清单给出，过程底座不再自带，避免同一台设备出现两次。
            Actuators = [],
        };
    }

    /// <summary>
    /// 展开明细：每台设备在这次展开里的样子。
    /// </summary>
    /// <remarks>
    /// 明细按快照存：场景之后怎么改都不影响这里。学生照着明细接线，
    /// 教师照着明细讲地址，两边看到的是同一份。
    /// </remarks>
    private static IReadOnlyList<SceneInstanceDeviceDetailDto> BuildDetail(
        IReadOnlyList<DeviceAssemblyItem> assembly,
        IReadOnlyList<AssembledDeviceGroup> groups,
        IReadOnlyDictionary<string, DeviceInstanceRow> bySerial)
    {
        List<SceneInstanceDeviceDetailDto> detail = [];
        foreach (DeviceAssemblyItem item in assembly)
        {
            AssembledDeviceGroup? group = groups.FirstOrDefault(candidate =>
                candidate.ComponentIds.Contains(item.ComponentId, StringComparer.Ordinal));
            if (group is null)
            {
                continue;
            }

            bySerial.TryGetValue(item.SerialNumber, out DeviceInstanceRow? row);
            detail.Add(new SceneInstanceDeviceDetailDto(
                item.SerialNumber,
                item.Type,
                row?.DisplayName ?? item.ComponentId,
                item.ComponentId,
                row?.Manufacturer ?? string.Empty,
                row?.Model ?? string.Empty,
                group.UnitId,
                SegmentsFor(item, group.Bindings),
                DeviceLibraryService.ParseCalibration(row?.CalibrationJson),
                item.Parameters));
        }

        return detail;
    }

    /// <summary>一台设备占的地址段：按区分组，同一区里地址连续。</summary>
    private static IReadOnlyList<SceneAddressSegmentDto> SegmentsFor(
        DeviceAssemblyItem item,
        IReadOnlyList<RegisterBinding> bindings)
    {
        List<RegisterBinding> own = bindings
            .Where(binding => binding.ComponentId == item.ComponentId)
            .ToList();
        if (own.Count == 0)
        {
            return [];
        }

        List<SceneAddressSegmentDto> segments = [];
        foreach (IGrouping<RegisterArea, RegisterBinding> area in own.GroupBy(binding => binding.Area))
        {
            List<RegisterBinding> ordered = area.OrderBy(binding => binding.StartAddress).ToList();
            int width = WidthOf(ordered[^1], item.Tags);
            int span = ordered[^1].StartAddress - ordered[0].StartAddress + width;
            segments.Add(new SceneAddressSegmentDto(
                AreaName(area.Key),
                ordered[0].DisplayAddress,
                span));
        }

        return segments;
    }

    /// <summary>一个点位占多少字。点位定义查不到时按一个字算，不让明细整条失败。</summary>
    private static int WidthOf(RegisterBinding binding, IReadOnlyList<DeviceTagDescriptor> tags)
    {
        DeviceTagDescriptor? tag = tags.FirstOrDefault(item =>
            string.Equals(item.Name, binding.TagName, StringComparison.OrdinalIgnoreCase));
        if (tag is null || !Enum.TryParse(tag.DataType, ignoreCase: true, out DataType dataType))
        {
            return 1;
        }

        return RegisterBinding.WordCount(dataType);
    }

    /// <summary>寄存器区的名字。</summary>
    private static string AreaName(RegisterArea area) => area switch
    {
        RegisterArea.Coil => "coil",
        RegisterArea.DiscreteInput => "discrete",
        RegisterArea.InputRegister => "input",
        RegisterArea.HoldingRegister => "holding",
        _ => area.ToString(),
    };

    /// <summary>校验设备清单：类型要存在，数量要是正整数，总数不能超限。</summary>
    private static IReadOnlyList<SceneDeviceItemDto> Normalize(IReadOnlyList<SceneDeviceItemDto> items)
    {
        List<SceneDeviceItemDto> result = [];
        int total = 0;
        foreach (SceneDeviceItemDto item in items)
        {
            DeviceTypeDescriptor? type = DeviceLibraryService.FindType(item.Type);
            if (type is null)
            {
                throw new SceneException($"未知的设备类型：{item.Type}。");
            }

            if (item.Count <= 0)
            {
                throw new SceneException($"{type.DisplayName} 的数量必须是正整数。");
            }

            total += item.Count;
            if (total > MaxSceneDevices)
            {
                throw new SceneException($"一个场景最多 {MaxSceneDevices} 台设备。");
            }

            // 逐台覆盖与逐台名字的下标是组内第几台，多了就是写错了。
            if (item.PerDevice is { Count: > 0 } perDevice && perDevice.Count > item.Count)
            {
                throw new SceneException($"{type.DisplayName} 的逐台参数给了 {perDevice.Count} 项，超过台数 {item.Count}。");
            }

            if (item.DisplayNames is { Count: > 0 } names && names.Count > item.Count)
            {
                throw new SceneException($"{type.DisplayName} 的逐台名字给了 {names.Count} 项，超过台数 {item.Count}。");
            }

            // 参数名要是这个类型真有的：写错了当场拦下，别等展开时才报「没有参数」。
            foreach (IReadOnlyDictionary<string, double>? overrides in item.PerDevice ?? [])
            {
                foreach (string name in (overrides ?? Empty).Keys)
                {
                    if (!type.Parameters.Any(parameter => parameter.Name == name))
                    {
                        throw new SceneException($"{type.DisplayName} 没有参数 {name}。");
                    }
                }
            }

            foreach (string name in (item.Parameters ?? Empty).Keys)
            {
                if (!type.Parameters.Any(parameter => parameter.Name == name))
                {
                    throw new SceneException($"{type.DisplayName} 没有参数 {name}。");
                }
            }

            result.Add(item);
        }

        return result;
    }

    /// <summary>校验室外条件。</summary>
    private static SceneOutdoorDto NormalizeOutdoor(SceneOutdoorDto? dto)
    {
        SceneOutdoorDto value = dto ?? new SceneOutdoorDto();
        string mode = (value.Mode ?? string.Empty).Trim().ToLowerInvariant();
        if (mode.Length == 0)
        {
            mode = SceneOutdoorMode.Constant;
        }

        if (mode is not (SceneOutdoorMode.Constant or SceneOutdoorMode.Diurnal))
        {
            throw new SceneException($"未知的室外模式：{value.Mode}。");
        }

        if (!double.IsFinite(value.Temperature) || !double.IsFinite(value.Light)
            || !double.IsFinite(value.Humidity) || !double.IsFinite(value.Co2))
        {
            throw new SceneException("室外条件的数值不合法。");
        }

        return value with { Mode = mode };
    }

    /// <summary>
    /// 校验剧本故障：引用要指向真实存在的设备与点位，故障种类与时间窗也要站得住。
    /// </summary>
    private static IReadOnlyList<SceneFaultDto> NormalizeFaults(
        IReadOnlyList<SceneFaultDto> faults,
        IReadOnlyList<SceneDeviceItemDto> items)
    {
        List<SceneFaultDto> result = [];
        foreach (SceneFaultDto fault in faults)
        {
            if (fault.GroupIndex < 0 || fault.GroupIndex >= items.Count)
            {
                throw new SceneException($"故障引用了不存在的设备组（第 {fault.GroupIndex + 1} 组）。");
            }

            SceneDeviceItemDto item = items[fault.GroupIndex];
            if (fault.DeviceIndex < 0 || fault.DeviceIndex >= item.Count)
            {
                throw new SceneException($"故障引用了不存在的设备（第 {fault.DeviceIndex + 1} 台）。");
            }

            DeviceTypeDescriptor? type = DeviceLibraryService.FindType(item.Type);
            if (type is null || !type.Tags.Any(tag =>
                    string.Equals(tag.Name, fault.TagName, StringComparison.OrdinalIgnoreCase)))
            {
                throw new SceneException($"{type?.DisplayName ?? item.Type} 没有点位 {fault.TagName}。");
            }

            if (!Enum.TryParse(fault.Kind, ignoreCase: true, out FaultKind _))
            {
                throw new SceneException($"未知的故障种类：{fault.Kind}。");
            }

            double end = fault.EndSeconds ?? double.MaxValue;
            if (!double.IsFinite(fault.StartSeconds) || fault.StartSeconds < 0
                || !double.IsFinite(end) || end < fault.StartSeconds)
            {
                throw new SceneException("故障的时间窗无效。");
            }

            if (!double.IsFinite(fault.Magnitude))
            {
                throw new SceneException("故障的幅度无效。");
            }

            result.Add(fault);
        }

        return result;
    }

    /// <summary>找场景：公开的谁都看得见，私有的只有作者。</summary>
    private async Task<SceneRow> FindVisibleAsync(int id, string ownerId, CancellationToken cancellationToken)
    {
        SceneRow row = await repository.FindAsync(id, cancellationToken)
            ?? throw new SceneNotFoundException("没有这个场景。");
        if (!row.IsPublic && !row.OwnerId.Equals(ownerId, StringComparison.Ordinal))
        {
            throw new SceneNotFoundException("没有这个场景。");
        }

        return row;
    }

    private async Task<SceneRow> FindOwnAsync(int id, string ownerId, CancellationToken cancellationToken)
    {
        SceneRow row = await repository.FindAsync(id, cancellationToken)
            ?? throw new SceneNotFoundException("没有这个场景。");
        if (!row.OwnerId.Equals(ownerId, StringComparison.Ordinal))
        {
            throw new SceneNotFoundException("这个场景不属于你。");
        }

        return row;
    }

    /// <summary>找场景实例，并确认是归属者自己的。</summary>
    private async Task<SceneInstanceRow> FindOwnInstanceAsync(
        int id,
        string ownerId,
        CancellationToken cancellationToken)
    {
        SceneInstanceRow row = await repository.FindInstanceAsync(id, cancellationToken)
            ?? throw new SceneNotFoundException("没有这个场景实例。");
        if (!row.OwnerId.Equals(ownerId, StringComparison.Ordinal))
        {
            throw new SceneNotFoundException("没有这个场景实例。");
        }

        return row;
    }

    private static bool IsParticipant(SceneInstanceRow row, string userName) =>
        DeserializeParticipants(row.ParticipantsJson).Contains(userName, StringComparer.Ordinal);

    private static List<string> DeserializeParticipants(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>把登录名翻成显示名，认不出的人就还用登录名。</summary>
    private async Task<IReadOnlyList<SceneParticipantDto>> DescribeParticipantsAsync(
        SceneInstanceRow row,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<UserAccount> users = await accounts.ListAsync(cancellationToken);
        Dictionary<string, string> names = users.ToDictionary(
            user => user.UserName, user => user.DisplayName, StringComparer.Ordinal);
        return DeserializeParticipants(row.ParticipantsJson)
            .Select(name => new SceneParticipantDto(name, names.GetValueOrDefault(name, name)))
            .ToList();
    }

    /// <summary>邀请码：去掉容易看错的字符，十位够用又不好猜。</summary>
    private static string NewInviteCode()
    {
        const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<char> code = stackalloc char[10];
        for (int index = 0; index < code.Length; index++)
        {
            code[index] = Alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return new string(code);
    }

    /// <summary>邀请码只存哈希。</summary>
    private static string HashCode(string code)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(code.Trim()));
        return Convert.ToHexString(hash);
    }

    private static IReadOnlyList<SceneDeviceItemDto> DeserializeItems(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<SceneDeviceItemDto>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlyList<SceneFaultDto> DeserializeFaults(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<SceneFaultDto>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static SceneOutdoorDto DeserializeOutdoor(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SceneOutdoorDto>(json, JsonOptions) ?? new SceneOutdoorDto();
        }
        catch (JsonException)
        {
            return new SceneOutdoorDto();
        }
    }

    /// <summary>场景里的室外条件盖住骨架的默认值。</summary>
    private static OutdoorTemplate ToOutdoor(OutdoorTemplate baseline, SceneOutdoorDto value) => new()
    {
        Mode = value.Mode,
        Temperature = value.Temperature,
        Light = value.Light,
        Humidity = value.Humidity,
        Co2 = value.Co2,
        MeanTemperature = baseline.MeanTemperature,
        TemperatureAmplitude = baseline.TemperatureAmplitude,
        PeakLight = baseline.PeakLight,
    };

    private static IReadOnlyDictionary<string, double> DeserializeParameters(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, double>>(json, JsonOptions) ?? Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    private static readonly Dictionary<string, double> Empty = new(StringComparer.Ordinal);

    private static SceneDto ToDto(SceneRow row) => new(
        row.Id,
        row.Name,
        row.Description,
        row.OwnerId,
        row.IsPublic,
        row.ProcessType,
        DeserializeParameters(row.ProcessJson),
        DeserializeItems(row.DevicesJson),
        row.StartTime,
        row.StepSeconds,
        row.CreatedAt,
        row.UpdatedAt,
        DeserializeOutdoor(row.OutdoorJson),
        DeserializeFaults(row.FaultsJson));

    private async Task<SceneInstanceDto> ToInstanceDtoAsync(
        SceneInstanceRow row,
        bool running,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<SceneParticipantDto> participants =
            await DescribeParticipantsAsync(row, cancellationToken);
        IReadOnlyList<SceneInstanceDeviceDetailDto> detail = row.PersistExpansion
            ? DeserializeDetail(row.ExpansionJson)
            : [];
        return new SceneInstanceDto(
            row.Id, row.SceneId, row.Name, row.OwnerId, row.Mode, row.RunId,
            DeserializeDevices(row.DevicesJson), participants, running, row.CreatedAt,
            detail, row.PersistExpansion && detail.Count > 0);
    }

    private static IReadOnlyList<SceneInstanceDeviceDto> DeserializeDevices(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<SceneInstanceDeviceDto>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlyList<SceneInstanceDeviceDetailDto> DeserializeDetail(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<SceneInstanceDeviceDetailDto>>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
