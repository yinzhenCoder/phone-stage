const { contextBridge, ipcRenderer } = require('electron');

const call = name => (...args) => ipcRenderer.invoke('phone-stage:' + name, ...args);
const on = name => callback => {
  ipcRenderer.on(name, (_event, value) => callback(value));
};

contextBridge.exposeInMainWorld('phoneStage', {
  layout: call('layout'),
  save: call('save'),
  play: call('play'),
  probe: call('probe'),
  windows: call('windows'),
  bindWindow: call('bind-window'),
  screenSettings: call('screen-settings'),
  watch: call('watch'),
  apk: call('apk'),
  tool: call('tool'),
  phones: call('phones'),
  address: call('address'),
  install: call('install'),
  debug: call('debug'),
  stageLayout: call('stage-layout'),
  resolveWindow: call('resolve-window'),
  fullscreen: call('fullscreen'),
  onLayout: on('stage:layout'),
  onFullscreen: on('stage:fullscreen'),
  onFeedClosed: on('stage:feed-closed'),
});
