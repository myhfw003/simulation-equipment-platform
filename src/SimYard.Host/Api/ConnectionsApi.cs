using System.Text.Json;
using SimYard.Host.Contracts;
using SimYard.Host.Devices;
using SimYard.Host.Simulation;
using SimYard.Storage;

namespace SimYard.Host.Api;

/// <summary>
/// 接入接口：用连接令牌换准入。
/// </summary>
/// <remarks>
/// <para>
/// 令牌是「准入证」，不是账号。持有者不必是平台用户，凭令牌就能把<b>自己这台机器</b>
/// 的来源地址登记到目标实例的准入名单里，之后用标准 Modbus 工具连上即可。
/// </para>
/// <para>
/// 因此这个接口不要求登录：令牌本身就是凭证。登记按来源 IP 生效，
/// 所以要在<b>将来运行 Modbus 程序的那台机器</b>上兑换，换了机器得再换一次。
/// </para>
/// </remarks>
public static class ConnectionsApi
{
    /// <summary>把接入接口挂到应用上。</summary>
    public static void MapConnectionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/connections");

        // 凭令牌换准入：不需要登录，令牌即凭证。
        group.MapPost("/redeem", RedeemAsync);
    }

    /// <summary>
    /// 出示连接令牌，把调用方的来源 IP 登记到目标实例的准入名单。
    /// </summary>
    private static async Task<IResult> RedeemAsync(
        HttpContext context,
        RunManager manager,
        ConnectionGuideService guides,
        AuditService audit,
        CancellationToken cancellationToken)
    {
        RedeemConnectionRequest? request = await context.Request
            .ReadFromJsonAsync<RedeemConnectionRequest>(cancellationToken);
        string token = request?.Token?.Trim() ?? string.Empty;
        if (token.Length == 0)
        {
            return Results.Problem(detail: "请填写连接令牌。", statusCode: StatusCodes.Status400BadRequest);
        }

        RunInstance? run = manager.FindByConnectionToken(token);
        if (run is null)
        {
            // 令牌不对与令牌不存在对外表现一致，不泄露哪个实例发过令牌。
            await audit.RecordAsync("connection.redeem.denied", null, "run", null,
                "连接令牌无效", SourceIp(context), cancellationToken);
            return Results.Problem(detail: "连接令牌无效。", statusCode: StatusCodes.Status404NotFound);
        }

        string ip = SourceIp(context);
        if (!await run.RedeemConnectionTokenAsync(token, ip))
        {
            await audit.RecordAsync("connection.redeem.denied", null, "run", run.Id,
                "连接令牌无效", ip, cancellationToken);
            return Results.Problem(detail: "连接令牌无效。", statusCode: StatusCodes.Status404NotFound);
        }

        await audit.RecordAsync("connection.redeem", null, "run", run.Id,
            $"来源 {ip} 凭令牌接入", ip, cancellationToken);

        context.Response.Headers.CacheControl = "private, no-store";
        return Results.Ok(BuildGrant(run, manager, guides));
    }

    /// <summary>
    /// 接入包：地址、站号与点表。
    /// </summary>
    /// <remarks>
    /// 只有 Modbus 的东西。MQTT 用独立的用户名口令，不随令牌发出去——
    /// 令牌管的是「能不能连上这台设备」，不是「能拿到全部凭据」。
    /// </remarks>
    private static ConnectionGrantDto BuildGrant(
        RunInstance run,
        RunManager manager,
        ConnectionGuideService guides)
    {
        ConnectionGuide guide = guides.Build(run, manager.ModbusPublicHost, manager.MqttPublicHost);
        return new ConnectionGrantDto(
            run.Id,
            run.Name,
            guide.Host,
            guide.Port,
            // 主站号以分区为准（网关分配的站号），没有分区时才用默认站号。
            run.Context.ModbusPartitions.Count > 0 ? run.Context.ModbusPartitions[0].UnitId : run.Context.ConnectionInfo.UnitId,
            guide.Groups,
            guide.CSharp,
            guide.Python);
    }

    // 只使用宿主解析的远端地址，不直接采信客户端提供的转发头。
    private static string SourceIp(HttpContext context)
    {
        System.Net.IPAddress? address = context.Connection.RemoteIpAddress;
        return address?.IsIPv4MappedToIPv6 == true ? address.MapToIPv4().ToString() : address?.ToString() ?? "127.0.0.1";
    }
}
