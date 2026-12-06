import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

declare const process: { env: Record<string, string | undefined> };
const apiPort = process.env.RUNS_DASHBOARD_PORT || '8766';

export default defineConfig({
  plugins: [react()],
  base: './',
  server: { proxy: { '/api': `http://127.0.0.1:${apiPort}` } },
  build: { outDir: 'dist' },
});
