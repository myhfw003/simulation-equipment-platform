import { useMemo, useState } from 'react';
import { useAuth } from '../../app/auth';
import { useAction, useLoad } from '../../components/common/feedback';
import { Modal } from '../../components/common/ui';
import type { AdminUser } from '../../lib/api';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

const ROLE_LABEL: Record<string, string> = {
  Admin: '管理员', Teacher: '教师', Student: '学生',
};

/** 角色的徽标色调。颜色只是辅助，角色名本身写清楚了。 */
const ROLE_TONE: Record<string, 'ok' | 'violet' | 'warn'> = {
  Student: 'ok', Teacher: 'violet', Admin: 'warn',
};

/** 角色能做的事。与后端的授权口径一致，别在这里吹大。 */
const ROLE_SCOPE: Record<string, string> = {
  Student: '开实例 · 用库存设备 · 加入共享实例',
  Teacher: '查看全部实例 · 故障注入 · 设备库 · 导入学生',
  Admin: '账号 / 审计 · 设备库 · 全部实例',
};

const ROLE_FILTERS = [
  { key: 'all', label: '全部' },
  { key: 'Student', label: '学生' },
  { key: 'Teacher', label: '教师' },
  { key: 'Admin', label: '管理员' },
] as const;

type RoleFilter = typeof ROLE_FILTERS[number]['key'];

/** 新建账号的表单。口令用两次输入，避免手滑。 */
type CreateForm = { userName: string; displayName: string; role: string; password: string; confirm: string };

const EMPTY_CREATE: CreateForm = { userName: '', displayName: '', role: 'Student', password: '', confirm: '' };

/**
 * 账号管理：新建、停用与启用、重置口令、批量导入。
 *
 * 只有管理员能进；后端按同一口径把关。停用立即生效，但不删账号已有的场景与实例。
 */
