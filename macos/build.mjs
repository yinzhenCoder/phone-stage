import { packager } from '@electron/packager';
import checksums from 'electron/checksums.json' with { type: 'json' };
import { mkdtemp, readFile, rm, rmdir, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { screenStreamApk, verifyScreenStream } from './android.js';

const dir = fileURLToPath(new URL('.', import.meta.url));
const out = resolve(dir, '..', 'bin', 'macos');
const arch = process.argv[2] ?? process.arch;
if (!['arm64', 'x64'].includes(arch)) throw new Error('请选择 arm64 或 x64。');

const files = new Set([
  'android.js', 'control.html', 'control.js', 'layout.js', 'main.js', 'package.json', 'preload.cjs',
  'screenstream.js', 'stage.html', 'stage.js', 'styles.css',
]);
const extraResource = [];
let temporary;
try {
  if (process.env.PHONE_STAGE_APK) {
    const data = await readFile(process.env.PHONE_STAGE_APK);
    verifyScreenStream(data);
    temporary = await mkdtemp(join(tmpdir(), 'phone-stage-build-'));
    const apk = join(temporary, screenStreamApk);
    await writeFile(apk, data);
    extraResource.push(apk, resolve(dir, '..', 'installer', 'ScreenStream-LICENSE.txt'));
  }
  const outputs = await packager({
    dir,
    name: 'PhoneStage',
    appBundleId: 'cn.msfpswlai.phonestage',
    platform: 'darwin',
    arch,
    out,
    asar: true,
    download: { cacheRoot: process.env.electron_config_cache, checksums },
    prune: false,
    overwrite: true,
    extraResource,
    extendInfo: {
      NSLocalNetworkUsageDescription: '手机同屏通过局域网连接安卓手机的 ScreenStream 直播。',
    },
    ignore: path => Boolean(path && path !== '/' && !files.has(path.replace(/^[/\\]/, ''))),
  });
  if (!outputs.length) throw new Error('未生成应用包。请在支持创建符号链接的环境中构建。');
  for (const output of outputs) console.log(join(output, 'PhoneStage.app'));
} finally {
  if (temporary) {
    await rm(join(temporary, screenStreamApk), { force: true });
    await rmdir(temporary);
  }
}
