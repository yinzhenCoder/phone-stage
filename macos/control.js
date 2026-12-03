import { nextColorIndex, palettes, resolveStreamAddress, sourceColor } from './layout.js';

const api = window.phoneStage;
const byId = id => document.getElementById(id);
const address = byId('address');
const status = byId('status');
const debugStatus = byId('debug-status');
const sourceList = byId('sources');
const picker = byId('picker');
const screenSettings = document.createElement('button');
screenSettings.textContent = '打开屏幕录制设置';
screenSettings.type = 'button';
screenSettings.hidden = true;
screenSettings.addEventListener('click', () => api.screenSettings());
byId('capture').after(screenSettings);

const layout = await api.layout();
const chosenWindows = new Map();
let streamHealth = {};
let probing = false;

function message(error) {
  return error.message.replace(/^Error invoking remote method '[^']+': (?:Error: )?/, '');
}

async function commit() {
  try {
    await api.save(layout);
    byId('save-status').textContent = '';
    return true;
  } catch (error) {
    byId('save-status').textContent = '布局未写入磁盘。' + message(error);
    return false;
  }
}

function remember(uri) {
  layout.history = [uri.href, ...layout.history.filter(item => item !== uri.href)].slice(0, 20);
  address.value = uri.href;
  byId('history').replaceChildren(...layout.history.map(value => {
    const option = document.createElement('option');
    option.value = value;
    return option;
  }));
}

function cell(row, text = '') {
  const item = row.insertCell();
  item.textContent = text;
  return item;
}

function action(label, handler, disabled = false) {
  const button = document.createElement('button');
  button.type = 'button';
  button.textContent = label;
  button.disabled = disabled;
  button.addEventListener('click', handler);
  return button;
}

function move(index, offset) {
  const [source] = layout.sources.splice(index, 1);
  layout.sources.splice(index + offset, 0, source);
  renderSources();
  void commit();
}

function renderHealth() {
  for (const entry of sourceList.querySelectorAll('[data-health]')) {
    const online = streamHealth[entry.dataset.health];
    entry.textContent = online === undefined ? '待检测' : online ? '已连接' : '等待共享';
    entry.classList.toggle('connected', online === true);
  }
}

function renderSources() {
  sourceList.replaceChildren();
  byId('empty-sources').hidden = layout.sources.length > 0;
  byId('launch').disabled = !layout.sources.some(source => source.enabled);
  for (const [index, source] of layout.sources.entries()) {
    const row = sourceList.insertRow();
    const checked = document.createElement('input');
    checked.type = 'checkbox';
    checked.checked = source.enabled;
    checked.setAttribute('aria-label', '展示 ' + source.role);
    checked.addEventListener('change', () => {
      source.enabled = checked.checked;
      byId('launch').disabled = !layout.sources.some(item => item.enabled);
      void commit();
    });
    cell(row).append(checked);

    const role = document.createElement('input');
    role.value = source.role;
    role.maxLength = 100;
    role.setAttribute('aria-label', '角色标签 ' + (index + 1));
    role.addEventListener('change', () => {
      source.role = role.value.trim() || source.title;
      role.value = source.role;
      checked.setAttribute('aria-label', '展示 ' + source.role);
      void commit();
    });
    cell(row).append(role);

    const origin = cell(row, source.address ?? source.title);
    origin.className = 'source-address';
    origin.title = origin.textContent;
    const health = cell(row, '投屏窗口');
    if (source.kind === 'stream') health.dataset.health = source.id;

    const color = document.createElement('input');
    color.type = 'color';
    color.value = sourceColor(source, layout);
    color.setAttribute('aria-label', '标签颜色 ' + (index + 1));
    color.addEventListener('change', () => {
      source.color = color.value;
      void commit();
    });
    cell(row).append(color);

    const order = cell(row);
    order.className = 'row-actions';
    order.append(
      action('上移', () => move(index, -1), index === 0),
      action('下移', () => move(index, 1), index === layout.sources.length - 1),
      action('移除', () => {
        layout.sources.splice(index, 1);
        chosenWindows.delete(source.id);
        renderSources();
        void commit();
      }),
    );
  }
  renderHealth();
}

