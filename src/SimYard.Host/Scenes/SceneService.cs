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
    RunManager manager)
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
        return await repository.DeleteAsync(row.Id, cancellationToken);
    }

    /// <summary>
    /// 把场景展开成一个运行实例：生成设备、接线、排地址、起仿真。
    /// </summary>
    /// <param name="ownerId">使用者登录名。</param>
    /// <param name="sceneId">场景 Id。</param>
    /// <param name="request">实例名称与使用方式。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<SceneInstanceDto> InstantiateAsync(
        string ownerId,
        int sceneId,
        InstantiateSceneRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        // 展开公开的场景不需要是它的作者：场景库的意义就在这儿。
        SceneRow scene = await FindVisibleAsync(sceneId, ownerId, cancellationToken);

        string mode = string.IsNullOrWhiteSpace(request.Mode)
            ? SceneInstanceMode.Independent
            : request.Mode.Trim();
        if (mode is not (SceneInstanceMode.Independent or SceneInstanceMode.Shared))
        {
            throw new SceneException("使用方式只能是独立副本或共享一份。");
        }

        IReadOnlyList<SceneDeviceItemDto> manifest = DeserializeItems(scene.DevicesJson);

        // 设备按清单生成：现场生成的按类型派生个体特征，取自库存的照抄母本的个体特征。
        List<DeviceInstanceRow> created = [];
        foreach (SceneDeviceItemDto item in manifest)
        {
            try
            {
                if (item.Source == SceneDeviceSource.Stock)
                {
                    created.AddRange(await library.CreateFromStockAsync(
                        ownerId, item.Type, item.Count, cancellationToken));
                    continue;
                }

                created.AddRange(await library.CreateBatchAsync(
                    ownerId,
                    [new DeviceBatchItem(item.Type, item.Count, item.Parameters)],
                    cancellationToken: cancellationToken));
            }
            catch (DeviceLibraryException error)
            {
                // 缺货、类型不对这类问题要说得让人能改，而不是甩一个内部异常。
                throw new SceneException(error.Message);
            }
        }
        await devices.MarkStateAsync(
            created.Select(row => row.Id).ToList(),
            DeviceInstanceState.Assigned,
            cancellationToken);

        // 过程底座 + 设备清单。执行器也在清单里，由端子表自动接到过程对象上。
        DeviceSceneSpec spec = BuildSpec(scene);
        IReadOnlyList<DeviceAssemblyItem> assembly = DeviceGroupService.ToItems(created, "p");
        DeviceGroupInput group = new(DeviceGroupService.PersonalUnitId, true, assembly);
        AssembledScene assembled = DeviceSceneAssembler.Assemble(
            spec, [group], DeviceLibraryService.Types);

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
        RunInstance run = await manager.CreateAsync(
            ownerId, name, assembled.Template, partitions, [new RunDeviceGroup(
                DeviceGroupService.PersonalUnitId, true, runDevices)], cancellationToken);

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
            CreatedAt = DateTimeOffset.UtcNow,
        }, cancellationToken);

        return ToInstanceDto(instance, true);
    }

    /// <summary>列出某人的场景实例。</summary>
    public async Task<IReadOnlyList<SceneInstanceDto>> ListInstancesAsync(
        string ownerId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SceneInstanceRow> rows = await repository.ListInstancesAsync(ownerId, cancellationToken);
        return rows.Select(row => ToInstanceDto(row, manager.Find(row.RunId) is not null)).ToList();
    }

    /// <summary>按 Id 读场景实例。只允许读自己的。</summary>
    public async Task<SceneInstanceDto> GetInstanceAsync(
        int id,
        string ownerId,
        CancellationToken cancellationToken = default)
    {
        SceneInstanceRow row = await repository.FindInstanceAsync(id, cancellationToken)
            ?? throw new SceneNotFoundException("没有这个场景实例。");
        if (!row.OwnerId.Equals(ownerId, StringComparison.Ordinal))
        {
            throw new SceneNotFoundException("这个场景实例不属于你。");
        }

        return ToInstanceDto(row, manager.Find(row.RunId) is not null);
    }

    /// <summary>场景的过程底座：温室骨架，加上场景里覆盖的过程参数与起始时刻。</summary>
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
            Outdoor = spec.Outdoor,
            ProcessType = scene.ProcessType,
            ProcessParameters = parameters,
            // 执行器由场景的设备清单给出，过程底座不再自带，避免同一台设备出现两次。
            Actuators = [],
        };
    }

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

            result.Add(item);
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
        row.UpdatedAt);

    private static SceneInstanceDto ToInstanceDto(SceneInstanceRow row, bool running)
    {
        List<SceneInstanceDeviceDto> devices = [];
        try
        {
            devices = JsonSerializer.Deserialize<List<SceneInstanceDeviceDto>>(row.DevicesJson, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            devices = [];
        }

        return new SceneInstanceDto(
            row.Id, row.SceneId, row.Name, row.OwnerId, row.Mode, row.RunId, devices, running, row.CreatedAt);
    }
}
