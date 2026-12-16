import { Link, useNavigate, useParams } from 'react-router';
import { useAuth } from '../../app/auth';
import { Loading, useLoad } from '../../components/common/feedback';
import { TemplateEditor } from './TemplateEditor';

const time = new Intl.DateTimeFormat('zh-CN', { dateStyle: 'medium', timeStyle: 'short' });

/**
 * 场景模板列表。学生只读公开模板；教师可以新建与编辑。
 * 参数表单与连线画布在 M2b（见 docs/08 §5.4）。
 */
export function TemplatesPage() {
  const { api, user } = useAuth();
  const templates = useLoad(api.templates);

  if (!user) return null;
  const teacher = user.role !== 'Student';

  return <section>
    <div className="sectionTitle">
      <h1>场景模板</h1>
      <div className="buttons">
        {teacher && <Link className="buttonLink" to="/templates/new">新建模板</Link>}
        <button className="plain" onClick={templates.reload}>刷新</button>
      </div>
    </div>
    {!templates.data ? <Loading {...templates} /> : templates.data.length === 0
      ? <p className="empty">还没有可用的场景模板。</p>
      : <div className="panel list">
        {templates.data.map(template =>
          <div className="publication" key={template.id}>
            <div className="row">
              <strong>{template.name}</strong>
              <small>创建者 · {template.ownerId}</small>
              <code>#{template.id}</code>
            </div>
            <div className="meta">
              <span>结构版本 {template.schemaVersion}</span>
              <span>{template.isPublic ? '公开' : '私有'}</span>
              {template.updatedAt && <time dateTime={template.updatedAt}>{time.format(new Date(template.updatedAt))}</time>}
            </div>
            {teacher && <div className="buttons">
              {/* 后端只允许归属者与管理员改模板，入口跟着同一口径。 */}
              {(template.ownerId === user.userName || user.role === 'Admin') &&
                <Link className="buttonLink" to={`/templates/${template.id}`}>编辑</Link>}
              <button disabled title="M2b 开放">发布课次</button>
            </div>}
          </div>)}
      </div>}
    {teacher && <p className="muted">
      模板决定场景里有哪些设备、参数怎么填、点位绑到哪个寄存器。
      组件与参数来自设备目录，改设备不用改模板。
    </p>}
  </section>;
}

/** 模板编辑路由：/templates/new 与 /templates/:templateId 共用。 */
export function TemplateEditorRoute() {
  const { api } = useAuth();
  const navigate = useNavigate();
  const { templateId } = useParams();

  return <TemplateEditor
    // 按模板号重挂：切换模板时表单要重新载入，画布上的手动位置也不能带过去。
    key={templateId ?? 'new'}
    api={api}
    templateId={templateId && templateId !== 'new' ? Number(templateId) : undefined}
    onDone={() => navigate('/templates')} />;
}
