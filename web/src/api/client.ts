/**
 * 后端 API 客户端占位。M1 之后由 OpenAPI 契约生成类型化客户端，
 * 契约见 docs/02-架构设计.md §7.1。
 */
const baseUrl = import.meta.env.VITE_API_BASE_URL ?? '';

export async function getHealth(): Promise<{ status: string }> {
  const response = await fetch(`${baseUrl}/healthz`);
  if (!response.ok) {
    throw new Error(`健康检查失败：${response.status}`);
  }

  return (await response.json()) as { status: string };
}
