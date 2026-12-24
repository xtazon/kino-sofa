'use strict';

const TRAILER_TIMEOUT_MS = 15000;
const NO_TRAILER_SECONDS = 15;  // Time to read about a movie that has no trailer

const $ = id => document.getElementById(id);
const send = (type, more) => chrome.webview.postMessage({ type, ...more });
let state = { movies: [], categories: [], texts: {}, busy: '' };
let current = null;      // the movie on the trailer screen
let trailer = null;      // the trailer that is loading or playing
let countdown = 0;
let category = null;     // the category chosen on the first page
let started = false;     // the first movie was opened, or the person did something first
const opened = [];       // the movies that were on the trailer screen, for "previous movie"
let upcoming = null;     // the random movie that comes after the current one
let shown = readShown(); // movies that had their turn, also before the app was closed

const T = key => state.texts[key] || '';
const ratingText = m => m.rating.toFixed(1).replace('.', state.language === 'en' ? '.' : ',');
const byId = id => state.movies.find(m => m.id === id);

// Makes an element. Text is always set as text, never as HTML.
function el(tag, props, ...children) {
  const node = Object.assign(document.createElement(tag), props);
  node.append(...children.filter(c => c !== null && c !== undefined));
  return node;
}

function readShown() {
  try { return new Set(JSON.parse(localStorage.getItem('shown')) || []); } catch { return new Set(); }
}

function markShown(id) {
  shown.add(id);
  localStorage.setItem('shown', JSON.stringify([...shown]));
}

// All icons are drawn in one style on a 24 by 24 field. The dots are short thick lines.
const CALENDAR = 'M4 6h16v14H4zM4 10h16M8 3v4M16 3v4';
const THUMB = 'M7 10.500V20.500H3.500V10.500zM7 10.500l3.800-7.800c1.700 0 2.800 1.300 2.500 3l-.6 3.600h5.800a2 2 0 0 1 2 2.400l-1.400 7.200a2 2 0 0 1-2 1.600H7';
const CATEGORY_ICONS = {
  // Four movies, a teddy bear, a house with a heart, headphones, a laughing face
  all: 'M4 4h6.5v6.5H4zM13.5 4H20v6.5h-6.5zM4 13.5h6.5V20H4zM13.5 13.5H20V20h-6.5z',
  cartoons: 'M7 7.6A3 3 0 1 1 9.6 5.6M14.4 5.6A3 3 0 1 1 17 7.6M12 5.2a7.6 7.6 0 1 0 0 15.200a7.6 7.6 0 1 0 0-15.200zM9.200 11.500v.3M14.800 11.500v.3M12 13.600a2.700 2.200 0 1 0 0 4.400a2.700 2.200 0 1 0 0-4.400zM12 15v.2',
  family: 'M2.500 11.500L12 3.500l9.500 8M5 9.500V20.500h14V9.500M12 17.800c-4.600-2.900-3.600-6-1.800-6c1.200 0 1.800 1.200 1.800 1.500c0-.3.6-1.500 1.800-1.500c1.800 0 2.800 3.100-1.800 6z',
  teenage: 'M4 15v-3a8 8 0 0 1 16 0v3M3 14.500h4V21H4.500A1.500 1.500 0 0 1 3 19.500zM21 14.500h-4V21h2.500a1.500 1.500 0 0 0 1.500-1.500z',
  comedy: 'M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18zM7.200 10.300q1.300-2.200 2.600 0M14.200 10.300q1.300-2.200 2.600 0M7 13.300h10a5 5 0 0 1-10 0z',
  // A magic wand, an explosion, a heart, a cowboy hat
  adventure: 'M3.500 20.500L13 11M17 2.500l1.200 3.300L21.500 7l-3.300 1.200L17 11.500l-1.200-3.300L12.500 7l3.300-1.200zM7 3.500v4M5 5.500h4M19.500 15v4M17.500 17h4',
  action: 'M12 2l2 5.500L18.500 4l-1 5.500l5 1l-4 3l3 4.500l-5.500-1l-1.500 5l-3-4.500L7 21l.5-5.200L2 15.500L6 12L2.500 8l5.500.5z',
  love: 'M12 20.500C2.500 13.500 3 8.500 5 6.200C7.300 3.700 10.800 4.500 12 7.300C13.200 4.500 16.700 3.700 19 6.200C21 8.500 21.500 13.500 12 20.500z',
  western: 'M2 15c3 4.500 17 4.500 20 0c-2.500.7-4 .2-4.800-1.800L15.500 7c-.5-2-2.500-.8-3.500-.8S9 5 8.500 7l-1.700 6.200C6 15.200 4.500 15.700 2 15zM7 12.600c3 1.700 7 1.700 10 0',
  // A star, a crown, a magnifying glass, theatre masks, a ghost
  success: 'M12 2.800l2.800 5.900l6.400.9l-4.700 4.500l1.200 6.400L12 17.400l-5.700 3.100l1.200-6.400L2.800 9.600l6.400-.9z',
  history: 'M4.500 17L2.800 7l5 4L12 4l4.200 7l5-4l-1.700 10zM4.500 20.500h15',
  thriller: 'M10 3.500a6.500 6.500 0 1 0 0 13a6.500 6.500 0 1 0 0-13zM14.800 14.800L21 21',
  drama: 'M2.500 4.500c4 1.600 8 1.600 12 0V11c0 4-3 6.500-6 6.500s-6-2.500-6-6.500zM6 9v.3M11 9v.3M5.800 12.300q2.700 2.600 5.400 0M17.500 8c1.500 0 3-.3 4-.8V14c0 4-3 6.500-6 6.500c-1.200 0-2.400-.4-3.400-1.100M18.300 12v.3M15.500 16.800q1.800-1.700 3.500-.6',
  horror: 'M5 20.500V11a7 7 0 0 1 14 0v9.500l-2.500-2l-2.300 2l-2.200-2l-2.200 2l-2.300-2zM9.500 10.500v.8M14.500 10.500v.8M12 14v.8',
  // A television
  series: 'M3 7.500h18v12H3zM8 2.500l4 5l4-5M17.500 11v.3M17.500 14.500v.3M6 10.500h8v6H6z'
};

