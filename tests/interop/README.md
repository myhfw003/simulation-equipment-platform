# Modbus 互操作

从仓库根目录执行。先安装 .NET 10 SDK、Python 3.12，恢复一次宿主依赖。两套脚本都使用仓内的同一套启动与清理逻辑；不接受外部设备或项目路径。

~~~sh
dotnet restore src/SimYard.Host/SimYard.Host.csproj

# 只用标准库的入口回归，不发网络请求。
python -m unittest discover -s tests/interop/python

# 独立 Python 客户端。
python -m pip install pymodbus==3.16.3
python tests/interop/python/interop_pymodbus.py

# Debian / Ubuntu 另装 mbpoll，使用独立的命令行客户端。
bash tests/interop/shell/interop_mbpoll.sh
~~~

入口使用 --no-restore 构建 Release，直接启动本次生成的 Host DLL。两种协议均只绑定 IPv4 回环地址和动态端口。脚本从子进程私有管道校验本次随机标记、进程号和实际 Modbus 端口，读到合法温室样本后才允许写入。进程退出、启动超时或身份不匹配则停止。关闭输入管道通知仿真退出。

可通过 SIMYARD_TIMEOUT 设置就绪等待秒数（1–600，默认 90）。旧的 SIMYARD_PORT 和 SIMYARD_PROJECT 必须移除。第三方客户端的非预期断线、解析失败不算通过。

.NET 侧 NModbus4 用例在 tests/SimYard.Protocols.ModbusTcp.Tests/。历史结果与待补项见[互操作测试报告](../../docs/05-互操作测试报告.md)。
