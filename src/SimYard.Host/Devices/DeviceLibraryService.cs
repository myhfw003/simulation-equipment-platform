using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SimYard.Core;
using SimYard.Scenes;
using SimYard.Storage;

namespace SimYard.Host.Devices;

/// <summary>批量创建里的一项。</summary>
/// <param name="Type">设备类型名。</param>
/// <param name="Count">数量。</param>
/// <param name="Parameters">该类型的参数覆盖，应用于这一项的全部设备。</param>
/// <param name="PerDevice">
/// 逐台参数覆盖：下标对应组内第几台（从 0 起），覆盖同级的整项覆盖。
/// </param>
/// <param name="DisplayNames">
/// 逐台显示名：下标对应组内第几台（从 0 起）。留空用类型显示名。
/// </param>
public sealed record DeviceBatchItem(
    string Type,
    int Count,
    IReadOnlyDictionary<string, double>? Parameters = null,
    IReadOnlyList<IReadOnlyDictionary<string, double>?>? PerDevice = null,
    IReadOnlyList<string?>? DisplayNames = null);

/// <summary>设备库操作失败。消息直接面向使用者。</summary>
public sealed class DeviceLibraryException(string message) : Exception(message);

/// <summary>
/// 设备库服务：把「类型 × 数量」展开成一批具体的设备实例。
/// </summary>
/// <remarks>
/// <para>
/// 展开的每一台设备都有自己的序列号、校准偏差与噪声种子，因此同型号的设备读数不完全一样，
/// 这正是真实仪表的样子。
/// </para>
/// <para>
/// 展开是原子的：整批在一个事务里完成，要么全成，要么全不成，不留半成品。
/// </para>
/// </remarks>
public sealed class DeviceLibraryService(DeviceRepository repository, AppDbContext database)
{
    /// <summary>单次批量创建的上限。防止误操作把设备库灌爆。</summary>
    public const int MaxBatchSize = 200;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// 设备类型目录。端口、点位与参数由实际构建的组件推导，厂商与型号取自类型声明。
    /// </summary>
    private static readonly SceneBuilder Builder = GreenhouseTemplate.CreateBuilder();

    public static IReadOnlyList<DeviceTypeDescriptor> Types { get; } = Builder.DescribeTypes();

