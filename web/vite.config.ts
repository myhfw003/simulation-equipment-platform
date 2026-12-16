import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// 后端地址。默认是本机 8080；要同时跑多个实例时用环境变量指到别的端口。
const apiTarget = process.env.SIMYARD_API_TARGET ?? 'http://127.0.0.1:8080';

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    // 允许局域网内的浏览器访问开发服务器：学生机连同网段即可打开。
    // 需要 --host 或 host: true，这里直接默认开，免得每次手工加参数。
    host: true,
    // Vite 默认只放行 localhost 与字面 IP；学生机若用主机名访问会被挡成 403。
    // 开发服务器本就在局域网内，放开主机名校验省得排查。
    allowedHosts: true,
    proxy: {
      // xfwd 让代理把客户端真实 IP 放进 X-Forwarded-For。
      // 不带它，服务端看到的是回环地址：Modbus 按激活时的来源 IP 准入，
      // 学生机自己的程序就接不上自己领的实例。
      '/healthz': { target: apiTarget, xfwd: true },
      '/api': { target: apiTarget, changeOrigin: true, xfwd: true },
      '/hubs': { target: apiTarget, ws: true, xfwd: true },
    },
  },
  build: { outDir: 'dist' },
});
