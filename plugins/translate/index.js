// Translations from MyMemory (https://mymemory.translated.net), the free plan: about 5000 characters a day.
const LANGUAGES = ['en', 'tr', 'de', 'es', 'fr', 'it', 'pt', 'nl', 'pl', 'ru', 'uk', 'ar', 'ja', 'ko', 'zh'];

async function translate(text, from, to) {
  try {
    return await ask(text, from, to);
  } catch (error) {
    // If the service won't detect the language, assume English (or Turkish when translating into English).
    if (from !== 'autodetect') throw error;
    return ask(text, to === 'en' ? 'tr' : 'en', to);
  }
}

async function ask(text, from, to) {
  const { email } = await dockhub.settings.get();
  let url = 'https://api.mymemory.translated.net/get?q=' + encodeURIComponent(text) + '&langpair=' + from + '|' + to;
  if (email) url += '&de=' + encodeURIComponent(email);
  const answer = await dockhub.http.request({ url });
  if (!answer.ok) throw new Error('The translation service answered ' + answer.status + '.');
  const data = JSON.parse(answer.body);
  if (data.responseStatus !== 200 && data.responseStatus !== '200') throw new Error(data.responseDetails || 'The translation failed.');
  const best = data.responseData.translatedText;
  const others = (data.matches || [])
    .map((m) => m.translation)
    .filter((t, i, all) => t && t !== best && all.indexOf(t) === i)
    .slice(0, 4);
  return [best, ...others];
}

dockhub.command('translate', async ({ query }) => {
  let text = query.trim();
  if (!text) return { items: [], emptyText: 'Type something to translate. Start with a language code and a colon (de:) to pick the language.' };
  let { to } = await dockhub.settings.get();
  const prefix = text.match(/^([a-z]{2})\s*:\s*(.+)$/i);
  if (prefix && LANGUAGES.includes(prefix[1].toLowerCase())) {
    to = prefix[1].toLowerCase();
    text = prefix[2];
  }
  if (!to || to === 'auto') to = dockhub.language === 'en' ? 'tr' : dockhub.language;
  if (text.length > 500) return { items: [], emptyText: 'Up to 500 characters at a time.' };
  let results = await translate(text, 'autodetect', to);
  // Text already in the target language: translate it into English instead.
  if (results[0].trim().toLowerCase() === text.toLowerCase() && to !== 'en') {
    to = 'en';
    results = await translate(text, 'autodetect', 'en');
  }
  return {
    items: results.map((t, i) => ({
      title: t,
      subtitle: i === 0 ? 'Into ' + to.toUpperCase() + ' · Enter copies, Ctrl+Enter pastes' : 'Another translation',
      icon: i === 0 ? 'F2B7' : 'E8BD',
      actions: [{ type: 'copy', title: 'Copy', text: t }, { type: 'paste', title: 'Paste', text: t }],
    })),
  };
});
