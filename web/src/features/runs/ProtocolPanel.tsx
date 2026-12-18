import { useEffect, useMemo, useRef, useState } from 'react';
import type { Api, ModbusPreview, MqttSample, Point, SnapshotTag, Wiring } from '../../lib/api';
import { SEMANTIC_LABEL, label } from '../../lib/labels';
import { useRunStream } from './useRunStream';

type AreaKey = 'holding' | 'coil';

const AREA_LABEL: Record<AreaKey, string> = { holding: '保持寄存器', coil: '线圈' };

type BindingRow = { row: Point; area: AreaKey; displayAddress: number; offset: number; wordCount: number; scale: number };

function hex4(value: number) {
  return (value & 0xFFFF).toString(16).toUpperCase().padStart(4, '0');
}

function formatValue(value: number, unit: string) {
  if (!Number.isFinite(value)) return '—';
  const text = Math.abs(value) >= 100 ? value.toFixed(0) : value.toFixed(2);
  return unit ? text + ' ' + unit : text;
}

/** 显示地址的基数：保持寄存器从 40001 起，线圈从 1 起。 */
function baseOf(area: AreaKey) {
  return area === 'holding' ? 40001 : 1;
}

function pendingText(preview: ModbusPreview | null | undefined) {
  return preview ? '—' : '…';
}

/** 把 wire 点表摊平成可寻址的保持寄存器 / 线圈绑定。预览只读这两个区。 */
function bindingsOf(wiring: Wiring): BindingRow[] {
  const rows: BindingRow[] = [];
  for (const row of wiring.rows) {
    for (const binding of row.modbus) {
      if (binding.area === 'HoldingRegister') {
        rows.push({
          row, area: 'holding', displayAddress: binding.displayAddress, offset: binding.offset,
          wordCount: binding.wordCount, scale: binding.scale,
        });
      } else if (binding.area === 'Coil') {
        rows.push({
          row, area: 'coil', displayAddress: binding.displayAddress, offset: binding.offset,
          wordCount: binding.wordCount, scale: binding.scale,
        });
      }
    }
  }
  return rows.sort((a, b) => a.area === b.area
    ? a.offset - b.offset
    : (a.area === 'holding' ? -1 : 1));
}

function rangeOf(bindings: BindingRow[], area: AreaKey) {
  const list = bindings.filter(item => item.area === area);
  if (!list.length) return null;
  const start = Math.min(...list.map(item => item.offset));
  const end = Math.max(...list.map(item => item.offset + Math.max(1, item.wordCount)));
  return { start, count: end - start };
}

/** 一次读取预览的结果：报文字节、字段摘要与解码后的点位。 */
function PreviewResult({ preview, area, componentName, tagDisplay }: {
  preview: ModbusPreview; area: AreaKey; componentName: Map<string, string>;
  tagDisplay: (componentId: string, tagName: string) => string;
}) {
  const base = baseOf(area);
  const fcText = preview.functionCode === 3 ? '读保持寄存器' : '读线圈';
  const rawWords = preview.words.length ? preview.words.map(hex4).join(' ') : '—';

  return <div className="od-stack" style={{ '--od-gap': '10px' } as React.CSSProperties}>
    {preview.error && <div className="callout bad" role="alert">{preview.error}</div>}
    {preview.tx && <div className="hex-pair">
      <div className="hex-row"><span className="hex-k">TX 请求</span><code className="hex mono">{preview.tx}</code></div>
      <div className="hex-row"><span className="hex-k">RX 响应</span><code className="hex mono">{preview.rx}</code></div>
    </div>}
    <div className="kv-grid">
      <div className="kv"><span className="kv-k">功能码</span><span className="kv-v mono">0x0{preview.functionCode}（{fcText}）</span></div>
      <div className="kv"><span className="kv-k">站号</span><span className="kv-v mono">{preview.unitId}</span></div>
      <div className="kv"><span className="kv-k">起始偏移</span><span className="kv-v mono">{preview.startAddress}</span></div>
      <div className="kv"><span className="kv-k">数量</span><span className="kv-v mono">{preview.quantity}</span></div>
      <div className="kv"><span className="kv-k">原始字</span><span className="kv-v mono">{rawWords}</span></div>
    </div>
    {preview.ok && preview.values.length > 0 && <div className="table-wrap">
      <table className="data">
        <thead><tr><th scope="col">显示地址</th><th scope="col">设备 · 点位</th><th scope="col">原始字</th><th scope="col">解码值</th></tr></thead>
        <tbody>
          {preview.values.map(value => {
            const index = value.displayAddress - base - preview.startAddress;
            const words = area === 'coil'
              ? (index >= 0 && index < preview.words.length ? [preview.words[index]] : [])
              : preview.words.slice(Math.max(0, index), Math.max(0, index) + value.wordCount);
            const decoded = area === 'coil'
              ? (value.rawValue ? '1（得电）' : '0（失电）')
              : formatValue(value.value, value.unit);
            return <tr key={value.componentId + '.' + value.tagName}>
              <td className="mono strong">{String(value.displayAddress).padStart(5, '0')}</td>
              <td>
                <b>{componentName.get(value.componentId) ?? value.componentId} · {tagDisplay(value.componentId, value.tagName)}</b>
                <div className="sub mono">{value.componentId}.{value.tagName}</div>
              </td>
              <td className="mono">{words.length ? words.map(hex4).join(' ') : '—'}</td>
              <td className="mono">{decoded}</td>
            </tr>;
          })}
        </tbody>
      </table>
    </div>}
  </div>;
}

