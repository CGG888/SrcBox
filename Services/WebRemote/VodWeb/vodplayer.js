(function () {
  'use strict';
  var $ = function (id) { return document.getElementById(id); };
  var params = new URLSearchParams(location.search);
  var token = params.get('token') || '';
  var video = $('video');
  var busyMask = $('busyMask');
  var state = null;
  var currentSrc = '';
  var triedProxy = false;
  var hls = null;
  var mpegtsPlayer = null;
  var mediaFlvTs = '';
  var retries = 0;
  var skipAppliedFor = '';
  var outroHandledFor = '';
  var switching = false;
  var lastSentAt = 0, lastSentSeconds = -1;
  var skipPollTimer = 0;

  function setStatus(text, isError) {
    var el = $('status');
    el.textContent = text;
    el.className = isError ? 'error' : '';
  }
  function setBusy(text) {
    if (!text) { busyMask.hidden = true; return; }
    busyMask.innerHTML = '<span><span class="spinner"></span>' + text + '</span>';
    busyMask.hidden = false;
  }
  function updateTitle() {
    if (!state) return;
    var ep = state.episodeCount ? '第 ' + (state.episodeIndex + 1) + ' 集 / 共 ' + state.episodeCount + ' 集' : '';
    if (state.episodeName) ep += (ep ? ' · ' : '') + state.episodeName;
    $('title').textContent = state.title || 'SrcBox 播放';
    $('episodeBadge').textContent = ep || '正在加载…';
    document.title = 'SrcBox · ' + (state.title || '播放') + (ep ? ' · ' + ep : '');
    var meta = [];
    if (state.sourceName) meta.push('片源：' + state.sourceName);
    if (state.lineCount) meta.push('线路 ' + (state.lineIndex + 1) + '/' + state.lineCount);
    if (state.episodeCount) meta.push('第 ' + (state.episodeIndex + 1) + '/' + state.episodeCount + ' 集');
    $('nowMeta').textContent = meta.join(' · ');
    $('prevEp').disabled = !state.episodeCount || state.episodeIndex <= 0;
    $('nextEp').disabled = !state.episodeCount || state.episodeIndex >= state.episodeCount - 1;
  }

  function renderOptions() {
    if (!state) return;
    var sources = Array.isArray(state.sources) ? state.sources : [];
    $('sourceOptions').innerHTML = sources.map(function (s) {
      var active = s.siteId === state.sourceId;
      return '<button type="button" class="opt-btn' + (active ? ' active' : '') + '" data-source="' + esc(s.siteId) + '">' +
        esc(s.name || s.siteId || '未命名片源') + (s.primary ? '<small>主源</small>' : '') + '</button>';
    }).join('') || '<span class="hint">没有其他可选片源</span>';

    var lines = Array.isArray(state.lines) ? state.lines : [];
    $('lineOptions').innerHTML = lines.map(function (line, i) {
      return '<button type="button" class="opt-btn' + (i === state.lineIndex ? ' active' : '') + '" data-line="' + i + '">线路 ' + (i + 1) + '</button>';
    }).join('') || '<span class="hint">没有可选线路</span>';

    var currentLine = lines[state.lineIndex] || (lines[0] || null);
    var episodes = currentLine && Array.isArray(currentLine.episodes) ? currentLine.episodes : [];
    $('episodeHint').textContent = episodes.length ? '共 ' + episodes.length + ' 集' : '暂无可选剧集';
    $('episodeOptions').innerHTML = episodes.map(function (ep, i) {
      return '<button type="button" class="opt-btn' + (i === state.episodeIndex ? ' active' : '') + '" data-episode="' + i + '" title="' + esc(ep.name || ('第 ' + (i + 1) + ' 集')) + '">' +
        esc(ep.name || ('第 ' + (i + 1) + ' 集')) + '</button>';
    }).join('') || '<span class="hint">当前线路没有剧集</span>';
  }
  function esc(value) {
    return String(value == null ? '' : value).replace(/[&<>"']/g, function (ch) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[ch];
    });
  }

  function applySkipForm() {
    var skip = state && state.skip ? state.skip : { enabled: false, introSeconds: 0, outroSeconds: 0 };
    $('skipEnabled').checked = !!skip.enabled;
    $('skipIntro').value = String(skip.introSeconds || 0);
    $('skipOutro').value = String(skip.outroSeconds || 0);
    $('skipError').hidden = true;
  }
  function applySkipRules(startSeek) {
    var skip = state && state.skip;
    if (!skip || !skip.enabled) return;
    var key = state.episodeIndex + '|' + state.lineIndex + '|' + skip.introSeconds + '|' + skip.outroSeconds;
    var dur = Number.isFinite(video.duration) ? video.duration : 0;
    if (skip.introSeconds > 0 && video.currentTime < skip.introSeconds - 1 && dur > skip.introSeconds + 1 && skipAppliedFor !== key) {
      skipAppliedFor = key;
      try { video.currentTime = skip.introSeconds; } catch (e) { }
    }
  }
  function checkOutro() {
    var skip = state && state.skip;
    if (!skip || !skip.enabled || skip.outroSeconds <= 0) return;
    var dur = Number.isFinite(video.duration) ? video.duration : 0;
    var key = state.episodeIndex + '|' + state.lineIndex;
    if (dur > skip.outroSeconds + 1 && video.currentTime >= skip.outroSeconds && outroHandledFor !== key) {
      outroHandledFor = key;
      if (state.episodeIndex < state.episodeCount - 1) switchPlayer({ episodeIndex: state.episodeIndex + 1 });
      else { video.pause(); setStatus('已跳过片尾（最后一集）。'); }
    }
  }

  function reportProgress(force, useBeacon) {
    if (!token) return;
    var seconds = Number(video.currentTime) || 0;
    var now = Date.now();
    if (!force) {
      if (seconds < 1) return;
      if (Math.abs(seconds - lastSentSeconds) < 3 && now - lastSentAt < 8000) return;
    }
    lastSentAt = now; lastSentSeconds = seconds;
    var payload = JSON.stringify({
      token: token, seconds: seconds,
      duration: Number.isFinite(video.duration) ? video.duration : 0,
      ended: video.ended === true,
      episodeIndex: state ? state.episodeIndex : undefined,
      lineIndex: state ? state.lineIndex : undefined,
      generation: state ? state.generation : undefined
    });
    if (useBeacon && navigator.sendBeacon) {
      try { navigator.sendBeacon('/vod/progress', new Blob([payload], { type: 'application/json' })); return; } catch (e) { }
    }
    try { fetch('/vod/progress', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: payload, keepalive: true }).catch(function () { }); } catch (e) { }
  }

  video.addEventListener('timeupdate', function () {
    if (video.currentTime > 0) { reportProgress(false); checkOutro(); }
  });
  video.addEventListener('playing', function () {
    setBusy(null);
    if (!document.hidden) setStatus('正在播放');
  });
  video.addEventListener('waiting', function () { if (!switching) setStatus('正在缓冲…'); });
  video.addEventListener('loadedmetadata', function () { applySkipRules(); });
  video.addEventListener('pause', function () { reportProgress(true); });
  video.addEventListener('seeked', function () { reportProgress(true); });
  video.addEventListener('ended', function () { reportProgress(true); });
  document.addEventListener('visibilitychange', function () { if (document.hidden) reportProgress(true, true); else refreshSkipState(); });
  window.addEventListener('pagehide', function () { reportProgress(true, true); });
  window.addEventListener('beforeunload', function () { reportProgress(true, true); });

  function destroyHls() {
    if (hls) { try { hls.destroy(); } catch (e) { } hls = null; }
    if (mpegtsPlayer) { try { mpegtsPlayer.destroy(); } catch (e) { } mpegtsPlayer = null; }
  }
  function detectFlvTs(url) {
    if (!url) return '';
    var path = String(url).split('?')[0].toLowerCase();
    if (path.slice(-4) === '.flv') return 'flv';
    if (path.slice(-3) === '.ts') return 'mpegts';
    return '';
  }

  function loadMedia(url, startSeconds) {
    destroyHls();
    retries = 0;
    video.onerror = null;
    skipAppliedFor = '';
    outroHandledFor = '';
    // HTTPS remote page + HTTP source is blocked as mixed content by every browser; go through
    // the same-origin relay right away instead of waiting for a failed direct attempt.
    if (location.protocol === 'https:' && url.slice(0, 7).toLowerCase() === 'http://' && state && state.proxySrc && state.proxySrc !== url) {
      url = state.proxySrc;
      triedProxy = true;
    } else {
      triedProxy = false;
    }
    currentSrc = url;
    video.pause();
    try { video.removeAttribute('src'); video.load(); } catch (e) { }
    function applyStart() {
      if (startSeconds > 0 && Number.isFinite(video.duration) && video.duration > startSeconds + 1) {
        try { video.currentTime = startSeconds; } catch (e) { }
      }
    }
    function onFatal(message) {
      if (!triedProxy && state && state.proxySrc && state.proxySrc !== currentSrc) {
        triedProxy = true;
        setStatus('直连源地址播放失败，尝试通过本地代理重试…');
        loadMedia(state.proxySrc, Number(video.currentTime) || startSeconds || 0);
        return;
      }
      setStatus(message || '视频加载失败。若仍失败，可能是浏览器不支持该视频编码（如 H.265/AC3）或格式，请切换线路/片源，或在 SrcBox 桌面端播放。', true);
    }
    function startNative() {
      video.onerror = function () { onFatal('浏览器无法直接播放该地址，已尝试回退。'); };
      video.src = url;
      video.addEventListener('loadedmetadata', applyStart, { once: true });
      video.play().catch(function () { setStatus('请点击播放按钮开始播放。'); });
    }
    function startWithMpegts(mpegts) {
      try {
        mpegtsPlayer = mpegts.createPlayer({
          type: mediaFlvTs === 'flv' ? 'flv' : 'mpegts',
          url: url,
          isLive: false
        }, { enableWorker: true, enableStashBuffer: true, lazyLoad: false });
        mpegtsPlayer.on(mpegts.Events.ERROR, function (type, detail) {
          if (retries < 1) {
            retries++;
            setStatus('网络波动，正在重试…');
            try { mpegtsPlayer.unload(); mpegtsPlayer.load(); mpegtsPlayer.play(); } catch (e) { onFatal(); }
            return;
          }
          onFatal();
        });
        mpegtsPlayer.attachMediaElement(video);
        video.addEventListener('loadedmetadata', applyStart, { once: true });
        mpegtsPlayer.load();
        var p = mpegtsPlayer.play();
        if (p && p.catch) p.catch(function () { setStatus('请点击播放按钮开始播放。'); });
      } catch (e) {
        onFatal();
      }
    }
    function startWithHls(Hls) {
      hls = new Hls({ startPosition: startSeconds > 0 ? startSeconds : -1, enableWorker: true, lowLatencyMode: false });
      hls.on(Hls.Events.ERROR, function (_, data) {
        if (!data || !data.fatal) return;
        if (retries < 2) {
          retries++;
          setStatus('网络波动，正在重试…');
          if (data.type === Hls.ErrorTypes.NETWORK_ERROR) hls.startLoad();
          else if (data.type === Hls.ErrorTypes.MEDIA_ERROR) hls.recoverMediaError();
          else onFatal();
          return;
        }
        onFatal();
      });
      hls.on(Hls.Events.MANIFEST_PARSED, function () {
        var quality = $('quality');
        if (quality && hls.levels && hls.levels.length > 1) {
          var options = [{ index: -1, label: '自动' }];
          for (var i = 0; i < hls.levels.length; i++) {
            var level = hls.levels[i];
            var label = level.height ? level.height + 'P' : (level.bitrate ? (level.bitrate / 1000000).toFixed(1) + ' Mbps' : '清晰度 ' + (i + 1));
            options.push({ index: i, label: label });
          }
          options.sort(function (a, b) { return b.index - a.index; });
          quality.innerHTML = options.map(function (o) { return '<option value="' + o.index + '">' + o.label + '</option>'; }).join('');
          quality.value = '-1';
          quality.hidden = false;
          quality.onchange = function () { hls.currentLevel = Number(quality.value); };
        }
        video.play().catch(function () { setStatus('请点击播放按钮开始播放。'); });
      });
      hls.loadSource(url);
      hls.attachMedia(video);
    }
    function loadScript(urls, index, onDone) {
      if (index >= urls.length) {
        if (onDone) onDone(false); else startNative();
        return;
      }
      var script = document.createElement('script');
      script.src = urls[index];
      script.onload = function () {
        if (onDone) { onDone(true); return; }
        if (window.Hls && window.Hls.isSupported()) startWithHls(window.Hls);
        else startNative();
      };
      script.onerror = function () { script.remove(); loadScript(urls, index + 1, onDone); };
      document.head.appendChild(script);
    }
    if (mediaFlvTs) {
      loadScript(['/vod/mpegts.js?v=1.8.0'], 0, function (ok) {
        if (ok && window.mpegts && window.mpegts.isSupported()) startWithMpegts(window.mpegts);
        else startNative();
      });
    } else if (video.canPlayType('application/vnd.apple.mpegurl')) { startNative(); }
    else if (url.toLowerCase().indexOf('.m3u8') >= 0 || url.indexOf('/vod/hls/') === 0) {
      loadScript([
        '/vod/hls.js?v=1.5.20',
        'https://cdn.jsdelivr.net/npm/hls.js@1.5.20/dist/hls.min.js',
        'https://unpkg.com/hls.js@1.5.20/dist/hls.min.js'
      ], 0);
    } else { startNative(); }
  }

  async function fetchJson(url, options) {
    var response = await fetch(url, options || {});
    return await response.json();
  }
  async function loadState() {
    if (!token) {
      // Legacy direct parameters still work for manual links.
      var src = params.get('src') || '';
      var start = Number(params.get('start') || 0) || 0;
      var title = params.get('title') || '';
      if (title) { $('title').textContent = title; document.title = 'SrcBox · ' + title; }
      if (src) { setStatus('正在加载视频…'); loadMedia(src, start); }
      else setStatus('播放令牌缺失，请从 SrcBox 重新打开播放。', true);
      return;
    }
    setStatus('正在加载剧集信息…');
    try {
      var res = await fetchJson('/vod/player/state?token=' + encodeURIComponent(token));
      if (!res || !res.ok) { setStatus('播放会话已过期，请返回 SrcBox 重新打开播放。', true); return; }
      state = res.data;
      mediaFlvTs = detectFlvTs(state.src);
      applySkipForm();
      renderOptions();
      updateTitle();
      if (state.src) { setStatus('正在加载视频…'); loadMedia(state.src, Number(state.startSeconds) || 0); }
      else setStatus('未能解析出可播放的地址。', true);
      startSkipPolling();
    } catch (e) {
      setStatus('加载播放信息失败，请检查与 SrcBox 的连接。', true);
    }
  }

  async function switchPlayer(payload) {
    if (!token || !state || switching) return;
    switching = true;
    var keepTime = 0;
    if (payload.lineIndex != null || payload.siteId != null) keepTime = Number(video.currentTime) || 0;
    var oldEpisode = state.episodeIndex;
    $('picker').hidden = true;
    setBusy('正在切换…');
    try {
      var body = Object.assign({ token: token }, payload);
      var res = await fetchJson('/vod/player/switch', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
      if (!res || !res.ok || !res.data) {
        var code = res && res.code;
        var msg = code === 'source_failed' || code === 'resolve_failed' ? '该来源暂时无法解析出播放地址，请换一个片源或线路。' : (code === 'progress_expired' ? '播放会话已过期，请返回重新打开。' : '切换失败，请重试。');
        setStatus(msg, true);
        setBusy(null);
        switching = false;
        return;
      }
      state = res.data.state;
      mediaFlvTs = detectFlvTs(state.src);
      applySkipForm();
      renderOptions();
      updateTitle();
      var startAt = state.episodeIndex === oldEpisode ? keepTime : 0;
      setStatus('正在加载视频…');
      setBusy(null);
      loadMedia(res.data.src, startAt);
    } catch (e) {
      setStatus('切换失败，请检查网络连接。', true);
      setBusy(null);
    } finally {
      switching = false;
    }
  }

  function startSkipPolling() {
    if (skipPollTimer) return;
    skipPollTimer = setInterval(function () {
      if (document.hidden || !state || !token) return;
      refreshSkipState();
    }, 4000);
  }
  async function refreshSkipState() {
    if (!state || !token) return;
    try {
      var res = await fetchJson('/vod/player/skip?token=' + encodeURIComponent(token));
      if (!res || !res.ok || !res.data || !res.data.skip) return;
      var next = res.data.skip;
      var cur = state.skip || { enabled: false, introSeconds: 0, outroSeconds: 0 };
      if (next.enabled === cur.enabled && next.introSeconds === cur.introSeconds && next.outroSeconds === cur.outroSeconds) return;
      state.skip = next;
      if ($('skipModal').hidden) applySkipForm();
      applySkipRules();
    } catch (e) { }
  }

  async function saveSkip() {
    if (!token) return;
    var enabled = $('skipEnabled').checked;
    var intro = Math.round(Number($('skipIntro').value) || 0);
    var outro = Math.round(Number($('skipOutro').value) || 0);
    var err = $('skipError');
    if (intro < 0 || intro > 600 || outro < 0 || outro > 600) { err.textContent = '片头/片尾必须是 0-600 的整数秒。'; err.hidden = false; return; }
    if (outro > 0 && intro >= outro) { err.textContent = '片头结束位置必须小于片尾开始位置。'; err.hidden = false; return; }
    try {
      var res = await fetchJson('/vod/player/skip', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ token: token, enabled: enabled, introSeconds: intro, outroSeconds: outro })
      });
      if (!res || !res.ok) {
        err.textContent = '保存失败，请稍后重试。'; err.hidden = false; return;
      }
      state.skip = res.data.skip;
      applySkipForm();
      skipAppliedFor = '';
      applySkipRules();
      $('skipModal').hidden = true;
      setStatus('跳过片头片尾设置已保存，并已同步到播放器端。');
    } catch (e) {
      err.textContent = '保存失败，请检查网络连接。'; err.hidden = false;
    }
  }

  $('openPicker').addEventListener('click', function () { renderOptions(); $('picker').hidden = false; });
  $('openSkip').addEventListener('click', function () { refreshSkipState().then(function () { applySkipForm(); $('skipModal').hidden = false; }); });
  document.querySelectorAll('[data-close]').forEach(function (btn) {
    btn.addEventListener('click', function () { $(btn.getAttribute('data-close')).hidden = true; });
  });
  $('picker').addEventListener('click', function (event) { if (event.target === $('picker')) $('picker').hidden = true; });
  $('skipModal').addEventListener('click', function (event) { if (event.target === $('skipModal')) $('skipModal').hidden = true; });
  $('sourceOptions').addEventListener('click', function (event) {
    var btn = event.target.closest('[data-source]'); if (!btn || !state) return;
    var siteId = btn.getAttribute('data-source');
    if (siteId === state.sourceId) { $('picker').hidden = true; return; }
    switchPlayer({ siteId: siteId, lineIndex: 0, episodeIndex: state.episodeIndex });
  });
  $('lineOptions').addEventListener('click', function (event) {
    var btn = event.target.closest('[data-line]'); if (!btn || !state) return;
    var line = Number(btn.getAttribute('data-line'));
    if (line === state.lineIndex) { $('picker').hidden = true; return; }
    switchPlayer({ lineIndex: line, episodeIndex: state.episodeIndex });
  });
  $('episodeOptions').addEventListener('click', function (event) {
    var btn = event.target.closest('[data-episode]'); if (!btn || !state) return;
    var episode = Number(btn.getAttribute('data-episode'));
    if (episode === state.episodeIndex) { $('picker').hidden = true; return; }
    switchPlayer({ episodeIndex: episode });
  });
  $('prevEp').addEventListener('click', function () { if (state && state.episodeIndex > 0) switchPlayer({ episodeIndex: state.episodeIndex - 1 }); });
  $('nextEp').addEventListener('click', function () { if (state && state.episodeIndex < state.episodeCount - 1) switchPlayer({ episodeIndex: state.episodeIndex + 1 }); });
  $('skipSave').addEventListener('click', saveSkip);
  $('skipCancel').addEventListener('click', function () { applySkipForm(); $('skipModal').hidden = true; });

  loadState();
})();
