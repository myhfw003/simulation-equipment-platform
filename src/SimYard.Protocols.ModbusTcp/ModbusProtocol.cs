namespace SimYard.Protocols.ModbusTcp;

/// <summary>Modbus 功能码。</summary>
internal static class ModbusFunction
{
    public const byte ReadCoils = 0x01;
    public const byte ReadDiscreteInputs = 0x02;
    public const byte ReadHoldingRegisters = 0x03;
    public const byte ReadInputRegisters = 0x04;
    public const byte WriteSingleCoil = 0x05;
    public const byte WriteSingleRegister = 0x06;
    public const byte WriteMultipleCoils = 0x0F;
    public const byte WriteMultipleRegisters = 0x10;
}

/// <summary>Modbus 异常码。</summary>
internal static class ModbusExceptionCode
{
    public const byte IllegalFunction = 0x01;
    public const byte IllegalDataAddress = 0x02;
    public const byte IllegalDataValue = 0x03;
    public const byte SlaveDeviceFailure = 0x04;
}

/// <summary>协议处理中抛出的异常，会被转换为 Modbus 异常响应。</summary>
internal sealed class ModbusException(byte code) : Exception
{
    public byte Code { get; } = code;
}