    /// <summary>按类型名查类型。找不到返回 null。</summary>
    public static DeviceTypeDescriptor? FindType(string? type) =>
        Types.FirstOrDefault(item => string.Equals(item.Type, type, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 按这台设备的参数取它实际声明的点位。
    /// </summary>
    /// <remarks>
    /// 温度探头打开 <c>exposeQualityPoint</c> 后多出质量点，地址分配与接线单都要把它算进去。
    /// </remarks>
    public static IReadOnlyList<DeviceTagDescriptor> TagsFor(
        DeviceTypeDescriptor type,
        IReadOnlyDictionary<string, double>? parameters)
    {
        if (parameters is null || parameters.Count == 0)
        {
            return type.Tags;
        }

        IReadOnlyList<DeviceTagDescriptor> described = Builder.DescribeTags(type.Type, parameters);
        return described.Count == 0 ? type.Tags : described;
    }

    /// <summary>
    /// 按批量项展开出一批设备实例并落库。
    /// </summary>
    /// <param name="ownerId">创建者账号 Id。</param>
    /// <param name="items">批量项。</param>
    /// <param name="recipeId">来源配方 Id，可空。</param>
    /// <param name="seed">
    /// 展开用的随机种子。给定时结果可复现；不给时每批不同——它们是不同的物理设备。
    /// </param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<IReadOnlyList<DeviceInstanceRow>> CreateBatchAsync(
        string ownerId,
        IReadOnlyList<DeviceBatchItem> items,
        int? recipeId = null,
        ulong? seed = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentNullException.ThrowIfNull(items);

        List<(DeviceTypeDescriptor Type, DeviceBatchItem Item)> plan = [];
        int total = 0;
        foreach (DeviceBatchItem item in items)
        {
            DeviceTypeDescriptor? type = FindType(item.Type);
            if (type is null)
            {
                throw new DeviceLibraryException($"未知的设备类型：{item.Type}。");
            }

            if (item.Count <= 0)
            {
                throw new DeviceLibraryException($"{type.DisplayName} 的数量必须是正整数。");
            }

            total += item.Count;
            if (total > MaxBatchSize)
            {
                throw new DeviceLibraryException($"单次最多创建 {MaxBatchSize} 台设备。");
            }

            plan.Add((type, item));
        }

        if (total == 0)
        {
            throw new DeviceLibraryException("没有要创建的设备。");
        }

        var random = new DeterministicRandom(seed ?? RandomSeed());
        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<DeviceInstanceRow> rows = [];
        Dictionary<DeviceInstanceRow, string> displayBases = [];

        foreach ((DeviceTypeDescriptor type, DeviceBatchItem item) in plan)
        {
            for (int index = 0; index < item.Count; index++)
            {
                Dictionary<string, double> parameters = Defaults(type);
                HashSet<string> explicitNames = new(StringComparer.Ordinal);
                foreach ((string name, double value) in item.Parameters ?? EmptyParameters)
                {
                    if (!parameters.ContainsKey(name))
                    {
                        throw new DeviceLibraryException(
                            $"{type.DisplayName} 没有参数 {name}，无法按项覆盖。");
                    }

                    parameters[name] = value;
                    explicitNames.Add(name);
                }

                // 逐台覆盖：同型号的设备可以有各自的校准与采样参数。
                if (item.PerDevice is { Count: > 0 } perDevice && index < perDevice.Count)
                {
                    foreach ((string name, double value) in perDevice[index] ?? EmptyParameters)
                    {
                        if (!parameters.ContainsKey(name))
                        {
                            throw new DeviceLibraryException(
                                $"{type.DisplayName} 没有参数 {name}，无法逐台覆盖。");
                        }

                        parameters[name] = value;
                        explicitNames.Add(name);
                    }
                }

                // 校准偏差逐点位派生：不同点位的单位不同，不能合成一个标量。
                // 教师明确给了这一台的校准，就用它，不抽随机偏差——随机偏差是给没指定的那几台的。
                Dictionary<string, double> calibration = [];
                foreach (DeviceCalibrationDescriptor entry in type.Calibrations)
                {
                    double value = entry.StdDev > 0
                        ? Math.Clamp(random.NextGaussian(entry.StdDev), -entry.Limit, entry.Limit)
                        : 0;
                    if (explicitNames.Contains(entry.ParameterName))
                    {
                        value = parameters[entry.ParameterName];
                    }

                    calibration[entry.PointName] = value;
                    parameters[entry.ParameterName] = value;
                }

                // 噪声种子逐台派生：同型号的两台设备读数不能完全一样。
                long deviceSeed = (long)(random.NextUInt64() >> 11);
                if (parameters.ContainsKey("seed"))
                {
                    parameters["seed"] = deviceSeed;
                }

                var row = new DeviceInstanceRow
                {
                    Type = type.Type,
                    DisplayName = type.DisplayName,
                    SerialNumber = $"pending-{Guid.NewGuid():N}",
                    Manufacturer = type.Manufacturer,
                    Model = type.Model,
                    CalibrationJson = JsonSerializer.Serialize(calibration, JsonOptions),
                    Seed = deviceSeed,
                    ParametersJson = JsonSerializer.Serialize(parameters, JsonOptions),
                    RecipeId = recipeId,
                    OwnerId = ownerId,
                    State = DeviceInstanceState.Available,
                    CreatedAt = now,
                };

                rows.Add(row);
                // 逐台显示名：留空就用类型显示名。
                displayBases[row] = DisplayNameFor(item.DisplayNames, index) ?? type.DisplayName;
            }
        }

        // 调用方（如批量展开）已经在事务里时直接加入，不另起事务。
        IDbContextTransaction? transaction = database.Database.CurrentTransaction is null
            ? await database.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            repository.AddRange(rows);
            await repository.SaveChangesAsync(cancellationToken);

            // 序列号要含主键才有全局唯一性，所以拿到 Id 之后再回填一次。
            foreach (DeviceInstanceRow row in rows)
            {
                string serial = $"{SerialPrefix(row)}-{row.Id:D6}";
                row.SerialNumber = serial;
                row.DisplayName = $"{displayBases[row]} {serial}";
            }

            await repository.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }

            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }

