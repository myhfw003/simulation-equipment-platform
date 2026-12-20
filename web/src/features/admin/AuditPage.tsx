import { useMemo, useState } from 'react';
import { useAuth } from '../../app/auth';
import { useAction, useLoad } from '../../components/common/feedback';
import type { AuditEntry } from '../../lib/api';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'short', timeStyle: 'medium' });

const PAGE_SIZES = [20, 50, 100];

/** 动作分前缀归组，与后端的动作命名一致。 */
const GROUPS = [
  { key: 'all', label: '全部' },
  { key: 'run', label: '实例操作' },
  { key: 'scene', label: '场景变更' },
  { key: 'device', label: '设备库' },
  { key: 'account', label: '账号' },
  { key: 'auth', label: '登录' },
] as const;

type GroupKey = typeof GROUPS[number]['key'];

/** 动作的中文名。认不出来的就原样显示动作代码，不猜。 */
const ACTION_LABEL: Record<string, string> = {
  // 实例
  'run.activate': '激活 Modbus',
  'run.activate.denied': '激活被拒',
  'run.deactivate': '撤销 Modbus 激活',
  'run.deactivate.denied': '撤销被拒',
  'run.pause': '暂停时钟',
  'run.resume': '恢复时钟',
  'run.speed': '调整倍速',
  'run.step': '推进步数',
  'run.stop': '停止实例',
  'run.stop.denied': '停止被拒',
  'run.tag.write': '写入控制量',
  'run.fault.inject': '注入运行故障',
  'run.fault.clear': '清除运行故障',
  'run.fault.clear.miss': '清除故障未命中',
  'run.fault.denied': '注入故障被拒',
  'run.token.issue': '发放连接令牌',
  'run.token.revoke': '收回连接令牌',
  // 场景
  'scene.save': '保存场景',
  'scene.instantiate': '展开场景',
  'scene.invite': '邀请成员',
  'scene.join': '加入共享实例',
  'scene.delete': '删除场景',
  // 设备库
  'device.create': '新增库存设备',
  'device.clone': '复制设备母本',
  'device.assign': '指派设备',
  'device.unassign': '收回设备',
  'device.distribute': '批量铺开设备',
  'device.pool.add': '放入共享池',
  'device.pool.remove': '移出共享池',
  'device.retire': '报废设备',
  'device-recipe.create': '新增设备配方',
  'device-recipe.update': '修改设备配方',
  'device-recipe.delete': '删除设备配方',
  // 账号与登录
  'account.create': '新建账号',
  'account.disable': '停用账号',
  'account.enable': '启用账号',
  'account.reset-password': '重置口令',
  'account.run-quota': '设定单独配额',
  'user.import': '批量导入账号',
  'auth.login': '登录',
  'auth.login.failed': '登录失败',
  'auth.logout': '退出登录',
  'auth.password.changed': '修改口令',
  // 接入
  'connection.redeem': '凭令牌接入',
  'connection.redeem.denied': '接入被拒',
};

/** 动作的徽标色调。 */
function toneOf(action: string): 'ok' | 'warn' | 'bad' | 'signal' | 'violet' | 'muted' {
  if (/^run\.fault\./.test(action)) return 'warn';
  if (/^run\.(stop|deactivate)$/.test(action) || /logout$/.test(action)) return 'muted';
  if (/^scene\.delete$/.test(action) || /^device\.revoke$/.test(action)) return 'muted';
  if (/^(device|device-recipe|account|user\.import)\./.test(action)) return 'violet';
  if (/^auth\./.test(action)) return 'ok';
  return 'signal';
}

/** 动作归组：取第一个点号前的前缀。设备配方单列到设备库。 */
function groupOf(action: string): string {
  const index = action.indexOf('.');
  if (index <= 0) return 'other';
  const prefix = action.slice(0, index);
  return prefix === 'device-recipe' ? 'device' : prefix;
}

/** datetime-local 的值转成 ISO 时间。空值表示不限。 */
function toIso(value: string) {
  if (!value) return undefined;
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? undefined : parsed.toISOString();
}

