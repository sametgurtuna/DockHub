// GitHub for the DockHub launcher: dockhub.http.request reaches api.github.com (permissions.network).
const api = async (path) => {
  const { token } = await dockhub.settings.get();
  const headers = { Accept: 'application/vnd.github+json', 'X-GitHub-Api-Version': '2022-11-28' };
  if (token) headers.Authorization = 'Bearer ' + token;
  const answer = await dockhub.http.request({ url: 'https://api.github.com' + path, headers });
  if (answer.status === 401) throw new Error('GitHub refused the token. Check it in Settings, Launcher plugins.');
  if (answer.status === 403) throw new Error('GitHub asks to wait a minute (rate limit). A token raises the limit.');
  if (!answer.ok) throw new Error('GitHub answered ' + answer.status + '.');
  return JSON.parse(answer.body);
};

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
  const found = await api('/search/repositories?per_page=20&q=' + encodeURIComponent(text));
  return { items: found.items.map(repoItem), emptyText: 'Nothing found for “' + text + '”.' };
});

dockhub.command('mine', async ({ query }) => {
  const { token } = await dockhub.settings.get();
  if (!token) return { items: [], emptyText: 'Add a personal access token in Settings, Launcher plugins, GitHub.' };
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
