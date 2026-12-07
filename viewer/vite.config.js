import { defineConfig } from 'vite';
import { fileViewerRenderers } from '@file-viewer/vite-plugin';
import { cpSync, copyFileSync } from 'node:fs';

export default defineConfig({
  plugins: [
    fileViewerRenderers({ preset: 'standard', inject: false, copyAssets: false }),
    { name: 'agentdesk-offline-assets', closeBundle() {
      cpSync('node_modules/@file-viewer/assets-standard/viewer', 'dist/file-viewer', { recursive: true });
      copyFileSync('node_modules/@file-viewer/web/LICENSE', 'dist/LICENSE-Flyfish.txt');
      copyFileSync('node_modules/@file-viewer/geometry-engine/dist/vendor/occt.NOTICE.txt', 'dist/OCCT-NOTICE.txt');
    } }
  ],
  build: { target: 'es2022', license: { fileName: 'THIRD-PARTY-LICENSES.md' } }
});
