import { app, BrowserWindow, desktopCapturer, dialog, ipcMain, net, protocol, session, shell, systemPreferences } from 'electron';
import { existsSync, mkdirSync, readFileSync, renameSync, writeFileSync } from 'node:fs';
import { basename, dirname, join } from 'node:path';
import { Readable } from 'node:stream';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { connectAndroid, findTool, installScreenStream, openScrcpy, screenStreamApk, usbDevices, wifiAddress } from './android.js';
import { normalizeLayout, streamAddress } from './layout.js';
import { openFeed, probeFeed } from './screenstream.js';

const directory = dirname(fileURLToPath(import.meta.url));
const origin = 'phonestage://app';
const assets = new Set(['control.html', 'control.js', 'layout.js', 'stage.html', 'stage.js', 'styles.css']);
const windowOptions = { types: ['window'], thumbnailSize: { width: 0, height: 0 }, fetchWindowIcons: false };
const controllerTitle = '手机同屏';
const stageTitle = '手机同屏演示';
const captures = new Map();
const feeds = new Map();
const debugWindows = new Map();
let controller;
let stage;
let layout;
let tools;
let pendingWindows;
let listedWindows = [];

protocol.registerSchemesAsPrivileged([{
  scheme: 'phonestage',
  privileges: { standard: true, secure: true, supportFetchAPI: true, stream: true },
}]);

function loadJson(name) {
  try {
    const value = JSON.parse(readFileSync(join(app.getPath('userData'), name), 'utf8'));
    return value && typeof value === 'object' && !Array.isArray(value) ? value : {};
  } catch {
    return {};
  }
}

function saveJson(name, value) {
  const file = join(app.getPath('userData'), name);
  mkdirSync(dirname(file), { recursive: true });
  writeFileSync(file + '.tmp', JSON.stringify(value, null, 2));
  renameSync(file + '.tmp', file);
}

function notifyStage(channel, value) {
  if (stage && !stage.isDestroyed()) stage.webContents.send(channel, value);
}

function stopUnusedFeeds(enabled = []) {
  for (const [id, feed] of feeds) {
    if (enabled.some(source => source.id === id && source.address === feed.address)) continue;
    feeds.delete(id);
    feed.controller.abort();
  }
}

async function handleRequest(request) {
  const url = new URL(request.url);
  if (url.hostname !== 'app' || request.method !== 'GET') return new Response(null, { status: 404 });
  const name = url.pathname.slice(1);
  if (assets.has(name)) return net.fetch(pathToFileURL(join(directory, name)).href);

  const source = layout.sources.find(item => name === 'feed/' + item.id && item.kind === 'stream' && item.enabled);
  if (!source || !stage) return new Response(null, { status: 404 });

  feeds.get(source.id)?.controller.abort();
  const feed = { controller: new AbortController(), address: source.address, connected: false };
  feeds.set(source.id, feed);
  const signal = AbortSignal.any([feed.controller.signal, request.signal]);
  const stopped = () => {
    if (feeds.get(source.id) !== feed) return;
    feeds.delete(source.id);
    if (!signal.aborted) notifyStage('stage:feed-closed', { id: source.id, attempt: url.searchParams.get('attempt') });
  };
  try {
    const response = await openFeed(source.address, { signal });
    feed.connected = true;
    response.once('close', stopped);
    return new Response(Readable.toWeb(response), {
      headers: { 'Content-Type': response.headers['content-type'], 'Cache-Control': 'no-store' },
    });
  } catch {
    stopped();
    return new Response(null, { status: 502 });
  }
}

function createWindow(page, title, options) {
  const window = new BrowserWindow({
    title,
    show: false,
    ...options,
    webPreferences: {
      preload: join(directory, 'preload.cjs'),
      contextIsolation: true,
      sandbox: true,
      nodeIntegration: false,
    },
  });
  window.webContents.setWindowOpenHandler(() => ({ action: 'deny' }));
  window.webContents.on('will-navigate', event => event.preventDefault());
  window.once('ready-to-show', () => window.show());
  void window.loadURL(origin + '/' + page);
  return window;
}