function svg(path) {
  const node = document.createElementNS('http://www.w3.org/2000/svg', 'svg');
  node.setAttribute('viewBox', '0 0 24 24');
  const line = document.createElementNS('http://www.w3.org/2000/svg', 'path');
  line.setAttribute('d', path);
  node.append(line);
  return node;
}

const icon = (path, text) => el('span', {}, svg(path), text);

// Only categories that have movies
const usedCategories = () => state.categories.filter(key => state.movies.some(m => m.categories.includes(key)));

function showCategory(key) {
  started = true;
  closeSearch();
  if (current) closeMovie();
  category = key;
  renderHome();
  $('home').scrollTop = 0;
  updateScroll();
}

// ---------- Library ----------

const fill = (key, ...values) => values.reduce((text, value, i) => text.replace(`{${i}}`, value), T(key));
const seenText = m => fill('episodesSeen', m.series.watched, m.series.episodes.length);

function episodeName(m, episode) {
  return new Set(m.series.episodes.map(e => e.season)).size > 1
    ? fill('seasonEpisode', episode.season, episode.number) : fill('episode', episode.number);
}

function card(m) {
  const art = el('div', { className: 'art' },
    m.poster ? el('img', { src: m.poster, alt: '', loading: 'lazy' }) : el('div', { className: 'name', textContent: m.title }),
    m.rating ? el('span', { className: 'stars', textContent: '★ ' + ratingText(m) }) : null);
  if (m.progress > 0.01) {
    const seen = el('div', { className: 'seen' });
    seen.style.width = m.progress * 100 + '%';
    art.append(seen);
  }
  const button = el('button', {
    className: 'card',
    onclick: () => openMovie(m.id)
  }, art, el('b', { textContent: m.title }), el('small', { textContent: [m.year, m.countries[0]?.name, m.series && seenText(m)].filter(Boolean).join(' · ') }));
  button.dataset.id = m.id;
  return button;
}

// All movies of a category, below each other when there are many. The page only moves up and down.
function row(key, title, movies) {
  const section = el('section', { className: 'row' },
    el('h2', {}, CATEGORY_ICONS[key] ? svg(CATEGORY_ICONS[key]) : null, title),
    el('div', { className: 'grid' }, ...movies.map(card)));
  section.dataset.key = key;
  return section;
}