async function checkStreams() {
  if (probing || !layout.sources.some(source => source.kind === 'stream')) return;
  probing = true;
  try {
    streamHealth = await api.probe();
    renderHealth();
  } finally {
    probing = false;
  }
}

function addSource(item) {
  const source = item.address
    ? layout.sources.find(existing => existing.address === item.address)
    : layout.sources.find(existing => existing.kind === 'window' && existing.title === item.title && !chosenWindows.has(existing.id));
  if (source) {
    source.enabled = true;
    return source;
  }
  const created = {
    ...item,
    id: crypto.randomUUID(),
    enabled: true,
    color: null,
    colorIndex: nextColorIndex(layout),
  };
  layout.sources.push(created);
  return created;
}

async function addWindow(title, captureId) {
  const existing = layout.sources.find(source => captureId && chosenWindows.get(source.id) === captureId);
  const number = layout.sources.filter(source => source.title.startsWith('安卓调试 · ')).length + 1;
  const source = existing ?? addSource({ kind: 'window', title, role: title.startsWith('安卓调试 · ') ? '安卓 ' + number : title });
  source.enabled = true;
  renderSources();
  await commit();
  if (captureId) {
    chosenWindows.set(source.id, captureId);
    await api.bindWindow(source.id, captureId);
  }
}

function chooseItem(title, items) {
  if (items.length === 1) return Promise.resolve(items[0].value);
  if (picker.open) return Promise.resolve(null);
  const select = byId('picker-items');
  byId('picker-title').textContent = title;
  select.replaceChildren(...items.map(({ label }, index) => new Option(label, String(index))));
  select.selectedIndex = 0;
  picker.returnValue = 'cancel';
  picker.showModal();
  select.focus();
  return new Promise(resolve => {
    picker.addEventListener('close', () => {
      resolve(picker.returnValue === 'select' ? items[select.selectedIndex]?.value : null);
    }, { once: true });
  });
}

async function withStatus(button, label, task) {
  button.disabled = true;
  label.textContent = '正在处理…';
  try {
    await task();
  } catch (error) {
    label.textContent = message(error);
  } finally {
    button.disabled = false;
  }
}

async function choosePhone() {
  const connected = await api.phones();
  if (!connected.length) throw new Error('请接上安卓手机并开启 USB 调试。');
  const phone = await chooseItem('选择 USB 安卓手机', connected.map(device => ({
    label: [device.model || '安卓', device.serial, device.state === 'device' ? '已授权' : '等待授权'].join(' · '),
    value: device,
  })));
  if (phone && phone.state !== 'device') throw new Error('请在手机上确认「允许 USB 调试」。');
  return phone?.serial;
}

async function fillWifiAddress(serial) {
  const ip = await api.address(serial);
  const previous = layout.history.map(value => new URL(value)).find(uri => uri.hostname === ip);
  remember(previous ?? new URL('http://' + ip + ':8080'));
  await commit();
}

byId('stream-form').addEventListener('submit', async event => {
  event.preventDefault();
  try {
    const uri = resolveStreamAddress(address.value, layout.history);
    addSource({ kind: 'stream', address: uri.href, title: uri.host, role: uri.host });
    remember(uri);
    renderSources();
    await commit();
    status.textContent = '观看地址已加入演示。';
    void checkStreams();
  } catch (error) {
    status.textContent = message(error);
  }
});

