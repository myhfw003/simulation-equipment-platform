import { useState } from 'react';
import { useAuth } from '../../app/auth';
import { Loading, useAction, useLoad } from '../../components/common/feedback';
import type { AdminUser } from '../../lib/api';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

const ROLE_LABEL: Record<string, string> = {
  Admin: '管理员', Teacher: '教师', Student: '学生',
};

/**
 * 账号管理：导入名单、停用与启用、重置口令。
 * 只有管理员能进；后端按同一口径把关。
 */
export function UsersPage() {
  const { api, user } = useAuth();
  const users = useLoad(api.adminUsers);
  const action = useAction();
  const [csv, setCsv] = useState('');
  const [imported, setImported] = useState('');
  const [resetting, setResetting] = useState<string>();
  const [password, setPassword] = useState('');

  if (!user) return null;
  if (user.role !== 'Admin') {
    return <div className="feedback" role="alert">账号管理只对管理员开放。</div>;
  }

  function toggleActive(target: AdminUser) {
    void action.run(async () => {
      await api.setUserActive(target.userName, !target.isActive);
      users.reload();
    });
  }

  async function reset() {
    if (!resetting) return;
    if (password.length < 12) throw new Error('新口令至少 12 位。');
    const name = resetting;
    await api.resetPassword(name, password);
    setResetting(undefined);
    setPassword('');
  }

  async function importCsv() {
    if (!csv.trim()) throw new Error('请先粘贴 CSV 内容。');
    const result = await api.importUsers(csv);
    setImported(`新建 ${result.created} 个，跳过 ${result.skipped} 个，失败 ${result.failed} 个。`);
    setCsv('');
    users.reload();
  }

  const list = users.data ?? [];

  return <section>
    <div className="sectionTitle">
      <h1>账号管理</h1>
      <button className="plain" onClick={users.reload}>刷新</button>
    </div>
    {action.error && <p role="alert">{action.error}</p>}
    {imported && <p className="success" role="status">{imported}</p>}

    <div className="panel">
      <h2>批量导入</h2>
      <p className="muted">
        首行表头：<code>用户名,显示名,初始密码,角色</code>；角色取 admin / teacher / student。
        导入后学生用初始密码登录，登录名区分大小写。
      </p>
      <label>CSV 内容
        <textarea rows={5} value={csv} onChange={event => setCsv(event.target.value)}
          placeholder={'用户名,显示名,初始密码,角色\nu-001,张三,初始口令-2026,student'}
          spellCheck={false} aria-label="CSV 内容" />
      </label>
      <button className="primary" disabled={action.pending} onClick={() => void action.run(importCsv)}>
        {action.pending ? '导入中…' : '导入'}
      </button>
    </div>

    <div className="panel">
      <div className="sectionTitle"><h2>账号清单</h2>
        <span className="muted">共 {list.length} 个</span>
      </div>
      {!users.data ? <Loading {...users} /> : list.length === 0
        ? <p className="empty">还没有账号。</p>
        : <table className="tags">
          <thead><tr><th>用户名</th><th>显示名</th><th>角色</th><th>状态</th><th>创建时间</th><th>操作</th></tr></thead>
          <tbody>
            {list.map(item => <tr key={item.userName}>
              <td><code>{item.userName}</code></td>
              <td>{item.displayName}</td>
              <td>{ROLE_LABEL[item.role] ?? item.role}</td>
              <td>
                <span className={'state' + (item.isActive ? ' on' : '')}>
                  {item.isActive ? '启用' : '停用'}
                </span>
              </td>
              <td><time dateTime={item.createdAt}>{time.format(new Date(item.createdAt))}</time>
                <small className="muted"> {item.source}</small></td>
              <td>
                <div className="buttons">
                  <button onClick={() => void toggleActive(item)} disabled={action.pending}>
                    {item.isActive ? '停用' : '启用'}
                  </button>
                  <button onClick={() => { setResetting(item.userName); setPassword(''); }}
                    disabled={action.pending}>重置口令</button>
                </div>
              </td>
            </tr>)}
          </tbody>
        </table>}
    </div>

    {resetting && <div className="panel">
      <h2>重置「{resetting}」的口令</h2>
      <p className="muted">新口令至少 12 位。重置后该账号的旧会话立即失效，需要用新口令重新登录。</p>
      <label>新口令
        <input type="password" value={password} autoComplete="new-password"
          onChange={event => setPassword(event.target.value)} aria-label="新口令" />
      </label>
      <div className="buttons">
        <button className="primary" disabled={action.pending} onClick={() => void action.run(reset)}>
          {action.pending ? '处理中…' : '确认重置'}
        </button>
        <button onClick={() => { setResetting(undefined); setPassword(''); }}>取消</button>
      </div>
    </div>}
  </section>;
}
