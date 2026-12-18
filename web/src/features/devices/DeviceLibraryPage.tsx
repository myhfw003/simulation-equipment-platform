import { useMemo, useState } from 'react';
import { useAuth } from '../../app/auth';
import { useAction, useLoad } from '../../components/common/feedback';
import { Icon } from '../../components/common/Icon';
import { Modal } from '../../components/common/ui';
import type { DeviceInstance } from '../../lib/api';

/**
 * 设备状态。分两个维度看：
 *
 * - 指派关系：设备分给了哪个学生（`DeviceAssignments` 表）
 * - 设备自身的状态：在库 / 共享池 / 已随实例发放 / 已退役
 *
 * 后端的 `Assigned` 指的是「已随某个运行实例发放」，不是「已指派给某个学生」，
 * 所以页面上把这两件事分开：已指派看指派关系，其余看状态。
 */
type StatusKey = 'Available' | 'Assigned' | 'Shared' | 'Issued' | 'Retired';

const STATUS_LABEL: Record<StatusKey, string> = {
  Available: '在库',
  Assigned: '已指派',
  Shared: '共享中',
  Issued: '已发放',
  Retired: '已退役',
};

const STATUS_TONE: Record<StatusKey, 'ok' | 'violet' | 'signal' | 'muted'> = {
  Available: 'ok', Assigned: 'signal', Shared: 'violet', Issued: 'muted', Retired: 'muted',
};

const STATUS_FILTERS = [
  { key: 'all', label: '全部' },
  { key: 'Available', label: '在库' },
  { key: 'Assigned', label: '已指派' },
  { key: 'Shared', label: '共享中' },
  { key: 'Issued', label: '已发放' },
  { key: 'Retired', label: '已退役' },
] as const;

type StatusFilter = typeof STATUS_FILTERS[number]['key'];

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
 * 放进共享池（所有学生都能连，只读）。同一台设备同一时刻只能处于一种状态。
 */
