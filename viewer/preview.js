import { mountViewer } from '@file-viewer/web';
import standard, { createFullAssetOptions } from '@file-viewer/preset-standard';
import model from '@file-viewer/renderer-3d';

const root = document.querySelector('#viewer');
const channel = window.chrome.webview;
const send = (state, detail = '') => channel.postMessage({ state, detail });
const renderers = [...standard.renderers, model];
const extensions = new Set(renderers.flatMap(plugin =>
  (plugin.definitions ?? []).flatMap(definition => definition.extensions)));

async function isText(file) {
  const bytes = new Uint8Array(await file.slice(0, 8192).arrayBuffer());
  if (bytes.some(b => b < 9 || (b > 13 && b < 32))) return false;
  try {
    new TextDecoder('utf-8', { fatal: true }).decode(bytes, { stream: bytes.length < file.size });
    return true;
  } catch { return false; }
}

async function preview({ url, name, size, mime }) {
  const ext = name.toLowerCase().split('.').pop();
  if (/^(audio|video)\//.test(mime) || ext === 'svg') {
    const media = document.createElement(ext === 'svg' ? 'img' : mime.split('/')[0]);
    media.controls = true;
    media.addEventListener(ext === 'svg' ? 'load' : 'loadedmetadata', () => send('shown'), { once: true });
    media.addEventListener('error', () => send('bytes', '当前解码器无法显示此文件。'), { once: true });
    media.src = url;
    root.append(media);
    return;
  }
  if (!size) return send('bytes', '文件为空。');
  if (size > 128 * 1024 * 1024) return send('bytes', '文件超过文档渲染内存上限，已启用分页读取。');
  const response = await fetch(url, { cache: 'no-store' });
  if (!response.ok) throw new Error('文件读取失败');
  const file = new File([await response.blob()], name, { type: mime });
  let type = ext;
  if (['html','htm','xhtml','mhtml','mht'].includes(ext)) type = 'txt';
  else if (!extensions.has(ext)) {
    if (!(await isText(file))) return send('bytes', '此格式支持查看原始字节。');
    type = 'txt';
  }
  const controller = mountViewer(root, {
    file, filename: file.name, type,
    options: {
      ...createFullAssetOptions('/file-viewer/'), renderers, rendererMode: 'replace',
      builtinRenderers: 'none', autoRenderers: false, locale: 'zh-CN', theme: 'light',
      ai: false, toolbar: { download: false, exportHtml: false, print: false }
    },
    onStateChange(state) {
      if (state.error) send('bytes', '内容解析失败，可查看原始字节。');
      else if (state.ready) send('shown');
    }
  });
  window.addEventListener('pagehide', () => controller.destroy(), { once: true });
}

channel.addEventListener('message', async event => {
  try { await preview(event.data); }
  catch { send('bytes', '无法渲染所选文件。'); }
}, { once: true });
channel.postMessage({ state: 'ready' });
