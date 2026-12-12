// GitHub for the DockHub launcher: dockhub.http.request reaches api.github.com (permissions.network).
// GitHub allows 10 searches a minute without a token (30 with one): wait until typing stops, and remember answers.
const cache = new Map();
const CACHE_MS = 2 * 60 * 1000;
let typing = 0;
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/** True when nothing newer was typed in the meantime (DockHub drops answers to older text anyway). */
async function settled() {
  const mine = ++typing;
  await sleep(450);
  return mine === typing;
}

function problem(answer) {
  let message = '';
  try { message = JSON.parse(answer.body).message || ''; } catch { /* not JSON */ }
  const headers = answer.headers || {};
  const limited = headers['x-ratelimit-remaining'] === '0' || answer.status === 429 || /rate limit/i.test(message);
  if (limited) {
    const reset = Number(headers['x-ratelimit-reset']) * 1000;
    const seconds = reset ? Math.max(1, Math.ceil((reset - Date.now()) / 1000)) : 60;
    return new Error('GitHub allows only a few searches a minute' + (headers['x-ratelimit-limit'] ? ' (' + headers['x-ratelimit-limit'] + ')' : '') +
      '. Try again in ' + seconds + ' s, or add a token in Settings, Launcher plugins, GitHub for more.');
  }
  if (answer.status === 401) return new Error('GitHub refused the token. Check it in Settings, Launcher plugins, GitHub.');
  return new Error('GitHub answered ' + answer.status + (message ? ': ' + message : '.'));
}

const api = async (path) => {
  const hit = cache.get(path);
  if (hit && Date.now() - hit.at < CACHE_MS) return hit.data;
  const { token } = await dockhub.settings.get();
  const headers = { Accept: 'application/vnd.github+json', 'X-GitHub-Api-Version': '2022-11-28' };
  if (token) headers.Authorization = 'Bearer ' + token;
  const answer = await dockhub.http.request({ url: 'https://api.github.com' + path, headers });
  if (!answer.ok) throw problem(answer);
  const data = JSON.parse(answer.body);
  cache.set(path, { at: Date.now(), data });
  if (cache.size > 100) cache.delete(cache.keys().next().value);
  return data;
};

dockhub.settings.onChange(() => cache.clear());

const repoItem = (repo) => ({
  title: repo.full_name,
  subtitle: repo.description || '',
  accessory: '★ ' + repo.stargazers_count,
  actions: [
    { type: 'open', title: 'Open', url: repo.html_url },
    { type: 'copy', title: 'Copy clone URL', text: repo.clone_url },
  ],
});

dockhub.command('search', async ({ query }) => {
  const text = query.trim();
  if (!text) {
    const { token } = await dockhub.settings.get();
    if (!token) return { items: [], emptyText: 'Type a name or a topic to search repositories.' };
    const repos = await api('/user/repos?sort=updated&per_page=20');
    return { items: repos.map(repoItem), emptyText: 'No repositories yet.' };
  }
  if (text.length < 2) return { items: [], emptyText: 'Keep typing…' };
  if (!(await settled())) return { items: [] };
  const found = await api('/search/repositories?per_page=20&q=' + encodeURIComponent(text));
  return { items: found.items.map(repoItem), emptyText: 'Nothing found for “' + text + '”.' };
});

dockhub.command('mine', async ({ query }) => {
  const { token } = await dockhub.settings.get();
  if (!token) return { items: [], emptyText: 'Add a personal access token in Settings, Launcher plugins, GitHub.' };
  if (query.trim() && !(await settled())) return { items: [] };
  const filter = query.trim() ? ' ' + query.trim() : '';
  const q = encodeURIComponent('is:open archived:false involves:@me' + filter);
  const found = await api('/search/issues?per_page=30&sort=updated&q=' + q);
  return {
    items: found.items.map((it) => ({
      title: it.title,
      subtitle: it.repository_url.replace('https://api.github.com/repos/', '') + ' #' + it.number + (it.pull_request ? ' · pull request' : ' · issue'),
      icon: it.pull_request ? 'E8AB' : 'E946',
      accessory: it.comments ? it.comments + ' 💬' : '',
      actions: [
        { type: 'open', title: 'Open', url: it.html_url },
        { type: 'copy', title: 'Copy link', text: it.html_url },
      ],
    })),
    emptyText: 'Nothing open. Nice.',
  };
});
