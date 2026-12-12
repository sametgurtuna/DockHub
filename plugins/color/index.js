// Color picker and converter for the DockHub launcher.
const clamp = (n, lo, hi) => Math.min(hi, Math.max(lo, n));
const hex2 = (n) => clamp(Math.round(n), 0, 255).toString(16).padStart(2, '0').toUpperCase();
const toHex = ({ r, g, b }) => '#' + hex2(r) + hex2(g) + hex2(b);

function toHsl({ r, g, b }) {
  r /= 255; g /= 255; b /= 255;
  const max = Math.max(r, g, b), min = Math.min(r, g, b);
  const l = (max + min) / 2;
  let h = 0, s = 0;
  if (max !== min) {
    const d = max - min;
    s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
    h = max === r ? (g - b) / d + (g < b ? 6 : 0) : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
    h *= 60;
  }
  return { h: Math.round(h), s: Math.round(s * 100), l: Math.round(l * 100) };
}

function fromHsl(h, s, l) {
  s /= 100; l /= 100;
  const k = (n) => (n + h / 30) % 12;
  const a = s * Math.min(l, 1 - l);
  const f = (n) => l - a * Math.max(-1, Math.min(k(n) - 3, Math.min(9 - k(n), 1)));
  return { r: f(0) * 255, g: f(8) * 255, b: f(4) * 255 };
}

function parse(text) {
  const t = text.trim().toLowerCase();
  let m = t.match(/^#?([0-9a-f]{3}|[0-9a-f]{6})$/);
  if (m) {
    let h = m[1];
    if (h.length === 3) h = h.split('').map((c) => c + c).join('');
    return { r: parseInt(h.slice(0, 2), 16), g: parseInt(h.slice(2, 4), 16), b: parseInt(h.slice(4, 6), 16) };
  }
  m = t.match(/^rgba?\(?\s*(\d{1,3})[\s,]+(\d{1,3})[\s,]+(\d{1,3})/);
  if (m) return { r: clamp(+m[1], 0, 255), g: clamp(+m[2], 0, 255), b: clamp(+m[3], 0, 255) };
  m = t.match(/^hsla?\(?\s*(\d{1,3})(?:deg)?[\s,]+(\d{1,3})%?[\s,]+(\d{1,3})%?/);
  if (m) return fromHsl(clamp(+m[1], 0, 360), clamp(+m[2], 0, 100), clamp(+m[3], 0, 100));
  return null;
}

const formats = (c) => {
  const hsl = toHsl(c);
  return [
    toHex(c),
    `rgb(${Math.round(c.r)} ${Math.round(c.g)} ${Math.round(c.b)})`,
    `hsl(${hsl.h} ${hsl.s}% ${hsl.l}%)`,
  ];
};

async function remember(hex) {
  const recent = ((await dockhub.storage.get('recent')) || []).filter((h) => h !== hex);
  recent.unshift(hex);
  await dockhub.storage.set('recent', recent.slice(0, 12));
}

/** @returns {Promise<DockHubPlugin.View>} */
async function pick() {
  const hex = await dockhub.screen.pickColor();
  if (!hex) return { close: true };
  await remember(hex);
  await dockhub.clipboard.copy(hex);
  await dockhub.notify({ title: 'Copied ' + hex, body: formats(parse(hex)).slice(1).join(' · ') });
  return { close: true };
}

dockhub.command('pick', pick);
dockhub.action('pick', pick);

dockhub.command('colors', async ({ query }) => {
  const color = parse(query);
  if (color) {
    const hex = toHex(color);
    return {
      items: formats(color).map((text, i) => ({
        title: text,
        subtitle: ['HEX', 'RGB', 'HSL'][i],
        icon: '🎨',
        actions: [{ type: 'copy', title: 'Copy', text }, { type: 'run', title: 'Remember', id: 'remember', value: hex }],
      })),
    };
  }
  const recent = (await dockhub.storage.get('recent')) || [];
  return {
    items: [
      { title: 'Pick a color from the screen', subtitle: 'Click anywhere; the color is copied as HEX', icon: 'EF3C', actions: [{ type: 'run', title: 'Pick', id: 'pick' }] },
      ...recent.map((hex) => ({
        title: hex,
        subtitle: formats(parse(hex)).slice(1).join(' · '),
        icon: '🎨',
        actions: [{ type: 'copy', title: 'Copy', text: hex }, { type: 'paste', title: 'Paste', text: hex }],
      })),
    ],
  };
});

dockhub.action('remember', async (hex) => {
  await remember(hex);
  await dockhub.clipboard.copy(hex);
  return { close: true };
});
