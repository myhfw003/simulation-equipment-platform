import { useState } from 'react';
import type { Api, Point, Wiring } from '../../lib/api';
import { useAction } from '../../components/common/feedback';

const areas = {
  Coil: '线圈', DiscreteInput: '离散输入', InputRegister: '输入寄存器', HoldingRegister: '保持寄存器',
};
const access = { Read: '测量', Write: '给定', ReadWrite: '读写' };

function PointRow({ point, heat }: { point: Point; heat: boolean }) {
  return <tr>
    <th scope="row">{point.displayName || point.tagName} {point.unit && <small>({point.unit})</small>}
      <code>{point.pointId}</code>
      <small>{point.dataType} · {access[point.access]}</small>
      {heat && point.tagName === 'quality' && <small className="qualityKey">0 正常 · 1 异常 · 2 不确定</small>}
    </th>
    <td>
      {point.modbus.length === 0 && <small>未映射</small>}
      {point.modbus.map((m, index) => <div className="binding" key={index}>
        <strong>{areas[m.area]} <code>{String(m.displayAddress).padStart(5, '0')}</code></strong>
        <span>站号 {m.unitId} · 偏移 {m.offset} · {m.writable ? '可写' : '只读'}</span>
        {point.dataType !== 'Bool' && <>
          <span>{m.wordCount} 字 · {m.byteOrder}</span>
          <code>工程值 = 原始值 × {m.scale}{m.valueOffset !== 0 && (m.valueOffset > 0 ? ' + ' : ' − ') + Math.abs(m.valueOffset)}</code>
        </>}
      </div>)}
    </td>
    <td>
      {point.mqtt.length === 0 && <small>未映射</small>}
      {point.mqtt.map((m, index) => <div className="binding" key={index}>
        <span>字段 <code>tags.{m.field}</code></span>
        <code>订阅　{m.telemetryTopic}</code>
        {m.commandTopic && <code>下发　{m.commandTopic}</code>}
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

  return <section className="panel sheet">
    <div className="sectionTitle">
      <h2>点位映射 <small>{rows.length} / {sheet.rows.length}</small></h2>
      <div className="buttons">
        <button onClick={() => save(new Blob([JSON.stringify(sheet, null, 2)], { type: 'application/json' }), file + '.json')}>
          下载 JSON
        </button>
        <button disabled={download.pending} onClick={() => download.run(async () => save(await api.csv(sheet.runId), file + '.csv'))}>
          {download.pending ? '下载中…' : '下载 CSV'}
        </button>
      </div>
    </div>
    {download.error && <p role="alert">{download.error}</p>}
    <input type="search" aria-label="查找点位" placeholder="查找设备、点位或显示地址"
      value={query} onChange={e => setQuery(e.target.value)} />
    {rows.length === 0 ? <p className="empty">{term ? '没有匹配的点位。' : '当前实例没有已配置的点位。'}</p>
      : <table>
        <thead><tr><th scope="col">点位</th><th scope="col">Modbus TCP</th><th scope="col">MQTT · 工程值</th></tr></thead>
        <tbody>{rows.map(point => <PointRow key={point.pointId} point={point} heat={heat} />)}</tbody>
      </table>}
  </section>;
}
