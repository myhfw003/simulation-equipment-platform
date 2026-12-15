import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    proxy: {
      '/healthz': { target: 'http://127.0.0.1:8080' },
      '/api': { target: 'http://127.0.0.1:8080', changeOrigin: true },
      '/hubs': { target: 'http://127.0.0.1:8080', ws: true },
    },
  },
  build: { outDir: 'dist' },
});