// The best rating comes first, movies without a rating come last.
const byRating = () => [...state.movies].sort((a, b) =>
  (b.rating || 0) - (a.rating || 0) || (b.votes || 0) - (a.votes || 0) || a.title.localeCompare(b.title, state.language));

// The categories in their order, each with its movies. A movie without a category goes to the end.
function shelves() {
  const movies = byRating();
  return [...usedCategories(), undefined]
    .map(key => ({ key, movies: movies.filter(m => m.categories[0] === key) }))
    .filter(shelf => shelf.movies.length);
}

function renderHome() {
  $('busy').textContent = state.busy;
  const rows = $('rows');
  $('categories').hidden = !state.movies.length;

  if (!state.movies.length) {
    if (state.busy) return rows.replaceChildren();
    return rows.replaceChildren(el('div', { className: 'empty' },
      el('h2', { textContent: T(state.hasFolder ? 'noneYet' : 'where') }),
      el('p', { textContent: T('chooseFolder') }),
      el('button', { className: 'main', textContent: T('addFolder'), onclick: () => send('chooseFolder') })));
  }

  // "movies" is everything except series. It has no button of its own, only the voice opens it.
  if (category && category !== 'movies' && !usedCategories().includes(category)) category = null;
  $('categories').replaceChildren(...[null, ...usedCategories()].map(key => el('button', {
    className: 'quiet' + (key === category ? ' chosen' : ''), onclick: () => showCategory(key)
  }, svg(CATEGORY_ICONS[key || 'all']), T(key ? 'cat_' + key : 'all'))));

  const list = shelves().filter(shelf => !category || (category === 'movies' ? shelf.key !== 'series' : shelf.key === category))
    .map(({ key, movies }) => row(key || 'all', T(key ? 'cat_' + key : 'all'), movies));

  // Keep the chosen card when new details arrive.
  const focused = rows.contains(document.activeElement) ? document.activeElement.dataset.id : null;
  rows.replaceChildren(...list);
  if (focused) [...rows.querySelectorAll('.card')].find(c => c.dataset.id === focused)?.focus({ preventScroll: true });
}

// ---------- Search ----------

const search = { text: '', ids: [], hint: '', listening: false, examples: [] };

function renderSearch() {
  if ($('find').hidden) return;
  $('q-text').textContent = search.text || search.hint || T(state.voice ? 'voiceHint' : 'clickHint');
  $('q-text').classList.toggle('dim', !search.text);
  $('q-mic').hidden = !state.voice;
  $('q-mic').textContent = T(search.listening ? 'listening' : 'voice');
  $('q-mic').classList.toggle('listening', search.listening);
  $('q-examples').replaceChildren(el('h2', { textContent: T('examples') }), ...search.examples.map(text => el('button', {
    textContent: text, className: text === search.text ? 'chosen' : '',
    onclick: () => { stopListening(); send('find', { text }); }
  })));
  $('q-results').replaceChildren(...search.ids.map(byId).filter(Boolean).map(card));
}

function stopListening() {
  if (search.listening) send('stopListening');
  search.listening = false;
}

function listen() {
  started = true;
  if ($('find').hidden) {
    Object.assign(search, { text: '', hint: '', ids: [] });
    $('find').hidden = false;
    send('examples');
  } else if (search.listening) {
    stopListening();
    return renderSearch();
  }
  if (state.voice) {
    Object.assign(search, { listening: true, text: '', hint: '' });
    send('listen');
  }
  renderSearch();
  updateScroll();
}

function closeSearch() {
  stopListening();
  $('find').hidden = true;
  updateScroll();
}

// Big arrows to scroll a page that is longer than the screen
const page = () => $('find').hidden ? $('home') : $('find');
function updateScroll() {
  const area = page();
  $('up').hidden = area.scrollTop < 5;
  $('down').hidden = area.scrollTop + area.clientHeight > area.scrollHeight - 5;
}
for (const id of ['home', 'find']) $(id).onscroll = updateScroll;
$('up').onclick = () => page().scrollBy({ top: -innerHeight * 0.7, behavior: 'smooth' });
$('down').onclick = () => page().scrollBy({ top: innerHeight * 0.7, behavior: 'smooth' });

