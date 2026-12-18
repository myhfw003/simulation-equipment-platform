import { useState } from 'react';
import type { Api, Point, Wiring } from '../../lib/api';
import { useAction } from '../../components/common/feedback';

const areas = {
  Coil: '线圈', DiscreteInput: '离散输入', InputRegister: '输入寄存器', HoldingRegister: '保持寄存器',
};
const access = { Read: '测量', Write: '给定', ReadWrite: '读写' };

function PointRow({ point, heat }: { point: Point; heat: boolean }) {
  return <tr>
    <td>
      <b>{point.displayName || point.tagName}</b>
      {point.unit && <span className="sub"> ({point.unit})</span>}
      <div className="sub mono">{point.pointId}</div>
      <div className="sub">{point.dataType} · {access[point.access]}</div>
      {heat && point.tagName === 'quality' && <div className="sub">0 正常 · 1 异常 · 2 不确定</div>}
    </td>
    <td>
      {point.modbus.length === 0 && <span className="sub">未映射</span>}
      {point.modbus.map((m, index) => <div className="dev-lines" key={index}>
        <div className="dev-line">
          <b>{areas[m.area]}</b>
          <span className="mono" style={{ color: 'var(--signal)' }}>
            {String(m.displayAddress).padStart(5, '0')}
          </span>
          <span className="sub">站号 {m.unitId} · 偏移 {m.offset} · {m.writable ? '可写' : '只读'}</span>
        </div>
        {point.dataType !== 'Bool' && <div className="dev-line">
          <span className="sub">{m.wordCount} 字 · {m.byteOrder}</span>
          <span className="mono sub">
            工程值 = 原始值 × {m.scale}{m.valueOffset !== 0 && (m.valueOffset > 0 ? ' + ' : ' − ') + Math.abs(m.valueOffset)}
          </span>
        </div>}
      </div>)}
    </td>
    <td>
      {point.mqtt.length === 0 && <span className="sub">未映射</span>}
      {point.mqtt.map((m, index) => <div className="dev-lines" key={index}>
        <div className="dev-line">
          <span className="sub">字段</span>
          <span className="mono">tags.{m.field}</span>
        </div>
        <div className="dev-line">
          <span className="sub">订阅</span>
          <span className="mono">{m.telemetryTopic}</span>
        </div>
        {m.commandTopic && <div className="dev-line">
          <span className="sub">下发</span>
          <span className="mono">{m.commandTopic}</span>
        </div>}
      </div>)}
    </td>
  </tr>;
}

function save(blob: Blob, name: string) {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  link.click();
  setTimeout(() => URL.revokeObjectURL(url), 30000);
}

export function PointSheet({ api, sheet, heat }: { api: Api; sheet: Wiring; heat: boolean }) {
  const [query, setQuery] = useState('');
  const download = useAction();
  const file = 'simyard-' + sheet.runId;
  const term = query.trim().toLowerCase();
  const rows = sheet.rows.filter(point => !term || [point.pointId, point.displayName,
    ...point.modbus.map(binding => binding.displayAddress)].join(' ').toLowerCase().includes(term));

  return <section className="panel">
    <div className="panel-head">
      <h3 className="panel-title">点位映射</h3>
      <div className="panel-tools">
        <span className="sub">{rows.length} / {sheet.rows.length}</span>
        <button className="btn ghost sm"
          onClick={() => save(new Blob([JSON.stringify(sheet, null, 2)], { type: 'application/json' }), file + '.json')}>
          下载 JSON
        </button>
        <button className="btn ghost sm" disabled={download.pending}
          onClick={() => download.run(async () => save(await api.csv(sheet.runId), file + '.csv'))}>
          {download.pending ? '下载中…' : '下载 CSV'}
        </button>
      </div>
    </div>
    <div className="panel-body">
      {download.error && <div className="err-text" role="alert">{download.error}</div>}
      <div className="toolbar">
        <div className="search-box">
          <input className="input" type="search" aria-label="查找点位" placeholder="查找设备、点位或显示地址"
            value={query} onChange={e => setQuery(e.target.value)} />
        </div>
      </div>
    </div>
    {rows.length === 0 ? <div className="panel-body">
      <div className="empty sm">
        <div className="empty-title">{term ? '没有匹配的点位' : '当前实例没有已配置的点位'}</div>
        <div className="empty-sub">{term ? '换一个关键词试试。' : '场景里的设备清单定了，展开后就会有地址。'}</div>
      </div>
    </div> : <div className="table-wrap">
      <table className="data">
        <thead><tr><th scope="col">点位</th><th scope="col">Modbus TCP</th><th scope="col">MQTT · 工程值</th></tr></thead>
        <tbody>{rows.map(point => <PointRow key={point.pointId} point={point} heat={heat} />)}</tbody>
      </table>
    </div>}
  </section>;
}
