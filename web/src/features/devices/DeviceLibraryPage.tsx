import { useState } from 'react';
import { useAuth } from '../../app/auth';
import { Loading, useAction, useLoad } from '../../components/common/feedback';
import type { DeviceInstance } from '../../lib/api';

/** 设备状态。库存里的设备是「可派发」，进了共享池是「共享」，退役是「已退役」。 */
const STATE_LABEL: Record<string, string> = {
  Available: '可派发',
  Shared: '共享中',
  Assigned: '已指派',
  Retired: '已退役',
};

/** 校准偏差的文字。逐点位给出，单位跟着点位走。 */
function calibration(device: DeviceInstance) {
  const entries = Object.entries(device.calibration ?? {});
  if (!entries.length) return '—';
  return entries.map(([name, value]) => `${name} ${value >= 0 ? '+' : ''}${value.toFixed(2)}`).join('，');
}

/**
 * 设备库：批量造设备、指派给学生、放进共享池。
 *
 * 三种去处：留在库存里（谁都连不到）、指派给某个学生（他能写）、
 * 放进共享池（所有学生都能连，只读）。
 */
export function DeviceLibraryPage() {
  const { api, user } = useAuth();
  const types = useLoad(api.deviceTypes);
  const devices = useLoad(() => api.deviceInstances({ take: 200 }));
  const pool = useLoad(api.poolDevices);
  const assignments = useLoad(api.deviceAssignments);
  const classroom = useLoad(api.classroom);
  const action = useAction();

  const [type, setType] = useState('');
  const [count, setCount] = useState(4);
  const [picked, setPicked] = useState<number[]>([]);
  const [assignee, setAssignee] = useState('');
  const [pickedStudents, setPickedStudents] = useState<string[]>([]);
  const [notice, setNotice] = useState('');

  if (!user) return null;
  if (user.role === 'Student') return null;

  const students = classroom.data?.students ?? [];
  const sensorTypes = (types.data ?? []).filter(item => item.category !== '过程');

  function toggle(id: number) {
    setPicked(previous => previous.includes(id)
      ? previous.filter(item => item !== id)
      : [...previous, id]);
  }

  function refresh() {
    devices.reload();
    pool.reload();
    assignments.reload();
  }

  async function create() {
    if (!type) throw new Error('请选择设备类型。');
    if (count < 1) throw new Error('数量至少是 1。');
    const created = await api.createDevices('', [{ type, count }]);
    setNotice(`已创建 ${created.length} 台设备，每台有自己的序列号与校准偏差。`);
    refresh();
  }

  async function addToPool() {
    if (!picked.length) throw new Error('请先勾选设备。');
    const result = await api.addToPool(picked);
    setNotice(`${result.inPool} 台设备进入共享池：所有学生都能连，只读。`);
    setPicked([]);
    refresh();
  }

  async function removeFromPool() {
    if (!picked.length) throw new Error('请先勾选设备。');
    const result = await api.removeFromPool(picked);
    setNotice(`${result.removed} 台设备离开共享池，回到库存。`);
    setPicked([]);
    refresh();
  }

  async function assign() {
    if (!assignee) throw new Error('请选择要指派给的学生。');
    if (!picked.length) throw new Error('请先勾选设备。');
    const result = await api.assignDevices(assignee, picked);
    setNotice(`已把 ${result.assigned} 台设备指派给 ${assignee}，他会拿到自己的站号。`);
    setPicked([]);
    refresh();
  }

  async function unassign() {
    if (!picked.length) throw new Error('请先勾选设备。');
    const result = await api.unassignDevices(picked);
    setNotice(`已取消 ${result.unassigned} 台设备的指派，它们回到库存。`);
    setPicked([]);
    refresh();
  }

  function toggleStudent(userName: string) {
    setPickedStudents(previous => previous.includes(userName)
      ? previous.filter(item => item !== userName)
      : [...previous, userName]);
  }

  async function distribute() {
    if (!picked.length) throw new Error('请先在清单里勾选设备。');
    if (!pickedStudents.length) throw new Error('请先勾选要分给的学生。');
    const result = await api.distributeDevices(picked, pickedStudents);
    const given = result.items.reduce((sum, item) => sum + item.count, 0);
    const missing = result.unassigned.length
      ? `；${result.unassigned.join('、')} 没分到（设备不够）`
      : '';
    setNotice(`已铺开 ${given} 台设备给 ${result.items.length} 个学生${missing}。`);
    setPicked([]);
    setPickedStudents([]);
    refresh();
  }

  return <section>
    <div className="sectionTitle">
      <h1>设备库</h1>
      <button className="plain" onClick={refresh}>刷新</button>
    </div>
    <p className="muted">
      设备库是平台上的库存。按「类型 × 数量」批量造出来的每台设备都有自己的序列号与校准偏差，
      因此同型号的设备读数不会完全一样。造好之后可以指派给某个学生（他能读写），
      或者放进共享池（所有学生都能连，但只读）。
    </p>

    <div className="panel">
      <h2>批量创建</h2>
      <div className="row">
        <select value={type} onChange={event => setType(event.target.value)}>
          <option value="">选择设备类型…</option>
          {sensorTypes.map(item =>
            <option key={item.type} value={item.type}>
              {item.displayName}{item.model ? `（${item.model}）` : ''}
            </option>)}
        </select>
        <label className="mapping">
          数量
          <input type="number" min={1} max={200} value={count}
            onChange={event => setCount(Number(event.target.value))} />
        </label>
        <button className="primary" disabled={action.pending}
          onClick={() => void action.run(create)}>创建</button>
      </div>
      {action.error && <p role="alert">{action.error}</p>}
      {notice && <p className="muted">{notice}</p>}
    </div>

    <div className="panel">
      <div className="sectionTitle">
        <h2>设备清单</h2>
        <span className="muted">已勾选 {picked.length} 台</span>
      </div>
      {!devices.data ? <Loading {...devices} /> : devices.data.items.length === 0
        ? <p className="empty">设备库还是空的，先在上面造几台。</p>
        : <table className="tags">
          <thead><tr>
            <th style={{ width: 36 }}></th><th>序列号</th><th>名称</th><th>型号</th><th>状态</th><th>校准偏差</th>
          </tr></thead>
          <tbody>
            {devices.data.items.map(device => <tr key={device.id}>
              <td>
                <input type="checkbox" checked={picked.includes(device.id)}
                  onChange={() => toggle(device.id)} aria-label={`选择 ${device.serialNumber}`} />
              </td>
              <td><code>{device.serialNumber}</code></td>
              <td>{device.displayName}</td>
              <td>{device.model || '—'}</td>
              <td>{STATE_LABEL[device.state] ?? device.state}</td>
              <td className="mono">{calibration(device)}</td>
            </tr>)}
          </tbody>
        </table>}

      <div className="buttons">
        <button disabled={action.pending} onClick={() => void action.run(addToPool)}>加入共享池</button>
        <button disabled={action.pending} onClick={() => void action.run(removeFromPool)}>移出共享池</button>
        <select value={assignee} onChange={event => setAssignee(event.target.value)}>
          <option value="">指派给…</option>
          {students.map(student =>
            <option key={student.userName} value={student.userName}>
              {student.displayName}（{student.userName}）
            </option>)}
        </select>
        <button disabled={action.pending} onClick={() => void action.run(assign)}>指派</button>
        <button disabled={action.pending} onClick={() => void action.run(unassign)}>取消指派</button>
      </div>
    </div>

    <div className="cards">
      <div className="panel">
        <h2>按学生批量铺开</h2>
        <p className="muted">
          一个班几十台设备一台台指派不现实。这里勾好设备、再勾好学生，
          设备按序列号顺序连续切分，一人一份，数量尽量均等；设备不够时排在后面的人分不到。
        </p>
        <div className="roster">
          {students.length === 0 && <span className="muted">还没有学生账号。</span>}
          {students.map(student =>
            <label className="mapping" key={student.userName}>
              <input type="checkbox" checked={pickedStudents.includes(student.userName)}
                onChange={() => toggleStudent(student.userName)} />
              {student.displayName}（{student.userName}）
            </label>)}
        </div>
        <div className="buttons">
          <span className="muted">
            已勾选 {picked.length} 台设备 · {pickedStudents.length} 个学生
          </span>
          <button className="primary" disabled={action.pending}
            onClick={() => void action.run(distribute)}>铺开</button>
        </div>
      </div>

      <div className="panel">
        <h2>共享池</h2>
        <p className="muted">共享池里的设备对所有学生开放，只能读。学生领取实验时会带上它们。</p>
        {!pool.data ? <Loading {...pool} /> : pool.data.length === 0
          ? <p className="empty">共享池是空的。</p>
          : <table className="tags">
            <tbody>
              {pool.data.map(device => <tr key={device.id}>
                <td><code>{device.serialNumber}</code></td>
                <td>{device.displayName}</td>
              </tr>)}
            </tbody>
          </table>}
      </div>

      <div className="panel">
        <h2>指派情况</h2>
        {!assignments.data ? <Loading {...assignments} /> : assignments.data.length === 0
          ? <p className="empty">还没有指派任何设备。</p>
          : <table className="tags">
            <tbody>
              {assignments.data.map(item => <tr key={item.instanceId}>
                <td><code>{item.serialNumber}</code></td>
                <td>{item.displayName}</td>
                <td>{item.assigneeUserName}</td>
              </tr>)}
            </tbody>
          </table>}
      </div>
    </div>
  </section>;
}