// ---------- Trailer screen ----------

function openMovie(id) {
  current = byId(id);
  if (!current) return;
  started = true;
  markShown(id);
  if (opened.at(-1) !== id) opened.push(id);
  if (upcoming === id) upcoming = null;
  vote = null;
  $('show').hidden = false;
  renderInfo();
  startTrailer();
  $('s-play').focus();
}

function closeMovie() {
  const id = current?.id;
  stopTrailer();
  current = null;
  $('show').hidden = true;
  [...page().querySelectorAll('.card')].find(c => c.dataset.id === id)?.focus();
}

// A random movie that did not have its turn yet. When all had their turn, it starts again.
// Movies whose details are still being loaded wait.
function randomMovie() {
  const others = state.movies.filter(m => m.status !== 'New' && m.id !== current?.id);
  // A series plays when somebody chooses it. By chance come only movies, if there are any.
  const films = others.filter(m => !m.series);
  const ready = films.length ? films : others;
  if (!ready.length) return null;
  let fresh = ready.filter(m => !shown.has(m.id));
  if (!fresh.length) {
    // A new round. A movie with more dislikes than likes sits out most of them: with one dislike it comes
    // in about every third round, with two in every fifth.
    const out = ready.filter(m => m.dislikes > m.likes && Math.random() > 1 / (1 + 2 * (m.dislikes - m.likes)));
    shown = new Set([...(current ? [current.id] : []), ...out.map(m => m.id)]);
    fresh = ready.filter(m => !shown.has(m.id));
    if (!fresh.length) fresh = ready;
  }
  return fresh[Math.floor(Math.random() * fresh.length)].id;
}

// Chosen once and kept, so that the button shows the movie that really comes next.
function nextMovie() {
  if (!byId(upcoming) || upcoming === current?.id) upcoming = randomMovie();
  return byId(upcoming) || null;
}

function goNext() {
  const next = nextMovie() || current;   // one movie alone repeats
  if (next) openMovie(next.id);
}

function fact(label, ...content) {
  return el('div', {}, el('small', { textContent: label }), el('strong', {}, ...content));
}

function renderInfo() {
  const m = current;
  $('s-title').textContent = m.title;
  $('s-poster').hidden = !m.poster;
  if (m.poster) $('s-poster').src = m.poster;
  const picture = url => url ? `url("${url}")` : 'none';
  $('backdrop').style.backgroundImage = picture(m.screenshots[0] || m.poster);
  $('cover').style.backgroundImage = picture(m.screenshots[1] || m.screenshots[0]);

  $('s-icons').replaceChildren(...[
    m.year && icon(CALENDAR, String(m.year)),
    ...m.categories.map(key => icon(CATEGORY_ICONS[key], T('cat_' + key)))
  ].filter(Boolean));

  $('s-categories').replaceChildren(...usedCategories().map(key => el('button', {
    className: key === m.categories[0] ? 'chosen' : '', onclick: () => showCategory(key)
  }, svg(CATEGORY_ICONS[key]), el('span', { textContent: T('cat_' + key) }))));

  $('s-description').textContent = m.description || T({ New: 'loadingDetails', Failed: 'failedDetails' }[m.status] || 'noDetails');

  $('s-facts').replaceChildren(...[
    m.rating && fact(T('rating'), el('span', { className: 'imdb', textContent: 'IMDb' }), ratingText(m),
      el('em', { textContent: m.votes.toLocaleString(state.language) + ' ' + T('votes') })),
    m.countries.length && fact(T('madeIn'),
      ...m.countries.slice(0, 6).map(c => c.flag ? el('img', { src: c.flag, alt: c.name }) : c.name)),
    m.cost && fact(T('cost'), m.cost)
  ].filter(Boolean));

  $('s-shots').replaceChildren(...m.screenshots.map(src => el('img', { src, alt: '' })));
  $('s-play').textContent = playText(m);
  renderEpisodes(m);
  renderVotes(m);

  const movie = nextMovie();
  $('s-next').hidden = !movie;
  if (movie) {
    const image = movie.poster || movie.screenshots[0];
    $('n-title').textContent = movie.title;
    $('n-poster').hidden = !image;
    if (image) $('n-poster').src = image;
  }
  fitInfo();
}

