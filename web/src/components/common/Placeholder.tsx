/** 尚未开工的模块：说明位置与计划，避免路由点开是空白。 */
export function Placeholder({ title, plan }: { title: string; plan: string }) {
  return <section className="page">
    <div className="page-head">
      <div>
        <h2 className="page-title">{title}</h2>
        <p className="page-sub">{plan}</p>
      </div>
    </div>
    <div className="callout info">
      排期见 [Web 控制台设计](../../docs/08-Web控制台设计.md) 与 [MVP 计划](../../docs/03-MVP计划.md)。
    </div>
  </section>;
}