export function UsersPage() {
  const { api, user } = useAuth();
  const users = useLoad(api.adminUsers);
  const action = useAction();
  const [role, setRole] = useState<RoleFilter>('all');
  const [query, setQuery] = useState('');
  const [creating, setCreating] = useState(false);
  const [form, setForm] = useState<CreateForm>(EMPTY_CREATE);
  const [resetting, setResetting] = useState<AdminUser>();
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [disabling, setDisabling] = useState<AdminUser>();
  const [quotaTarget, setQuotaTarget] = useState<AdminUser>();
  const [quotaValue, setQuotaValue] = useState('');
  const [importing, setImporting] = useState(false);
  const [csv, setCsv] = useState('');
  const [notice, setNotice] = useState('');

  const list = users.data ?? [];

  const filtered = useMemo(() => {
    const q = query.trim().toLowerCase();
    return list.filter(item => {
      if (role !== 'all' && item.role !== role) return false;
      if (!q) return true;
      return [item.userName, item.displayName, ROLE_LABEL[item.role] ?? item.role]
        .join(' ').toLowerCase().includes(q);
    });
  }, [list, role, query]);

  const stats = useMemo(() => ({
    total: list.length,
    active: list.filter(item => item.isActive).length,
    students: list.filter(item => item.role === 'Student' && item.isActive).length,
    staff: list.filter(item => item.role !== 'Student' && item.isActive).length,
    off: list.filter(item => !item.isActive).length,
  }), [list]);

  if (!user) return null;
  if (user.role !== 'Admin') {
    return <div className="callout bad" role="alert">账号管理只对管理员开放。</div>;
  }

  async function submitCreate() {
    if (form.password !== form.confirm) throw new Error('两次输入的口令不一致。');
    if (form.password.length < 12) throw new Error('初始口令至少 12 位。');
    await api.createUser({
      userName: form.userName.trim(),
      displayName: form.displayName.trim(),
      password: form.password,
      role: form.role,
    });
    setCreating(false);
    setForm(EMPTY_CREATE);
    setNotice(`已创建账号 ${form.userName.trim()}（${ROLE_LABEL[form.role]}）。`);
    users.reload();
  }

  async function submitReset() {
    if (!resetting) return;
    if (newPassword !== confirmPassword) throw new Error('两次输入的口令不一致。');
    if (newPassword.length < 12) throw new Error('新口令至少 12 位。');
    await api.resetPassword(resetting.userName, newPassword);
    setResetting(undefined);
    setNewPassword('');
    setConfirmPassword('');
    setNotice(`已重置 ${resetting.userName} 的口令，该账号的旧会话随即失效。`);
  }

  async function submitImport() {
    if (!csv.trim()) throw new Error('请先粘贴 CSV 内容。');
    const result = await api.importUsers(csv);
    setImporting(false);
    setCsv('');
    setNotice(`导入完成：新建 ${result.created} 个，跳过 ${result.skipped} 个，失败 ${result.failed} 个。`);
    users.reload();
  }

  async function submitQuota() {
    if (!quotaTarget) return;
    const trimmed = quotaValue.trim();
    const value = trimmed === '' ? null : Number(trimmed);
    if (value !== null && (!Number.isInteger(value) || value < 0)) {
      throw new Error('实例上限应为不小于 0 的整数；留空恢复全局默认，0 表示不限。');
    }
    await api.setRunQuota(quotaTarget.userName, value);
    setQuotaTarget(undefined);
    setNotice(value === null
      ? `已恢复 ${quotaTarget.userName} 的默认实例上限。`
      : `已将 ${quotaTarget.userName} 的实例上限设为 ${value === 0 ? '不限' : value + ' 个'}。`);
    users.reload();
  }

  async function toggleActive(target: AdminUser) {
    await api.setUserActive(target.userName, !target.isActive);
    setDisabling(undefined);
    setNotice(`已${target.isActive ? '停用' : '启用'} ${target.displayName}。`);
    users.reload();
  }

  return <section className="page">
    <div className="page-head">
      <div>
        <h2 className="page-title">账号管理</h2>
        <p className="page-sub">
          管理平台的学生、教师与管理员账号：新建、停用 / 启用、重置口令。
          停用立即生效，但不会删除账号已有的场景与实例。
        </p>
      </div>
      <div className="page-actions">
        <button className="btn ghost" onClick={() => setImporting(true)}>批量导入</button>
        <button className="btn primary" onClick={() => setCreating(true)}>新建账号</button>
      </div>
    </div>

    {action.error && <div className="callout bad" role="alert">{action.error}</div>}
    {notice && <div className="callout ok" role="status">{notice}</div>}

    <div className="stat-row">
      <div className="stat-card">
        <div className="stat-label">账号总数</div>
        <div className="stat-value mono">{stats.total}</div>
        <div className="stat-sub">{stats.active} 个启用 · {stats.off} 个停用</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">启用学生</div>
        <div className="stat-value mono">{stats.students}</div>
        <div className="stat-sub">可被指派设备、邀请进共享实例</div>
      </div>
      <div className="stat-card">
        <div className="stat-label">启用教师 / 管理员</div>
        <div className="stat-value mono">{stats.staff}</div>
        <div className="stat-sub">可查看全部实例；管理员另有账号与审计权限</div>
      </div>
      <div className={'stat-card' + (stats.off ? ' warn' : '')}>
        <div className="stat-label">已停用</div>
        <div className="stat-value mono">{stats.off}</div>
        <div className="stat-sub">无法登录，已有数据保留</div>
      </div>
    </div>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">账号列表</h3>
        <div className="chips">
          {ROLE_FILTERS.map(item => {
            const count = item.key === 'all'
              ? list.length
              : list.filter(account => account.role === item.key).length;
            return <button key={item.key} type="button"
              className={'chip-btn' + (role === item.key ? ' active' : '')}
              onClick={() => setRole(item.key)}>
              {item.label} <b className="mono">{count}</b>
            </button>;
          })}
        </div>
      </div>
      <div className="panel-body">
        <div className="toolbar">
          <div className="search-box">
            <input className="input" type="search" placeholder="搜索账号或姓名"
              value={query} onChange={event => setQuery(event.target.value)}
              aria-label="搜索账号或姓名" />
          </div>
          <span className="sub">共 {filtered.length} 个账号</span>
        </div>
      </div>
      <div className="table-wrap">
        <table className="data">
          <thead><tr>
            <th>用户</th><th>角色</th><th>状态</th><th>来源 / 创建时间</th><th>权限范围</th><th></th>
          </tr></thead>
          <tbody>
            {filtered.length === 0 ? <tr><td colSpan={6}>
              <div className="empty sm">
                <div className="empty-title">没有匹配的账号</div>
                <div className="empty-sub">换一个角色筛选或关键词。</div>
              </div>
            </td></tr> : filtered.map(item => <tr key={item.userName}>
              <td>
                <div className="cell-user">
                  <span className="avatar sm">{(item.displayName || item.userName).slice(0, 1)}</span>
                  <div>
                    <b>{item.displayName}</b>
                    {item.userName === user.userName && <span className="badge signal">当前登录</span>}
                    <div className="sub mono">{item.userName}</div>
                  </div>
                </div>
              </td>
              <td><span className={'badge ' + (ROLE_TONE[item.role] ?? 'muted')}>
                {ROLE_LABEL[item.role] ?? item.role}</span></td>
              <td>{item.isActive
                ? <span className="badge ok"><i className="dot" />启用</span>
                : <span className="badge muted"><i className="dot" />已停用</span>}</td>
              <td className="sub">
                {item.source}
                <div className="mono">{time.format(new Date(item.createdAt))}</div>
              </td>
              <td className="sub">{ROLE_SCOPE[item.role] ?? '—'}</td>
              <td className="ta-r">
                <div className="row-actions">
                  <button className="btn ghost sm" title={item.runQuota === null || item.runQuota === undefined ? '沿用全局默认' : '已单独设定'}
                    onClick={() => {
                      setQuotaTarget(item);
                      setQuotaValue(item.runQuota === null || item.runQuota === undefined ? '' : String(item.runQuota));
                    }}>{item.runQuota === null || item.runQuota === undefined ? '配额' : `配额 ${item.runQuota === 0 ? '不限' : item.runQuota}`}</button>
                  <button className="btn ghost sm" onClick={() => {
                    setResetting(item);
                    setNewPassword('');
                    setConfirmPassword('');
                  }}>重置口令</button>
                  <button className={'btn ghost sm' + (item.isActive ? ' danger-text' : '')}
                    disabled={item.userName === user.userName}
                    title={item.userName === user.userName ? '不能停用当前登录的账号' : undefined}
                    onClick={() => setDisabling(item)}>
                    {item.isActive ? '停用' : '启用'}
                  </button>
                </div>
              </td>
            </tr>)}
          </tbody>
        </table>
      </div>
    </section>

    <div className="callout info">
      <b>口令约定：</b>初始口令至少 12 位，账号建成后由本人登录修改。
      忘记口令时管理员在这里重置；重置后该账号的旧会话立即失效。
    </div>

    {creating && <Modal title="新建账号" width={620} onClose={() => setCreating(false)}
      foot={<>
        <button className="btn ghost" onClick={() => setCreating(false)}>取消</button>
        <button className="btn primary" disabled={action.pending}
          onClick={() => void action.run(submitCreate)}>
          {action.pending ? '创建中…' : '创建账号'}
        </button>
      </>}>
      <div className="form-grid cols-2">
        <label className="field">
          <span className="label">账号</span>
          <input className="input mono" value={form.userName} maxLength={64}
            autoComplete="off" placeholder="小写字母开头，如 stu_wang"
            onChange={event => setForm({ ...form, userName: event.target.value })} />
          <span className="hint">区分大小写，全局唯一</span>
        </label>
        <label className="field">
          <span className="label">姓名</span>
          <input className="input" value={form.displayName} maxLength={64}
            placeholder="显示在实例、场景与审计里"
            onChange={event => setForm({ ...form, displayName: event.target.value })} />
          <span className="hint">留空就用账号</span>
        </label>
        <label className="field">
          <span className="label">角色</span>
          <select className="select" value={form.role}
            onChange={event => setForm({ ...form, role: event.target.value })}>
            <option value="Student">学生</option>
            <option value="Teacher">教师</option>
            <option value="Admin">管理员</option>
          </select>
          <span className="hint">角色决定可执行的操作</span>
        </label>
        <label className="field">
          <span className="label">初始口令</span>
          <input className="input" type="password" value={form.password} maxLength={64}
            autoComplete="new-password"
            onChange={event => setForm({ ...form, password: event.target.value })} />
          <span className="hint">至少 12 位</span>
        </label>
        <label className="field">
          <span className="label">确认口令</span>
          <input className="input" type="password" value={form.confirm} maxLength={64}
            autoComplete="new-password"
            onChange={event => setForm({ ...form, confirm: event.target.value })} />
        </label>
      </div>
      <div className="callout info" style={{ marginTop: 12 }}>
        新账号创建后立即可用，状态为「启用」。学生账号可被指派设备、被邀请进共享实例；
        教师可查看全部实例并注入故障；管理员额外拥有账号管理、审计日志与设备库权限。
      </div>
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
    </Modal>}

    {resetting && <Modal title="重置口令" width={460} onClose={() => setResetting(undefined)}
      foot={<>
        <button className="btn ghost" onClick={() => setResetting(undefined)}>取消</button>
        <button className="btn primary" disabled={action.pending}
          onClick={() => void action.run(submitReset)}>
          {action.pending ? '处理中…' : '重置口令'}
        </button>
      </>}>
      <div className="modal-scene">
        <b>{resetting.displayName}</b>
        <span className="mono">{resetting.userName} · {ROLE_LABEL[resetting.role]}</span>
      </div>
      <label className="field" style={{ marginTop: 12 }}>
        <span className="label">新口令</span>
        <input className="input" type="password" value={newPassword} maxLength={64}
          autoComplete="new-password" onChange={event => setNewPassword(event.target.value)} />
        <span className="hint">至少 12 位</span>
      </label>
      <label className="field" style={{ marginTop: 12 }}>
        <span className="label">确认新口令</span>
        <input className="input" type="password" value={confirmPassword} maxLength={64}
          autoComplete="new-password" onChange={event => setConfirmPassword(event.target.value)} />
      </label>
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
    </Modal>}

    {quotaTarget && <Modal title="单独配额" width={460} onClose={() => setQuotaTarget(undefined)}
      foot={<>
        <button className="btn ghost" onClick={() => setQuotaTarget(undefined)}>取消</button>
        <button className="btn primary" disabled={action.pending}
          onClick={() => void action.run(submitQuota)}>
          {action.pending ? '处理中…' : '保存'}
        </button>
      </>}>
      <div className="modal-scene">
        <b>{quotaTarget.displayName}</b>
        <span className="mono">{quotaTarget.userName} · {ROLE_LABEL[quotaTarget.role]}</span>
      </div>
      <label className="field" style={{ marginTop: 12 }}>
        <span className="label">同时运行的实例上限</span>
        <input className="input" type="number" min={0} value={quotaValue}
          placeholder="留空 = 沿用全局默认"
          onChange={event => setQuotaValue(event.target.value)} />
        <span className="hint">0 表示不限；留空恢复全局默认（学生默认 20 个）。</span>
      </label>
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
    </Modal>}

    {disabling && <Modal title={disabling.isActive ? '停用账号' : '启用账号'} width={460}
      onClose={() => setDisabling(undefined)}
      foot={<>
        <button className="btn ghost" onClick={() => setDisabling(undefined)}>取消</button>
        <button className={'btn ' + (disabling.isActive ? 'danger' : 'primary')} disabled={action.pending}
          onClick={() => void action.run(() => toggleActive(disabling))}>
          {disabling.isActive ? '停用' : '启用'}
        </button>
      </>}>
      <p className="modal-text">
        停用 {disabling.displayName}（{disabling.userName}）？
        停用后该账号无法登录，也不能被指派设备或邀请进共享实例；已有实例保持不变。
      </p>
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
    </Modal>}

    {importing && <Modal title="批量导入账号" width={620} onClose={() => setImporting(false)}
      foot={<>
        <button className="btn ghost" onClick={() => setImporting(false)}>取消</button>
        <button className="btn primary" disabled={action.pending}
          onClick={() => void action.run(submitImport)}>
          {action.pending ? '导入中…' : '导入'}
        </button>
      </>}>
      <p className="modal-text">
        首行表头：<span className="mono">用户名,显示名,初始密码,角色</span>；
        角色取 admin / teacher / student。登录名已存在的行会跳过，格式错误的行计入失败数。
      </p>
      <label className="field">
        <span className="label">CSV 内容</span>
        <textarea className="textarea" rows={8} value={csv} spellCheck={false}
          placeholder={'用户名,显示名,初始密码,角色\nu-001,张三,初始口令-2026,student'}
          onChange={event => setCsv(event.target.value)} />
      </label>
      {action.error && <div className="err-text" role="alert">{action.error}</div>}
    </Modal>}
  </section>;
}