function playText(m) {
  if (!m.series) return T(m.progress > 0.01 ? 'continue' : 'play');
  if (m.series.watched === m.series.episodes.length) return T('againSeries');
  const episode = m.series.episodes.find(e => e.id === m.series.current);
  return fill(episode.progress > 0.01 && !episode.watched ? 'continueEpisode' : 'playEpisode', episodeName(m, episode).toLowerCase());
}

// One vote each time the screen is opened. A second click takes it back, a click on the other thumb changes it.
let vote = null;
function renderVotes(m) {
  for (const [id, key, count] of [['s-like', 'like', m.likes], ['s-dislike', 'dislike', m.dislikes]]) {
    $(id).replaceChildren(svg(THUMB), String(count));
    $(id).title = T(key);
    $(id).classList.toggle('chosen', vote === key);
  }
}

function castVote(key) {
  const m = current;
  if (vote) { send('vote', { id: m.id, text: 'un' + vote }); m[vote + 's']--; }
  vote = vote === key ? null : key;
  if (vote) { send('vote', { id: m.id, text: vote }); m[vote + 's']++; }
  renderVotes(m);
}

// The episodes of a series: how much of each was seen, and a click plays it. Of many seasons only the current one is shown.
function renderEpisodes(m) {
  $('s-series').hidden = !m.series;
  if (!m.series) return;
  const { episodes, current: at } = m.series;
  const seasons = [...new Set(episodes.map(e => e.season))];
  if (season.id !== m.id || !seasons.includes(season.number)) Object.assign(season, { id: m.id, number: episodes.find(e => e.id === at).season });
  $('s-seen').textContent = `${seenText(m)} · ${Math.round(m.progress * 100)}%`;
  $('s-seenbar').style.width = m.progress * 100 + '%';
  $('s-seasons').replaceChildren(...(seasons.length > 1 ? seasons : []).map(number => el('button', {
    className: 'quiet' + (number === season.number ? ' chosen' : ''), textContent: fill('season', number),
    onclick: () => { season.number = number; renderEpisodes(m); fitInfo(); }
  })));
  $('s-episodes').replaceChildren(...episodes.filter(e => e.season === season.number).map(e => {
    const bar = el('i', {});
    bar.style.width = e.progress * 100 + '%';
    return el('button', {
      className: e.id === at ? 'current' : '', title: episodeName(m, e), onclick: () => play(e.id)
    }, e.watched ? '✓ ' + e.number : String(e.number), bar);
  }));
}
const season = { id: null, number: 0 };

// Long titles and descriptions get a little smaller, so that everything stays on one screen.
function fitInfo() {
  const info = $('s-info'), title = $('s-title');
  for (let size = 2.3; size >= 1.2; size -= 0.1) {
    title.style.fontSize = size + 'rem';
    if (title.scrollWidth <= title.clientWidth) break;   // a long word fits on its line
  }
  const room = info.parentElement.clientHeight - parseFloat(getComputedStyle(info.parentElement).paddingTop);
  for (let zoom = 1; zoom >= 0.6; zoom -= 0.04) {
    info.style.zoom = zoom;
    if (info.getBoundingClientRect().height <= room) break;
  }
}
$('s-poster').onload = fitInfo;
window.addEventListener('resize', () => { updateScroll(); if (current) fitInfo(); });

// ---------- Trailer ----------
// The trailer starts by itself, with sound. A picture from the movie covers it until YouTube really plays.

function startTrailer(index = 0, startedAt = performance.now()) {
  stopTrailer();
  const video = current.trailers.slice(index).find(id => /^[\w-]{11}$/.test(id));
  if (!video) {
    if (current.status === 'New') return message(T('trailerLooking'));
    return startCountdown(T('trailerNone'));
  }

  const frame = el('iframe', { allow: 'autoplay; encrypted-media', title: 'YouTube', tabIndex: -1 });
  frame.referrerPolicy = 'strict-origin-when-cross-origin';
  frame.src = `https://www.youtube.com/embed/${video}?` + new URLSearchParams({
    enablejsapi: 1, autoplay: 1, controls: 1, rel: 0, fs: 0, playsinline: 1, iv_load_policy: 3, hl: state.language, origin: location.origin
  });
  const t = trailer = { frame, index, startedAt, showing: false, timer: 0 };
  frame.onload = () => {
    command(t, null);
    for (const event of ['onStateChange', 'onError']) command(t, 'addEventListener', event);
  };
  $('trailer').replaceChildren(frame);
  message(T('trailerSoon'));

  t.timer = setInterval(() => {
    if (performance.now() - startedAt < TRAILER_TIMEOUT_MS) return command(t, null);
    stopTrailer();
    startCountdown(T('trailerTimeout'));
  }, 250);
}

