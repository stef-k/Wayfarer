import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';

export default defineConfig(({ command }) => ({
  // Match ViteAssets.Read for generated preloads while keeping dev modules at the server root.
  base: command === 'build' ? '/vite/trip-editor/' : '/',
  plugins: [vue()],
  server: {
    port: 5173,
    strictPort: true,
    watch: {
      ignored: ['**/.local/**', '**/playwright-report/**', '**/test-results/**']
    }
  },
  build: {
    outDir: 'wwwroot/vite/trip-editor',
    emptyOutDir: true,
    manifest: 'manifest.json',
    rollupOptions: {
      // Each page loads one entry; shared editor/style imports are emitted as Vite chunks.
      input: ['ClientApps/trip-editor/src/main.ts', 'ClientApps/trip-editor/src/recovery/myTrips.ts', 'ClientApps/trip-editor/src/recovery/viewerSharing.ts', 'ClientApps/rich-notes/location-edit.js',
        'ClientApps/rich-notes/location-create.js', 'ClientApps/rich-notes/location-bulk.js',
        'ClientApps/rich-notes/visit-edit.js']
    }
  }
}));
