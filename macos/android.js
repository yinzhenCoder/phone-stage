import { execFile, spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { constants } from 'node:fs';
import { access, mkdtemp, readFile, rm, rmdir, writeFile } from 'node:fs/promises';
import { isIP } from 'node:net';
import { homedir, tmpdir } from 'node:os';
import { dirname, join, delimiter } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

export const screenStreamApk = 'ScreenStream-4.5.2.apk';
const apkSha256 = '430ed12567b2c331401fc83712b9855043e089ae733a24a33936f925472a0a2f';
const serialPattern = /^[a-z0-9_.:\[\]%-]+$/i;
const pairingType = '_adb-tls-pairing._tcp';
const connectionType = '_adb-tls-connect._tcp';

export async function findTool(name, preferred) {
  const executable = process.platform === 'win32' ? name + '.exe' : name;
  const candidates = [preferred];
  if (name === 'adb') {
    for (const sdk of [process.env.ANDROID_HOME, process.env.ANDROID_SDK_ROOT, join(homedir(), 'Library', 'Android', 'sdk')]) {
      if (sdk) candidates.push(join(sdk, 'platform-tools', executable));
    }
  }
  for (const directory of [...(process.env.PATH ?? '').split(delimiter), '/opt/homebrew/bin', '/usr/local/bin', '/opt/local/bin']) {
    if (directory) candidates.push(join(directory, executable));
  }
  for (const path of new Set(candidates.filter(Boolean))) {
    try {
      await access(path, constants.X_OK);
      return path;
    } catch {
      // Try the next installation.
    }
  }
  throw new Error(`未找到 ${name}。请先安装，或在安卓调试设置中选择其位置。`);
}

function run(file, args, { pin, timeout = 12000, cwd } = {}) {
  return new Promise((resolve, reject) => {
    const child = execFile(file, args, { cwd, timeout, windowsHide: true, maxBuffer: 512 * 1024 }, (error, stdout, stderr) => {
      if (error && typeof error.code !== 'number') {
        reject(new Error(error.killed ? 'ADB 操作超时，请检查手机连接后重试。' : '无法运行 ADB，请检查所选工具。'));
        return;
      }
      resolve({ code: error?.code ?? 0, output: stdout + '\n' + stderr });
    });
    child.stdin.on('error', () => {});
    child.stdin.end(pin ? pin + '\n' : undefined);
  });
}

function endpoint(text) {
  const boundary = text.lastIndexOf(':');
  const host = text.slice(0, boundary).replace(/^\[|\]$/g, '');
  const port = text.slice(boundary + 1);
  const family = isIP(host);
  if (boundary <= 0 || !family || !/^\d{1,5}$/.test(port) || Number(port) < 1 || Number(port) > 65535) return null;
  const formatted = family === 6 ? `[${host}]` : host;
  return { host, address: `${formatted}:${Number(port)}` };
}

async function devices(adb) {
  const reply = await run(adb, ['devices', '-l']);
  if (reply.code) throw new Error('暂时无法读取安卓设备，请重试。');
  return [...reply.output.matchAll(/^([a-z0-9_.:\[\]%-]+)[ \t]+(device|unauthorized|offline)\b([^\r\n]*)/gim)]
    .map(([, serial, state, details]) => ({
      serial,
      state,
      model: /\bmodel:(\S+)/.exec(details)?.[1].replaceAll('_', ' ') ?? '',
      usb: /\busb:\S+/.test(details) || !/:|^emulator-|\._adb-/i.test(serial),
    }));
}

export async function usbDevices(adb) {
  return (await devices(adb)).filter(device => device.usb);
}

async function requireUsb(adb, serial) {
  if (typeof serial !== 'string' || !serialPattern.test(serial)
    || !(await usbDevices(adb)).some(device => device.serial === serial && device.state === 'device')) {
    throw new Error('请用数据线连接安卓手机，并在手机上允许 USB 调试。');
  }
}

export async function wifiAddress(adb, serial) {
  await requireUsb(adb, serial);
  const reply = await run(adb, ['-s', serial, 'shell', 'ip', '-o', '-4', 'addr', 'show', 'scope', 'global']);
  const ip = /^\d+:\s+(?:wlan|wifi)\d+\s+inet\s+(\d+(?:\.\d+){3})\//im.exec(reply.output)?.[1];
  if (reply.code || isIP(ip ?? '') !== 4) {
    throw new Error('没有读到手机的 Wi-Fi 地址，请填入手机显示的观看地址。');
  }
  return ip;
}

export function verifyScreenStream(data) {
  if (createHash('sha256').update(data).digest('hex') !== apkSha256) {
    throw new Error('请选择与现有安装版一致的 ScreenStream 4.5.2 原版 APK。');
  }
}

export async function installScreenStream(adb, serial, apkPath) {
  await requireUsb(adb, serial);
  const data = await readFile(apkPath);
  verifyScreenStream(data);
  const packageArgs = ['-s', serial, 'shell', 'dumpsys', 'package', 'info.dvkr.screenstream'];
  const installedVersion = async () => {
    const reply = await run(adb, packageArgs);
    return Number(/^\s*versionCode=(\d+)/m.exec(reply.output)?.[1] ?? 0);
  };
  if (await installedVersion() >= 45002) return;

  const folder = await mkdtemp(join(tmpdir(), 'phone-stage-apk-'));
  try {
    await writeFile(join(folder, screenStreamApk), data);
    const reply = await run(adb, ['-s', serial, 'install', '--no-streaming', '-r', screenStreamApk], {
      timeout: 90000,
      cwd: folder,
    });
    if (reply.code || !/^Success\s*$/m.test(reply.output)) {
      if (reply.output.includes('INSTALL_FAILED_UPDATE_INCOMPATIBLE')) {
        throw new Error('手机已有签名不同的 ScreenStream，请继续使用现有版本或通过原渠道更新。');
      }
      throw new Error('安装未完成。请解锁手机、确认安装提示，再检查 USB 连接。');
    }
    if (await installedVersion() < 45002) throw new Error('手机未返回可核对的 ScreenStream 版本。');
  } finally {
    await rm(join(folder, screenStreamApk), { force: true });
    await rmdir(folder);
  }
}

async function services(adb, type) {
  const reply = await run(adb, ['mdns', 'services']);
  return [...reply.output.matchAll(/^\s*(\S+)[ \t]+(_adb-tls-(?:pairing|connect)\._tcp)\.?[ \t]+(\S+)/gm)]
    .filter(([, , serviceType]) => type === serviceType)
    .flatMap(([, name, , address]) => {
      const parsed = endpoint(address);
      return parsed ? [{ name, ...parsed }] : [];
    });
}

function requireEndpoint(value, location) {
  const parsed = endpoint(value);
  if (!parsed) throw new Error(`请填写手机「${location}」显示的 IP:端口。`);
  return parsed;
}

async function onlineDevice(adb, address, names = []) {
  return (await devices(adb)).find(device => device.state === 'device'
    && (device.serial === address || names.some(name => device.serial.replace(/\.$/, '') === `${name}.${connectionType}`)))?.serial;
}

async function connectEndpoint(adb, target) {
  await run(adb, ['connect', target.address]);
  const names = (await services(adb, connectionType)).filter(item => item.address === target.address).map(item => item.name);
  return onlineDevice(adb, target.address, names);
}

export async function connectAndroid(adb, { mode, serial, address = '', pin = '' }) {
  if (mode === 'usb') {
    await requireUsb(adb, serial);
    return serial;
  }
  if (mode === 'reconnect') {
    if (address) {
      const device = await connectEndpoint(adb, requireEndpoint(address, '无线调试主页'));
      if (device) return device;
    } else {
      const online = (await devices(adb)).filter(device => !device.usb && device.state === 'device');
      if (online.length === 1) return online[0].serial;
      const addresses = [...new Map((await services(adb, connectionType)).map(item => [item.address, item])).values()];
      if (!online.length && addresses.length === 1) {
        const device = await connectEndpoint(adb, addresses[0]);
        if (device) return device;
      }
    }
    throw new Error('请确认无线调试已开启，并填写手机无线调试主页显示的连接地址。');
  }
  if (mode !== 'pair' || !/^\d{6}$/.test(pin)) throw new Error('请输入手机弹窗里的 6 位配对码。');

  let target;
  if (address) {
    target = requireEndpoint(address, '配对弹窗');
  } else {
    const addresses = [...new Map((await services(adb, pairingType)).map(item => [item.address, item])).values()];
    if (addresses.length !== 1) throw new Error('请保持配对码弹窗打开，并填写目标手机的配对地址。');
    target = addresses[0];
  }
  const reply = await run(adb, ['pair', target.address], { pin });
  if (reply.code || !/successfully paired/i.test(reply.output)) throw new Error('配对失败，请重新打开配对弹窗，核对地址和配对码。');
  const guid = /guid=([^\]\s]+)/i.exec(reply.output)?.[1];
  const names = guid ? [guid] : [];
  for (let attempt = 0; attempt < 6; attempt++) {
    const direct = await onlineDevice(adb, null, names);
    if (direct) return direct;
    const matches = (await services(adb, connectionType)).filter(item => item.host === target.host && (!guid || item.name === guid));
    const connections = [...new Map(matches.map(item => [item.address, item])).values()];
    if (connections.length === 1) {
      const device = await connectEndpoint(adb, connections[0]);
      if (device) return device;
    }
    await delay(350);
  }
  throw new Error('配对成功。请填写手机无线调试主页显示的地址，再点「已配对，直接连」。');
}

export async function openScrcpy(scrcpy, adb, serial, title) {
  const child = spawn(scrcpy, ['--serial=' + serial, '--window-title=' + title, '--no-audio', '--max-fps=30'], {
    cwd: dirname(scrcpy),
    env: { ...process.env, ADB: adb },
    stdio: 'ignore',
    detached: true,
  });
  await new Promise((resolve, reject) => {
    const error = new Error('无法打开 scrcpy，请确认手机已解锁，且调试连接可用。');
    const timer = setTimeout(resolve, 500);
    const failed = () => {
      clearTimeout(timer);
      reject(error);
    };
    child.once('error', failed);
    child.once('exit', failed);
  });
  child.unref();
  return child;
}