function command(t, func, ...args) {
  t.frame.contentWindow?.postMessage(JSON.stringify(func
    ? { event: 'command', func, args, id: 1, channel: 'widget' }
    : { event: 'listening', id: 1, channel: 'widget' }), 'https://www.youtube.com');
}

function showTrailer(t) {
  clearInterval(t.timer);
  t.showing = true;
  applySound();
  // No subtitles in the trailer, also when YouTube wants to show them.
  for (const wait of [0, 700, 2500]) setTimeout(() => { if (trailer === t) command(t, 'unloadModule', 'captions'); }, wait);
  $('cover').classList.add('gone');
}

// Without a trailer the movie still starts by itself.
function startCountdown(reason) {
  let left = NO_TRAILER_SECONDS;
  const show = () => message(`${reason} ${T('startsIn').replace('{0}', left)}`);
  countdown = setInterval(() => {
    if (--left <= 0) play();
    else show();
  }, 1000);
  show();
}

function stopTrailer() {
  clearInterval(countdown);
  if (trailer) clearInterval(trailer.timer);
  trailer = null;
  $('trailer').replaceChildren();
  $('cover').classList.remove('gone');
  message('');
}

function message(text) {
  $('s-message').textContent = text;
}

window.addEventListener('message', e => {
  const t = trailer;
  if (!t || e.origin !== 'https://www.youtube.com' || e.source !== t.frame.contentWindow) return;
  let data;
  try { data = JSON.parse(e.data); } catch { return; }
  if (data.event === 'onReady' && !t.showing) command(t, 'playVideo');
  if (data.event === 'onError') return startTrailer(t.index + 1, t.startedAt);
  const playerState = data.event === 'onStateChange' ? data.info : data.info?.playerState;
  if (playerState === 1 || playerState === 2) t.paused = playerState === 2;
  if (playerState === 1 && !t.showing) showTrailer(t);
  // The trailer is over: start the movie.
  if (playerState === 0 && t.showing) play();
});

function play(episode, at) {
  const id = current.id, nextId = nextMovie()?.id;
  stopTrailer();
  send('play', { id, nextId, text: episode, at });
}

function toast(text) {
  $('toast').textContent = text;
  $('toast').hidden = false;
  clearTimeout(toast.timer);
  toast.timer = setTimeout(() => { $('toast').hidden = true; }, 7000);
}

// ---------- Buttons ----------

$('mic').onclick = $('q-mic').onclick = listen;
$('q-back').onclick = closeSearch;
// The button names the other language, in that language.
for (const node of document.querySelectorAll('.language')) node.onclick = () => {
  stopListening();
  Object.assign(search, { text: '', hint: '', ids: [], examples: [] });
  if (!$('find').hidden) closeSearch();
  send('language', { text: state.language === 'en' ? 'lt' : 'en' });
};
$('quit').onclick = () => send('quit');
$('s-back').onclick = closeMovie;
$('s-play').onclick = () => play();
$('s-next').onclick = goNext;
$('s-like').onclick = () => castVote('like');
$('s-dislike').onclick = () => castVote('dislike');

// ---------- Arrow keys, for the buttons of a TV remote ----------

