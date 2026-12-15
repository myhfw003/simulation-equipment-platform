import { useEffect, useRef, useState } from 'react';

function describe(error: unknown) {
  return error instanceof Error ? error.message : '操作失败，请重试。';
}

/**
 * 加载一份数据。刷新时保留上一次的内容，只标记 loading：
 * 整页退回「正在加载…」会把用户已经展开的凭据、搜索结果都冲掉。
 *
 * 重新加载只认版本号。加载函数常常是内联箭头函数，每次渲染都是新引用，
 * 若把它放进依赖数组，每次渲染都会重新拉一遍数据，页面就成了请求风暴。
 * 依赖变化（如换了筛选条件）由调用方显式 reload()，这里取的是最新一份加载函数。
 */
export function useLoad<T>(load: () => Promise<T>) {
  const [version, setVersion] = useState(0);
  const [result, setResult] = useState<{ data?: T; error?: string; loading: boolean }>({ loading: true });
  const loader = useRef(load);
  useEffect(() => { loader.current = load; }, [load]);
  useEffect(() => {
    let live = true;
    setResult(previous => ({ ...previous, loading: true, error: undefined }));
    loader.current().then(
      data => { if (live) setResult({ data, loading: false }); },
      error => {
        if (live) {
          setResult(previous => ({ ...previous, error: describe(error), loading: false }));
        }
      },
    );
    return () => { live = false; };
  }, [version]);
  return { ...result, reload: () => setVersion(v => v + 1) };
}

export function useAction() {
  const lock = useRef(false);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState('');
  async function run(action: () => Promise<void>) {
    if (lock.current) return;
    lock.current = true;
    setPending(true);
    setError('');
    try {
      await action();
    } catch (error) {
      setError(describe(error));
    } finally {
      lock.current = false;
      setPending(false);
    }
  }
  return { pending, error, run };
}

export function Loading({ error, reload }: { error?: string; reload: () => void }) {
  return error
    ? <div className="feedback" role="alert">{error} <button onClick={reload} type="button">重试</button></div>
    : <p className="muted" role="status">正在加载…</p>;
}

export function Version({ hash }: { hash: string }) {
  return <code className="version" title={hash}>版本 {hash.slice(0, 10)}</code>;
}

export function Brand() {
  return <div className="brand">
    <svg width="30" height="30" viewBox="0 0 32 32" fill="none" aria-hidden="true">
      <path d="M3 11 16 3l13 8v10l-13 8-13-8Z M3 11l13 8 13-8 M16 19v10 M10 7l13 8" />
    </svg>SimYard
  </div>;
}
