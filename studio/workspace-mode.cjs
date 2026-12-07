'use strict';

function workspaceMode(mode='studio'){
 if(mode!=='desk'&&mode!=='studio')throw Error('未知的工作空间模式：'+mode);
 return mode;
}
// Records created before Desk shipped are game workspaces.
function hasGameTools(info){return workspaceMode(info?.Mode)==='studio';}
module.exports={workspaceMode,hasGameTools};