        return rows;
    }

    /// <summary>
    /// 按库存母本复制一批设备：继承个体特征（校准偏差与噪声种子），换新的序列号。
    /// </summary>
    /// <remarks>
    /// 场景清单可以写「取自库存」。教师在设备库里把一批设备调到满意的状态（校准偏差、
    /// 噪声种子、参数），场景引用它们，展开出来的实例就带着这些个体特征。
    /// 母本保持可用，场景可以反复展开；序列号是资产身份，副本要占新的号。
    /// </remarks>
    /// <param name="ownerId">副本的归属账号。</param>
    /// <param name="type">设备类型名。</param>
    /// <param name="count">要复制几台。</param>
    /// <param name="displayNames">逐台显示名：下标对应第几台（从 0 起）。留空用类型显示名。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<IReadOnlyList<DeviceInstanceRow>> CreateFromStockAsync(
        string ownerId,
        string type,
        int count,
        IReadOnlyList<string?>? displayNames = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (count <= 0)
        {
            throw new DeviceLibraryException("数量必须是正整数。");
        }

        DeviceTypeDescriptor? descriptor = FindType(type);
        if (descriptor is null)
        {
            throw new DeviceLibraryException($"未知的设备类型：{type}。");
        }

        IReadOnlyList<DeviceInstanceRow> stock = await repository.ListAvailableAsync(type, 500, cancellationToken);
        if (stock.Count < count)
        {
            throw new DeviceLibraryException(
                $"设备库里的{descriptor.DisplayName}只有 {stock.Count} 台，场景要 {count} 台。先去设备库补货。");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        List<DeviceInstanceRow> rows = [];
        Dictionary<DeviceInstanceRow, string> displayBases = [];

        foreach (DeviceInstanceRow source in stock.Take(count))
        {
            var row = new DeviceInstanceRow
            {
                Type = source.Type,
                DisplayName = source.DisplayName,
                SerialNumber = $"pending-{Guid.NewGuid():N}",
                Manufacturer = source.Manufacturer,
                Model = source.Model,
                // 个体特征照抄：校准偏差与噪声种子决定这台设备「像不像那一台」。
                CalibrationJson = source.CalibrationJson,
                Seed = source.Seed,
                ParametersJson = source.ParametersJson,
                RecipeId = source.RecipeId,
                OwnerId = ownerId,
                State = DeviceInstanceState.Available,
                CreatedAt = now,
            };
            rows.Add(row);
            // 副本的名字用类型显示名加新序列号：母本的名字里带着母本的号。
            displayBases[row] = DisplayNameFor(displayNames, rows.Count - 1) ?? descriptor.DisplayName;
        }

        // 调用方已经在事务里时直接加入，不另起事务。
        IDbContextTransaction? transaction = database.Database.CurrentTransaction is null
            ? await database.Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            repository.AddRange(rows);
            await repository.SaveChangesAsync(cancellationToken);

            foreach (DeviceInstanceRow row in rows)
            {
                string serial = $"{SerialPrefix(row)}-{row.Id:D6}";
                row.SerialNumber = serial;
                row.DisplayName = $"{displayBases[row]} {serial}";
            }

            await repository.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken);
            }
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }

            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
            }
        }

        return rows;
    }

    /// <summary>克隆一台设备：换序列号、换校准偏差、换噪声种子，其余照旧。</summary>
    /// <param name="id">被克隆的设备 Id。</param>
    /// <param name="ownerId">操作者账号 Id。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<DeviceInstanceRow> CloneAsync(int id, string ownerId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        DeviceInstanceRow? source = await repository.FindAsync(id, cancellationToken);
        if (source is null)
        {
            throw new DeviceLibraryException("要克隆的设备不存在。");
        }

        DeviceTypeDescriptor? type = FindType(source.Type);
        if (type is null)
        {
            throw new DeviceLibraryException($"设备类型 {source.Type} 已不在平台里，无法克隆。");
        }

        IReadOnlyList<DeviceInstanceRow> created = await CreateBatchAsync(
            ownerId,
            [new DeviceBatchItem(source.Type, 1, ParseParameters(source.ParametersJson))],
            source.RecipeId,
            cancellationToken: cancellationToken);

        return created[0];
    }

    /// <summary>逐台显示名。越界或留空都算没有。</summary>
    private static string? DisplayNameFor(IReadOnlyList<string?>? names, int index)
    {
        if (names is null || index >= names.Count)
        {
            return null;
        }

        string? name = names[index];
        return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
    }

    /// <summary>读出设备实例存的参数覆盖。</summary>
    public static IReadOnlyDictionary<string, double> ParseParameters(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return EmptyParameters;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, double>>(json, JsonOptions) ?? EmptyParameters;
        }
        catch (JsonException)
        {
            // 参数是历史数据，坏掉不该让整台设备读不出来。
            return EmptyParameters;
        }
    }

    /// <summary>读出设备实例存的校准偏差。</summary>
    public static IReadOnlyDictionary<string, double> ParseCalibration(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return EmptyParameters;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, double>>(json, JsonOptions) ?? EmptyParameters;
        }
        catch (JsonException)
        {
            return EmptyParameters;
        }
    }

    /// <summary>类型的默认参数。数值参数取默认值，枚举参数取默认选项。</summary>
    private static Dictionary<string, double> Defaults(DeviceTypeDescriptor type)
    {
        Dictionary<string, double> parameters = [];
        foreach (DeviceParameterDescriptor parameter in type.Parameters)
        {
            parameters[parameter.Name] = parameter.Kind == DeviceParameterKind.Number
                ? parameter.DefaultNumber ?? 0
                : double.TryParse(parameter.DefaultText, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double value)
                    ? value
                    : 0;
        }

        return parameters;
    }

    /// <summary>序列号前缀：优先用型号，没有型号就用类型名。</summary>
    private static string SerialPrefix(DeviceInstanceRow row)
    {
        string source = string.IsNullOrWhiteSpace(row.Model) ? row.Type : row.Model;
        var builder = new System.Text.StringBuilder(source.Length);
        foreach (char character in source)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToUpperInvariant(character));
            }
        }

        string prefix = builder.ToString();
        return prefix.Length == 0 ? "DEV" : prefix[..Math.Min(prefix.Length, 12)];
    }

    private static ulong RandomSeed() =>
        BitConverter.ToUInt64(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));

    private static readonly Dictionary<string, double> EmptyParameters = new(StringComparer.Ordinal);
}