function moveFocus(key) {
  const area = current ? $('show') : page();
  const all = [...area.querySelectorAll('button')].filter(n => n.offsetParent);
  const from = document.activeElement;
  if (!all.includes(from)) return (area.querySelector('.card') || all[0])?.focus();
  const a = from.getBoundingClientRect();
  const across = key === 'ArrowLeft' || key === 'ArrowRight';
  const forward = key === 'ArrowRight' || key === 'ArrowDown';
  let best = null, bestDistance = Infinity;
  for (const node of all) {
    if (node === from) continue;
    const b = node.getBoundingClientRect();
    const dx = (b.left + b.right - a.left - a.right) / 2, dy = (b.top + b.bottom - a.top - a.bottom) / 2;
    const along = (across ? dx : dy) * (forward ? 1 : -1);
    if (along <= 4) continue;
    if (across && (b.bottom <= a.top || b.top >= a.bottom)) continue;   // sideways stays in the row
    const distance = along + Math.abs(across ? dy : dx) * 2;
    if (distance < bestDistance) { best = node; bestDistance = distance; }
  }
  best?.focus();
  best?.scrollIntoView({ block: 'center', inline: 'nearest', behavior: 'smooth' });
}

document.addEventListener('keydown', e => {
  if (e.key === 'Escape' || e.key === 'BrowserBack') {
    goBack();
    return;
  }
  if (!e.key.startsWith('Arrow')) return;
  e.preventDefault();
  moveFocus(e.key);
});

// ---------- The microphone of the remote ----------

// What is heard, big and in the middle. A short answer goes away by itself.
function showVoice(text, seconds, small) {
  clearTimeout(showVoice.timer);
  $('voice').classList.toggle('small', !!small);
  $('voice').hidden = !text;
  $('voice').textContent = text || '';
  if (text && seconds) showVoice.timer = setTimeout(() => showVoice(null), seconds * 1000);
}

// Everything that can be said. It closes by itself, with "back" or with a click.
function showHelp(help, seconds) {
  showVoice(' ', seconds, true);
  $('voice').replaceChildren(el('h2', { textContent: T('helpTitle') }), el('div', { className: 'commands' },
    ...help.flatMap(h => [el('b', { textContent: h.name }), el('span', { textContent: h.say })])));
}
document.addEventListener('pointerdown', () => { if ($('voice').classList.contains('small')) showVoice(null); });

// Small tips that change: a few seconds one, a pause, then the next one for the screen that is open.
const TIP_SECONDS = 8, TIP_PAUSE = 5;
let tips = [];
const tipAt = {};
function changeTip() {
  clearTimeout(changeTip.timer);
  for (const node of document.querySelectorAll('.tip')) node.classList.remove('on');
  if (!tips.length) return;
  const place = current ? 'trailer' : $('find').hidden ? 'library' : 'search';
  const fitting = tips.filter(t => t.place === place || t.place === 'any');
  const tip = fitting[(tipAt[place] = (tipAt[place] ?? -1) + 1) % fitting.length];
  const node = (current ? $('show') : page()).querySelector('.tip');
  node.replaceChildren(...T('tip').split(/([„“]\{0\}[“”])/).filter(Boolean)
    .map(part => part.includes('{0}') ? el('b', { textContent: part.replace('{0}', tip.say) }) : part.replace('{1}', tip.what)));
  node.classList.add('on');
  changeTip.timer = setTimeout(() => {
    node.classList.remove('on');
    changeTip.timer = setTimeout(changeTip, TIP_PAUSE * 1000);
  }, TIP_SECONDS * 1000);
}

// The sound of the trailer: percent, off by command, and quiet while somebody speaks.
const sound = { volume: 100, muted: false, quiet: false };
function applySound() {
  if (trailer) command(trailer, 'setVolume', sound.muted ? 0 : sound.quiet ? sound.volume / 8 : sound.volume);
}

function setSound(volume) {
  Object.assign(sound, { volume: Math.max(0, Math.min(100, volume)), muted: false });
  applySound();
  showVoice(`🔊 ${sound.volume}%`, 1.5);
}

function goBack() {
  if (current) closeMovie();
  else if (!$('find').hidden) closeSearch();
  else if (category) showCategory(null);
  else goNext();   // from the library back to the movies that play by themselves
}

