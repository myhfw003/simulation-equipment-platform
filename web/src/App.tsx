/**
 * 前端骨架。M2 里程碑接入运行控制台、场景模板管理与 SignalR 实时推送。
 */
export default function App() {
  return (
    <main className="app">
      <h1>SimYard</h1>
      <p>虚拟设备仿真平台 · 前端骨架</p>
      <p className="muted">
        平台在中心服务器上仿真传感器、执行器与工艺过程，
        学生用自己的程序经 Modbus TCP / MQTT 接入。
      </p>
    </main>
  );
}
