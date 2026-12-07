import('./preview.js').catch(() =>
  window.chrome.webview.postMessage({ state: 'bytes', detail: '查看器资源加载失败。' }));
