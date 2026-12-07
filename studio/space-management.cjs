'use strict';
const fs = require('node:fs');
const path = require('node:path');
const { atomic } = require('./store.cjs');

function manageSpace(space, action, value) {
  const manifest = path.join(space.dir, 'run.json');
  // Share the workspace write lock across desktop windows and read the latest fields under the lock.
  return space.tx(() => {
    const info = JSON.parse(fs.readFileSync(manifest, 'utf8'));
    if (info.Deleted && !['restore', 'delete'].includes(action))
      throw Error('请先从回收站恢复空间');
    switch (action) {
      case 'rename':
      case 'category': {
        const text = (value ?? '').trim();
        const limit = action === 'rename' ? 120 : 40;
        if ((action === 'rename' && !text) || text.length > limit || /[\x00-\x1F]/u.test(text))
          throw Error('名称无效，最多 ' + limit + ' 个字符');
        info[action === 'rename' ? 'Title' : 'Category'] = text;
        break;
      }
      case 'pin': info.Pinned = true; break;
      case 'unpin': info.Pinned = false; break;
      case 'archive': info.Archived = true; break;
      case 'unarchive': info.Archived = false; break;
      case 'delete': info.Deleted = true; break;
      case 'restore': info.Deleted = false; break;
      default: throw Error('未知空间管理操作');
    }
    atomic(manifest, info, 2500);
    return info;
  });
}
module.exports = { manageSpace };
