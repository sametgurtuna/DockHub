// Developer tools for the DockHub launcher. Nothing leaves the PC.
/** @returns {DockHubPlugin.Item} */
const copyItem = (title, subtitle, icon) => ({
  title,
  subtitle,
  icon,
  actions: [{ type: 'copy', title: 'Copy', text: title }, { type: 'paste', title: 'Paste', text: title }],
});

const utf8ToBase64 = (text) => btoa(String.fromCharCode(...new TextEncoder().encode(text)));
const base64ToUtf8 = (text) => new TextDecoder('utf-8', { fatal: true }).decode(Uint8Array.from(atob(text), (c) => c.charCodeAt(0)));

async function sha(name, text) {
  const digest = await crypto.subtle.digest(name, new TextEncoder().encode(text));
  return [...new Uint8Array(digest)].map((b) => b.toString(16).padStart(2, '0')).join('');
}

dockhub.command('tools', async ({ query }) => {
  const text = query;
  /** @type {DockHubPlugin.Item[]} */
  const items = [];
  if (!text.trim()) {
    const now = new Date();
    items.push(copyItem(crypto.randomUUID(), 'New UUID', 'E8C8'));
    items.push(copyItem(String(Math.floor(now.getTime() / 1000)), 'Unix time now (seconds)', 'E823'));
    items.push(copyItem(now.toISOString(), 'Now in ISO 8601 (UTC)', 'E823'));
    return { items };
  }

  const trimmed = text.trim();
  if (/^\d{9,13}$/.test(trimmed)) {
    const ms = trimmed.length > 11 ? +trimmed : +trimmed * 1000;
    const date = new Date(ms);
    items.push(copyItem(date.toLocaleString(dockhub.language), 'Local time', 'E823'));
    items.push(copyItem(date.toISOString(), 'ISO 8601 (UTC)', 'E823'));
  }
  const parsedDate = Date.parse(trimmed);
  if (!/^\d+$/.test(trimmed) && !Number.isNaN(parsedDate) && /\d{4}/.test(trimmed)) {
    items.push(copyItem(String(Math.floor(parsedDate / 1000)), 'Unix time (seconds)', 'E823'));
  }
  if (/^[\[{]/.test(trimmed)) {
    try {
      const json = JSON.parse(trimmed);
      items.push(copyItem(JSON.stringify(json), 'JSON on one line', 'E943'));
      items.push({ title: 'Indented JSON', subtitle: 'Copies it indented with two spaces', icon: 'E943', actions: [{ type: 'copy', title: 'Copy', text: JSON.stringify(json, null, 2) }] });
    } catch (e) {
      items.push({ title: 'Not valid JSON', subtitle: String(e.message), icon: 'E783' });
    }
  }
  if (/^[A-Za-z0-9+/=\s]+$/.test(trimmed) && trimmed.length % 4 === 0 && trimmed.length >= 4) {
    try { items.push(copyItem(base64ToUtf8(trimmed.replace(/\s/g, '')), 'Base64 decoded', 'E8C1')); } catch { /* not text */ }
  }
  if (/%[0-9a-f]{2}/i.test(text)) {
    try { items.push(copyItem(decodeURIComponent(text), 'URL decoded', 'E71B')); } catch { /* malformed */ }
  }
  items.push(copyItem(utf8ToBase64(text), 'Base64', 'E8C1'));
  items.push(copyItem(encodeURIComponent(text), 'URL encoded', 'E71B'));
  items.push(copyItem(await sha('SHA-256', text), 'SHA-256', 'E72E'));
  items.push(copyItem(await sha('SHA-1', text), 'SHA-1', 'E72E'));
  const words = trimmed ? trimmed.split(/\s+/).length : 0;
  items.push(copyItem(text.length + (text.length === 1 ? ' character, ' : ' characters, ') + words + (words === 1 ? ' word' : ' words'), 'Length', 'E8EF'));
  return { items };
});

const SETS = {
  lower: 'abcdefghijkmnopqrstuvwxyz',
  upper: 'ABCDEFGHJKLMNPQRSTUVWXYZ',
  digits: '23456789',
  symbols: '!#$%&*+-=?@_',
};

function randomFrom(chars, count) {
  const out = [];
  const values = new Uint32Array(count);
  crypto.getRandomValues(values);
  for (const v of values) out.push(chars[v % chars.length]);
  return out.join('');
}

function password(length, symbols) {
  const all = SETS.lower + SETS.upper + SETS.digits + (symbols ? SETS.symbols : '');
  for (;;) {
    const p = randomFrom(all, length);
    if (/[a-z]/.test(p) && /[A-Z]/.test(p) && /\d/.test(p) && (!symbols || /[!#$%&*+\-=?@_]/.test(p))) return p;
  }
}

dockhub.command('password', ({ query }) => {
  const n = parseInt(query, 10);
  const length = Number.isFinite(n) ? Math.min(128, Math.max(8, n)) : 16;
  return {
    items: [
      copyItem(password(length, true), length + ' characters, with symbols', 'E8D7'),
      copyItem(password(length, true), length + ' characters, with symbols', 'E8D7'),
      copyItem(password(length, false), length + ' characters, letters and digits', 'E8D7'),
      copyItem(password(length, false), length + ' characters, letters and digits', 'E8D7'),
    ],
  };
});

dockhub.command('uuid', async () => {
  await dockhub.clipboard.copy(crypto.randomUUID());
  return { close: true };
});