// The voice says what to do. During a movie the app does it, everywhere else this page.
function obey({ name, value, text, ids }) {
  started = true;
  stopListening();
  const cards = [...page().querySelectorAll('.card')];
  switch (name) {
    case 'play': return current ? play() : cards.includes(document.activeElement) ? document.activeElement.click() : goNext();
    case 'resume': return current && trailer?.paused ? command(trailer, 'playVideo') : current ? play() : goNext();
    case 'pause': clearInterval(countdown); return trailer && command(trailer, 'pauseVideo');
    case 'next': case 'nextMovie': case 'random': return goNext();
    case 'previous': {
      // The last one is the movie on the screen, or the one that was just playing.
      if (current || value) opened.pop();
      const id = opened.pop();
      return byId(id) ? openMovie(id) : goNext();
    }
    case 'restart': return current && play(undefined, 0);
    case 'goto': return current && play(undefined, value);
    case 'about': case 'similar': {
      const id = current?.id || opened.at(-1);
      return byId(id) ? send(name, { id }) : goNext();
    }
    case 'nextEpisode': return current?.series ? play() : goNext();
    case 'episode': {
      if (text && current?.id !== text) openMovie(text);
      const chosen = current?.series?.episodes.find(e => e.season === season.number && e.number === value);
      return chosen && play(chosen.id);
    }
    case 'like': case 'dislike': return current && vote !== name && castVote(name);
    case 'louder': return setSound(sound.volume + 15);
    case 'quieter': return setSound(sound.volume - 15);
    case 'volume': return setSound(value);
    case 'mute': sound.muted = true; return applySound();
    case 'unmute': sound.muted = false; return applySound();
    case 'back': return goBack();
    case 'home': return showCategory(null);
    case 'movies': return showCategory('movies');
    case 'category': return showCategory(text);
    case 'open': closeSearch(); return openMovie(text);
    case 'choose': return cards[value - 1] && !current && openMovie(cards[value - 1].dataset.id);
    case 'down': case 'up': return current || page().scrollBy({ top: innerHeight * (name === 'down' ? 0.7 : -0.7), behavior: 'smooth' });
    case 'search':
      if (current) closeMovie();
      Object.assign(search, { text: text || '', hint: text ? '' : T('holdButton'), ids });
      $('find').hidden = false;
      send(text ? 'exampleList' : 'examples');
      renderSearch();
      updateScroll();
  }
}

// ---------- Messages from the app ----------

chrome.webview.addEventListener('message', ({ data }) => {
  if (data.type === 'state') {
    state = data;
    for (const node of document.querySelectorAll('[data-t]')) node.textContent = T(node.dataset.t);
    document.documentElement.lang = state.language;
    for (const node of document.querySelectorAll('.language')) node.textContent = state.language === 'en' ? 'Lietuvių' : 'English';
    $('up').ariaLabel = T('up');
    $('down').ariaLabel = T('down');
    renderHome();
    renderSearch();
    updateScroll();
    if (current) {
      const waiting = current.status === 'New';
      const fresh = byId(current.id);
      if (!fresh) return state.movies.length ? goNext() : closeMovie();   // the file was deleted
      current = fresh;
      renderInfo();
      // The details arrived while the person was waiting on this screen.
      if (waiting && fresh.status !== 'New' && !trailer) startTrailer();
    } else if (!started) goNext();   // the app opens with a random movie
  } else if (data.type === 'hearing') {
    if (search.listening) { search.text = data.text; $('q-text').textContent = data.text; }
  } else if (data.type === 'examples') {
    search.examples = data.list;
    if (data.ids) search.ids = data.ids;
    renderSearch();
  } else if (data.type === 'heard') {
    Object.assign(search, { listening: false, text: data.text, ids: data.ids, hint: data.text ? '' : T('notHeard') });
    renderSearch();
  } else if (data.type === 'voice') {
    showVoice(data.text, data.seconds, data.small);
  } else if (data.type === 'help') {
    showHelp(data.help, data.seconds);
  } else if (data.type === 'tips') {
    tips = data.tips;
    changeTip();
  } else if (data.type === 'quiet') {
    if (data.on && search.listening) { stopListening(); renderSearch(); }
    sound.quiet = data.on;
    applySound();
  } else if (data.type === 'obey') {
    obey(data);
  } else if (data.type === 'voiceError') {
    Object.assign(search, { listening: false, hint: T('noMicrophone') });
    renderSearch();
  } else if (data.type === 'playerClosed') {
    // A finished, skipped or broken movie is followed by the next one, starting with its trailer.
    if (data.error) toast(data.error);
    if (current && (data.goOn || (data.error && nextMovie()))) goNext();
    else closeMovie();
  } else if (data.type === 'error') {
    toast(data.text);
  }
});

send('ready');