export function DeviceLibraryPage() {
  const { api, user } = useAuth();
  const types = useLoad(api.deviceTypes);
  const devices = useLoad(() => api.deviceInstances({ take: 200 }));
  const pool = useLoad(api.poolDevices);
  const assignments = useLoad(api.deviceAssignments);
  const students = useLoad(api.students);
  const action = useAction();

  const [status, setStatus] = useState<StatusFilter>('all');
  const [typeFilter, setTypeFilter] = useState('');
  const [query, setQuery] = useState('');
  const [picked, setPicked] = useState<number[]>([]);
  const [pickedStudents, setPickedStudents] = useState<string[]>([]);
  const [notice, setNotice] = useState('');

  // 新增库存设备
  const [adding, setAdding] = useState(false);
  const [newType, setNewType] = useState('');
  const [newCount, setNewCount] = useState(4);

  // 指派给某个学生
  const [assigning, setAssigning] = useState<DeviceInstance[]>();
  const [assignee, setAssignee] = useState('');

  const list = devices.data?.items ?? [];
  const roster = students.data ?? [];
  const sensorTypes = (types.data ?? []).filter(item => item.category !== '过程');

  // 指派关系单独取：设备表里的 Assigned 是「已随实例发放」，不是「已指派给谁」。
  const holderOf = useMemo(() => {
    const map = new Map<number, string>();
    for (const item of assignments.data ?? []) map.set(item.instanceId, item.assigneeUserName);
    return map;
  }, [assignments.data]);

  const statusOf = useMemo(() => (device: DeviceInstance): StatusKey => {
    if (holderOf.has(device.id)) return 'Assigned';
    switch (device.state) {
      case 'Shared': return 'Shared';
      case 'Assigned': return 'Issued';
      case 'Retired': return 'Retired';
      default: return 'Available';
    }
  }, [holderOf]);

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    return list.filter(device => {
      if (status !== 'all' && statusOf(device) !== status) return false;
      if (typeFilter && device.type !== typeFilter) return false;
      if (!q) return true;
      return [device.serialNumber, device.displayName, device.model, holderOf.get(device.id) ?? '']
        .join(' ').toLowerCase().includes(q);
    });
  }, [list, status, statusOf, typeFilter, holderOf, query]);

  const stats = useMemo(() => ({
    total: list.length,
    available: list.filter(device => statusOf(device) === 'Available').length,
    assigned: list.filter(device => statusOf(device) === 'Assigned').length,
    shared: list.filter(device => statusOf(device) === 'Shared').length,
    issued: list.filter(device => statusOf(device) === 'Issued').length,
  }), [list, statusOf]);

  if (!user) return null;
  if (user.role === 'Student') return null;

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
    if (!newType) throw new Error('请选择设备类型。');
    if (newCount < 1) throw new Error('数量至少是 1。');
    const created = await api.createDevices('', [{ type: newType, count: newCount }]);
    setAdding(false);
    setNewType('');
    setNewCount(4);
    setNotice(`已创建 ${created.length} 台设备，每台有自己的序列号与校准偏差。`);
    refresh();
  }

  async function addToPool(ids: number[]) {
    if (!ids.length) throw new Error('请先勾选设备。');
    const result = await api.addToPool(ids);
    setNotice(`${result.inPool} 台设备进入共享池：所有学生都能连，只读。`);
    setPicked([]);
    refresh();
  }

  async function removeFromPool(ids: number[]) {
    if (!ids.length) throw new Error('请先勾选设备。');
    const result = await api.removeFromPool(ids);
    setNotice(`${result.removed} 台设备离开共享池，回到库存。`);
    setPicked([]);
    refresh();
  }

  async function assign() {
    if (!assignee) throw new Error('请选择要指派给的学生。');
    if (!assigning?.length) throw new Error('请先勾选设备。');
    const result = await api.assignDevices(assignee, assigning.map(device => device.id));
    setNotice(`已把 ${result.assigned} 台设备指派给 ${assignee}，他会拿到自己的站号。`);
    setAssigning(undefined);
    setAssignee('');
    setPicked([]);
    refresh();
  }

  async function unassign(ids: number[]) {
    if (!ids.length) throw new Error('请先勾选设备。');
    const result = await api.unassignDevices(ids);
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

  function typeName(type: string): string {
    return (types.data ?? []).find(item => item.type === type)?.displayName ?? type;
  }

  function rowActions(device: DeviceInstance) {
    const status = statusOf(device);
    if (status === 'Available') return <>
      <button className="btn ghost sm"
        onClick={() => { setAssigning([device]); setAssignee(''); }}>指派</button>
      <button className="btn ghost sm"
        onClick={() => void action.run(() => addToPool([device.id]))}>放入共享池</button>
    </>;
    if (status === 'Assigned') return <>
      <button className="btn ghost sm"
        onClick={() => void action.run(() => unassign([device.id]))}>取消指派</button>
    </>;
    if (status === 'Shared') return <>
      <button className="btn ghost sm"
        onClick={() => void action.run(() => removeFromPool([device.id]))}>移出共享池</button>
    </>;
    return <span className="sub">{status === 'Issued' ? '随实例发放' : '已退役'}</span>;
  }

  return <section className="page">
    <div className="page-head">
      <div>
        <h2 className="page-title">设备库</h2>
        <p className="page-sub">
          设备库是「库存（Stock）」设备的母本仓库：按「类型 × 数量」批量造出来的每台设备
          都有自己的序列号与校准偏差，因此同型号的读数不会完全一样。
          指派给学生后他能读写，放进共享池后所有学生都能连、但只能读。
        </p>
      </div>
      <div className="page-actions">
        <button className="btn primary" onClick={() => setAdding(true)}>
          <Icon name="plus" /><span>新增库存设备</span>
        </button>
      </div>
    </div>

    {action.error && <div className="callout bad" role="alert">{action.error}</div>}
    {notice && <div className="callout ok" role="status">{notice}</div>}

    <div className="stat-row">
      <div className="stat-card">
        <div className="stat-label">设备总数</div>
        <div className="stat-value mono">{stats.total}</div>
        <div className="stat-sub">其中 {stats.issued} 台已随实例发放</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">在库</div>
        <div className="stat-value mono">{stats.available}</div>
        <div className="stat-sub">可指派给学生或放入共享池</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">已指派</div>
        <div className="stat-value mono">{stats.assigned}</div>
        <div className="stat-sub">已分给某个学生账号，可写</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">共享池</div>
        <div className="stat-value mono">{stats.shared}</div>
        <div className="stat-sub">只读共享，所有实例可取用</div>
      </div>
    </div>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">设备清单</h3>
        <div className="chips">
          {STATUS_FILTERS.map(item => {
            const count = item.key === 'all'
              ? list.length
              : list.filter(device => statusOf(device) === item.key).length;
            return <button key={item.key} type="button"
              className={'chip-btn' + (status === item.key ? ' active' : '')}
              onClick={() => setStatus(item.key)}>
              {item.label} <b className="mono">{count}</b>
            </button>;
          })}
        </div>
      </div>
      <div className="panel-body">
        <div className="toolbar">
          <div className="search-box">
            <input className="input" type="search" placeholder="搜索序列号、型号、持有人"
              value={query} onChange={event => setQuery(event.target.value)}
              aria-label="搜索设备" />
          </div>
          <select className="select" value={typeFilter} aria-label="按类型筛选"
            onChange={event => setTypeFilter(event.target.value)}>
            <option value="">全部类型</option>
            {(types.data ?? []).filter(item => item.category !== '过程').map(item =>
              <option key={item.type} value={item.type}>{item.displayName}</option>)}
          </select>
          <span className="sub">共 {filtered.length} 台</span>
        </div>
      </div>
      <div className="table-wrap">
        <table className="data">
          <thead><tr>
            <th style={{ width: 36 }}></th>
            <th>设备</th><th>型号</th><th>状态</th><th>持有人 / 去向</th><th>校准偏差</th><th></th>
          </tr></thead>
          <tbody>
            {filtered.length === 0 ? <tr><td colSpan={7}>
              <div className="empty sm">
                <div className="empty-title">没有匹配的设备</div>
                <div className="empty-sub">换一个状态筛选或关键词。</div>
              </div>
            </td></tr> : filtered.map(device => <tr key={device.id}>
              <td>
                <input type="checkbox" checked={picked.includes(device.id)}
                  onChange={() => toggle(device.id)} aria-label={`选择 ${device.serialNumber}`} />
              </td>
              <td>
                <div className="cell-user">
                  <span className="comp-ico"><Icon name="chip" /></span>
                  <div>
                    <b>{device.displayName || typeName(device.type)}</b>
                    <div className="sub mono">{device.serialNumber}</div>
                  </div>
                </div>
              </td>
              <td className="sub">{device.model || '—'}</td>
              <td><span className={'badge ' + STATUS_TONE[statusOf(device)]}>
                {STATUS_LABEL[statusOf(device)]}</span></td>
              <td className="sub">{holderOf.get(device.id) ?? '—'}</td>
              <td className="mono sub">{calibration(device)}</td>
              <td className="ta-r"><div className="row-actions">{rowActions(device)}</div></td>
            </tr>)}
          </tbody>
        </table>
      </div>
      {picked.length > 0 && <div className="panel-foot">
        <span className="sub">已勾选 {picked.length} 台</span>
        <div className="row-actions">
          <button className="btn ghost sm" onClick={() => { setAssigning(picked.map(id => list.find(device => device.id === id)!)); setAssignee(''); }}>
            指派给…
          </button>
          <button className="btn ghost sm" onClick={() => void action.run(() => unassign(picked))}>取消指派</button>
          <button className="btn ghost sm" onClick={() => void action.run(() => addToPool(picked))}>加入共享池</button>
          <button className="btn ghost sm" onClick={() => void action.run(() => removeFromPool(picked))}>移出共享池</button>
          <button className="btn ghost sm" onClick={() => setPicked([])}>清除选择</button>
        </div>
      </div>}
    </section>

    <section className="panel">
      <div className="panel-head"><h3 className="panel-title">按学生批量铺开</h3></div>
      <div className="panel-body">
        <p className="page-sub" style={{ marginBottom: 10 }}>
          一个班几十台设备一台台指派不现实。这里勾好设备、再勾好学生，
          设备按序列号顺序连续切分，一人一份，数量尽量均等；设备不够时排在后面的人分不到。
        </p>
        <div className="roster">
          {roster.length === 0 && <span className="sub">还没有学生账号。</span>}
          {roster.map(student =>
            <label className="mapping" key={student.userName}>
              <input type="checkbox" checked={pickedStudents.includes(student.userName)}
                onChange={() => toggleStudent(student.userName)} />
              {student.displayName}（{student.userName}）
            </label>)}
        </div>
        <div className="row-actions" style={{ marginTop: 12 }}>
          <span className="sub">已勾选 {picked.length} 台设备 · {pickedStudents.length} 个学生</span>
          <button className="btn primary" disabled={action.pending}
            onClick={() => void action.run(distribute)}>铺开</button>
        </div>
      </div>
    </section>

    <div className="callout info">
      <b>占用规则：</b>同一台设备母本同一时刻只能处于一种状态——在库、已指派或共享池。
      已指派的设备要先取消指派才能放进共享池；共享池设备指派给别人时会自动移出池子。
      已随实例发放的设备（场景展开时生成的副本）不再回到库存。序列号相同的设备不能重复入库。
    </div>

    {adding && <Modal title="新增库存设备" width={520} onClose={() => setAdding(false)}
      foot={<>
        <button className="btn ghost" onClick={() => setAdding(false)}>取消</button>
        <button className="btn primary" disabled={action.pending}
          onClick={() => void action.run(create)}>
          {action.pending ? '创建中…' : '创建'}
        </button>
      </>}>
      <div className="form-grid cols-2">
        <label className="field">
          <span className="label">设备类型</span>
          <select className="select" value={newType} onChange={event => setNewType(event.target.value)}>
            <option value="">选择类型…</option>
            {sensorTypes.map(item =>
              <option key={item.type} value={item.type}>
                {item.displayName}{item.model ? `（${item.model}）` : ''}
              </option>)}
          </select>
        </label>
        <label className="field">
          <span className="label">数量</span>
          <input className="input" type="number" min={1} max={200} value={newCount}
            onChange={event => setNewCount(Number(event.target.value))} />
          <span className="hint">每台设备有自己的序列号与校准偏差</span>
        </label>
      </div>
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
    </Modal>}

    {assigning && <Modal title="指派设备" width={520} onClose={() => setAssigning(undefined)}
      foot={<>
        <button className="btn ghost" onClick={() => setAssigning(undefined)}>取消</button>
        <button className="btn primary" disabled={action.pending}
          onClick={() => void action.run(assign)}>
          {action.pending ? '指派中…' : '指派'}
        </button>
      </>}>
      <div className="modal-scene">
        <b>{assigning.length} 台设备</b>
        <span className="mono">{assigning.map(device => device.serialNumber).join('、')}</span>
      </div>
      <label className="field" style={{ marginTop: 12 }}>
        <span className="label">指派给</span>
        <select className="select" value={assignee} onChange={event => setAssignee(event.target.value)}>
          <option value="">选择学生…</option>
          {roster.map(student =>
            <option key={student.userName} value={student.userName}>
              {student.displayName}（{student.userName}）
            </option>)}
        </select>
        <span className="hint">指派后该学生开实例时能读写这台设备</span>
      </label>
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
    </Modal>}
  </section>;
}