/**
 * 协议调试：学生在写程序之前，先看清「这一帧长什么样、这个载荷长什么样」。
 *
 * 三块内容：
 * - Modbus 读取预览：拼出请求 / 响应报文，解出点位值。只读，不改点位，不连网络。
 * - 点表 · 实时原始字：每个点位此刻在寄存器里的原始字。
 * - MQTT 遥测样例：主题与当前载荷，用真实发布的同一个载荷构造器生成。
 */
export function ProtocolPanel({ api, runId, wiring }: { api: Api; runId: string; wiring: Wiring }) {
  const stream = useRunStream(api, runId);
  const snapshot = stream.snapshot;
  const bindings = useMemo(() => bindingsOf(wiring), [wiring]);

  const ranges = useMemo(() => ({
    holding: rangeOf(bindings, 'holding'),
    coil: rangeOf(bindings, 'coil'),
  }), [bindings]);

  // 设备列表：有 MQTT 绑定的设备才给样例。顺序跟快照里的组件顺序走。
  const mqttDevices = useMemo(() => {
    const withMqtt = new Set(wiring.rows.filter(row => row.mqtt.length > 0).map(row => row.deviceId));
    const ordered = (snapshot?.components ?? [])
      .filter(component => withMqtt.has(component.id))
      .map(component => ({ id: component.id, title: component.displayName, type: component.type }));
    if (ordered.length) return ordered;
    return [...withMqtt].map(id => ({ id, title: id, type: '' }));
  }, [wiring, snapshot?.components]);

  const tagByKey = useMemo(() => {
    const map = new Map<string, SnapshotTag>();
    for (const tag of snapshot?.tags ?? []) map.set(tag.componentId + '.' + tag.tagName, tag);
    return map;
  }, [snapshot?.tags]);

  const componentName = useMemo(() => {
    const map = new Map<string, string>();
    for (const component of snapshot?.components ?? []) map.set(component.id, component.displayName);
    for (const row of wiring.rows) if (!map.has(row.deviceId)) map.set(row.deviceId, row.deviceId);
    return map;
  }, [snapshot?.components, wiring]);

  const [area, setArea] = useState<AreaKey>('holding');
  const [startText, setStartText] = useState('0');
  const [countText, setCountText] = useState('8');
  const [query, setQuery] = useState<{ area: AreaKey; start: number; count: number } | null>(null);
  const [preview, setPreview] = useState<ModbusPreview | null>(null);
  const [previewError, setPreviewError] = useState('');
  const [pending, setPending] = useState(false);
  // 只有用户新发起的读取才显示「读取中…」：后台每秒刷新不闪按钮。
  const startedQuery = useRef('');

  const [live, setLive] = useState<{ holding?: ModbusPreview; coil?: ModbusPreview }>({});
  const [mqttDevice, setMqttDevice] = useState('');
  const [mqtt, setMqtt] = useState<MqttSample | null>(null);
  const [mqttError, setMqttError] = useState('');
  const [copyStatus, setCopyStatus] = useState('');

  useEffect(() => {
    if (!mqttDevice && mqttDevices.length) setMqttDevice(mqttDevices[0].id);
  }, [mqttDevice, mqttDevices]);

  function tagDisplay(componentId: string, tagName: string) {
    return tagByKey.get(componentId + '.' + tagName)?.displayName || tagName;
  }

  // 仿真时刻没推进（暂停 / 停住）就不重复取；每推进一帧刷新一次实时原始字与样例。
  const tick = snapshot?.elapsedSeconds;
  const holdingRangeKey = ranges.holding ? ranges.holding.start + ':' + ranges.holding.count : '';
  const coilRangeKey = ranges.coil ? ranges.coil.start + ':' + ranges.coil.count : '';
  const queryKey = query ? query.area + ':' + query.start + ':' + query.count : '';

  useEffect(() => {
    let alive = true;
    const requests: Promise<unknown>[] = [];

    for (const key of ['holding', 'coil'] as AreaKey[]) {
      const range = ranges[key];
      if (!range) continue;
      requests.push(api.previewModbusRead(runId, key, range.start, range.count).then(
        result => { if (alive) setLive(previous => ({ ...previous, [key]: result })); },
        () => { if (alive) setLive(previous => ({ ...previous, [key]: undefined })); },
      ));
    }

    if (query) {
      const fresh = startedQuery.current !== queryKey;
      startedQuery.current = queryKey;
      setPending(fresh);
      requests.push(api.previewModbusRead(runId, query.area, query.start, query.count).then(
        result => {
          if (!alive) return;
          setPreview(result);
          setPreviewError('');
        },
        reason => {
          if (!alive) return;
          setPreview(null);
          setPreviewError(reason instanceof Error ? reason.message : '读取失败。');
        },
      ).finally(() => { if (alive) setPending(false); }));
    }

    if (mqttDevice) {
      requests.push(api.mqttSample(runId, mqttDevice).then(
        sample => {
          if (!alive) return;
          setMqtt(sample);
          setMqttError('');
        },
        reason => {
          if (!alive) return;
          setMqtt(null);
          setMqttError(reason instanceof Error ? reason.message : '读取失败。');
        },
      ));
    }

    void Promise.allSettled(requests);
    return () => { alive = false; };
    // 区间内容由下面两个 key 表达，不把对象引用放进依赖数组。
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, runId, tick, query, queryKey, mqttDevice, holdingRangeKey, coilRangeKey]);

  function read() {
    const start = Math.max(0, Math.trunc(Number(startText)) || 0);
    const count = Math.max(1, Math.trunc(Number(countText)) || 1);
    setQuery({ area, start, count });
  }

  const maxCount = area === 'coil' ? 2000 : 125;

  function rawWordsOf(binding: BindingRow) {
    const result = live[binding.area];
    if (!result?.ok) return pendingText(result);
    const range = ranges[binding.area];
    if (!range) return '—';
    const index = binding.offset - range.start;
    const width = binding.area === 'coil' ? 1 : Math.max(1, binding.wordCount);
    const words = result.words.slice(index, index + width);
    return words.length ? words.map(hex4).join(' ') : '—';
  }

  const prettyPayload = mqtt ? (() => {
    try { return JSON.stringify(JSON.parse(mqtt.payload), null, 2); } catch { return mqtt.payload; }
  })() : '';

  async function copyPayload() {
    try {
      await navigator.clipboard.writeText(mqtt!.payload);
      setCopyStatus('已复制到剪贴板');
    } catch {
      setCopyStatus('浏览器不支持自动复制，请手动选中 JSON 复制。');
    }
    window.setTimeout(() => setCopyStatus(''), 3000);
  }

  return <div className="od-stack" style={{ '--od-gap': '16px' } as React.CSSProperties}>
    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">Modbus 读取预览</h3>
        <span className="sub">只读 · 不改点位 · 与服务端从站同一套编解码</span>
      </div>
      <div className="panel-body od-stack" style={{ '--od-gap': '12px' } as React.CSSProperties}>
        <div className="mb-form">
          <label className="field">
            <span className="label">区域</span>
            <select className="select" value={area} onChange={event => setArea(event.target.value as AreaKey)}>
              <option value="holding">保持寄存器（功能码 03）</option>
              <option value="coil">线圈（功能码 01）</option>
            </select>
          </label>
          <label className="field">
            <span className="label">起始偏移（零基）</span>
            <input className="input mono" type="number" min={0} max={65535} step={1} value={startText}
              onChange={event => setStartText(event.target.value)} />
          </label>
          <label className="field">
            <span className="label">数量</span>
            <input className="input mono" type="number" min={1} max={maxCount} step={1} value={countText}
              onChange={event => setCountText(event.target.value)} />
          </label>
          <button className="btn primary" type="button" onClick={read} disabled={pending}>
            {pending ? '读取中…' : '读取'}
          </button>
        </div>
        <div className="hint">
          显示地址 40001 对应零基偏移 0；40005 对应偏移 4。多字点位按点表里的字节序排列（如 ABCD 高字在前）。
          地址没有全部映射到点位时，协议会返回异常码 02（非法数据地址），这里照样把异常响应帧列出来。
        </div>
        {previewError && <div className="callout bad" role="alert">{previewError}</div>}
        {!query ? <div className="empty sm">
          <div className="empty-title">还没有读取</div>
          <div className="empty-sub">选择区域、起始偏移与数量后点「读取」，这里会给出请求 / 响应报文与解码后的点位值。</div>
        </div> : preview && <PreviewResult preview={preview} area={query.area}
            componentName={componentName} tagDisplay={tagDisplay} />}
      </div>
    </section>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">点表 · 实时原始字</h3>
        <span className="sub">{bindings.length} 个点位 · {stream.live ? '实时推送中' : '轮询中'}</span>
      </div>
      {bindings.length === 0 ? <div className="panel-body">
        <div className="empty sm">
          <div className="empty-title">这个实例没有可寻址点位</div>
          <div className="empty-sub">点表里保持寄存器与线圈都是空的。</div>
        </div>
      </div> : <div className="table-wrap">
        <table className="data">
          <thead><tr>
            <th scope="col">显示地址</th><th scope="col">区</th><th scope="col">设备</th>
            <th scope="col">点位</th><th scope="col">语义</th><th scope="col">类型</th>
            <th scope="col">倍率 / 单位</th><th scope="col">读写</th><th scope="col">原始字</th>
          </tr></thead>
          <tbody>
            {bindings.map(binding => {
              const tag = tagByKey.get(binding.row.deviceId + '.' + binding.row.tagName);
              const semantic = tag ? label(SEMANTIC_LABEL, tag.semantic) : '—';
              return <tr key={binding.area + ':' + binding.row.pointId}>
                <td className="mono strong">{String(binding.displayAddress).padStart(5, '0')}</td>
                <td>{AREA_LABEL[binding.area]}</td>
                <td>
                  {componentName.get(binding.row.deviceId) ?? binding.row.deviceId}
                  <div className="sub mono">{binding.row.deviceId}</div>
                </td>
                <td>
                  {binding.row.displayName || binding.row.tagName}
                  <div className="sub mono">{binding.row.tagName}</div>
                </td>
                <td><span className="sub">{semantic}</span></td>
                <td className="mono">
                  {binding.row.dataType}
                  {binding.wordCount > 1 && <span className="sub"> ×{binding.wordCount} 字</span>}
                </td>
                <td className="mono">{binding.scale}{binding.row.unit ? ' · ' + binding.row.unit : ''}</td>
                <td>{binding.row.access === 'Read' ? <span className="sub">只读</span> : <span className="chip write">可写</span>}</td>
                <td className="mono">{rawWordsOf(binding)}</td>
              </tr>;
            })}
          </tbody>
        </table>
      </div>}
      <div className="panel-body">
        <div className="hint">
          原始字按当前读数实时量化：Int16 有符号、UInt16 无符号，多字点位按点表里的字节序；质量镜像点 0 正常 / 1 坏 / 2 未就绪。
          只列出保持寄存器与线圈——读取预览只读这两个区。
        </div>
      </div>
    </section>

    <section className="panel">
      <div className="panel-head">
        <h3 className="panel-title">MQTT 遥测样例</h3>
        <span className="sub">主题由设备组站号展开 · 载荷与真实发布一字不差</span>
      </div>
      <div className="panel-body od-stack" style={{ '--od-gap': '10px' } as React.CSSProperties}>
        {mqttDevices.length === 0 ? <div className="empty sm">
          <div className="empty-title">这个实例没有 MQTT 主题</div>
          <div className="empty-sub">点表里没有设备绑定 MQTT 主题。</div>
        </div> : <>
          <label className="field" style={{ maxWidth: 420 }}>
            <span className="label">设备</span>
            <select className="select" value={mqttDevice} onChange={event => setMqttDevice(event.target.value)}>
              {mqttDevices.map(device => <option key={device.id} value={device.id}>
                {device.title}（{device.id}{device.type ? ' · ' + device.type : ''}）
              </option>)}
            </select>
          </label>
          {mqttError && <div className="callout bad" role="alert">{mqttError}</div>}
          {mqtt && <>
            <div className="kv-grid">
              <div className="kv"><span className="kv-k">遥测主题</span><span className="kv-v mono">{mqtt.telemetryTopic}</span></div>
              <div className="kv">
                <span className="kv-k">命令主题</span>
                <span className="kv-v mono">
                  {mqtt.commandTopic ?? '—'}
                  {!mqtt.writable && <span className="sub"> （仅执行器需要）</span>}
                </span>
              </div>
              <div className="kv"><span className="kv-k">状态主题</span><span className="kv-v mono">{mqtt.statusTopic}</span></div>
            </div>
            <div className="code-head">
              <span className="sub">当前遥测载荷 · 随仿真时刻刷新</span>
              <button className="btn ghost sm" type="button" onClick={() => void copyPayload()}>复制 JSON</button>
            </div>
            <pre className="code mono">{prettyPayload}</pre>
            {copyStatus && <div className="sub" role="status">{copyStatus}</div>}
          </>}
        </>}
        <div className="hint">样例用服务端真实发布遥测的同一个载荷构造器对当前快照组包，可直接拿来对照自己程序的收发。</div>
      </div>
    </section>
  </div>;
}
