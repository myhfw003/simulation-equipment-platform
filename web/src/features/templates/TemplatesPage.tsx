import { useAuth } from '../../app/auth';
import { Loading, useLoad } from '../../components/common/feedback';

/**
 * 场景模板列表。本期只做只读清单与编辑入口占位；
 * 参数表单与可视化画布在 M2b（见 docs/08 §4.9）。
 */
export function TemplatesPage() {
  const { api, user } = useAuth();
  const templates = useLoad(api.templates);

  if (!user) return null;
  return <section>
    <div className="sectionTitle">
      <h1>场景模板</h1>
      <button className="plain" onClick={templates.reload}>刷新</button>
    </div>
    <p className="muted">模板的参数表单与可视化画布在 M2b；现在可以先查看有哪些模板可发布。</p>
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
            <div className="buttons">
              <button disabled title="M2b 开放">编辑</button>
              <button disabled title="M2b 开放">发布课次</button>
            </div>
          </div>)}
      </div>}
  </section>;
}
