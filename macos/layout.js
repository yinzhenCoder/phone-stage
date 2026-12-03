export const palettes = {
  '深柔': ['#4c72b0', '#dd8452', '#55a868', '#c44e52', '#8172b3', '#937860', '#da8bc3', '#64b5cd'],
  '柔和': ['#4878d0', '#ee854a', '#6acc64', '#d65f5f', '#956cb4', '#8c613c', '#dc7ec0', '#82c6e2'],
  '浅柔': ['#a1c9f4', '#ffb482', '#8de5a1', '#ff9f9b', '#d0bbff', '#debb9b', '#fab0e4', '#b9f2f0'],
};

export function streamAddress(value) {
  if (typeof value !== 'string' || !value.trim()) return null;
  try {
    const text = value.trim();
    const url = new URL(text.includes('://') ? text : 'http://' + text);
    if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password) return null;
    url.hash = '';
    return url;
  } catch {
    return null;
  }
}

export function resolveStreamAddress(value, history) {
  const text = value.trim();
  if (/^\d+$/.test(text)) {
    if (text.length > 3 || Number(text) > 255) throw new Error('IP 末位请输入 0 到 255。');
    const base = history.map(streamAddress).find(url => url && /^(\d+\.){3}\d+$/.test(url.hostname));
    if (!base) throw new Error('请先填一次完整的 IPv4 观看地址。');
    base.hostname = base.hostname.replace(/\d+$/, String(Number(text)));
    base.pathname = '/';
    base.search = '';
    return base;
  }
  const url = streamAddress(text);
  if (!url) throw new Error('请填手机显示的完整观看地址，或同一网段的 IP 末位。');
  return url;
}

export function mjpegEndpoint(address) {
  const url = streamAddress(address);
  if (!url) throw new Error('观看地址无效。');
  if (url.pathname === '/') url.pathname = '/mjpeg';
  return url;
}

export function stageColumns(count) {
  return count <= 4 ? Math.max(1, count) : Math.ceil(Math.sqrt(count));
}

function isColor(value) {
  return typeof value === 'string' && /^#[0-9a-f]{6}$/i.test(value);
}

export function activePalette(layout) {
  return layout.palette === '自定义' ? layout.customPalette : palettes[layout.palette];
}

export function sourceColor(source, layout) {
  const palette = activePalette(layout);
  return source.color ?? palette[source.colorIndex % palette.length];
}

export function foreground(color) {
  const [red, green, blue] = color.slice(1).match(/../g).map(channel => {
    const value = Number.parseInt(channel, 16) / 255;
    return value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
  });
  return 0.2126 * red + 0.7152 * green + 0.0722 * blue > 0.179 ? '#101826' : '#ffffff';
}

export function nextColorIndex(layout) {
  const counts = activePalette(layout).map(() => 0);
  for (const source of layout.sources) {
    if (!source.color) counts[source.colorIndex % counts.length]++;
  }
  return counts.indexOf(Math.min(...counts));
}

export function normalizeLayout(value = {}) {
  const sources = [];
  const ids = new Set();
  for (const source of Array.isArray(value.sources) ? value.sources : []) {
    if (!source || typeof source.id !== 'string' || !/^[a-f0-9-]{36}$/.test(source.id) || ids.has(source.id)) continue;
    const address = source.kind === 'stream' ? streamAddress(source.address) : null;
    const title = source.kind === 'window' && typeof source.title === 'string' ? source.title.trim() : '';
    if (!address && !title) continue;
    ids.add(source.id);
    sources.push({
      id: source.id,
      kind: address ? 'stream' : 'window',
      address: address?.href,
      title: address?.host ?? title,
      role: (typeof source.role === 'string' ? source.role.trim().slice(0, 100) : '') || address?.host || title,
      enabled: source.enabled !== false,
      color: isColor(source.color) ? source.color : null,
      colorIndex: Number.isInteger(source.colorIndex) && source.colorIndex >= 0 ? source.colorIndex : 0,
    });
  }
  const history = Array.isArray(value.history) ? value.history.map(streamAddress).filter(Boolean).map(url => url.href) : [];
  const colors = Array.isArray(value.customPalette) ? value.customPalette.filter(isColor).slice(0, 8) : [];
  return {
    sources,
    history: [...new Set(history)].slice(0, 20),
    fontSize: Number.isInteger(value.fontSize) ? Math.max(10, Math.min(42, value.fontSize)) : 13,
    palette: typeof value.palette === 'string' && (Object.hasOwn(palettes, value.palette) || value.palette === '自定义')
      ? value.palette : '深柔',
    customPalette: colors.length ? colors : [...palettes['深柔']],
    showDebug: value.showDebug === true,
  };
}