function showController() {
  if (controller && !controller.isDestroyed()) {
    controller.show();
    return;
  }
  controller = createWindow('control.html', controllerTitle, { width: 1040, height: 730, minWidth: 800, minHeight: 520 });
  controller.on('closed', () => { controller = null; });
}

function showStage() {
  if (stage && !stage.isDestroyed()) {
    stage.show();
    return;
  }
  stage = createWindow('stage.html', stageTitle, {
    width: 1200, height: 675, minWidth: 570, minHeight: 340, backgroundColor: '#0f141d',
  });
  stage.webContents.on('before-input-event', (event, input) => {
    if (input.type !== 'keyDown' || input.isAutoRepeat) return;
    if (input.key === 'F11' || (input.control && input.meta && input.key.toLowerCase() === 'f')) {
      event.preventDefault();
      stage.setFullScreen(!stage.isFullScreen());
    } else if (input.key === 'Escape' && stage.isFullScreen()) {
      event.preventDefault();
      stage.setFullScreen(false);
    }
  });
  stage.on('enter-full-screen', () => notifyStage('stage:fullscreen', true));
  stage.on('leave-full-screen', () => notifyStage('stage:fullscreen', false));
  stage.on('closed', () => {
    stage = null;
    stopUnusedFeeds();
  });
}

function registerAction(name, action, sender = () => controller) {
  ipcMain.handle('phone-stage:' + name, (event, ...args) => {
    const owner = sender();
    if (!owner || owner.webContents !== event.sender || event.senderFrame !== owner.webContents.mainFrame) {
      throw new Error('窗口无法执行此操作。');
    }
    return action(...args);
  });
}

function visibleWindows() {
  pendingWindows ??= desktopCapturer.getSources(windowOptions)
    .then(sources => sources.filter(source => source.name && ![controllerTitle, stageTitle].includes(source.name)))
    .finally(() => { pendingWindows = null; });
  return pendingWindows;
}

async function selectWindows() {
  const windows = await visibleWindows();
  listedWindows = windows.map(({ id, name }) => ({ id, name }));
  return {
    windows: listedWindows,
    screenPermission: process.platform === 'darwin' ? systemPreferences.getMediaAccessStatus('screen') : 'granted',
  };
}

async function resolveWindow(id) {
  const source = layout.sources.find(item => item.id === id && item.enabled && item.kind === 'window');
  if (!source) return null;
  const matches = (await visibleWindows()).filter(window => window.name === source.title);
  const selected = matches.find(window => window.id === captures.get(id));
  if (selected) return selected.id;
  const sameTitle = layout.sources.filter(item => item.kind === 'window' && item.title === source.title);
  return matches.length === 1 && sameTitle.length === 1 ? matches[0].id : null;
}

async function chooseTool(name) {
  if (!['adb', 'scrcpy'].includes(name)) throw new Error('请选择安卓调试工具。');
  const choice = await dialog.showOpenDialog(controller, { title: '选择 ' + name, properties: ['openFile'] });
  if (choice.canceled) return null;
  const path = choice.filePaths[0];
  if (![name, name + '.exe'].includes(basename(path))) throw new Error('请选择可执行文件 ' + name + '。');
  tools[name] = path;
  saveJson('android-tools.json', tools);
  return path;
}

function selectedTool(name) {
  return findTool(name, typeof tools[name] === 'string' ? tools[name] : null);
}

async function installApk(serial) {
  const adb = await selectedTool('adb');
  let path = join(process.resourcesPath, screenStreamApk);
  if (!existsSync(path)) {
    const choice = await dialog.showOpenDialog(controller, {
      title: '选择 ScreenStream 4.5.2 原版 APK',
      properties: ['openFile'],
      filters: [{ name: '安卓安装包', extensions: ['apk'] }],
    });
    if (choice.canceled) return false;
    path = choice.filePaths[0];
  }
  await installScreenStream(adb, serial, path);
  return true;
}

