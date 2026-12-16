import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// In development the UI runs on :5173 and forwards API calls to the
// Issuarr backend on :8788 (start it with `dotnet run` in src/Issuarr.Host).
const backend = process.env.ISSUARR_URL ?? 'http://localhost:8788';

export default defineConfig({
  plugins: [react()],
  build: {
    target: 'es2022',
    rollupOptions: {
      output: {
        manualChunks(id) {
          if (id.includes('node_modules/react/') || id.includes('node_modules/react-dom/') || id.includes('node_modules/react-router')) {
            return 'react-vendor';
          }
          if (id.includes('node_modules/lucide-react')) {
            return 'icons';
          }
        },
      },
    },
  },
  server: {
    port: 5173,
    proxy: {
      '/api': backend,
      '/feed': backend,
      '/opds': backend,
      '/login': backend,
      '/logout': backend,
      '/invite': backend,
      '/ping': backend,
      '/initialize.json': backend,
    },
  },
});
