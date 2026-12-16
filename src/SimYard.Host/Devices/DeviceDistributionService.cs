using SimYard.Host.Contracts;
using SimYard.Storage;

namespace SimYard.Host.Devices;

/// <summary>
/// 按学生名单把一批设备铺开。
///
/// 课堂上的实际做法是：老师按类型批量拉出 30 台传感器，再一台台指给 30 个学生。
/// 逐台指派在这个规模上不可用，因此这里把「发牌」这件事做掉：
/// 设备按 Id 升序（也就是序列号顺序）连续切分，每人一份，数量尽量均等。
/// </summary>
public sealed class DeviceDistributionService(
    DeviceRepository repository,
    DeviceAssignmentRepository assignments,
    AccountService accounts)
{
    /// <summary>把设备按学生名单连续切分并指派。</summary>
    /// <param name="instanceIds">设备 Id。</param>
    /// <param name="assignees">学生登录名，按顺序领设备。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>每个学生分到了什么，以及谁没分到。</returns>
    /// <exception cref="DeviceLibraryException">参数不合法、账号不存在或选中了已退役的设备。</exception>
    public async Task<DeviceDistributeResultDto> DistributeAsync(
        IReadOnlyList<int> instanceIds,
        IReadOnlyList<string> assignees,
        CancellationToken cancellationToken = default)
    {
        if (instanceIds.Count == 0)
        {
            throw new DeviceLibraryException("先选要铺开的设备。");
        }

        List<string> students = [];
        foreach (string name in assignees)
        {
            string trimmed = name.Trim();
            if (trimmed.Length > 0 && !students.Contains(trimmed, StringComparer.Ordinal))
            {
                students.Add(trimmed);
            }
        }

        if (students.Count == 0)
        {
            throw new DeviceLibraryException("先选要分给谁。");
        }

        IReadOnlyList<UserAccount> users = await accounts.ListAsync(cancellationToken);
        HashSet<string> known = users
            .Where(user => user.IsActive)
            .Select(user => user.UserName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<string> unknown = students.Where(name => !known.Contains(name)).ToList();
        if (unknown.Count > 0)
        {
            throw new DeviceLibraryException("这些账号不存在或已停用：" + string.Join("、", unknown));
        }

        IReadOnlyList<DeviceInstanceRow> devices = await repository.ListByIdsAsync(instanceIds, cancellationToken);
        List<DeviceInstanceRow> retired = devices
            .Where(device => device.State == DeviceInstanceState.Retired)
            .ToList();
        if (retired.Count > 0)
        {
            throw new DeviceLibraryException(
                "选中的设备里有已退役的：" + string.Join("、", retired.Select(device => device.SerialNumber)));
        }

        // 设备按 Id 升序，序列号顺序与它一致，切分结果才与教师看到的清单对得上。
        List<DeviceInstanceRow> ordered = devices.OrderBy(device => device.Id).ToList();
        List<KeyValuePair<string, IReadOnlyList<int>>> groups = [];
        List<DeviceDistributeItemDto> items = [];
        List<string> unassigned = [];

        int baseSize = ordered.Count / students.Count;
        int extra = ordered.Count % students.Count;
        int cursor = 0;
        for (int index = 0; index < students.Count; index++)
        {
            string student = students[index];
            int take = baseSize + (index < extra ? 1 : 0);
            List<DeviceInstanceRow> chunk = ordered.Skip(cursor).Take(take).ToList();
            cursor += take;

            if (chunk.Count == 0)
            {
                unassigned.Add(student);
                continue;
            }

            groups.Add(new KeyValuePair<string, IReadOnlyList<int>>(
                student, chunk.Select(device => device.Id).ToList()));
            items.Add(new DeviceDistributeItemDto(
                student, chunk.Count, chunk.Select(device => device.SerialNumber).ToList()));
        }

        await assignments.AssignManyAsync(groups, cancellationToken);
        return new DeviceDistributeResultDto(items, unassigned);
    }

    /// <summary>列出在读的学生账号，供教师点名。</summary>
    public async Task<IReadOnlyList<DeviceStudentDto>> ListStudentsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<UserAccount> users = await accounts.ListAsync(cancellationToken);
        return users
            .Where(user => user.Role == UserRole.Student && user.IsActive)
            .OrderBy(user => user.DisplayName, StringComparer.Ordinal)
            .ThenBy(user => user.UserName, StringComparer.Ordinal)
            .Select(user => new DeviceStudentDto(user.UserName, user.DisplayName))
            .ToList();
    }
}