/** 把当前筛选出的记录拼成 CSV 文本。 */
function toCsv(items: AuditEntry[]) {
  const cell = (value: string) => {
    const text = value ?? '';
    return /[",\n]/.test(text) ? '"' + text.replace(/"/g, '""') + '"' : text;
  };
  const head = ['时间', '操作人', '动作代码', '动作', '对象', '来源 IP', '说明'];
  const rows = items.map(entry => [
    new Date(entry.occurredAt).toISOString(),
    entry.userId || '系统',
    entry.action,
    ACTION_LABEL[entry.action] ?? entry.action,
    entry.targetType + (entry.targetId ? ' ' + entry.targetId : ''),
    entry.ipAddress,
    entry.detail,
  ].map(cell).join(','));
  return '﻿' + [head.join(','), ...rows].join('\r\n');
}

/**
 * 审计日志：按动作、操作者与时间范围过滤，并分页。
 * 记录里不出现 MQTT 凭据与接线单口令。
 */
export function AuditPage() {
  const { api, user } = useAuth();
  const action = useAction();
  const [action_, setActionFilter] = useState('');
  const [actor, setActor] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [group, setGroup] = useState<GroupKey>('all');
  const [limit, setLimit] = useState(50);
  const [offset, setOffset] = useState(0);
  const [applied, setApplied] = useState({ action: '', actor: '', from: '', to: '' });

  const page = useLoad(() => api.audit({
    action: applied.action || undefined,
    actor: applied.actor || undefined,
    from: toIso(applied.from),
    to: toIso(applied.to),
    limit,
    offset,
  }));
  const accounts = useLoad(api.adminUsers);

  const data = page.data;
  const items = data?.items ?? [];
  const total = data?.total ?? 0;

  // 分组筛选在前端做：后端只按动作前缀过滤，分组是展示层的归类。
  const shown = useMemo(
    () => (group === 'all' ? items : items.filter(entry => groupOf(entry.action) === group)),
    [items, group]);

  const counts = useMemo(() => ({
    run: items.filter(entry => groupOf(entry.action) === 'run').length,
    scene: items.filter(entry => groupOf(entry.action) === 'scene').length,
    asset: items.filter(entry => ['device', 'account'].includes(groupOf(entry.action))).length,
  }), [items]);

  if (!user) return null;
  if (user.role !== 'Admin') {
    return <div className="callout bad" role="alert">审计日志只对管理员开放。</div>;
  }

  // useLoad 只认版本号：条件变了要显式重新取数，否则表格还是上一次的。
  function filter() {
    setOffset(0);
    setApplied({ action: action_.trim(), actor: actor.trim(), from, to });
    page.reload();
  }

  function reset() {
    setActionFilter('');
    setActor('');
    setFrom('');
    setTo('');
    setOffset(0);
    setApplied({ action: '', actor: '', from: '', to: '' });
    page.reload();
  }

  function exportCsv() {
    const blob = new Blob([toCsv(shown)], { type: 'text/csv;charset=utf-8' });
    const link = document.createElement('a');
    const now = new Date();
    const stamp = `${now.getFullYear()}${String(now.getMonth() + 1).padStart(2, '0')}${String(now.getDate()).padStart(2, '0')}`;
    link.href = URL.createObjectURL(blob);
    link.download = `simyard-audit-${stamp}.csv`;
    link.click();
    URL.revokeObjectURL(link.href);
  }

  return <section className="page">
    <div className="page-head">
      <div>
        <h2 className="page-title">审计日志</h2>
        <p className="page-sub">
          谁在什么时候对哪个对象做了什么：开实例、激活连接、写入控制量、注入故障、
          改场景、管设备与账号，全部按时间倒序记录在案。
        </p>
      </div>
      <div className="page-actions">
        <button className="btn ghost" onClick={exportCsv} disabled={shown.length === 0}>导出 CSV</button>
        <button className="btn ghost" onClick={page.reload}>刷新</button>
      </div>
    </div>

    {action.error && <div className="callout bad" role="alert">{action.error}</div>}

    <div className="callout info">
      <b>说明：</b>故障注入只记入审计日志，<b>不会通知</b>实例归属者——这是教学验收的一部分：
      学生要从数据里自己看出异常。
    </div>

    <div className="stat-row">
      <div className="stat-card">
        <div className="stat-label">记录总数</div>
        <div className="stat-value mono">{total}</div>
        <div className="stat-sub">符合当前筛选条件的全部记录</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">本页实例操作</div>
        <div className="stat-value mono">{counts.run}</div>
        <div className="stat-sub">开实例、激活、暂停、写入、故障、停止</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">本页场景变更</div>
        <div className="stat-value mono">{counts.scene}</div>
        <div className="stat-sub">新建、编辑、删除、展开场景</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">本页设备与账号</div>
        <div className="stat-value mono">{counts.asset}</div>
        <div className="stat-sub">设备库流转与账号管理</div>
      </div>
    </div>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">操作记录</h3>
        <span className="sub">本页显示 {shown.length} 条 / 符合条件共 {total} 条</span>
      </div>
      <div className="panel-body">
        <div className="toolbar">
          <div className="chips">
            {GROUPS.map(item => <button key={item.key} type="button"
              className={'chip-btn' + (group === item.key ? ' active' : '')}
              onClick={() => setGroup(item.key)}>{item.label}</button>)}
          </div>
          <select className="select" value={applied.actor} aria-label="操作者"
            onChange={event => {
              const next = event.target.value;
              setActor(next);
              setOffset(0);
              setApplied({ ...applied, actor: next });
              page.reload();
            }}>
            <option value="">全部操作人</option>
            {(accounts.data ?? []).map(item =>
              <option key={item.userName} value={item.userName}>
                {item.displayName}（{item.userName}）
              </option>)}
          </select>
          <div className="search-box">
            <input className="input" type="search" placeholder="动作代码前缀，例：run"
              value={action_} onChange={event => setActionFilter(event.target.value)}
              aria-label="按动作代码筛选" />
          </div>
        </div>
        <div className="form-grid cols-4">
          <label className="field">
            <span className="label">从</span>
            <input className="input" type="datetime-local" value={from}
              onChange={event => setFrom(event.target.value)} />
          </label>
          <label className="field">
            <span className="label">到</span>
            <input className="input" type="datetime-local" value={to}
              onChange={event => setTo(event.target.value)} />
          </label>
          <label className="field">
            <span className="label">每页</span>
            <select className="select" value={String(limit)} onChange={event => {
              setLimit(Number(event.target.value));
              setOffset(0);
              page.reload();
            }}>
              {PAGE_SIZES.map(size => <option key={size} value={size}>{size} 条</option>)}
            </select>
          </label>
          <div className="field">
            <span className="label">操作</span>
            <div className="row-actions">
              <button className="btn primary" onClick={filter}>筛选</button>
              <button className="btn ghost" onClick={reset}>清空条件</button>
            </div>
          </div>
        </div>
      </div>
      <div className="table-wrap">
        <table className="data">
          <thead><tr>
            <th>时间</th><th>操作人</th><th>动作</th><th>对象</th><th>来源 IP</th><th>说明</th>
          </tr></thead>
          <tbody>
            {shown.length === 0 ? <tr><td colSpan={6}>
              <div className="empty sm">
                <div className="empty-title">没有匹配的审计记录</div>
                <div className="empty-sub">换一个分组、操作人或关键词试试。</div>
              </div>
            </td></tr> : shown.map((entry, index) => <tr key={entry.occurredAt + entry.action + index}>
              <td className="mono nowrap">
                <time dateTime={entry.occurredAt}>{time.format(new Date(entry.occurredAt))}</time>
              </td>
              <td>
                <div className="cell-user">
                  <span className={'avatar sm' + (entry.userId ? '' : ' sys')}>
                    {entry.userId ? entry.userId.slice(0, 1).toUpperCase() : '·'}</span>
                  <div>
                    <b>{entry.userId || '系统'}</b>
                    <div className="sub mono">{entry.userId || 'system'}</div>
                  </div>
                </div>
              </td>
              <td>
                <span className={'badge ' + toneOf(entry.action)}>{ACTION_LABEL[entry.action] ?? entry.action}</span>
                <div className="sub mono">{entry.action}</div>
              </td>
              <td className="mono">
                {entry.targetType || '—'}
                {entry.targetId && <div className="sub">{entry.targetId}</div>}
              </td>
              <td className="mono sub">{entry.ipAddress || '—'}</td>
              <td>{entry.detail || '—'}</td>
            </tr>)}
          </tbody>
        </table>
      </div>
      <div className="panel-foot">
        <span className="sub">
          {total === 0 ? '0' : offset + 1}–{Math.min(offset + items.length, total)} / {total}
        </span>
        <div className="row-actions">
          <button className="btn ghost sm" disabled={offset === 0}
            onClick={() => { setOffset(Math.max(0, offset - limit)); page.reload(); }}>上一页</button>
          <button className="btn ghost sm" disabled={offset + items.length >= total}
            onClick={() => { setOffset(offset + limit); page.reload(); }}>下一页</button>
        </div>
      </div>
    </section>
  </section>;
}
