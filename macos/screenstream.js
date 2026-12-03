import http from 'node:http';
import https from 'node:https';
import { mjpegEndpoint } from './layout.js';

export function openFeed(address, { signal, timeout = 12000 } = {}) {
  const endpoint = mjpegEndpoint(address);
  const client = endpoint.protocol === 'https:' ? https : http;
  return new Promise((resolve, reject) => {
    const request = client.get(endpoint, { signal, timeout, agent: false }, response => {
      const type = String(response.headers['content-type']);
      if (response.statusCode !== 200 || !/^multipart\/x-mixed-replace\s*;/i.test(type)
        || !/;\s*boundary\s*=\s*\S/i.test(type)) {
        response.destroy();
        reject(new Error('无法读取手机的 MJPEG 直播流。'));
        return;
      }
      resolve(response);
    });
    request.once('timeout', () => request.destroy(new Error('连接直播流超时。')));
    request.on('error', reject);
  });
}

export async function probeFeed(address) {
  try {
    const response = await openFeed(address, { signal: AbortSignal.timeout(4500), timeout: 4500 });
    let last = -1;
    for await (const chunk of response) {
      if ((last === 255 && chunk[0] === 216) || chunk.includes(Buffer.from([255, 216]))) return true;
      last = chunk.at(-1);
    }
  } catch {
    return false;
  }
  return false;
}
