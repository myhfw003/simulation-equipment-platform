import { useEffect, useRef, useState } from 'react';
import { HubConnectionBuilder, LogLevel, type HubConnection } from '@microsoft/signalr';
import type { Api, Snapshot } from '../../lib/api';

type TagUpdate = {
  componentId: string; tagName: string; value: number; quality: string; timestamp: string;
};
type TagsChanged = {
  runId: string; simTime: string; elapsedSeconds: number; tags: TagUpdate[];
};
type RunStateChanged = {
  runId: string; state: string; speed: number; paused: boolean;
  simTime: string; elapsedSeconds: number;
};

function applyTags(snapshot: Snapshot, message: TagsChanged): Snapshot {
  if (!message.tags.length) return snapshot;
  const changed = new Map(message.tags.map(tag => [tag.componentId + '.' + tag.tagName, tag]));
  let touched = false;
  const tags = snapshot.tags.map(tag => {
    const update = changed.get(tag.componentId + '.' + tag.tagName);
    if (!update) return tag;
    touched = true;
    return { ...tag, value: update.value, quality: update.quality, timestamp: update.timestamp };
  });
  if (!touched) return snapshot;
  return { ...snapshot, tags, elapsedSeconds: message.elapsedSeconds, simTime: message.simTime };
}

function applyState(snapshot: Snapshot, message: RunStateChanged): Snapshot {
  return {
    ...snapshot,
    state: message.state,
    speed: message.speed,
    paused: message.paused,
    simTime: message.simTime,
    elapsedSeconds: message.elapsedSeconds,
  };
}

/**
 * 实例的实时数据。
 *
 * 走 SignalR：订阅后服务端先推一份全量快照，之后只推变化的点位。
 * 连不上（代理没放行 WebSocket、网断）就退回每秒轮询快照，功能不缺，只是延迟大些。
 */
export function useRunStream(api: Api, runId: string) {
  const [snapshot, setSnapshot] = useState<Snapshot>();
  const [live, setLive] = useState(false);
  // 读失败与「实时通道不可用」是两回事：前者会自己恢复，后者要一直提示。
  const [error, setError] = useState('');
  const [degraded, setDegraded] = useState(false);
  const connection = useRef<HubConnection | null>(null);

  useEffect(() => {
    let cancelled = false;
    // 多节点部署时，实例属于哪个节点就只连哪个节点：节点号从实例 Id（run-n{节点}-…）里解析，
    // 反向代理按 /hubs/run/n{节点} 与 /hubs/run（主节点）分流；Id 不带节点号时仍连 /hubs/run。
    // 反向代理若是按路径前缀而非正则分开上游，节点号也会作为 ?node= 传一层。
    const nodeMatch = /^run-n([0-9]+)-/.exec(runId);
    const hubPath = nodeMatch ? `/hubs/run/n${nodeMatch[1]}?node=${nodeMatch[1]}` : '/hubs/run';
    const hub = new HubConnectionBuilder()
      .withUrl(hubPath)
      .withAutomaticReconnect([0, 1000, 3000, 5000, 10000])
      // 客户端自己的日志由界面表达（实时推送中 / 轮询中），
      // 库里的内部日志只会把「组件卸载时中止连接」这类正常情况刷成报错。
      .configureLogging(LogLevel.None)
      .build();

    hub.on('Snapshot', (message: Snapshot) => {
      if (cancelled) return;
      setSnapshot(message);
      setLive(true);
      setDegraded(false);
    });

    hub.on('TagsChanged', (message: TagsChanged) => {
      if (cancelled) return;
      setSnapshot(previous => previous ? applyTags(previous, message) : previous);
    });

    hub.on('RunStateChanged', (message: RunStateChanged) => {
      if (cancelled) return;
      setSnapshot(previous => previous ? applyState(previous, message) : previous);
    });

    // 重连期间不算在线，界面退回轮询；重连成功后重新订阅。
    hub.onreconnecting(() => setLive(false));
    hub.onreconnected(() => {
      void hub.invoke('Subscribe', runId).catch(() => setLive(false));
    });
    hub.onclose(() => {
      setLive(false);
      setDegraded(true);
    });

    connection.current = hub;
    void (async () => {
      try {
        await hub.start();
        if (cancelled) {
          void hub.stop();
          return;
        }
        await hub.invoke('Subscribe', runId);
        if (!cancelled) {
          setLive(true);
          setDegraded(false);
        }
      } catch {
        if (!cancelled) {
          setLive(false);
          setDegraded(true);
        }
      }
    })();

    return () => {
      cancelled = true;
      void hub.stop();
      connection.current = null;
    };
  }, [runId]);

  // 兜底轮询：只有实时通道没连上时才启用，连上后立刻停掉。
  useEffect(() => {
    if (live) return;
    let cancelled = false;
    const load = async () => {
      try {
        const next = await api.snapshot(runId);
        if (!cancelled) {
          setSnapshot(next);
          setError('');
        }
      } catch (reason) {
        if (!cancelled) {
          setError(reason instanceof Error ? reason.message : '读取快照失败。');
        }
      }
    };
    void load();
    const timer = window.setInterval(() => { void load(); }, 1000);
    return () => { cancelled = true; window.clearInterval(timer); };
  }, [api, runId, live]);

  return { snapshot, live, error, degraded };
}
