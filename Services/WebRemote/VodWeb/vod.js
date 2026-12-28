/* SrcBox VOD - a warm, remote-first film library for the separate /vod page. */
(function () {
  'use strict';

  var $ = function (id) { return document.getElementById(id); };
  var refs = {
    searchForm: $('searchForm'), searchInput: $('searchInput'), searchSubmit: $('searchSubmit'),
    themeSwitch: $('themeSwitch'), primaryNav: $('primaryNav'), categoryBar: $('categoryBar'), sourceBar: $('sourceBar'), subCategoryBar: $('subCategoryBar'), filterBar: $('filterBar'),
    resultEyebrow: $('resultEyebrow'), resultTitle: $('resultTitle'), resultActions: $('resultActions'),
    statusLine: $('statusLine'), featured: $('featured'), grid: $('grid'), emptyState: $('emptyState'),
    pager: $('pager'), pagerPrev: $('pagerPrev'), pagerNext: $('pagerNext'), pagerInfo: $('pagerInfo'), pagerJumpForm: $('pagerJumpForm'), pagerJumpInput: $('pagerJumpInput'),
    connectionBadge: $('connectionBadge'), connectionText: $('connectionText'),
    desktopDock: $('desktopDock'), dockDetails: $('dockDetails'), dockCollapse: $('dockCollapse'), dockTitle: $('dockTitle'), dockSub: $('dockSub'),
    dockCur: $('dockCur'), dockSeek: $('dockSeek'), dockDur: $('dockDur'), dockPrev: $('dockPrev'), dockNext: $('dockNext'),
    dockBack: $('dockBack'), dockToggle: $('dockToggle'), dockForward: $('dockForward'), dockFs: $('dockFs'), dockStop: $('dockStop'),
    dockMute: $('dockMute'), dockVolume: $('dockVolume'), dockVolumeValue: $('dockVolumeValue'),
    detailOverlay: $('detailOverlay'), detailClose: $('detailClose'), detailLoading: $('detailLoading'),
    detailContent: $('detailContent'), detailPoster: $('detailPoster'), detailFallback: $('detailFallback'), detailPosterRetry: $('detailPosterRetry'), detailTestAll: $('detailTestAll'),
    detailEyebrow: $('detailEyebrow'), detailTitle: $('detailTitle'), detailFavorite: $('detailFavorite'), detailMeta: $('detailMeta'),
    detailDesc: $('detailDesc'), detailSources: $('detailSources'), detailLinesGroup: $('detailLinesGroup'),
    detailLines: $('detailLines'), detailEpisodeHint: $('detailEpisodeHint'), detailEpisodes: $('detailEpisodes'),
    detailFooter: $('detailFooter'), playDesktop: $('playDesktop'), playBrowser: $('playBrowser'),
    passwordOverlay: $('passwordOverlay'), passwordForm: $('passwordForm'), passwordInput: $('passwordInput'),
    passwordSubmit: $('passwordSubmit'), passwordError: $('passwordError'), toast: $('toast')
  };

  var THEME_KEY = 'srcbox.vod.theme';
  var state = {
    config: null, catalog: { categories: [], sources: [], rankings: [], filters: { years: [], regions: [], genres: [] } }, ready: false, initialized: false, authenticated: false,
    tab: 'home', q: '', categoryKey: '', secondaryKey: '', rankingId: 'douban_top250', homeSiteId: '', searchSiteId: 'all',
    filters: { year: '', region: '', genre: '' },
    subCategories: [], items: [], statuses: [], page: 0, pageSize: 20, hasMore: false, fromCache: false, loading: false,
    loadError: null, querySeq: 0, unavailable: null,
    libraryView: 'history', library: { history: [], favorites: [], loaded: false }, libraryDirty: false,
    detail: null, detailOrigin: 'library', detailPlaying: null, detailSeq: 0, detailBusy: false, playBusy: null, favoriteBusy: false,
    sourceTests: {}, testingAll: false,
    selectedLine: 0, selectedEpisode: 0,
    desktop: null, nowId: '', dockCollapsed: false, dockScrubbing: false, dockScrubValue: 0, dockActionBusy: false, polling: false,
    volumeBusy: false, volumeDragging: false, connectedOnce: false, filterRevision: null, adultFilterEnabled: false
  };

  // -------------------------------------------------------------------------
  // Small helpers and presentation
  // -------------------------------------------------------------------------
  function esc(value) {
    return String(value == null ? '' : value).replace(/[&<>"']/g, function (ch) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[ch];
    });
  }
  function icon(name) { return '<svg class="icon" aria-hidden="true"><use href="#i-' + name + '"></use></svg>'; }
  function setIcon(button, name) { var use = button && button.querySelector('use'); if (use) use.setAttribute('href', '#i-' + name); }
  function clean(value) { return String(value == null ? '' : value).trim(); }
  function asInt(value, fallback) { value = Number(value); return Number.isFinite(value) ? value : fallback; }
  function clamp(value, min, max) { return Math.min(max, Math.max(min, value)); }
  function creditPreview(raw, limit) {
    var names = clean(raw).split(/\s*(?:\/|、|,|，|;|；)\s*/).filter(Boolean);
    if (!names.length) return { text: '', full: '' };
    var text = names.slice(0, limit).join('、');
    if (names.length > limit) text += ' 等 ' + names.length + ' 人';
    if (text.length > 42) text = text.slice(0, 41) + '…';
    return { text: text, full: names.join('、') };
  }
  function safePoster(url) { return typeof url === 'string' && url.indexOf('/vod/poster/') === 0 ? url : ''; }
  var POSTER_RETRY_LIMIT = 2;
  var POSTER_FAILURE_TTL = 45000;
  var posterFailures = {};
  function posterRecentlyFailed(url) {
    var until = posterFailures[url];
    if (!until) return false;
    if (until > Date.now()) return true;
    delete posterFailures[url];
    return false;
  }
  function markPosterFailed(url) { if (url) posterFailures[url] = Date.now() + POSTER_FAILURE_TTL; }
  function clearPosterFailed(url) { if (url) delete posterFailures[url]; }
  function retryDelay(attempt) { return attempt <= 1 ? 500 : 1500; }
  function isConnected() { return socket && socket.readyState === WebSocket.OPEN; }
  function formatTime(seconds) {
    var total = Number(seconds);
    if (!Number.isFinite(total) || total < 0) total = 0;
    total = Math.floor(total);
    var h = Math.floor(total / 3600), m = Math.floor((total % 3600) / 60), s = total % 60;
    var mm = String(m).padStart(2, '0'), ss = String(s).padStart(2, '0');
    return h > 0 ? String(h).padStart(2, '0') + ':' + mm + ':' + ss : mm + ':' + ss;
  }

  var messages = {
    vod_disabled: '点播暂不可用，请先在 SrcBox 的点播设置中开启点播。',
    source_unavailable: '这个片源当前不可用，请换一个片源试试。',
    empty_query: '请输入要搜索的片名、演员或导演。',
    unknown_category: '这个分类暂时不可用，请换一个分类。',
    item_expired: '影片信息已过期，请返回列表重新打开。',
    detail_failed: '暂时无法取得影片详情，请稍后重试。',
    source_failed: '这个片源暂时无法打开，请换一个片源试试。',
    resolve_failed: '暂时无法解析这集视频，请换一条线路或稍后再试。',
    no_episodes: '这个片源暂时没有可播放的剧集。',
    bad_mode: '不支持的播放方式。', bad_position: '无法定位到这个播放时间。',
    desktop_unavailable: 'SrcBox 播放器当前不可用，请稍后再试。',
    desktop_inactive: 'SrcBox 当前没有正在进行的点播。',
    session_expired: '播放信息已过期，请重新打开影片。',
    content_blocked: '该内容受成人内容保护限制，无法播放或收藏。',
    stale_request: '播放请求已更新，请重试当前操作。',
    step_unavailable: '暂时无法切换剧集，请确认这一集是否可用，或稍后再试。',
    bad_step: '无法切换剧集，请稍后重试。', bad_volume: '无法调整音量，请稍后重试。',
    favorite_failed: '收藏没有保存成功，请稍后重试。', bad_title: '这条观看记录无法移除。',
    internal_error: 'SrcBox 处理请求时遇到问题，请稍后重试。',
    vod_unavailable: 'SrcBox 当前无法提供点播服务，请稍后重试。',
    unknown_action: '当前 SrcBox 版本不支持这个操作，请更新后重试。',
    disconnected: '与 SrcBox 的连接已断开，请稍候重试。',
    timeout: 'SrcBox 响应超时，请检查连接后重试。',
    unauthorized: '访问密码已失效，请重新输入。'
  };
  function makeError(code) {
    var error = new Error(messages[code] || '操作没有成功，请稍后重试。');
    error.code = code || 'internal_error';
    return error;
  }
  function apiMessage(error) { return (error && error.message) || '操作没有成功，请稍后重试。'; }

  var toastTimer = 0;
  function toast(message, type, duration) {
    clearTimeout(toastTimer);
    refs.toast.textContent = message;
    refs.toast.className = 'toast show' + (type === 'error' ? ' error' : '');
    toastTimer = setTimeout(function () { refs.toast.className = 'toast'; }, duration || (type === 'error' ? 4200 : 2600));
  }
  var badgeTimer = 0;
  function setConnectionBadge(text) {
    clearTimeout(badgeTimer);
    if (!text) { refs.connectionBadge.hidden = true; return; }
    refs.connectionText.textContent = text;
    refs.connectionBadge.hidden = false;
  }
  function flashRecovered() {
    setConnectionBadge('连接已恢复');
    badgeTimer = setTimeout(function () { refs.connectionBadge.hidden = true; }, 1600);
  }
  function syncBodyLock() {
    document.body.classList.toggle('overlay-open', !refs.passwordOverlay.hidden || !refs.detailOverlay.hidden);
  }

  // -------------------------------------------------------------------------
  // Theme: daylight by default, midnight optional, or follow the device.
  // -------------------------------------------------------------------------
  var memoryTheme = document.documentElement.dataset.themePreference || 'light';
  function themeMedia() { return window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null; }
  function applyThemePreference(preference, persist, resolvedOverride) {
    if (preference !== 'light' && preference !== 'dark' && preference !== 'auto') preference = 'light';
    memoryTheme = preference;
    var media = themeMedia();
    var resolved = preference === 'auto' ? (resolvedOverride || (media && media.matches ? 'dark' : 'light')) : preference;
    document.documentElement.dataset.themePreference = preference;
    document.documentElement.dataset.theme = resolved;
    var themeMeta = $('themeColor');
    if (themeMeta) themeMeta.setAttribute('content', resolved === 'dark' ? '#14110f' : '#f4efe6');
    refs.themeSwitch.querySelectorAll('[data-theme-value]').forEach(function (button) {
      var active = button.getAttribute('data-theme-value') === preference;
      button.setAttribute('aria-pressed', active ? 'true' : 'false');
      button.classList.toggle('active', active);
    });
    if (persist) { try { localStorage.setItem(THEME_KEY, preference); } catch (_) { } }
  }
  function initTheme() {
    applyThemePreference(memoryTheme, false);
  }
  function syncAutoTheme() {
    if (document.documentElement.dataset.themePreference !== 'auto') return;
    var media = themeMedia();
    var resolved = media && media.matches ? 'dark' : 'light';
    if (resolved !== document.documentElement.dataset.theme) applyThemePreference('auto', false, resolved);
  }

  // -------------------------------------------------------------------------
  // Password and reliable request/reply transport
  // -------------------------------------------------------------------------
  var PASSWORD_KEY = 'srcbox.vod.session';
  var storedPassword = '';
  function savedPassword() {
    try { return sessionStorage.getItem(PASSWORD_KEY) || storedPassword; } catch (_) { return storedPassword; }
  }
  function rememberPassword(value) {
    storedPassword = value || '';
    try { if (value) sessionStorage.setItem(PASSWORD_KEY, value); else sessionStorage.removeItem(PASSWORD_KEY); } catch (_) { }
  }
  function setPasswordBusy(busy) {
    refs.passwordSubmit.disabled = busy;
    refs.passwordSubmit.textContent = busy ? '正在验证…' : '解锁点播';
    refs.passwordInput.disabled = busy;
  }
  function showPassword(message, refocus) {
    refs.passwordOverlay.hidden = false;
    refs.passwordError.hidden = !message;
    refs.passwordError.textContent = message || '';
    refs.passwordInput.value = '';
    setPasswordBusy(false);
    syncBodyLock();
    if (refocus !== false) setTimeout(function () { if (!refs.passwordOverlay.hidden) refs.passwordInput.focus(); }, 50);
  }
  function hidePassword() {
    refs.passwordOverlay.hidden = true;
    refs.passwordError.hidden = true; refs.passwordInput.value = ''; setPasswordBusy(false); syncBodyLock();
  }

  var socket = null, reconnectTimer = 0, reconnectDelay = 500, ridSeq = 0, connectionGen = 0;
  var pending = new Map();
  function rejectPending(code) {
    pending.forEach(function (entry) { clearTimeout(entry.timer); entry.reject(makeError(code)); });
    pending.clear();
  }
  function rpc(action, payload, timeoutMs) {
    return new Promise(function (resolve, reject) {
      if (!isConnected()) { reject(makeError('disconnected')); return; }
      var rid = ++ridSeq;
      var timer = setTimeout(function () {
        if (pending.delete(rid)) reject(makeError('timeout'));
      }, timeoutMs || 30000);
      pending.set(rid, { resolve: resolve, reject: reject, timer: timer, action: action });
      var message = Object.assign({}, payload || {}, { action: action, _rid: rid });
      try { socket.send(JSON.stringify(message)); }
      catch (_) { clearTimeout(timer); pending.delete(rid); reject(makeError('disconnected')); }
    });
  }
  async function vod(action, payload, timeoutMs) {
    var response = await rpc(action, payload, timeoutMs);
    if (response.ok !== true) throw makeError(response.code || 'internal_error');
    return response.data;
  }
  function onSocketMessage(event) {
    var msg;
    try { msg = JSON.parse(event.data); } catch (_) { return; }
    if (!msg || typeof msg !== 'object') return;
    if (msg.error === 'Unauthorized' && msg.requireAuth) {
      state.authenticated = false; showPassword(messages.unauthorized, false); rejectPending('unauthorized'); return;
    }
    if (msg._rid == null) return;
    var entry = pending.get(msg._rid);
    if (!entry) return;
    pending.delete(msg._rid); clearTimeout(entry.timer);
    if (msg.ok === false) {
      var error = makeError(msg.code || 'internal_error');
      if (entry.action === 'vodState' && error.code !== 'disconnected') error.code = 'internal_error';
      entry.reject(error);
    } else entry.resolve(msg);
  }
  function scheduleReconnect() {
    if (reconnectTimer) return;
    reconnectTimer = setTimeout(function () { reconnectTimer = 0; connectSocket(); }, reconnectDelay);
    reconnectDelay = Math.min(5000, Math.round(reconnectDelay * 1.65));
  }
  function connectSocket() {
    if (socket && (socket.readyState === WebSocket.OPEN || socket.readyState === WebSocket.CONNECTING)) return;
    var ws;
    try { ws = new WebSocket((location.protocol === 'https:' ? 'wss:' : 'ws:') + '//' + location.host); }
    catch (_) { scheduleReconnect(); return; }
    socket = ws;
    ws.onmessage = onSocketMessage;
    ws.onopen = async function () {
      if (socket !== ws) return;
      reconnectDelay = 500;
      var gen = ++connectionGen;
      var password = savedPassword();
      try {
        var auth = await rpc('auth', { password: password }, 10000);
        if (socket !== ws || gen !== connectionGen) return;
        if (auth.success) { if (password) rememberPassword(password); await finishAuthentication(gen); }
        else if (auth.requireAuth) {
          if (password) { rememberPassword(''); showPassword('访问密码不正确，请重新输入。'); }
          else showPassword('', true);
        } else await finishAuthentication(gen);
      } catch (_) { /* onclose owns reconnect; the password dialog remains available. */ }
    };
    ws.onclose = function () {
      if (socket !== ws) return;
      socket = null; state.authenticated = false; state.polling = false; state.filterRevision = null;
      rejectPending('disconnected');
      setConnectionBadge('连接已断开，正在重新连接…');
      scheduleReconnect();
    };
    ws.onerror = function () { /* A close event follows and handles recovery. */ };
  }
  async function finishAuthentication(gen) {
    if (gen !== connectionGen || !isConnected()) return;
    state.authenticated = true; hidePassword();
    var reconnect = state.connectedOnce; state.connectedOnce = true;
    await initializeSession(gen);
    if (reconnect && gen === connectionGen && state.ready) flashRecovered();
  }
  async function submitPassword(event) {
    event.preventDefault();
    if (refs.passwordSubmit.disabled) return;
    var password = refs.passwordInput.value;
    if (!password) { refs.passwordError.hidden = false; refs.passwordError.textContent = '请输入访问密码。'; refs.passwordInput.focus(); return; }
    var gen = connectionGen;
    setPasswordBusy(true); refs.passwordError.hidden = true;
    try {
      var auth = await rpc('auth', { password: password }, 10000);
      if (gen !== connectionGen) return;
      if (auth.success) { rememberPassword(password); await finishAuthentication(gen); }
      else { refs.passwordError.hidden = false; refs.passwordError.textContent = '访问密码不正确，请重试。'; refs.passwordInput.focus(); refs.passwordInput.select(); }
    } catch (error) {
      if (gen !== connectionGen) return;
      refs.passwordError.hidden = false; refs.passwordError.textContent = apiMessage(error);
    } finally { if (gen === connectionGen) setPasswordBusy(false); }
  }

  // -------------------------------------------------------------------------
  // Library navigation and session bootstrap
  // -------------------------------------------------------------------------
  function showUnavailable(reason) {
    var copy = {
      disabled: ['点播尚未开启', '请先在 SrcBox 的点播设置中启用点播功能，再回到这里重新检查。'],
      consent: ['点播还需要完成设置', '请在 SrcBox 的点播设置中确认相关说明，启用后回到这里重试。'],
      sites: ['还没有可用的点播源', '请在 SrcBox 的点播设置中启用至少一个点播站点，再回来重试。'],
      generic: ['点播暂时不可用', '请稍后再试，或检查 SrcBox 的点播设置与网络连接。']
    }[reason] || ['点播暂时不可用', '请稍后再试，或检查 SrcBox 的点播设置与网络连接。'];
    state.unavailable = { title: copy[0], text: copy[1] }; state.ready = false;
  }
  function resetSources() {
    state.catalog = { categories: [], sources: [], rankings: [], filters: { years: [], regions: [], genres: [] } }; state.config = null;
    state.library = { history: [], favorites: [], loaded: false };
  }
  async function initializeSession(gen) {
    try {
      var config = await vod('vodConfig', {}, 15000);
      if (gen !== connectionGen) return;
      if (!config || !config.enabled) {
        resetSources(); state.items = []; state.statuses = []; state.hasMore = false;
        showUnavailable(config && config.reason); renderNav(); renderCatalog(); return;
      }
      var catalog = await vod('vodCatalog', {}, 15000);
      if (gen !== connectionGen) return;
      var sources = Array.isArray(catalog.sources) ? catalog.sources : [];
      var categories = Array.isArray(catalog.categories) ? catalog.categories : [];
      var rankings = Array.isArray(catalog.rankings) ? catalog.rankings : [];
      var filters = catalog.filters && typeof catalog.filters === 'object'
        ? {
            years: Array.isArray(catalog.filters.years) ? catalog.filters.years : [],
            regions: Array.isArray(catalog.filters.regions) ? catalog.filters.regions : [],
            genres: Array.isArray(catalog.filters.genres) ? catalog.filters.genres : []
          }
        : { years: [], regions: [], genres: [] };
      state.config = config; state.catalog = { categories: categories, sources: sources, rankings: rankings, filters: filters };
      if (!rankings.some(function (r) { return r.key === state.rankingId; })) {
        state.rankingId = rankings.length ? rankings[0].key : 'douban_top250';
      }
      var ids = sources.map(function (s) { return s.id; });
      if (ids.indexOf(state.homeSiteId) < 0) {
        var primary = sources.filter(function (s) { return s.id === config.primarySiteId; })[0]
          || sources.filter(function (s) { return s.primary; })[0] || sources[0];
        state.homeSiteId = primary ? primary.id : '';
      }
      if (state.searchSiteId !== 'all' && ids.indexOf(state.searchSiteId) < 0) state.searchSiteId = 'all';
      if (state.tab === 'category' && !categories.some(function (c) { return c.key === state.categoryKey; })) {
        state.tab = 'home'; state.categoryKey = ''; state.secondaryKey = ''; state.subCategories = [];
      }
      state.ready = true; state.unavailable = null; state.initialized = true;
      renderNav();
      pollDesktop();
      await loadCurrentView();
    } catch (error) {
      if (gen !== connectionGen || (error && error.code === 'disconnected')) return;
      if (error && error.code === 'unauthorized') { state.authenticated = false; showPassword(messages.unauthorized, false); return; }
      if (error && error.code === 'vod_disabled') {
        resetSources(); state.items = []; state.statuses = []; showUnavailable('disabled'); renderNav(); renderCatalog(); return;
      }
      state.ready = false; state.unavailable = { title: '暂时无法加载点播', text: apiMessage(error) };
      renderNav(); renderCatalog();
    }
  }
  function loadCurrentView() {
    if (!state.ready) return Promise.resolve();
    if (state.tab === 'library') return loadLibrary();
    return loadView({ reset: true });
  }

  function renderNav() {
    var topTabs = [{ key: 'home', name: '片库', icon: 'film' }, { key: 'rank', name: '排行榜', icon: 'trophy' }, { key: 'library', name: '我的', icon: 'heart' }];
    var activeTop = state.tab === 'rank' ? 'rank' : state.tab === 'library' ? 'library' : 'home';
    refs.primaryNav.innerHTML = topTabs.map(function (t) {
      var active = activeTop === t.key;
      return '<button type="button" class="primary-tab' + (active ? ' active' : '') + '" data-primary-key="' + t.key + '"' + (active ? ' aria-current="page"' : '') + '>' + icon(t.icon) + '<span>' + t.name + '</span></button>';
    }).join('');

    var showCategories = state.ready && (state.tab === 'home' || state.tab === 'category');
    refs.categoryBar.hidden = !showCategories;
    if (!showCategories) refs.categoryBar.innerHTML = '';
    else {
      var tabs = [{ key: '', name: '发现', home: true }];
      state.catalog.categories.forEach(function (c) { tabs.push({ key: c.key, name: c.name }); });
      refs.categoryBar.innerHTML = tabs.map(function (t) {
        var active = t.home ? state.tab === 'home' : state.tab === 'category' && state.categoryKey === t.key;
        return '<button type="button" class="category-tab' + (active ? ' active' : '') + '" data-category-key="' + esc(t.key) + '"' + (active ? ' aria-current="true"' : '') + '>' + esc(t.name) + '</button>';
      }).join('');
    }

    var sourceMode = state.ready && (state.tab === 'home' || state.tab === 'search');
    refs.sourceBar.hidden = !(sourceMode || (state.ready && state.tab === 'library'));
    if (state.ready && state.tab === 'library') {
      var historyCount = state.library.loaded ? state.library.history.length : '·';
      var favoriteCount = state.library.loaded ? state.library.favorites.length : '·';
      refs.sourceBar.innerHTML = '<span class="source-label">' + icon('clock') + '我的片库</span>' +
        '<button type="button" class="source-chip library-chip' + (state.libraryView === 'history' ? ' active' : '') + '" data-library-view="history">' + icon('clock') + '观看历史 <b>' + esc(historyCount) + '</b></button>' +
        '<button type="button" class="source-chip library-chip' + (state.libraryView === 'favorites' ? ' active' : '') + '" data-library-view="favorites">' + icon('heart') + '我的收藏 <b>' + esc(favoriteCount) + '</b></button>';
    } else if (!sourceMode) refs.sourceBar.innerHTML = '';
    else {
      var html = '<span class="source-label">' + icon('film') + (state.tab === 'search' ? '搜索片源' : '片源') + '</span>';
      if (state.tab === 'search') html += '<button type="button" class="source-chip' + (state.searchSiteId === 'all' ? ' active' : '') + '" data-source-all="true">全部片源</button>';
      state.catalog.sources.forEach(function (s) {
        var active = state.tab === 'home' ? state.homeSiteId === s.id : state.searchSiteId === s.id;
        html += '<button type="button" class="source-chip' + (active ? ' active' : '') + '" data-source-id="' + esc(s.id) + '" title="' + esc(s.name || '') + '">' + (s.primary ? '<i class="primary-dot"></i>' : '') + esc(s.name || '未命名片源') + '</button>';
      });
      refs.sourceBar.innerHTML = html;
    }
    renderSubcategoryBar();
    renderFilterBar();
  }
  function renderSubcategoryBar() {
    if (!state.ready) { refs.subCategoryBar.hidden = true; refs.subCategoryBar.innerHTML = ''; return; }
    if (state.tab === 'rank') {
      var rankings = state.catalog.rankings || [];
      if (!rankings.length) { refs.subCategoryBar.hidden = true; refs.subCategoryBar.innerHTML = ''; return; }
      refs.subCategoryBar.hidden = false;
      refs.subCategoryBar.innerHTML = '<span class="source-label">' + icon('trophy') + '榜单</span>' + rankings.map(function (r) {
        return '<button type="button" class="source-chip' + (state.rankingId === r.key ? ' active' : '') + '" data-ranking-key="' + esc(r.key) + '">' + esc(r.name) + '</button>';
      }).join('');
      return;
    }
    if (state.tab !== 'category' || !state.subCategories.length) { refs.subCategoryBar.hidden = true; refs.subCategoryBar.innerHTML = ''; return; }
    refs.subCategoryBar.hidden = false;
    var html = '<span class="source-label">' + icon('search') + '细分</span><button type="button" class="source-chip' + (state.secondaryKey === '' ? ' active' : '') + '" data-secondary-key="">全部</button>';
    state.subCategories.forEach(function (s) {
      html += '<button type="button" class="source-chip' + (state.secondaryKey === s.key ? ' active' : '') + '" data-secondary-key="' + esc(s.key) + '">' + esc(s.name) + '</button>';
    });
    refs.subCategoryBar.innerHTML = html;
  }
  function renderFilterBar() {
    var filters = state.catalog.filters || {};
    var visible = state.ready && (state.tab === 'home' || state.tab === 'search' || state.tab === 'category');
    var groups = [
      { key: 'year', label: '时间', options: filters.years || [] },
      { key: 'region', label: '地区', options: filters.regions || [] },
      { key: 'genre', label: '类型', options: filters.genres || [] }
    ];
    if (!visible || !groups.some(function (g) { return g.options.length > 0; })) {
      refs.filterBar.hidden = true; refs.filterBar.innerHTML = ''; return;
    }
    refs.filterBar.hidden = false;
    refs.filterBar.innerHTML = groups.map(function (g) {
      if (!g.options.length) return '';
      var chips = g.options.map(function (o) {
        var active = (state.filters[g.key] || '') === o.key;
        return '<button type="button" class="source-chip' + (active ? ' active' : '') + '" data-filter-group="' + g.key + '" data-filter-key="' + esc(o.key) + '">' + esc(o.name) + '</button>';
      }).join('');
      return '<span class="filter-group"><span class="source-label">' + esc(g.label) + '</span>' + chips + '</span>';
    }).join('');
  }
  function activeRanking() {
    var rankings = state.catalog.rankings || [];
    return rankings.filter(function (r) { return r.key === state.rankingId; })[0] || rankings[0] || null;
  }
  function activeCategoryName() {
    var found = state.catalog.categories.filter(function (c) { return c.key === state.categoryKey; })[0];
    return found ? found.name : '';
  }
  function filterPayload(request) {
    if (state.filters.year) request.year = state.filters.year;
    if (state.filters.region) request.region = state.filters.region;
    if (state.filters.genre) request.genre = state.filters.genre;
    return request;
  }
  function buildViewRequest(page) {
    if (state.tab === 'search') {
      var request = filterPayload({ q: state.q, page: page });
      if (state.searchSiteId !== 'all') request.siteIds = [state.searchSiteId];
      return { action: 'vodSearch', payload: request };
    }
    if (state.tab === 'rank') return { action: 'vodRank', payload: { page: page, rankingId: state.rankingId } };
    if (state.tab === 'category') {
      var category = filterPayload({ key: state.categoryKey, page: page });
      if (state.secondaryKey) category.secondaryKey = state.secondaryKey;
      return { action: 'vodCategory', payload: category };
    }
    return { action: 'vodHome', payload: filterPayload({ siteId: state.homeSiteId, page: page }) };
  }
  async function loadView(options) {
    options = options || {};
    var page = Math.max(1, asInt(options.page, 1));
    var reset = options.reset === true || options.page == null;
    var seq = ++state.querySeq;
    if (!state.ready || state.tab === 'library') return;
    state.loading = true; state.loadError = null;
    if (reset) { state.items = []; state.statuses = []; state.page = 0; state.hasMore = false; state.fromCache = false; if (state.tab !== 'category') state.subCategories = []; }
    renderCatalog();
    var request = buildViewRequest(page);
    try {
      var data = await vod(request.action, request.payload, 60000);
      if (seq !== state.querySeq) return;
      var incoming = Array.isArray(data.items) ? data.items : [];
      var seen = Object.create(null);
      state.items = incoming.filter(function (item) {
        if (!item || seen[item.id]) return false;
        seen[item.id] = true;
        return true;
      });
      state.statuses = Array.isArray(data.statuses) ? data.statuses : [];
      state.hasMore = !!data.hasMore;
      state.page = asInt(data.page, page);
      state.pageSize = asInt(data.pageSize, 20);
      state.fromCache = !!data.fromCache;
      if (state.tab === 'category') state.subCategories = Array.isArray(data.subCategories) ? data.subCategories : [];
      state.loading = false; state.loadError = null;
      if (state.tab === 'category') { renderSubcategoryBar(); renderFilterBar(); }
      if (page > 1) scrollResultsToTop();
    } catch (error) {
      if (seq !== state.querySeq) return;
      state.loading = false;
      if (error && error.code === 'disconnected') { state.loadError = null; renderCatalog(); return; }
      if (error && error.code === 'vod_disabled') {
        resetSources(); state.items = []; state.statuses = []; state.hasMore = false;
        showUnavailable('disabled'); renderNav(); renderSubcategoryBar(); renderCatalog(); return;
      }
      state.loadError = apiMessage(error);
      if (state.items.length) toast(state.loadError, 'error');
    }
    renderCatalog();
  }
  function scrollResultsToTop() {
    try {
      if (refs.resultTitle && refs.resultTitle.scrollIntoView) refs.resultTitle.scrollIntoView({ behavior: 'smooth', block: 'start' });
    } catch (e) { }
  }
  function renderPager() {
    if (!refs.pager) return;
    var show = state.ready && !state.unavailable && state.tab !== 'library' && (state.page > 0 || state.hasMore);
    refs.pager.hidden = !show;
    if (!show) return;
    refs.pagerPrev.disabled = state.loading || state.page <= 1;
    refs.pagerNext.disabled = state.loading || !state.hasMore;
    refs.pagerInfo.textContent = '第 ' + state.page + ' 页 · 每页 ' + state.pageSize + ' 部';
    if (document.activeElement !== refs.pagerJumpInput) refs.pagerJumpInput.value = '';
  }
  async function loadLibrary() {
    if (!state.ready) return;
    var seq = ++state.querySeq;
    var previous = state.loading;
    state.loading = true; state.loadError = null; renderNav(); renderCatalog();
    try {
      var data = await vod('vodLibrary', {}, 15000);
      if (seq !== state.querySeq) return;
      state.library = {
        history: Array.isArray(data.history) ? data.history : [],
        favorites: Array.isArray(data.favorites) ? data.favorites : [], loaded: true
      };
      state.libraryDirty = false; state.loading = false; state.loadError = null;
    } catch (error) {
      if (seq !== state.querySeq) return;
      state.loading = false;
      if (error && error.code === 'vod_disabled') {
        resetSources(); state.items = []; showUnavailable('disabled'); renderNav(); renderCatalog(); return;
      }
      if (error && error.code !== 'disconnected') {
        state.loadError = apiMessage(error);
        if (state.library.loaded) toast(state.loadError, 'error');
      }
    }
    renderNav(); renderCatalog();
    if (previous) { /* A superseded request has already returned above. */ }
  }

  function renderCatalogLoading() {
    refs.featured.innerHTML = ''; refs.grid.innerHTML = skeletonHtmlRefs(6); refs.emptyState.hidden = true; if (refs.pager) refs.pager.hidden = true;
  }
  function renderLibrary() {
    var isHistory = state.libraryView === 'history';
    var items = isHistory ? state.library.history : state.library.favorites;
    refs.resultEyebrow.textContent = isHistory ? '我的片库 · 最近观看' : '我的片库 · 心动收藏';
    refs.resultTitle.textContent = isHistory ? '观看历史' : '我的收藏';
    refs.resultActions.textContent = state.library.loaded ? items.length + ' 部影片' : '';
    refs.statusLine.hidden = true; refs.featured.innerHTML = '';
    if (state.loading && !state.library.loaded) { refs.grid.innerHTML = skeletonHtmlRefs(6); refs.emptyState.hidden = true; if (refs.pager) refs.pager.hidden = true; return; }
    if (state.loadError && !items.length) {
      refs.grid.innerHTML = ''; refs.emptyState.hidden = false; if (refs.pager) refs.pager.hidden = true;
      refs.emptyState.innerHTML = emptyHtml('暂时无法读取我的片库', state.loadError, '<button type="button" class="button ghost" data-action="retry">重新加载</button>');
      return;
    }
    refs.grid.className = 'poster-grid library-grid';
    refs.grid.innerHTML = items.map(function (item) { return isHistory ? historyCardHtml(item) : favoriteCardHtml(item); }).join('');
    hydratePosters(refs.grid);
    refs.emptyState.hidden = items.length > 0;
    if (refs.pager) refs.pager.hidden = true;
    if (!items.length) {
      if (isHistory) refs.emptyState.innerHTML = emptyHtml('还没有观看记录', '在 SrcBox 或浏览器里点播过的节目，会留下上次看到的位置，方便接着看。', '<button type="button" class="button ghost" data-action="home">去片库发现好片</button>');
      else refs.emptyState.innerHTML = emptyHtml('还没有收藏的影片', '在影片详情里点亮爱心，喜欢的片子就会收在这里，随时回来找。', '<button type="button" class="button ghost" data-action="home">去片库发现好片</button>');
    }
  }

  // -------------------------------------------------------------------------
  // Library rendering: cards, poster hydration, empty and loading states
  // -------------------------------------------------------------------------
  function skeletonHtml(count) {
    var html = '';
    for (var i = 0; i < count; i++) html += '<div class="poster-card skeleton" aria-hidden="true"><span class="poster-wrap"></span><span class="sk-line"></span><span class="sk-line short"></span></div>';
    return html;
  }
  function skeletonHtmlRefs(count) { return skeletonHtml(count); }
  function hydratePosters(root) {
    root.querySelectorAll('img[data-poster]').forEach(function (img) {
      if (img.dataset.posterBound === '1') return;
      img.dataset.posterBound = '1';
      var wrap = img.closest('.poster-wrap');
      var base = img.getAttribute('data-poster-src') || img.getAttribute('src') || '';
      var retries = 0;
      var disposed = false;
      function loaded() {
        if (disposed) return;
        img.classList.remove('is-loading');
        img.classList.add('is-loaded');
        if (wrap) { wrap.classList.remove('is-failed', 'is-loading'); wrap.classList.add('is-loaded'); }
        clearPosterFailed(base);
      }
      function failed() {
        if (disposed) return;
        img.classList.remove('is-loading');
        img.classList.remove('is-loaded');
        if (wrap) { wrap.classList.remove('is-loading'); wrap.classList.remove('is-loaded'); wrap.classList.add('is-failed'); }
        if (retries < POSTER_RETRY_LIMIT && img.isConnected) {
          retries++;
          setTimeout(function () {
            if (disposed || !img.isConnected) return;
            img.classList.remove('is-loaded');
            img.classList.add('is-loading');
            if (wrap) { wrap.classList.remove('is-failed', 'is-loaded'); wrap.classList.add('is-loading'); }
            var sep = base.indexOf('?') < 0 ? '?' : '&';
            img.src = base + sep + 'r=' + retries + '&t=' + Date.now();
          }, retryDelay(retries));
          return;
        }
        markPosterFailed(base);
      }
      img.addEventListener('load', loaded);
      img.addEventListener('error', failed);
      img._posterDispose = function () { disposed = true; };
      if (wrap && !wrap.classList.contains('is-loaded') && !wrap.classList.contains('is-failed')) wrap.classList.add('is-loading');
      if (img.complete) { if (img.naturalWidth > 0) loaded(); else if (base) failed(); }
    });
  }
  function posterImage(url, eager) {
    url = safePoster(url); if (!url) return '';
    if (posterRecentlyFailed(url)) return '';
    return '<img data-poster data-poster-src="' + esc(url) + '" src="' + esc(url) + '" alt="" draggable="false" ' + (eager ? 'fetchpriority="high"' : 'loading="lazy"') + ' decoding="async">';
  }
  function cardHtml(item) {
    var sub = [item.year, item.typeName, item.area].filter(function (v) { return clean(v); }).join(' · ');
    var count = asInt(item.sourceCount, 0);
    return '<button type="button" class="poster-card" data-item-id="' + esc(item.id) + '" aria-label="查看 ' + esc(item.title || '未命名影片') + '">' +
      '<span class="poster-wrap">' + posterImage(item.poster, false) + '<span class="poster-fallback">' + esc(item.title || '暂无封面') + '</span>' +
      (clean(item.remarks) ? '<span class="poster-badge">' + esc(item.remarks) + '</span>' : '') +
      (count > 1 ? '<span class="poster-badge count">' + count + ' 个片源</span>' : '') +
      '</span><span class="card-title">' + esc(item.title || '未命名影片') + '</span>' + (sub ? '<span class="card-sub">' + esc(sub) + '</span>' : '') + '</button>';
  }
  function favoriteCardHtml(item) {
    return '<article class="library-entry">' + cardHtml(item) + '<span class="library-ribbon">' + icon('heartfill') + '已收藏</span></article>';
  }
  function historyCardHtml(item) {
    var position = Number(item.seconds);
    var watched = Number.isFinite(position) && position > 0 ? '上次看到 ' + formatTime(position) : '刚刚看过';
    var sub = [clean(item.siteName), watched].filter(Boolean).join(' · ');
    return '<article class="library-entry"><button type="button" class="poster-card history-card" data-item-id="' + esc(item.id) + '" aria-label="继续观看 ' + esc(item.title || '未命名影片') + '">' +
      '<span class="poster-wrap">' + posterImage(item.poster, false) + '<span class="poster-fallback">' + esc(item.title || '暂无封面') + '</span>' +
      (clean(item.remarks) ? '<span class="poster-badge">' + esc(item.remarks) + '</span>' : '') + '<span class="poster-play">' + icon('play') + '</span></span>' +
      '<span class="card-title">' + esc(item.title || '未命名影片') + '</span><span class="card-sub">' + esc(sub || '继续观看') + '</span></button>' +
      '<button type="button" class="history-remove" data-remove-history="' + esc(item.title || '') + '" aria-label="从观看历史移除 ' + esc(item.title || '') + '" title="移除这条观看记录">' + icon('trash') + '</button></article>';
  }
  function rankCardHtml(item, index) {
    var number = asInt(item.rank, index + 1);
    var rating = Number(item.rating);
    var genres = Array.isArray(item.genres) ? item.genres.filter(Boolean).slice(0, 3).join(' / ') : '';
    var sub = [item.year, item.area, genres || item.typeName].filter(function (v) { return clean(v); }).join(' · ');
    return '<button type="button" class="rank-card" data-rank-title="' + esc(clean(item.title)) + '" aria-label="搜索榜单第 ' + esc(number) + ' 名 ' + esc(item.title || '未命名影片') + '">' +
      '<span class="rank-number" aria-hidden="true">' + esc(String(number).padStart(2, '0')) + '</span>' +
      '<span class="rank-poster poster-wrap">' + posterImage(item.poster, false) + '<span class="poster-fallback">' + esc(item.title || '暂无封面') + '</span>' +
      '<span class="poster-badge">' + esc(clean(item.remarks) || ('No.' + number)) + '</span></span>' +
      '<span class="rank-body"><span class="rank-title">' + esc(item.title || '未命名影片') + '</span>' +
      (Number.isFinite(rating) && rating > 0 ? '<span class="rank-rating"><strong>' + rating.toFixed(1) + '</strong><small>豆瓣评分</small></span>' : '') +
      (sub ? '<span class="rank-sub">' + esc(sub) + '</span>' : '') + '<span class="rank-more">搜索片源 ' + icon('chevron') + '</span></span></button>';
  }
  function featuredHtml(item) {
    var meta = [];
    if (clean(item.year)) meta.push('<span>' + esc(item.year) + '</span>');
    if (clean(item.typeName)) meta.push('<span>' + esc(item.typeName) + '</span>');
    if (clean(item.area)) meta.push('<span>' + esc(item.area) + '</span>');
    if (clean(item.remarks)) meta.push('<span>' + esc(item.remarks) + '</span>');
    var names = Array.isArray(item.sourceNames) ? item.sourceNames.filter(function (n) { return clean(n); }) : [];
    if (names.length) meta.push('<span>' + esc(names.slice(0, 3).join('、')) + '</span>');
    var url = safePoster(item.poster), count = asInt(item.sourceCount, 1);
    return '<div class="featured">' +
      '<div class="featured-poster poster-wrap">' + posterImage(item.poster, true) + '<span class="poster-fallback">' + esc(item.title || '暂无封面') + '</span></div>' +
      '<div class="featured-info"><p class="featured-kicker"><i></i>本期精选</p><h2>' + esc(item.title || '未命名影片') + '</h2>' +
      (meta.length ? '<div class="featured-meta">' + meta.join('') + '</div>' : '') +
      '<div class="featured-actions"><button type="button" class="button primary" data-item-id="' + esc(item.id) + '">' + icon('play') + '查看详情与播放</button>' +
      '<button type="button" class="button ghost" data-item-id="' + esc(item.id) + '">' + icon('film') + (count > 1 ? '比较 ' + count + ' 个片源' : '查看影片信息') + '</button></div>' +
      '<p class="featured-note">多片源聚合 · 选一条顺畅的线路开始</p></div>' +
      (url ? '<div class="featured-glow" style="background-image:url(&quot;' + esc(url) + '&quot;)"></div>' : '') + '</div>';
  }
  function statusHtml() {
    var html = state.statuses.map(function (s) {
      var ok = !!s.ok;
      var text = ok ? (clean(s.siteName) || '片源') + ' · ' + asInt(s.count, 0) + ' 条' : (clean(s.siteName) || '片源') + ' · ' + (clean(s.message) || '暂时不可用');
      return '<span class="status-item' + (ok ? '' : ' failed') + '"' + (clean(s.message) ? ' title="' + esc(s.message) + '"' : '') + '><i></i>' + esc(text) + '</span>';
    });
    if (state.fromCache && state.tab === 'search') html.push('<span class="status-item cache"><i></i>来自搜索缓存</span>');
    return html.join('');
  }
  function emptyHtml(title, text, action) {
    return '<span class="empty-icon">' + icon('film') + '</span><h2>' + esc(title) + '</h2><p>' + esc(text) + '</p>' + (action || '');
  }
  function renderCatalog() {
    if (state.tab === 'library' && state.ready && !state.unavailable) { renderLibrary(); return; }
    refs.grid.className = state.tab === 'rank' ? 'rank-grid' : 'poster-grid';
    var isHome = state.tab === 'home', isSearch = state.tab === 'search', isCategory = state.tab === 'category', isRank = state.tab === 'rank';
    var ranking = isRank ? activeRanking() : null;
    refs.resultEyebrow.textContent = state.unavailable ? '点播' : isSearch ? '搜索' : isCategory ? '分类' : isRank ? '榜单 · 豆瓣' : '片库 · 随心发现';
    if (state.unavailable) {
      refs.resultTitle.textContent = state.unavailable.title; refs.resultActions.textContent = '';
      refs.statusLine.hidden = true; refs.featured.innerHTML = ''; refs.grid.innerHTML = ''; if (refs.pager) refs.pager.hidden = true; refs.emptyState.hidden = false;
      refs.emptyState.innerHTML = emptyHtml(state.unavailable.title, state.unavailable.text, '<button type="button" class="button ghost" data-action="reload">重新检查</button>'); return;
    }
    if (!state.ready) {
      refs.resultEyebrow.textContent = '连接 SrcBox'; refs.resultTitle.textContent = '正在连接 SrcBox…'; refs.resultActions.textContent = ''; refs.statusLine.hidden = true;
      refs.featured.innerHTML = ''; refs.grid.innerHTML = skeletonHtmlRefs(8); refs.emptyState.hidden = true; if (refs.pager) refs.pager.hidden = true; return;
    }
    var title;
    if (isSearch) title = '「' + state.q + '」的搜索结果';
    else if (isCategory) { var sub = state.subCategories.filter(function (s) { return s.key === state.secondaryKey; })[0]; title = (activeCategoryName() || '分类') + (state.secondaryKey && sub ? ' · ' + sub.name : ''); }
    else if (isRank) title = ranking ? ranking.name : '排行榜';
    else title = '发现好片';
    refs.resultTitle.textContent = title;
    var initialLoading = state.loading && state.items.length === 0;
    refs.resultActions.textContent = initialLoading ? '' : state.items.length ? '第 ' + Math.max(1, state.page) + ' 页 · 本页 ' + state.items.length + ' 部' : '';
    refs.statusLine.innerHTML = initialLoading || isRank ? '' : statusHtml();
    refs.statusLine.hidden = initialLoading || isRank || !refs.statusLine.innerHTML;
    if (initialLoading) { refs.featured.innerHTML = ''; refs.grid.innerHTML = skeletonHtmlRefs(isRank ? 6 : 8); refs.emptyState.hidden = true; if (refs.pager) refs.pager.hidden = true; return; }
    if (state.loadError && state.items.length === 0) {
      refs.featured.innerHTML = ''; refs.grid.innerHTML = ''; if (refs.pager) refs.pager.hidden = true; refs.emptyState.hidden = false;
      refs.emptyState.innerHTML = emptyHtml(isRank ? '榜单暂时没有加载出来' : '内容加载失败', state.loadError, '<button type="button" class="button ghost" data-action="retry">重新加载</button>'); return;
    }
    if (isRank) {
      refs.featured.innerHTML = '';
      refs.grid.innerHTML = state.items.map(function (item, index) { return rankCardHtml(item, index); }).join('');
      hydratePosters(refs.grid);
      refs.emptyState.hidden = state.items.length > 0;
      if (!state.items.length) refs.emptyState.innerHTML = state.page > 1
        ? emptyHtml('这一页没有更多内容', '已经到达榜单最后一页，可以返回上一页继续浏览。', '<button type="button" class="button ghost" data-action="prev-page">返回上一页</button>')
        : emptyHtml('榜单暂时没有内容', '可以稍后再来看看，或者先回片库发现好片。', '<button type="button" class="button ghost" data-action="home">返回片库</button>');
    } else {
      var featuredItem = isHome && state.page <= 1 && state.items.length > 0 ? state.items[0] : null;
      refs.featured.innerHTML = featuredItem ? featuredHtml(featuredItem) : '';
      var cards = featuredItem ? state.items.slice(1) : state.items;
      refs.grid.innerHTML = cards.map(cardHtml).join('');
      hydratePosters(refs.featured); hydratePosters(refs.grid);
      if (!state.items.length) {
        refs.emptyState.hidden = false;
        if (state.page > 1) refs.emptyState.innerHTML = emptyHtml('这一页没有更多内容', '已经到达最后一页，可以返回上一页继续浏览。', '<button type="button" class="button ghost" data-action="prev-page">返回上一页</button>');
        else if (isSearch) refs.emptyState.innerHTML = emptyHtml('没有找到「' + state.q + '」', state.searchSiteId === 'all' ? '换个片名、演员或导演试试，也可以调整关键词后重新搜索。' : '这个片源里没有找到匹配内容，可以切换其他片源或选择「全部片源」。', '<button type="button" class="button ghost" data-action="home">返回发现</button>');
        else if (isCategory) refs.emptyState.innerHTML = emptyHtml('这个分类暂时没有内容', '可以换一个分类或细分类型，或者等片源更新后再来看看。', '<button type="button" class="button ghost" data-action="retry">重新加载</button>');
        else refs.emptyState.innerHTML = emptyHtml('这个片源暂时没有内容', '可以换一个片源，或者稍后再来看看。', '<button type="button" class="button ghost" data-action="retry">重新加载</button>');
      } else refs.emptyState.hidden = true;
    }
    renderPager();
  }
  async function handleSearch(event) {
    if (event) event.preventDefault();
    var q = clean(refs.searchInput.value).replace(/\s+/g, ' ');
    if (!q) { refs.searchInput.focus(); toast('请输入要搜索的片名、演员或导演'); return; }
    if (q.length > 80) q = q.slice(0, 80);
    refs.searchInput.value = q; refs.searchInput.blur();
    state.q = q; state.tab = 'search'; renderNav(); await loadView({ reset: true });
  }
  function searchRankedTitle(title) {
    var q = clean(title).replace(/\s+/g, ' ');
    if (!q) return;
    // Rankings are discovery metadata only. Search every enabled source and let the user pick.
    state.searchSiteId = 'all'; refs.searchInput.value = q;
    window.scrollTo({ top: 0, behavior: 'smooth' });
    handleSearch();
  }
  function returnHome() {
    state.tab = 'home'; state.q = ''; state.secondaryKey = ''; state.subCategories = []; refs.searchInput.value = '';
    renderNav(); loadView({ reset: true });
  }
  function goPrimary(key) {
    if (!state.ready && key !== 'home') return;
    if (key === 'home') {
      if (state.tab === 'home') return;
      state.tab = 'home'; state.q = ''; state.secondaryKey = ''; state.subCategories = []; refs.searchInput.value = '';
      renderNav(); loadView({ reset: true });
    } else if (key === 'rank') {
      if (state.tab === 'rank') return;
      state.tab = 'rank'; state.q = ''; refs.searchInput.value = ''; renderNav(); loadView({ reset: true });
    } else if (key === 'library') {
      if (state.tab === 'library') return;
      state.tab = 'library'; state.q = ''; refs.searchInput.value = ''; renderNav(); loadLibrary();
    }
  }
  async function removeHistoryItem(title, button) {
    if (!title || (button && button.disabled)) return;
    if (button) button.disabled = true;
    try {
      await vod('vodRemoveHistory', { title: title }, 12000);
      state.library.history = state.library.history.filter(function (entry) { return entry.title !== title; });
      toast('已从观看历史移除'); renderNav(); renderCatalog();
    } catch (error) { if (button) button.disabled = false; toast(apiMessage(error), 'error'); }
  }

  // -------------------------------------------------------------------------
  // Detail sheet: source, line, episode and favorite selection
  // -------------------------------------------------------------------------
  function closeDetail() {
    state.detailSeq++; state.detail = null; state.detailBusy = false; state.playBusy = null; state.favoriteBusy = false;
    state.sourceTests = {}; state.testingAll = false;
    state.detailOrigin = 'library'; state.detailPlaying = null;
    refs.detailOverlay.hidden = true; refs.detailPoster.onload = null; refs.detailPoster.onerror = null; setDetailPosterRetryVisible(false); syncBodyLock();
    if (state.libraryDirty && state.tab === 'library' && state.ready) { state.libraryDirty = false; loadLibrary(); }
  }
  async function openDetail(id, options) {
    options = options || {};
    var fromDock = options.origin === 'dock';
    var snapshot = fromDock ? options.snapshot : null;
    var seq = ++state.detailSeq;
    state.detail = null; state.detailBusy = false; state.playBusy = null; state.favoriteBusy = false;
    state.sourceTests = {}; state.testingAll = false;
    state.detailOrigin = fromDock ? 'dock' : 'library';
    state.detailPlaying = fromDock && snapshot ? { lineIndex: asInt(snapshot.lineIndex, 0), episodeIndex: Math.max(0, asInt(snapshot.episodeIndex, 1) - 1) } : null;
    state.selectedLine = 0; state.selectedEpisode = 0;
    refs.detailOverlay.hidden = false; refs.detailLoading.hidden = false; refs.detailContent.hidden = true; refs.detailFooter.hidden = true;
    refs.detailEyebrow.textContent = fromDock ? '正在 SrcBox 播放' : '影片详情'; syncBodyLock();
    try {
      var detail = await vod('vodOpen', { id: id }, 60000);
      if (seq !== state.detailSeq) return;
      state.detail = detail;
      state.selectedLine = asInt(detail.lineIndex, 0); state.selectedEpisode = asInt(detail.episodeIndex, 0);
      if (fromDock && state.detailPlaying) {
        var lines = Array.isArray(detail.lines) ? detail.lines : [];
        state.selectedLine = clamp(state.detailPlaying.lineIndex, 0, Math.max(0, lines.length - 1));
        var eps = lines.length && lines[state.selectedLine] && Array.isArray(lines[state.selectedLine].episodes) ? lines[state.selectedLine].episodes : [];
        state.selectedEpisode = clamp(state.detailPlaying.episodeIndex, 0, Math.max(0, eps.length - 1));
      }
      refs.detailLoading.hidden = true; refs.detailContent.hidden = false; refs.detailFooter.hidden = false;
      renderDetail(); refs.detailContent.scrollTop = 0;
    } catch (error) {
      if (seq !== state.detailSeq) return;
      closeDetail(); toast(apiMessage(error), 'error');
      if (error && (error.code === 'item_expired' || error.code === 'session_expired' || error.code === 'content_blocked')) { if (state.tab === 'library') loadLibrary(); else loadView({ reset: true }); }
    }
  }
  async function openNowDetail() {
    if (!state.desktop || !state.desktop.active || state.dockActionBusy) return;
    state.dockActionBusy = true; syncDockControls();
    try {
      var live = await vod('vodState', {}, 10000);
      var snapshot = live && live.desktop;
      applyDesktopSnapshot(snapshot);
      var nowId = live && typeof live.nowId === 'string' ? live.nowId : '';
      state.nowId = nowId;
      if (!nowId || !snapshot || !snapshot.active) { toast('SrcBox 当前没有正在播放的节目'); return; }
      state.dockActionBusy = false;
      await openDetail(nowId, { origin: 'dock', snapshot: snapshot });
    } catch (error) {
      if (error && error.code === 'internal_error') toast('暂时无法读取正在播放的节目详情，请稍后重试。', 'error');
      else toast(apiMessage(error), 'error');
    } finally { state.dockActionBusy = false; syncDockControls(); }
  }
  function updateFavoriteButton() {
    var d = state.detail; if (!d) return;
    var active = !!d.favorite;
    setIcon(refs.detailFavorite, active ? 'heartfill' : 'heart');
    refs.detailFavorite.classList.toggle('active', active);
    refs.detailFavorite.setAttribute('aria-pressed', active ? 'true' : 'false');
    refs.detailFavorite.setAttribute('aria-label', active ? '取消收藏 ' + (d.title || '') : '收藏 ' + (d.title || ''));
    refs.detailFavorite.querySelector('span').textContent = active ? '已收藏' : '收藏';
    refs.detailFavorite.title = active ? '从我的收藏移除' : '加入我的收藏';
  }
  function setDetailInteractionBusy() {
    var busy = !!state.detailBusy || !!state.playBusy;
    refs.detailSources.querySelectorAll('button').forEach(function (b) {
      if (b.hasAttribute('data-test-source')) {
        var t = state.sourceTests[b.getAttribute('data-test-source')];
        b.disabled = busy || (t && t.state === 'testing');
      } else {
        b.disabled = busy;
      }
    });
    if (refs.detailTestAll) refs.detailTestAll.disabled = busy || state.testingAll;
    refs.detailLines.querySelectorAll('button').forEach(function (b) { b.disabled = busy; });
    refs.detailEpisodes.querySelectorAll('button').forEach(function (b) { b.disabled = busy; });
    refs.playDesktop.disabled = busy; refs.playBrowser.disabled = busy;
    refs.detailFavorite.disabled = busy || state.favoriteBusy;
    refs.playDesktop.querySelector('span').textContent = state.playBusy === 'desktop' ? '正在发送到 SrcBox…' : '在 SrcBox 播放';
    refs.playBrowser.querySelector('span').textContent = state.playBusy === 'browser' ? '正在解析播放地址…' : '在浏览器打开';
  }
  function setDetailPosterRetryVisible(visible) {
    if (!refs.detailPosterRetry) return;
    refs.detailPosterRetry.hidden = !visible;
  }
  var sourceSliderDragged = false;
  function bindSourceSlider() {
    var el = refs.detailSources; if (!el || el.dataset.sliderBound === '1') return;
    el.dataset.sliderBound = '1';
    var drag = null, inertiaFrame = 0;
    function stopInertia() { if (inertiaFrame) { cancelAnimationFrame(inertiaFrame); inertiaFrame = 0; } }
    function maxScroll() { return Math.max(0, el.scrollWidth - el.clientWidth); }
    function onDown(event) {
      if (event.pointerType === 'mouse' && event.button !== 0) return;
      if (maxScroll() <= 1) return;
      stopInertia();
      drag = { id: event.pointerId, startX: event.clientX, startY: event.clientY, startLeft: el.scrollLeft, lastX: event.clientX, lastT: performance.now(), velocity: 0, moved: false };
    }
    function onMove(event) {
      if (!drag || event.pointerId !== drag.id) return;
      var dx = event.clientX - drag.startX, dy = event.clientY - drag.startY;
      if (!drag.moved) {
        if (Math.abs(dx) < 6 && Math.abs(dy) < 6) return;
        if (Math.abs(dy) > Math.abs(dx)) { drag = null; return; }
        drag.moved = true;
        el.classList.add('is-dragging');
        try { el.setPointerCapture(drag.id); } catch (e) { }
      }
      if (event.cancelable) event.preventDefault();
      el.scrollLeft = Math.max(0, Math.min(maxScroll(), drag.startLeft - dx));
      var now = performance.now(), dt = Math.max(1, now - drag.lastT);
      drag.velocity = (event.clientX - drag.lastX) / dt;
      drag.lastX = event.clientX; drag.lastT = now;
    }
    function onUp(event) {
      if (!drag || (event && event.pointerId !== undefined && event.pointerId !== drag.id)) return;
      var moved = drag.moved, velocity = drag.velocity, id = drag.id;
      drag = null;
      el.classList.remove('is-dragging');
      try { el.releasePointerCapture(id); } catch (e) { }
      if (!moved) return;
      sourceSliderDragged = true;
      setTimeout(function () { sourceSliderDragged = false; }, 0);
      var max = maxScroll();
      if (Math.abs(velocity) > 0.2 && max > 0) {
        var pos = el.scrollLeft, speed = velocity * 16;
        function step() {
          if (drag) { inertiaFrame = 0; return; }
          pos = Math.max(0, Math.min(max, pos - speed));
          el.scrollLeft = pos;
          speed *= 0.92;
          if (Math.abs(speed) > 0.4 && pos > 0 && pos < max) inertiaFrame = requestAnimationFrame(step);
          else inertiaFrame = 0;
        }
        inertiaFrame = requestAnimationFrame(step);
      }
    }
    el.addEventListener('pointerdown', onDown);
    el.addEventListener('pointermove', onMove);
    el.addEventListener('pointerup', onUp);
    el.addEventListener('pointercancel', onUp);
    el.addEventListener('lostpointercapture', onUp);
    el.addEventListener('dragstart', function (event) { event.preventDefault(); });
    el.addEventListener('wheel', function (event) {
      var max = maxScroll(); if (max <= 0) return;
      if (Math.abs(event.deltaY) <= Math.abs(event.deltaX)) return;
      if ((event.deltaY < 0 && el.scrollLeft <= 0) || (event.deltaY > 0 && el.scrollLeft >= max)) return;
      event.preventDefault();
      el.scrollLeft = Math.max(0, Math.min(max, el.scrollLeft + event.deltaY));
    }, { passive: false });
  }
  function formatLatencyMs(ms) { return ms > 0 ? Math.round(ms) + ' ms' : '—'; }
  function formatSpeedBps(bps) {
    if (!(bps > 0)) return '—';
    return bps >= 1024 * 1024 ? (bps / (1024 * 1024)).toFixed(1) + ' MB/s' : Math.max(1, Math.round(bps / 1024)) + ' KB/s';
  }
  function testErrorText(error) {
    var text = clean(error);
    if (!text) return '测试失败';
    var lower = text.toLowerCase();
    if (lower === 'timeout') return '超时';
    if (lower === 'unavailable') return '来源不可用';
    if (lower.indexOf('http ') === 0) return 'HTTP ' + text.slice(5);
    return text;
  }
  function latencyQuality(ms) { return ms <= 0 ? 'unknown' : ms <= 300 ? 'good' : ms <= 800 ? 'fair' : 'slow'; }
  function speedQuality(bps) { return bps <= 0 ? 'unknown' : bps >= 512 * 1024 ? 'good' : bps >= 128 * 1024 ? 'fair' : 'slow'; }
  function sourceTestHtml(siteId) {
    var t = state.sourceTests[siteId];
    if (!t) return '<span class="test-chip is-idle">未测试</span>';
    if (t.state === 'testing') return '<span class="test-chip is-testing"><span class="mini-spinner"></span>测试中…</span>';
    if (t.state === 'failed') return '<span class="test-chip is-bad">' + esc(t.error ? '测试失败：' + testErrorText(t.error) : '测试失败') + '</span>';
    return '<span class="test-chip q-' + latencyQuality(t.latencyMs) + '"><b>延迟</b> ' + esc(formatLatencyMs(t.latencyMs)) + '</span>' +
      '<span class="test-chip q-' + speedQuality(t.bytesPerSecond) + '"><b>速度</b> ' + esc(formatSpeedBps(t.bytesPerSecond)) + '</span>';
  }
  function renderDetailSources() {
    var d = state.detail; if (!d) return;
    var sources = Array.isArray(d.sources) ? d.sources : [];
    refs.detailSources.innerHTML = sources.map(function (s) {
      var active = s.siteId === d.selectedSourceId;
      var t = state.sourceTests[s.siteId];
      var testing = t && t.state === 'testing';
      return '<div class="source-card' + (active ? ' active' : '') + '">' +
        '<button type="button" class="source-pick" data-detail-source="' + esc(s.siteId) + '" title="' + esc(s.name || '') + '"' + (active ? ' aria-current="true"' : '') + '>' +
          '<span class="source-radio" aria-hidden="true"></span>' +
          '<span class="source-name">' + esc(s.name || '未命名片源') + '</span>' +
          (s.primary ? '<span class="source-badge">主源</span>' : '') +
        '</button>' +
        '<div class="source-test-row">' +
          '<div class="source-test-result">' + sourceTestHtml(s.siteId) + '</div>' +
          '<button type="button" class="source-test-btn" data-test-source="' + esc(s.siteId) + '"' + (testing ? ' disabled' : '') + '>' + (testing ? '测试中…' : (t ? '重测' : '测速')) + '</button>' +
        '</div>' +
      '</div>';
    }).join('');
    if (refs.detailTestAll) {
      refs.detailTestAll.disabled = state.testingAll || !!state.detailBusy || !!state.playBusy;
      refs.detailTestAll.textContent = state.testingAll ? '测速中…' : '全部测速';
    }
  }
  function renderDetail() {
    var d = state.detail; if (!d) return;
    refs.detailEyebrow.textContent = state.detailOrigin === 'dock' ? '正在 SrcBox 播放' : '影片详情';
    refs.detailTitle.textContent = d.title || '未命名影片'; refs.detailFallback.textContent = d.title || '暂无封面';
    var img = refs.detailPoster, wrap = img.closest('.poster-wrap');
    img.onload = null; img.onerror = null;
    wrap.classList.remove('is-failed', 'is-loaded', 'is-loading'); img.classList.remove('is-loaded', 'is-loading'); img.alt = '';
    setDetailPosterRetryVisible(false);
    var poster = safePoster(d.poster);
    if (poster) {
      var detailRetries = 0, detailSeq = state.detailSeq;
      img.onload = function () {
        if (detailSeq !== state.detailSeq) return;
        img.classList.remove('is-loading'); img.classList.add('is-loaded');
        wrap.classList.remove('is-failed', 'is-loading'); wrap.classList.add('is-loaded');
        clearPosterFailed(poster); setDetailPosterRetryVisible(false);
      };
      img.onerror = function () { img.classList.remove('is-loaded'); wrap.classList.remove('is-loaded'); wrap.classList.add('is-failed'); wrap.classList.remove('is-loading');
        if (detailSeq !== state.detailSeq) return;
        if (detailRetries < POSTER_RETRY_LIMIT) {
          detailRetries++;
          setTimeout(function () {
            if (detailSeq !== state.detailSeq) return;
            wrap.classList.remove('is-failed'); wrap.classList.add('is-loading');
            var sep = poster.indexOf('?') < 0 ? '?' : '&';
            img.src = poster + sep + 'r=' + detailRetries + '&t=' + Date.now();
          }, retryDelay(detailRetries));
          return;
        }
        markPosterFailed(poster); setDetailPosterRetryVisible(true);
      };
      if (img.getAttribute('src') !== poster || img.naturalWidth === 0) {
        wrap.classList.add('is-loading');
        img.src = poster;
      }
      if (img.complete && img.naturalWidth > 0) { img.classList.remove('is-loading'); img.classList.add('is-loaded'); wrap.classList.remove('is-loading', 'is-failed'); wrap.classList.add('is-loaded'); }
    } else { img.removeAttribute('src'); wrap.classList.add('is-failed'); }
    var tags = [];
    if (clean(d.year)) tags.push(['', d.year]); if (clean(d.typeName)) tags.push(['accent', d.typeName]);
    if (clean(d.remarks)) tags.push(['', d.remarks]); if (clean(d.area)) tags.push(['', d.area]);
    var cast = creditPreview(d.actors, 3), crew = creditPreview(d.directors, 2);
    if (cast.text) tags.push(['', '主演 ' + cast.text, cast.full]); if (crew.text) tags.push(['', '导演 ' + crew.text, crew.full]);
    refs.detailMeta.innerHTML = tags.map(function (t) { return '<span class="meta-tag ' + t[0] + '"' + (t[2] ? ' title="' + esc(t[2]) + '"' : '') + '>' + esc(t[1]) + '</span>'; }).join('');
    refs.detailDesc.textContent = clean(d.description) || '暂无简介，选一集开始播放吧。';
    renderDetailSources();
    updateFavoriteButton(); renderDetailSelections(false); setDetailInteractionBusy();
  }
  function renderDetailSelections(keepScroll) {
    var d = state.detail; if (!d) return;
    var lines = Array.isArray(d.lines) ? d.lines : [];
    if (state.selectedLine < 0 || state.selectedLine >= lines.length) state.selectedLine = lines.length ? 0 : -1;
    state.selectedLine = clamp(asInt(state.selectedLine, 0), 0, Math.max(0, lines.length - 1));
    refs.detailLinesGroup.hidden = lines.length === 0;
    refs.detailLines.innerHTML = lines.map(function (line, i) {
      return '<button type="button" class="choice line-choice' + (i === state.selectedLine ? ' active' : '') + '" data-detail-line="' + i + '" title="第 ' + (i + 1) + ' 条线路">线路 ' + (i + 1) + '</button>';
    }).join('');
    var episodes = lines.length && Array.isArray(lines[state.selectedLine].episodes) ? lines[state.selectedLine].episodes : [];
    state.selectedEpisode = clamp(asInt(state.selectedEpisode, 0), 0, Math.max(0, episodes.length - 1));
    var scrollTop = keepScroll ? refs.detailEpisodes.scrollTop : 0;
    var playing = state.detailPlaying;
    refs.detailEpisodes.innerHTML = episodes.map(function (episode, i) {
      var isPlaying = state.detailOrigin === 'dock' && playing && state.selectedLine === playing.lineIndex && i === playing.episodeIndex;
      return '<button type="button" class="episode' + (i === state.selectedEpisode ? ' active' : '') + (isPlaying ? ' playing' : '') + '" data-detail-episode="' + i + '" title="' + esc(episode.name || ('第 ' + (i + 1) + ' 集')) + '">' + esc(episode.name || ('第 ' + (i + 1) + ' 集')) + (isPlaying ? '<span class="episode-live" aria-label="正在播放"></span>' : '') + '</button>';
    }).join('');
    refs.detailEpisodes.scrollTop = scrollTop;
    var selectedName = episodes[state.selectedEpisode] ? (episodes[state.selectedEpisode].name || ('第 ' + (state.selectedEpisode + 1) + ' 集')) : '';
    refs.detailEpisodeHint.textContent = episodes.length ? '共 ' + episodes.length + ' 集 · 已选 ' + selectedName : '暂无可选剧集';
    setDetailInteractionBusy();
  }
  async function runSourceTest(siteId) {
    var d = state.detail; if (!d || !siteId || state.detailBusy || state.playBusy) return;
    var existing = state.sourceTests[siteId];
    if (existing && existing.state === 'testing') return;
    state.sourceTests[siteId] = { state: 'testing' };
    renderDetailSources();
    setDetailInteractionBusy();
    var seq = state.detailSeq, sessionId = d.sessionId;
    try {
      var data = await vod('vodSourceTest', { sessionId: sessionId, siteId: siteId }, 12000);
      if (seq !== state.detailSeq || !state.detail || state.detail.sessionId !== sessionId) return;
      if (data && data.ok) {
        state.sourceTests[siteId] = { state: 'done', latencyMs: asInt(data.latencyMs, 0), bytesPerSecond: Number(data.bytesPerSecond) || 0 };
      } else {
        state.sourceTests[siteId] = { state: 'failed', error: (data && data.error) || 'failed' };
      }
    } catch (error) {
      if (seq !== state.detailSeq || !state.detail) return;
      state.sourceTests[siteId] = { state: 'failed', error: apiMessage(error) };
    }
    if (seq !== state.detailSeq || !state.detail) return;
    renderDetailSources();
    setDetailInteractionBusy();
  }
  async function runAllSourceTests() {
    var d = state.detail; if (!d || state.testingAll || state.detailBusy || state.playBusy) return;
    var sources = Array.isArray(d.sources) ? d.sources : [];
    if (!sources.length) return;
    state.testingAll = true;
    renderDetailSources();
    setDetailInteractionBusy();
    try {
      var queue = sources.map(function (s) { return s.siteId; });
      var limit = Math.min(3, queue.length);
      var workers = [];
      for (var w = 0; w < limit; w++) workers.push((async function () {
        while (queue.length && state.detail) {
          var siteId = queue.shift();
          if (siteId) await runSourceTest(siteId);
        }
      })());
      await Promise.all(workers);
    } finally {
      state.testingAll = false;
      if (state.detail) { renderDetailSources(); setDetailInteractionBusy(); }
    }
  }
  async function switchDetailSource(siteId) {
    var d = state.detail; if (!d || state.detailBusy || state.playBusy || !siteId || siteId === d.selectedSourceId) return;
    state.detailBusy = true; setDetailInteractionBusy();
    try {
      var next = await vod('vodSource', { sessionId: d.sessionId, siteId: siteId }, 60000);
      if (!state.detail || state.detail.sessionId !== d.sessionId) return;
      state.detail = next; state.selectedLine = asInt(next.lineIndex, 0); state.selectedEpisode = asInt(next.episodeIndex, 0);
      renderDetail(); refs.detailContent.scrollTop = 0;
    } catch (error) { toast(apiMessage(error), 'error'); }
    finally { state.detailBusy = false; if (state.detail) setDetailInteractionBusy(); }
  }
  async function toggleDetailFavorite() {
    var d = state.detail; if (!d || state.favoriteBusy || state.detailBusy || state.playBusy) return;
    state.favoriteBusy = true; setDetailInteractionBusy();
    try {
      var result = await vod('vodFavorite', { id: d.id }, 15000);
      if (!state.detail || state.detail.sessionId !== d.sessionId) return;
      state.detail.favorite = !!result.favorite; state.libraryDirty = true; updateFavoriteButton();
      toast(state.detail.favorite ? '已加入我的收藏' : '已取消收藏');
    } catch (error) {
      toast(apiMessage(error), 'error');
      if (error && error.code === 'item_expired') { closeDetail(); }
    } finally { state.favoriteBusy = false; if (state.detail && !refs.detailOverlay.hidden) setDetailInteractionBusy(); }
  }
  function applyPlaySelection(response) {
    var d = state.detail; if (!d || !response) return;
    var lines = Array.isArray(d.lines) ? d.lines : [];
    if (response.lineIndex != null) state.selectedLine = clamp(asInt(response.lineIndex, state.selectedLine), 0, Math.max(0, lines.length - 1));
    var episodes = lines.length && lines[state.selectedLine] ? lines[state.selectedLine].episodes : [];
    if (response.episodeIndex != null) state.selectedEpisode = clamp(asInt(response.episodeIndex, state.selectedEpisode), 0, Math.max(0, episodes.length - 1));
    d.lineIndex = state.selectedLine; d.episodeIndex = state.selectedEpisode;
  }
  async function playOnDesktop() {
    var d = state.detail; if (!d || state.playBusy || state.detailBusy) return;
    state.playBusy = 'desktop'; setDetailInteractionBusy();
    try {
      var result = await vod('vodPlay', { sessionId: d.sessionId, mode: 'desktop', lineIndex: state.selectedLine, episodeIndex: state.selectedEpisode }, 120000);
      if (!state.detail || state.detail.sessionId !== d.sessionId) return;
      applyPlaySelection(result); state.dockScrubbing = false; state.dockCollapsed = false; state.nowId = '';
      applyDesktopSnapshot(result.desktop); closeDetail(); toast('已开始在 SrcBox 播放'); pollDesktop();
    } catch (error) { handlePlayError(error); }
    finally { if (state.playBusy === 'desktop') state.playBusy = null; if (!refs.detailOverlay.hidden) setDetailInteractionBusy(); }
  }
  function showPendingTab(tab) {
    try {
      tab.document.title = 'SrcBox · 正在解析播放地址';
      tab.document.body.style.cssText = 'margin:0;min-height:100vh;display:grid;place-items:center;background:#f4efe6;color:#272019;font:16px/1.6 system-ui,sans-serif;text-align:center;padding:24px;box-sizing:border-box';
      var note = tab.document.createElement('p'); note.textContent = '正在解析播放地址，请稍候…'; tab.document.body.appendChild(note);
    } catch (_) { /* Some mobile browsers do not allow editing a pending tab. */ }
  }
  async function playInBrowser() {
    var d = state.detail; if (!d || state.playBusy || state.detailBusy) return;
    var tab = null;
    try { tab = window.open('about:blank', '_blank'); } catch (_) { tab = null; }
    if (!tab) { toast('浏览器阻止了新标签页，请允许 SrcBox 打开新标签页后重试。', 'error'); return; }
    try { tab.opener = null; } catch (_) { }
    showPendingTab(tab); state.playBusy = 'browser'; setDetailInteractionBusy();
    try {
      var result = await vod('vodPlay', { sessionId: d.sessionId, mode: 'browser', lineIndex: state.selectedLine, episodeIndex: state.selectedEpisode }, 180000);
      if (!state.detail || state.detail.sessionId !== d.sessionId) { try { tab.close(); } catch (_) { } return; }
      if (!result || typeof result.url !== 'string' || !/^https?:\/\//i.test(result.url)) throw { code: 'resolve_failed', message: '未能解析出可直接播放的地址。' };
      applyPlaySelection(result); state.libraryDirty = true; tab.location.replace(result.url); closeDetail();
    } catch (error) { try { tab.close(); } catch (_) { } handlePlayError(error); }
    finally { if (state.playBusy === 'browser') state.playBusy = null; if (!refs.detailOverlay.hidden) setDetailInteractionBusy(); }
  }
  function handlePlayError(error) {
    var code = error && error.code; toast(apiMessage(error), 'error');
    if (code === 'desktop_inactive') { state.desktop = null; state.nowId = ''; renderDock(); }
    if (code === 'session_expired' || code === 'content_blocked') { closeDetail(); if (state.tab === 'library') loadLibrary(); else loadView({ reset: true }); }
  }

  // -------------------------------------------------------------------------
  // Desktop control dock backed by the real SrcBox host adapter
  // -------------------------------------------------------------------------
  function applySeekVisual(input, currentLabel, seconds, duration) {
    var dur = Number.isFinite(Number(duration)) && Number(duration) > 0 ? Number(duration) : 0;
    var pos = Number.isFinite(Number(seconds)) && Number(seconds) > 0 ? Number(seconds) : 0;
    if (dur) pos = clamp(pos, 0, dur);
    input.max = String(dur || 1); input.value = String(pos);
    input.style.setProperty('--pct', dur ? (clamp(pos / dur, 0, 1) * 100).toFixed(2) + '%' : '0%');
    if (currentLabel) currentLabel.textContent = formatTime(dur ? pos : 0);
  }
  function paintVolume(volume, muted) {
    var vol = clamp(Number(volume), 0, 100); if (!Number.isFinite(vol)) vol = 0;
    refs.dockVolume.value = String(Math.round(vol));
    refs.dockVolume.style.setProperty('--pct', vol.toFixed(2) + '%');
    refs.dockVolumeValue.textContent = muted ? '已静音' : Math.round(vol) + '%';
  }
  function syncDockControls() {
    var active = !!(state.desktop && state.desktop.active), busy = state.dockActionBusy;
    var buttons = [refs.dockBack, refs.dockForward, refs.dockToggle, refs.dockFs, refs.dockStop, refs.dockPrev, refs.dockNext, refs.dockMute, refs.dockDetails];
    buttons.forEach(function (b) { b.disabled = busy || !active; });
    refs.desktopDock.classList.toggle('is-busy', busy);
    if (!active) { refs.dockSeek.disabled = true; refs.dockVolume.disabled = true; return; }
    var ep = Math.max(1, asInt(state.desktop.episodeIndex, 1)), count = asInt(state.desktop.episodeCount, 0);
    refs.dockPrev.disabled = busy || ep <= 1;
    refs.dockNext.disabled = busy || (count > 0 && ep >= count);
    var dur = Number(state.desktop.duration);
    refs.dockSeek.disabled = busy || !(Number.isFinite(dur) && dur > 0);
    refs.dockVolume.disabled = busy || state.volumeBusy;
  }
  function updateDockButton(snapshot) {
    var paused = !!snapshot.paused;
    setIcon(refs.dockToggle, paused ? 'play' : 'pause');
    refs.dockToggle.querySelector('span').textContent = paused ? '继续' : '暂停';
    refs.dockToggle.setAttribute('aria-label', paused ? '继续播放' : '暂停播放');
    var fullscreen = !!snapshot.fullscreen;
    setIcon(refs.dockFs, fullscreen ? 'exitfull' : 'full');
    refs.dockFs.querySelector('span').textContent = fullscreen ? '退出全屏' : '全屏';
    refs.dockFs.setAttribute('aria-label', fullscreen ? '退出 SrcBox 全屏' : '切换 SrcBox 全屏');
    refs.dockFs.title = fullscreen ? '退出全屏' : '全屏';
    var ep = Math.max(1, asInt(snapshot.episodeIndex, 1)), count = asInt(snapshot.episodeCount, 0);
    refs.dockPrev.title = ep <= 1 ? '已经是第一集' : '上一集';
    refs.dockNext.title = count > 0 && ep >= count ? '已经是最后一集' : '下一集';
    var muted = !!snapshot.muted, volume = Number(snapshot.volume);
    if (!Number.isFinite(volume)) volume = 0;
    setIcon(refs.dockMute, muted || volume <= 0 ? 'mute' : 'volume');
    refs.dockMute.setAttribute('aria-label', muted ? '取消静音' : '静音');
    refs.dockMute.setAttribute('aria-pressed', muted ? 'true' : 'false');
    refs.dockMute.title = muted ? '取消静音' : '静音';
  }
  function applyDesktopSnapshot(snapshot, forceProgress) {
    var active = !!(snapshot && snapshot.active);
    state.desktop = active ? snapshot : null;
    refs.desktopDock.hidden = !active;
    if (!active) { state.dockScrubbing = false; state.nowId = ''; state.volumeDragging = false; syncDockControls(); return; }
    refs.dockTitle.textContent = clean(snapshot.title) || '正在播放';
    var episodeText = clean(snapshot.episodeName);
    refs.dockSub.textContent = [clean(snapshot.sourceName), episodeText].filter(Boolean).join(' · ');
    refs.desktopDock.classList.toggle('collapsed', state.dockCollapsed);
    refs.dockCollapse.setAttribute('aria-label', state.dockCollapsed ? '展开 SrcBox 控制栏' : '收起 SrcBox 控制栏');
    refs.dockCollapse.title = state.dockCollapsed ? '展开控制栏' : '收起';
    updateDockButton(snapshot);
    var pos = Number(snapshot.position), dur = Number(snapshot.duration);
    if (!Number.isFinite(pos)) pos = 0; if (!Number.isFinite(dur) || dur < 0) dur = 0;
    refs.dockDur.textContent = formatTime(dur);
    if (!state.dockScrubbing || forceProgress) {
      var showPos = state.dockScrubbing ? state.dockScrubValue : pos;
      applySeekVisual(refs.dockSeek, refs.dockCur, showPos, dur);
    } else {
      refs.dockSeek.max = String(dur || 1);
      refs.dockSeek.style.setProperty('--pct', dur ? (clamp(state.dockScrubValue / dur, 0, 1) * 100).toFixed(2) + '%' : '0%');
    }
    if (!state.volumeDragging && !state.volumeBusy) paintVolume(snapshot.volume, !!snapshot.muted);
    syncDockControls();
  }
  function renderDock() { applyDesktopSnapshot(state.desktop, true); }
  function applyProtectionState(data) {
    if (!data || typeof data.filterRevision !== 'number') return;
    var changed = state.filterRevision !== null && state.filterRevision !== data.filterRevision;
    state.filterRevision = data.filterRevision;
    state.adultFilterEnabled = data.adultFilterEnabled === true;
    if (!changed) return;
    // The desktop session and browser item handles are invalidated by the host. Drop any
    // visible copy of a protected item immediately, then reload the current library view.
    closeDetail();
    state.desktop = null; state.nowId = ''; renderDock();
    state.libraryDirty = false;
    toast(state.adultFilterEnabled ? '成人内容保护已开启，内容列表已更新' : '成人内容过滤已关闭，内容列表已更新');
    if (state.tab === 'library') loadLibrary(); else loadView({ reset: true });
  }
  async function pollDesktop() {
    if (state.polling || !isConnected() || !state.authenticated || document.hidden) return;
    if (state.dockScrubbing || state.dockActionBusy) return;
    state.polling = true;
    try {
      var data = await vod('vodState', {}, 8000);
      if (data && Object.prototype.hasOwnProperty.call(data, 'desktop') && !state.dockScrubbing && !state.dockActionBusy) {
        if (data.desktop && data.desktop.active) state.nowId = typeof data.nowId === 'string' ? data.nowId : '';
        applyDesktopSnapshot(data.desktop);
      }
      applyProtectionState(data);
    } catch (_) { /* Transport failures are shown by the connection badge; polling resumes after reconnect. */ }
    finally { state.polling = false; }
  }
  async function dockControl(action, successText) {
    if (state.dockActionBusy || !state.desktop || !state.desktop.active) return;
    state.dockActionBusy = true; syncDockControls();
    try {
      var data = await vod(action, {}, 15000);
      if (!state.dockScrubbing) applyDesktopSnapshot(data.desktop);
      if (successText) toast(successText);
    } catch (error) {
      if (error.code === 'desktop_inactive') applyDesktopSnapshot(null); else toast(apiMessage(error), 'error');
    } finally { state.dockActionBusy = false; syncDockControls(); }
  }
  function toggleDockPlayback() { if (state.desktop) dockControl(state.desktop.paused ? 'vodResume' : 'vodPause'); }
  async function stepEpisode(delta) {
    if (!state.desktop || state.dockActionBusy || state.volumeBusy) return;
    var ep = Math.max(1, asInt(state.desktop.episodeIndex, 1)), count = asInt(state.desktop.episodeCount, 0);
    if (delta < 0 && ep <= 1) { toast('已经是第一集了'); return; }
    if (delta > 0 && count > 0 && ep >= count) { toast('已经是最后一集了'); return; }
    state.dockActionBusy = true; state.dockScrubbing = false; syncDockControls();
    try {
      var data = await vod('vodStep', { delta: delta }, 180000);
      applyDesktopSnapshot(data.desktop);
      toast(delta > 0 ? '已切到下一集' : '已切到上一集');
    } catch (error) {
      if (error.code === 'desktop_inactive') { applyDesktopSnapshot(null); toast(apiMessage(error), 'error'); }
      else if (error.code === 'step_unavailable' || error.code === 'bad_step') toast('这一集暂时无法播放，请稍后重试或打开详情换一集。', 'error');
      else toast(apiMessage(error), 'error');
    } finally { state.dockActionBusy = false; syncDockControls(); }
  }
  async function seekDesktop(seconds) {
    if (!state.desktop || state.dockActionBusy) return;
    var dur = Number(state.desktop.duration), pos = Number(state.desktop.position);
    if (!Number.isFinite(pos)) pos = 0; if (!Number.isFinite(dur) || dur < 0) dur = 0;
    var target = Math.max(0, Number.isFinite(seconds) ? seconds : 0); if (dur > 0) target = Math.min(target, dur);
    if (dur > 0) state.desktop = Object.assign({}, state.desktop, { position: target });
    state.dockActionBusy = true; syncDockControls();
    try {
      var data = await vod('vodSeek', { seconds: target }, 12000);
      state.dockScrubbing = false; applyDesktopSnapshot(data.desktop, true);
    } catch (error) {
      state.dockScrubbing = false;
      if (error.code === 'desktop_inactive') applyDesktopSnapshot(null); else { toast(apiMessage(error), 'error'); renderDock(); }
    } finally { state.dockActionBusy = false; syncDockControls(); }
  }
  function onDockInput() {
    if (!state.desktop) return;
    state.dockScrubbing = true; state.dockScrubValue = Number(refs.dockSeek.value);
    var dur = Number(state.desktop.duration); if (!Number.isFinite(dur) || dur < 0) dur = 0;
    applySeekVisual(refs.dockSeek, refs.dockCur, state.dockScrubValue, dur);
  }
  function onDockChange() {
    if (!state.desktop) return;
    state.dockScrubValue = Number(refs.dockSeek.value);
    seekDesktop(state.dockScrubValue);
  }
  function nudgeDesktop(delta) {
    if (!state.desktop || state.dockActionBusy) return;
    var pos = Number(state.desktop.position); if (!Number.isFinite(pos)) pos = 0;
    seekDesktop(pos + delta);
  }
  function onVolumeInput() {
    if (!state.desktop || state.volumeBusy) return;
    state.volumeDragging = true;
    paintVolume(refs.dockVolume.value, false);
  }
  function onVolumeChange() {
    if (!state.desktop || state.volumeBusy) return;
    applyDesktopVolume(Number(refs.dockVolume.value));
  }
  function resetVolumeDrag() {
    setTimeout(function () { if (state.volumeDragging && !state.volumeBusy) { state.volumeDragging = false; renderDock(); } }, 0);
  }
  async function applyDesktopVolume(value) {
    if (!state.desktop || state.volumeBusy) return;
    var vol = clamp(Number(value), 0, 100); if (!Number.isFinite(vol)) return;
    state.volumeBusy = true; state.volumeDragging = false; syncDockControls();
    try {
      var data = await vod('vodVolume', { volume: vol }, 15000);
      state.volumeBusy = false; applyDesktopSnapshot(data.desktop, true);
    } catch (error) {
      state.volumeBusy = false; state.volumeDragging = false;
      if (error.code === 'desktop_inactive') applyDesktopSnapshot(null); else { toast(apiMessage(error), 'error'); renderDock(); }
    } finally { state.volumeBusy = false; state.volumeDragging = false; syncDockControls(); }
  }

  // -------------------------------------------------------------------------
  // Input wiring
  // -------------------------------------------------------------------------
  function bindUi() {
    refs.themeSwitch.addEventListener('click', function (event) {
      var button = event.target.closest('[data-theme-value]'); if (button) applyThemePreference(button.getAttribute('data-theme-value'), true);
    });
    refs.primaryNav.addEventListener('click', function (event) {
      var button = event.target.closest('[data-primary-key]'); if (button) goPrimary(button.getAttribute('data-primary-key'));
    });
    refs.searchForm.addEventListener('submit', handleSearch);
    refs.searchInput.addEventListener('search', function () { if (!refs.searchInput.value && state.tab !== 'search' && state.ready) refs.searchInput.blur(); });
    refs.categoryBar.addEventListener('click', function (event) {
      var button = event.target.closest('[data-category-key]'); if (!button || !state.ready) return;
      var key = button.getAttribute('data-category-key');
      if (key) {
        if (state.tab === 'category' && state.categoryKey === key) return;
        state.tab = 'category'; state.categoryKey = key; state.secondaryKey = ''; state.subCategories = [];
      } else {
        if (state.tab === 'home') return;
        state.tab = 'home'; state.secondaryKey = ''; state.subCategories = [];
      }
      renderNav(); renderSubcategoryBar(); loadView({ reset: true });
    });
    refs.sourceBar.addEventListener('click', function (event) {
      var library = event.target.closest('[data-library-view]');
      if (library && state.tab === 'library' && state.ready) {
        var nextView = library.getAttribute('data-library-view');
        if (nextView !== state.libraryView) { state.libraryView = nextView; refs.contentScrollReset = true; window.scrollTo({ top: 0, behavior: 'smooth' }); renderNav(); renderCatalog(); }
        return;
      }
      var button = event.target.closest('[data-source-id],[data-source-all]'); if (!button || !state.ready) return;
      if (state.tab === 'home') {
        var home = button.getAttribute('data-source-id'); if (!home || home === state.homeSiteId) return;
        state.homeSiteId = home; renderNav(); loadView({ reset: true });
      } else if (state.tab === 'search') {
        var id = button.hasAttribute('data-source-all') ? 'all' : button.getAttribute('data-source-id');
        if (id === state.searchSiteId) return;
        state.searchSiteId = id; renderNav(); loadView({ reset: true });
      }
    });
    refs.subCategoryBar.addEventListener('click', function (event) {
      if (state.tab === 'rank') {
        var rankingButton = event.target.closest('[data-ranking-key]'); if (!rankingButton) return;
        var rankingKey = rankingButton.getAttribute('data-ranking-key') || '';
        if (rankingKey === state.rankingId) return;
        state.rankingId = rankingKey; renderSubcategoryBar(); loadView({ reset: true });
        return;
      }
      var button = event.target.closest('[data-secondary-key]'); if (!button || state.tab !== 'category') return;
      var key = button.getAttribute('data-secondary-key') || ''; if (key === state.secondaryKey) return;
      state.secondaryKey = key; renderSubcategoryBar(); loadView({ reset: true });
    });
    refs.filterBar.addEventListener('click', function (event) {
      var button = event.target.closest('[data-filter-group]'); if (!button || !state.ready) return;
      var group = button.getAttribute('data-filter-group');
      var key = button.getAttribute('data-filter-key') || '';
      if (group !== 'year' && group !== 'region' && group !== 'genre') return;
      if ((state.filters[group] || '') === key) return;
      state.filters[group] = key;
      renderFilterBar();
      if (state.tab !== 'library') loadView({ reset: true });
    });
    refs.grid.addEventListener('click', function (event) {
      var remove = event.target.closest('[data-remove-history]');
      if (remove) { removeHistoryItem(remove.getAttribute('data-remove-history'), remove); return; }
      var ranked = event.target.closest('[data-rank-title]');
      if (ranked) { searchRankedTitle(ranked.getAttribute('data-rank-title')); return; }
      var button = event.target.closest('[data-item-id]'); if (button) openDetail(button.getAttribute('data-item-id'));
    });
    refs.featured.addEventListener('click', function (event) { var button = event.target.closest('[data-item-id]'); if (button) openDetail(button.getAttribute('data-item-id')); });
    refs.emptyState.addEventListener('click', function (event) {
      var action = event.target.closest('[data-action]'); if (!action) return;
      var kind = action.getAttribute('data-action');
      if (kind === 'prev-page') { if (state.tab !== 'library') loadView({ page: Math.max(1, state.page - 1) }); }
      else if (kind === 'retry') { if (state.tab === 'library') loadLibrary(); else loadView({ reset: true }); }
      else if (kind === 'home') returnHome();
      else if (kind === 'reload') location.reload();
    });
    if (refs.pagerPrev) refs.pagerPrev.addEventListener('click', function () {
      if (!state.loading && state.ready && state.tab !== 'library' && state.page > 1) loadView({ page: state.page - 1 });
    });
    if (refs.pagerNext) refs.pagerNext.addEventListener('click', function () {
      if (!state.loading && state.ready && state.tab !== 'library' && state.hasMore) loadView({ page: state.page + 1 });
    });
    if (refs.pagerJumpForm) refs.pagerJumpForm.addEventListener('submit', function (event) {
      event.preventDefault();
      if (state.loading || !state.ready || state.tab === 'library') return;
      var raw = parseInt(refs.pagerJumpInput.value, 10);
      if (!Number.isFinite(raw) || raw < 1) { refs.pagerJumpInput.value = ''; return; }
      var target = Math.min(200, Math.max(1, raw));
      refs.pagerJumpInput.value = ''; refs.pagerJumpInput.blur();
      if (target === state.page) return;
      loadView({ page: target });
    });
    if (refs.detailPosterRetry) refs.detailPosterRetry.addEventListener('click', function (event) {
      event.preventDefault(); event.stopPropagation();
      var d = state.detail; if (!d) return;
      var poster = safePoster(d.poster); if (!poster) return;
      var img = refs.detailPoster, wrap = img.closest('.poster-wrap');
      clearPosterFailed(poster); setDetailPosterRetryVisible(false);
      wrap.classList.remove('is-failed'); wrap.classList.add('is-loading');
      img.src = poster + (poster.indexOf('?') < 0 ? '?' : '&') + 'r=' + Date.now();
    });
    refs.detailClose.addEventListener('click', closeDetail);
    refs.detailOverlay.addEventListener('click', function (event) { if (event.target.closest('[data-close-detail]')) closeDetail(); });
    refs.detailFavorite.addEventListener('click', toggleDetailFavorite);
    bindSourceSlider();
    refs.detailSources.addEventListener('click', function (event) {
      if (sourceSliderDragged) { sourceSliderDragged = false; return; }
      var testBtn = event.target.closest('[data-test-source]');
      if (testBtn) { event.preventDefault(); event.stopPropagation(); runSourceTest(testBtn.getAttribute('data-test-source')); return; }
      var button = event.target.closest('[data-detail-source]');
      if (button) switchDetailSource(button.getAttribute('data-detail-source'));
    });
    if (refs.detailTestAll) refs.detailTestAll.addEventListener('click', runAllSourceTests);
    refs.detailLines.addEventListener('click', function (event) {
      var button = event.target.closest('[data-detail-line]'); if (!button || state.detailBusy || state.playBusy) return;
      var line = asInt(button.getAttribute('data-detail-line'), state.selectedLine); if (line === state.selectedLine) return;
      state.selectedLine = line; state.selectedEpisode = 0; renderDetailSelections(false);
    });
    refs.detailEpisodes.addEventListener('click', function (event) {
      var button = event.target.closest('[data-detail-episode]'); if (!button || state.detailBusy || state.playBusy) return;
      var episode = asInt(button.getAttribute('data-detail-episode'), state.selectedEpisode); if (episode === state.selectedEpisode) return;
      state.selectedEpisode = episode; renderDetailSelections(true);
    });
    refs.playDesktop.addEventListener('click', playOnDesktop); refs.playBrowser.addEventListener('click', playInBrowser);

    refs.dockDetails.addEventListener('click', openNowDetail);
    refs.dockCollapse.addEventListener('click', function () {
      state.dockCollapsed = !state.dockCollapsed; refs.desktopDock.classList.toggle('collapsed', state.dockCollapsed);
      refs.dockCollapse.setAttribute('aria-label', state.dockCollapsed ? '展开 SrcBox 控制栏' : '收起 SrcBox 控制栏');
      refs.dockCollapse.title = state.dockCollapsed ? '展开控制栏' : '收起';
    });
    refs.dockToggle.addEventListener('click', toggleDockPlayback);
    refs.dockStop.addEventListener('click', function () { dockControl('vodStop', '已停止 SrcBox 播放'); });
    refs.dockFs.addEventListener('click', function () { dockControl('vodFullscreen'); });
    refs.dockBack.addEventListener('click', function () { nudgeDesktop(-10); });
    refs.dockForward.addEventListener('click', function () { nudgeDesktop(10); });
    refs.dockPrev.addEventListener('click', function () { stepEpisode(-1); });
    refs.dockNext.addEventListener('click', function () { stepEpisode(1); });
    refs.dockMute.addEventListener('click', function () { dockControl('vodMute'); });
    refs.dockVolume.addEventListener('input', onVolumeInput);
    refs.dockVolume.addEventListener('change', onVolumeChange);
    refs.dockVolume.addEventListener('pointerup', resetVolumeDrag);
    refs.dockVolume.addEventListener('pointercancel', resetVolumeDrag);
    refs.dockSeek.addEventListener('input', onDockInput);
    refs.dockSeek.addEventListener('change', onDockChange);
    refs.dockSeek.addEventListener('pointerup', function () { setTimeout(function () { if (state.dockScrubbing && !state.dockActionBusy && !state.volumeDragging) { state.dockScrubbing = false; renderDock(); } }, 0); });
    refs.dockSeek.addEventListener('pointercancel', function () { if (!state.dockActionBusy) { state.dockScrubbing = false; renderDock(); } });
    refs.dockSeek.addEventListener('keyup', function () { /* Native range change commits keyboard seeks. */ });

    refs.passwordForm.addEventListener('submit', submitPassword);
    document.addEventListener('keydown', function (event) {
      if (event.key !== 'Escape') return;
      if (!refs.passwordOverlay.hidden) return;
      if (!refs.detailOverlay.hidden) { closeDetail(); event.preventDefault(); }
    });
    document.addEventListener('visibilitychange', function () { if (!document.hidden) pollDesktop(); });
    window.addEventListener('online', function () { if (!isConnected()) { if (reconnectTimer) { clearTimeout(reconnectTimer); reconnectTimer = 0; } connectSocket(); } });
    window.addEventListener('beforeunload', function () { try { if (socket) socket.close(); } catch (_) { } });
  }

  initTheme();
  bindUi();
  renderNav();
  renderCatalog();
  connectSocket();
  setInterval(function () { pollDesktop(); }, 1000);
  setInterval(syncAutoTheme, 500);
})();
