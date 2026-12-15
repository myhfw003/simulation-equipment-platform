import { Component, type ErrorInfo, type ReactNode } from 'react';

interface Props { children: ReactNode }
interface State { error: Error | null }

/** 渲染出错时兜住整页，给出可复制的提示，而不是白屏。 */
export class ErrorBoundary extends Component<Props, State> {
  state: State = { error: null };

  static getDerivedStateFromError(error: Error): State {
    return { error };
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error('界面渲染出错', error, info.componentStack);
  }

  render() {
    const error = this.state.error;
    if (!error) return this.props.children;
    return <main className="frame work">
      <div className="panel">
        <h1>页面出错了</h1>
        <p role="alert">{error.message}</p>
        <p className="muted">可以刷新重试；如果反复出现，请把这段提示发给管理员。</p>
        <div className="buttons">
          <button onClick={() => this.setState({ error: null })}>重试</button>
          <button onClick={() => location.reload()}>刷新页面</button>
        </div>
      </div>
    </main>;
  }
}