byId('launch').addEventListener('click', () => api.play());
byId('watch').addEventListener('click', event => withStatus(event.currentTarget, status, async () => {
  const uri = resolveStreamAddress(address.value, layout.history);
  await api.watch(uri.href);
  remember(uri);
  await commit();
  status.textContent = '已打开观看页。需要时可将浏览器窗口加入演示。';
}));
byId('capture').addEventListener('click', event => withStatus(event.currentTarget, status, async () => {
  const result = await api.windows();
  screenSettings.hidden = result.screenPermission === 'granted';
  if (['denied', 'restricted'].includes(result.screenPermission)) {
    throw new Error('请在 macOS 的「屏幕与系统音频录制」中允许手机同屏，再重新选择窗口。');
  }
  if (!result.windows.length) throw new Error('请先打开 scrcpy 或 ScreenStream 观看窗口。');
  const window = await chooseItem('选择要加入演示的窗口', result.windows.map(item => ({ label: item.name, value: item })));
  if (window) await addWindow(window.name, window.id);
  status.textContent = window ? '投屏窗口已加入演示。' : '请选择要展示的投屏窗口。';
}));
byId('get-apk').addEventListener('click', event => withStatus(event.currentTarget, status, async () => {
  await api.apk();
  status.textContent = '安装后请在手机上选择局域网模式，开始共享。';
}));
byId('identify').addEventListener('click', event => withStatus(event.currentTarget, status, async () => {
  const serial = await choosePhone();
  if (serial) await fillWifiAddress(serial);
  status.textContent = serial ? '已填入手机的观看地址，可修改端口后加入演示。' : '请选择要识别的手机。';
}));
byId('install').addEventListener('click', event => withStatus(event.currentTarget, status, async () => {
  const serial = await choosePhone();
  if (!serial || !await api.install(serial)) {
    status.textContent = '请选择手机和 APK 后再安装。';
    return;
  }
  status.textContent = '安装已验证，请在手机上开启局域网共享。';
  try { await fillWifiAddress(serial); } catch { /* 用户可以手动填写地址。 */ }
}));

async function debug(mode) {
  const serial = mode === 'usb' ? await choosePhone() : undefined;
  if (mode === 'usb' && !serial) {
    debugStatus.textContent = '请选择要调试的手机。';
    return;
  }
  const title = await api.debug({ mode, serial, address: byId('endpoint').value, pin: byId('pin').value });
  byId('pin').value = '';
  if (mode !== 'usb') byId('endpoint').value = '';
  await addWindow(title);
  debugStatus.textContent = '已打开 scrcpy。请在该窗口操作手机，演示窗口展示画面。';
}

for (const [id, mode] of [['usb', 'usb'], ['pair', 'pair'], ['reconnect', 'reconnect']]) {
  byId(id).addEventListener('click', event => withStatus(event.currentTarget, debugStatus, () => debug(mode)));
}
for (const name of ['adb', 'scrcpy']) {
  byId('choose-' + name).addEventListener('click', event => withStatus(event.currentTarget, debugStatus, async () => {
    const path = await api.tool(name);
    debugStatus.textContent = path ? '已选择 ' + name + '。' : '请选择已安装的 ' + name + '。';
  }));
}

byId('font-size').value = layout.fontSize;
byId('font-size').addEventListener('change', event => {
  const field = event.currentTarget;
  layout.fontSize = Number.isInteger(field.valueAsNumber) ? Math.max(10, Math.min(42, field.valueAsNumber)) : 13;
  field.value = layout.fontSize;
  void commit();
});

function changePalette(palette) {
  layout.palette = palette;
  byId('palette').value = palette;
  for (const [index, source] of layout.sources.entries()) {
    source.color = null;
    source.colorIndex = index;
  }
  renderSources();
  void commit();
}

byId('palette').value = layout.palette;
byId('palette').addEventListener('change', event => changePalette(event.currentTarget.value));
byId('edit-palette').addEventListener('click', () => {
  const dialog = byId('custom-colors');
  const inputs = palettes['深柔'].map((fallback, index) => {
    const input = document.createElement('input');
    input.type = 'color';
    input.value = layout.customPalette[index] ?? fallback;
    input.setAttribute('aria-label', '色卡颜色 ' + (index + 1));
    return input;
  });
  byId('swatches').replaceChildren(...inputs);
  dialog.returnValue = 'cancel';
  dialog.showModal();
  dialog.addEventListener('close', () => {
    if (dialog.returnValue === 'save') {
      layout.customPalette = inputs.map(input => input.value);
      changePalette('自定义');
    }
  }, { once: true });
});

byId('debug').open = layout.showDebug;
byId('debug').addEventListener('toggle', event => {
  if (layout.showDebug === event.currentTarget.open) return;
  layout.showDebug = event.currentTarget.open;
  void commit();
});
if (layout.history.length) remember(new URL(layout.history[0]));
renderSources();
void checkStreams();
setInterval(() => { void checkStreams(); }, 5000);