async function startDebug(options) {
  const [adb, scrcpy] = await Promise.all([selectedTool('adb'), selectedTool('scrcpy')]);
  const serial = await connectAndroid(adb, {
    mode: options?.mode,
    serial: options?.serial,
    address: typeof options?.address === 'string' ? options.address.trim() : '',
    pin: typeof options?.pin === 'string' ? options.pin.trim() : '',
  });
  const title = '安卓调试 · ' + serial;
  if (!debugWindows.has(serial)) {
    const opening = openScrcpy(scrcpy, adb, serial, title);
    debugWindows.set(serial, opening);
    try {
      const child = await opening;
      child.once('exit', () => debugWindows.delete(serial));
    } catch (error) {
      debugWindows.delete(serial);
      throw error;
    }
  } else {
    await debugWindows.get(serial);
  }
  return title;
}

function registerActions() {
  registerAction('layout', () => layout);
  registerAction('save', value => {
    layout = normalizeLayout(value ?? {});
    stopUnusedFeeds(layout.sources.filter(source => source.enabled));
    for (const id of captures.keys()) {
      if (!layout.sources.some(source => source.id === id)) captures.delete(id);
    }
    notifyStage('stage:layout', layout);
    saveJson('layout.json', layout);
  });
  registerAction('play', showStage);
  registerAction('probe', async () => {
    const sources = layout.sources.filter(item => item.kind === 'stream');
    return Object.fromEntries(await Promise.all(sources.map(async source => [
      source.id, feeds.get(source.id)?.connected || await probeFeed(source.address),
    ])));
  });
  registerAction('windows', selectWindows);
  registerAction('bind-window', (id, captureId) => {
    const source = layout.sources.find(item => item.id === id && item.kind === 'window');
    if (source && listedWindows.some(item => item.id === captureId && item.name === source.title)) captures.set(id, captureId);
  });
  registerAction('screen-settings', () => {
    if (process.platform === 'darwin') return shell.openExternal('x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture');
  });
  registerAction('watch', value => {
    const url = streamAddress(value);
    if (!url) throw new Error('观看地址无效。');
    return shell.openExternal(url.href);
  });
  registerAction('apk', async () => {
    const bundled = join(process.resourcesPath, screenStreamApk);
    if (existsSync(bundled)) shell.showItemInFolder(bundled);
    else await shell.openExternal('https://f-droid.org/packages/info.dvkr.screenstream/');
  });
  registerAction('tool', chooseTool);
  registerAction('phones', async () => usbDevices(await selectedTool('adb')));
  registerAction('address', async serial => wifiAddress(await selectedTool('adb'), serial));
  registerAction('install', installApk);
  registerAction('debug', startDebug);
  registerAction('stage-layout', () => layout, () => stage);
  registerAction('resolve-window', resolveWindow, () => stage);
  registerAction('fullscreen', () => stage.setFullScreen(!stage.isFullScreen()), () => stage);
}

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on('second-instance', showController);
  app.on('activate', showController);
  app.on('window-all-closed', () => {
    if (process.platform !== 'darwin') app.quit();
  });
  void app.whenReady().then(() => {
    layout = normalizeLayout(loadJson('layout.json'));
    tools = loadJson('android-tools.json');
    protocol.handle('phonestage', handleRequest);
    const allowMedia = (contents, permission) => contents === stage?.webContents && permission === 'display-capture';
    session.defaultSession.setPermissionCheckHandler(allowMedia);
    session.defaultSession.setPermissionRequestHandler((contents, permission, callback) => callback(allowMedia(contents, permission)));
    registerActions();
    showController();
  });
}
