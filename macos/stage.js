import { foreground, sourceColor, stageColumns } from './layout.js';

const api = window.phoneStage;
const grid = document.getElementById('stage-grid');
const tiles = new Map();

function fitTag(tile) {
  const width = tile.media.naturalWidth ?? tile.media.videoWidth;
  const height = tile.media.naturalHeight ?? tile.media.videoHeight;
  const available = tile.frame.clientWidth;
  tile.tag.style.width = width && height
    ? Math.min(available, Math.floor(tile.frame.clientHeight * width / height)) + 'px'
    : '100%';
}

function setStatus(tile, text = '') {
  tile.status.textContent = text;
  tile.status.hidden = !text;
  tile.media.hidden = Boolean(text);
  fitTag(tile);
}

function retry(tile, text) {
  if (tile.removed || tile.retry) return;
  setStatus(tile, text);
  tile.retry = setTimeout(() => {
    tile.retry = null;
    if (tile.source.kind === 'stream') playStream(tile);
    else void playWindow(tile);
  }, 2500);
}

function playStream(tile) {
  tile.attempt = crypto.randomUUID();
  tile.media.src = 'feed/' + tile.source.id + '?attempt=' + tile.attempt;
}

async function playWindow(tile) {
  try {
    const id = await api.resolveWindow(tile.source.id);
    if (tile.removed) return;
    if (!id) {
      retry(tile, '等待来源窗口');
      return;
    }
    const stream = await navigator.mediaDevices.getUserMedia({
      audio: false,
      video: { mandatory: { chromeMediaSource: 'desktop', chromeMediaSourceId: id, maxFrameRate: 30 } },
    });
    if (tile.removed) {
      for (const track of stream.getTracks()) track.stop();
      return;
    }
    tile.media.srcObject = stream;
    for (const track of stream.getTracks()) {
      track.addEventListener('ended', () => {
        tile.media.srcObject = null;
        retry(tile, '等待来源窗口');
      }, { once: true });
    }
    await tile.media.play();
  } catch {
    for (const track of tile.media.srcObject?.getTracks() ?? []) track.stop();
    tile.media.srcObject = null;
    retry(tile, '请恢复投屏窗口并检查屏幕录制权限');
  }
}

function createTile(source) {
  const element = document.createElement('section');
  element.className = 'stage-tile';
  element.dataset.source = source.id;
  const tag = document.createElement('h2');
  tag.className = 'stage-tag';
  const frame = document.createElement('div');
  frame.className = 'stage-frame';
  const status = document.createElement('p');
  status.className = 'stage-status';
  const media = document.createElement(source.kind === 'stream' ? 'img' : 'video');
  const tile = { source, element, tag, frame, status, media };
  media.hidden = true;
  if (source.kind === 'stream') {
    media.alt = '';
    media.addEventListener('load', () => {
      if (!tile.retry) setStatus(tile);
    });
    media.addEventListener('error', () => retry(tile, '等待手机共享画面'));
  } else {
    media.muted = true;
    media.playsInline = true;
    media.addEventListener('playing', () => setStatus(tile));
    media.addEventListener('resize', () => fitTag(tile));
  }
  frame.append(media, status);
  element.append(tag, frame);
  tile.resize = new ResizeObserver(() => fitTag(tile));
  tile.resize.observe(frame);
  setStatus(tile, source.kind === 'stream' ? '正在连接手机…' : '正在连接来源窗口…');
  return tile;
}

function dispose(tile) {
  tile.removed = true;
  clearTimeout(tile.retry);
  tile.resize.disconnect();
  if (tile.source.kind === 'stream') tile.media.removeAttribute('src');
  else {
    for (const track of tile.media.srcObject?.getTracks() ?? []) track.stop();
    tile.media.srcObject = null;
  }
  tile.element.remove();
}

function show(layout) {
  const sources = layout.sources.filter(source => source.enabled);
  const columns = stageColumns(sources.length);
  grid.style.setProperty('--columns', columns);
  grid.style.setProperty('--rows', Math.max(1, Math.ceil(sources.length / columns)));
  grid.style.setProperty('--label-size', layout.fontSize + 'pt');
  document.getElementById('stage-empty').hidden = sources.length > 0;
  for (const [id, tile] of tiles) {
    const source = sources.find(item => item.id === id);
    if (!source || source.address !== tile.source.address || source.title !== tile.source.title || source.kind !== tile.source.kind) {
      dispose(tile);
      tiles.delete(id);
    }
  }
  for (const [index, source] of sources.entries()) {
    let tile = tiles.get(source.id);
    const added = !tile;
    if (added) {
      tile = createTile(source);
      tiles.set(source.id, tile);
    }
    tile.source = source;
    const color = sourceColor(source, layout);
    tile.tag.textContent = source.role;
    tile.tag.style.backgroundColor = color;
    tile.tag.style.color = foreground(color);
    if (grid.children[index] !== tile.element) grid.insertBefore(tile.element, grid.children[index] ?? null);
    if (added) {
      if (source.kind === 'stream') playStream(tile);
      else void playWindow(tile);
    }
  }
}

document.getElementById('fullscreen').addEventListener('click', () => api.fullscreen());
api.onFullscreen(full => document.body.classList.toggle('fullscreen', full));
api.onFeedClosed(({ id, attempt }) => {
  const tile = tiles.get(id);
  if (tile?.attempt === attempt) retry(tile, '等待手机共享画面');
});
let updated = false;
api.onLayout(layout => {
  updated = true;
  show(layout);
});
const initial = await api.stageLayout();
if (!updated) show(initial);
