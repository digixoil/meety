/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// The production build goes to Meety.Server/wwwroot, which ASP.NET Core serves.
// In development, `npm run dev` proxies server paths (API, health, identity, the integration API
// and its reference page) to the server on 127.0.0.1:8080.
const apiTarget = process.env.MEETY_API_URL ?? 'http://127.0.0.1:8080';

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../Meety.Server/wwwroot',
    emptyOutDir: true,
    sourcemap: false,
    // Fonts stay files: the server's Content-Security-Policy allows fonts only from the site
    // itself (`font-src 'self'`), so an inlined `data:` font would be blocked. Other small assets
    // keep Vite's default.
    assetsInlineLimit: (file) => (/\.(woff2?|ttf|otf)$/u.test(file) ? false : undefined),
  },
  server: {
    host: '127.0.0.1',
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': apiTarget,
      '/health': apiTarget,
      '/system': apiTarget,
      '/integration': apiTarget,
    },
  },
  test: {
    environment: 'jsdom',
    globals: true,
    setupFiles: ['./src/test-setup.ts'],
    restoreMocks: true,
  },
});
