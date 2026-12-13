/* SrcBox v4 · VOD acquisition mockups.
   One shell, six scenes: ?scene=live-collapsed | live-expanded | detail | playing | settings | drawer-tab
   All posters / video frames are pure CSS placeholders — no real artwork. */

const ICONS = {
  search: '<circle cx="6.8" cy="6.8" r="4.3"/><path d="M10 10l3.4 3.4"/>',
  chevdown: '<path d="M4.5 6.5 8 10l3.5-3.5"/>',
  chevup: '<path d="M4.5 9.5 8 6l3.5 3.5"/>',
  chevright: '<path d="M6.5 4.5 10 8l-3.5 3.5"/>',
  close: '<path d="M4.5 4.5l7 7M11.5 4.5l-7 7"/>',
  min: '<path d="M3.5 8.2h9"/>',
  max: '<rect x="4" y="4" width="8" height="8" rx="1"/>',
  play: '<path d="M5 3.4 12.6 8 5 12.6z" fill="currentColor" stroke="none"/>',
  pause: '<rect x="4.6" y="3.4" width="2.6" height="9.2" rx=".6" fill="currentColor" stroke="none"/><rect x="8.8" y="3.4" width="2.6" height="9.2" rx=".6" fill="currentColor" stroke="none"/>',
  stop: '<rect x="4.2" y="4.2" width="7.6" height="7.6" rx="1" fill="currentColor" stroke="none"/>',
  rew: '<path d="M7.6 4.2 3.4 8l4.2 3.8z" fill="currentColor" stroke="none"/><path d="M12.6 4.2 8.4 8l4.2 3.8z" fill="currentColor" stroke="none"/>',
  ffwd: '<path d="M8.4 4.2 12.6 8 8.4 11.8z" fill="currentColor" stroke="none"/><path d="M3.4 4.2 7.6 8l-4.2 3.8z" fill="currentColor" stroke="none"/>',
  prev: '<path d="M4 4v8"/><path d="M12.5 4.4 6.8 8l5.7 3.6z" fill="currentColor" stroke="none"/>',
  next: '<path d="M12 4v8"/><path d="M3.5 4.4 9.2 8l-5.7 3.6z" fill="currentColor" stroke="none"/>',
  volume: '<path d="M3.4 6.2h2.2L8.6 4v8L5.6 9.8H3.4z"/><path d="M10.8 5.8a3.2 3.2 0 0 1 0 4.4"/><path d="M12.4 4.4a5.4 5.4 0 0 1 0 7.2"/>',
  full: '<path d="M3.6 6.2V3.6h2.6M12.4 6.2V3.6h-2.6M3.6 9.8v2.6h2.6M12.4 9.8v2.6h-2.6"/>',
  list: '<path d="M3.4 4.6h9.2M3.4 8h9.2M3.4 11.4h9.2"/>',
  film: '<rect x="2.8" y="3.8" width="10.4" height="8.4" rx="1"/><path d="M5.4 3.8v8.4M10.6 3.8v8.4M2.8 8h10.4"/>',
  star: '<path d="M8 2.9l1.55 3.2 3.5.5-2.55 2.45.6 3.5L8 10.9l-3.1 1.65.6-3.5L2.95 6.6l3.5-.5z" fill="currentColor" stroke="none"/>',
  plus: '<path d="M8 3.6v8.8M3.6 8h8.8"/>',
  gear: '<circle cx="8" cy="8" r="2.1"/><path d="M8 2.6v1.5M8 11.9v1.5M2.6 8h1.5M11.9 8h1.5M4.2 4.2l1 1M10.8 10.8l1 1M11.8 4.2l-1 1M5.2 10.8l-1 1"/>',
  ext: '<path d="M9.4 3.4h3.2v3.2"/><path d="M12.6 3.4 7.4 8.6"/><path d="M11.6 9.6v2.4a1 1 0 0 1-1 1H4.4a1 1 0 0 1-1-1V5.8a1 1 0 0 1 1-1h2.4"/>',
  tv: '<rect x="2.6" y="4" width="10.8" height="7.2" rx="1"/><path d="M6 13.4h4"/>',
  chk: '<path d="M3.6 8.4 6.4 11 12.4 5"/>',
  info: '<circle cx="8" cy="8" r="5.4"/><path d="M8 7.2v3.4M8 5.4v.1"/>',
  clock: '<circle cx="8" cy="8" r="5.4"/><path d="M8 5.2V8l2 1.4"/>',
  folder: '<path d="M2.8 5.2h3.4l1.2 1.4h4.8v5.6a1 1 0 0 1-1 1H3.8a1 1 0 0 1-1-1z"/>',
  down: '<path d="M8 3.6v6.8M5 8.4 8 11.4 11 8.4M3.6 12.6h8.8"/>',
};

const I = (n, s = 15) =>
  `<svg width="${s}" height="${s}" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.35" stroke-linecap="round" stroke-linejoin="round">${ICONS[n] || ''}</svg>`;

/* ---------------- data ---------------- */

const PROGRAMS = [
  ['00:00', '专题', '回看'],
  ['00:30', '今日焦点', '回看'],
  ['01:00', '今日一线', '回看'],
  ['01:45', '老广的味道', '回看'],
  ['02:05', '今日关注', '回看'],
  ['05:40', '社会纵横', '回看'],
  ['06:00', '乡村振兴', '回看'],
  ['06:30', '广东新闻联播', 'LIVE'],
  ['07:20', '广东新闻', '回看'],
  ['08:00', '今日关注', '预约'],
  ['08:30', '广东新闻联播', '预约'],
  ['09:30', '今日一线', '预约'],
  ['10:00', '正点播报', '预约'],
  ['10:30', '专题', '预约'],
];

const CHANNELS = [
  ['广东卫视', '广东广播电视台 · 上午剧场《珠江人家》', '粤卫', '4K', true],
  ['广东珠江', '广东电视台 · 体育频道劳动节', '珠江', ''],
  ['广东新闻', '广东广播电视台 · 专题', '新闻', ''],
  ['广东民生', '广东电视台 · 哈尔滨1944', '民生', ''],
  ['广东体育', '广东电视台 · 粤港澳赛事直播', '体育', ''],
  ['经济科教', '广东电视台 · 上午财经直播', '科教', ''],
  ['大湾区卫视', '广东电视台 · 追剧迷城：72 家房客', '湾区', ''],
  ['广东影视', '广东电视台 · 冰虫宝贝', '影视', ''],
  ['广东少儿', '广东电视台 · 动画大冒险', '少儿', ''],
  ['嘉佳卡通', '广东电视台 · 动画大冒险', '嘉佳', ''],
  ['南方购物精选', '广东电视台 · 湘南古村七十码', '购物', ''],
  ['南方卫视', '广东电视台 · 生活广角', '南方', ''],
];

const SEARCH_RESULTS = [
  { t: '星际穿越', y: '2014', meta: '科幻 · 冒险 · 169 分钟', src: 3, pri: 1, tone: ['#1c3040', '#0b1219', '#060809'], q: 'HD' },
  { t: '星际迷航：发现号', y: '2024', meta: '剧集 · 3 季 · 更至 10 集', src: 2, pri: 1, tone: ['#242038', '#120f1c', '#07060b'], q: '4K' },
  { t: '星际之门', y: '2009', meta: '剧集 · 10 季 · 已完结', src: 1, pri: 0, tone: ['#2c2a1e', '#141310', '#080807'], q: '1080P' },
  { t: '星际特工：千星之城', y: '2017', meta: '科幻 · 动作 · 137 分钟', src: 2, pri: 0, tone: ['#3a2530', '#180f14', '#090608'], q: '4K' },
  { t: '星际探索', y: '2019', meta: '科幻 · 剧情 · 123 分钟', src: 1, pri: 0, tone: ['#1e2a35', '#0d141a', '#06090c'], q: '1080P' },
  { t: '星际传奇', y: '2000', meta: '动作 · 科幻 · 111 分钟', src: 2, pri: 0, tone: ['#282038', '#130f1b', '#07060a'], q: 'HD' },
  { t: '星际大争霸', y: '2004', meta: '剧集 · 4 季 · 已完结', src: 2, pri: 0, tone: ['#3a3226', '#1a150e', '#0a0805'], q: '4K' },
];

const EPISODES = Array.from({ length: 30 }, (_, i) => i + 1);

/* ---------------- pieces ---------------- */

function titleBar() {
  return `
  <div class="titlebar">
    <div class="brand"><span class="logo">源</span>源匣 (SrcBox) <span class="chev">${I('chevdown', 12)}</span></div>
    <div class="tb-spacer"></div>
    <div class="winbtn">${I('min', 14)}</div>
    <div class="winbtn">${I('max', 12)}</div>
    <div class="winbtn close">${I('close', 14)}</div>
  </div>`;
}

function epgPanel() {
  const rows = PROGRAMS.map(([t, name, act]) => {
    const now = act === 'LIVE';
    const btn = now
      ? '<span class="mini live">直播</span>'
      : act === '预约'
        ? '<span class="mini">预约</span>'
        : '<span class="mini">回看</span>';
    return `<div class="prog${now ? ' now' : ''}">
      <div class="t">${t}</div>
      <div><div class="p">${name}</div></div>
      <div>${btn}</div>
    </div>`;
  }).join('');
  return `
  <aside class="epg">
    <div class="epg-head">
      <div class="epg-title"><span>节目指南</span><span class="back">${I('chevright', 13)}</span></div>
      <div class="epg-chan"><b>广东新闻</b><span style="color:#777">·</span><span>2026-12-13 周六</span></div>
      <div class="date-row">
        <div class="date">前一天</div>
        <div class="date today">今天</div>
        <div class="date">后一天</div>
      </div>
    </div>
    <div class="prog-list">${rows}</div>
  </aside>`;
}

function channelRow([name, sub, lg, badge, star], i) {
  const cls = ['', 'a', 'b', 'c'][i % 3];
  return `<div class="chan${name === '广东新闻' ? ' sel' : ''}">
    <div class="idx">${i + 1}</div>
    <div>
      <div class="nm"><b>${name}</b></div>
      <div class="sub">${badge ? `<span class="badge4k">${badge}</span>` : ''}${sub}</div>
    </div>
    <div class="star">${I('star', 12)}</div>
    <div class="lg ${cls}">${lg}</div>
  </div>`;
}

function drawerChannels() {
  return `
  <aside class="drawer">
    <div class="drawer-head"><span class="drawer-title">频道列表</span><span style="color:#8a8a8a">${I('chevright', 14)}</span></div>
    <div class="drawer-tabs">
      <div class="dtab active">所有频道</div><div class="dtab">分组</div><div class="dtab">播放记录</div>
      <div class="dtab">录制</div><div class="dtab">收藏</div>
    </div>
    <div class="drawer-tools">
      <div class="input">${I('search', 13)}<span>搜索频道</span></div>
      <div class="chan-src"><span class="chip">DG ${I('chevdown', 10)}</span></div>
      <span style="font-size:11px;color:#8fb6dd">刷新</span>
    </div>
    <div class="chan-count">共 203 个频道</div>
    <div class="chan-list">${CHANNELS.map(channelRow).join('')}</div>
  </aside>`;
}

function drawerVod() {
  const rows = SEARCH_RESULTS.slice(0, 5).map((r) => `
    <div class="vod-row">
      <div class="th" style="background:linear-gradient(150deg,${r.tone[0]},${r.tone[1]})">
        <span class="q">${r.q}</span>${I('film', 16)}
      </div>
      <div>
        <div class="nm">${r.t}</div>
        <div class="mt">${r.y} · ${r.meta.split(' · ')[0]} · 共 ${r.src} 源</div>
        <div class="bg">${r.pri ? '<span class="badge primary">主源</span>' : ''}<span class="badge src">${r.src} 源</span></div>
      </div>
    </div>`).join('');
  return `
  <aside class="drawer">
    <div class="drawer-head"><span class="drawer-title">频道列表</span><span style="color:#8a8a8a">${I('chevright', 14)}</span></div>
    <div class="drawer-tabs">
      <div class="dtab">所有频道</div><div class="dtab">分组</div><div class="dtab">播放记录</div>
      <div class="dtab">录制</div><div class="dtab">收藏</div><div class="dtab active">点播</div>
    </div>
    <div class="drawer-tools">
      <div class="input focus">${I('search', 13)}<span class="val">星际</span><span class="caret"></span><span class="clear">${I('close', 11)}</span></div>
    </div>
    <div class="drawer-tools" style="padding-top:0">
      <span class="chip primary">${I('star', 10)} 主源 · 巨量资源站 ${I('chevdown', 10)}</span>
      <span class="chip">全部源 <span class="cnt">3</span></span>
    </div>
    <div class="chan-count">共 7 条结果 · 3 个采集站</div>
    <div class="vod-list" style="flex:1;min-height:0;overflow:hidden">${rows}</div>
    <div style="padding:10px 14px;border-top:1px solid #333;font-size:11px;color:#7d7d7d">
      资源来自你添加的采集站 · <span style="color:#8fb6dd">管理采集站</span>
    </div>
  </aside>`;
}

function videoLive(opts = {}) {
  return `
  <div class="video">
    <div class="ph"></div>
    <div class="now-overlay"><span class="dot"></span>广东新闻 · 正在播出 <span class="tag">LIVE</span></div>
    <div class="stage-label"><b>直播画面</b>示意占位 · 实际由 mpv 渲染</div>
  </div>`;
}

function videoVod() {
  return `
  <div class="video">
    <div class="ph" style="filter:hue-rotate(190deg) saturate(.7)"></div>
    <div class="now-overlay"><span class="tag" style="background:#1d4d6b">点播</span>三体 · 第 05 集<span style="color:#9fb0bd">· 共 30 集</span></div>
    <div class="stage-label"><b>点播画面</b>示意占位 · 内置 mpv 直连智能 M3U8</div>
    <div class="vod-overlay">
      <span class="pill">巨量资源站 · 智能线路</span>
      <span class="pill">1080P · H.264</span>
      <span class="pill">无缓存</span>
    </div>
  </div>`;
}

function dockCollapsed() {
  return `
  <div class="dock collapsed">
    <div class="dock-name">${I('film', 15)}点播资源</div>
    <div class="input" style="width:318px">${I('search', 13)}<span>搜索电影、剧集、综艺…</span></div>
    <span class="chip primary">${I('star', 10)} 主源 · 巨量资源站 ${I('chevdown', 10)}</span>
    <div class="grow"></div>
    <span class="dock-sub">3 个采集站</span>
    <span class="btn ghost small">${I('chevup', 12)} 展开</span>
  </div>`;
}

function resultCard(r, i) {
  const hover = i === 0 ? ' hover' : '';
  return `
  <div class="card${hover}">
    <div class="poster" style="background-image:radial-gradient(120% 70% at 12% 6%, rgba(255,255,255,.16), rgba(255,255,255,0) 55%),linear-gradient(160deg,${r.tone[0]},${r.tone[1]} 62%,${r.tone[2]})">
      <span class="ptag">${r.q}</span>
      <div class="ptitle">${r.t}</div>
      ${i === 0 ? `<div class="hoverbar"><span class="btn tiny primary">${I('play', 10)} 播放</span><span class="btn tiny ghost">详情</span></div>` : ''}
    </div>
    <div class="cname"><b>${r.t}</b><span>${r.y}</span></div>
    <div class="cmeta">${r.meta}</div>
    <div class="cbadges">
      ${r.pri ? '<span class="badge primary">主源</span>' : ''}
      <span class="badge src">${r.src} 源</span>
    </div>
  </div>`;
}

function dockExpanded() {
  return `
  <div class="dock expanded">
    <div class="dock-bar">
      <div class="dock-name">${I('film', 15)}点播资源</div>
      <div class="input focus" style="width:320px">${I('search', 13)}<span class="val">星际</span><span class="caret"></span><span class="clear">${I('close', 11)}</span></div>
      <span class="chip primary">${I('star', 10)} 主源 · 巨量资源站 ${I('chevdown', 10)}</span>
      <span class="chip"><span class="sw sm"></span>仅显示主源</span>
      <div class="grow"></div>
      <span class="btn ghost small">${I('chevdown', 12)} 收起</span>
    </div>
    <div class="dock-body">
      <div class="dock-filters">
        <span class="chip active">全部源 <span class="cnt">3</span></span>
        <span class="chip primary">${I('star', 9)} 巨量资源站</span>
        <span class="chip">星河影库</span>
        <span class="chip">枫叶影视</span>
        <div class="right">
          <span class="res-count">共 7 条结果</span>
          <span class="sort">排序：最近更新 ${I('chevdown', 10)}</span>
        </div>
      </div>
      <div class="results">${SEARCH_RESULTS.map(resultCard).join('')}</div>
      <div class="dock-foot">
        <span>采集内容由你添加的第三方站点提供，SrcBox 仅在本机聚合与播放，不存储影视文件。</span>
        <div class="grow"></div>
        <span class="link">管理采集站 →</span>
      </div>
    </div>
  </div>`;
}

function dockPlaying() {
  return `
  <div class="dock playing">
    <div class="play-strip">
      <span class="tag">点播</span>
      <div class="now">正在播放 <b>三体</b> · 第 05 集<span class="hint">巨量资源站 · 智能线路 · 下一集已预取</span></div>
      <div class="grow"></div>
      <span class="btn ghost small">${I('list', 12)} 选集</span>
      <span class="btn ghost small">${I('next', 11)} 下一集</span>
      <span class="btn ghost small">${I('ext', 12)}</span>
      <span class="btn small">${I('chevdown', 11)} 返回直播</span>
    </div>
  </div>`;
}

function transport(kind = 'live') {
  if (kind === 'live') {
    return `
    <div class="transport">
      <div class="progress"><div class="played" style="width:96%"></div><div class="knob" style="left:96%"></div></div>
      <div class="transport-row">
        <div class="tb-left">
          <span class="live-badge"><span class="dot" style="width:6px;height:6px;border-radius:50%;background:#ff453a"></span>直播</span>
          <span class="ctl">${I('pause', 15)}</span>
          <span class="ctl">${I('stop', 13)}</span>
          <span class="ctl">${I('rew', 15)}</span>
          <span class="ctl">${I('ffwd', 15)}</span>
          <span class="time">0:13 <span class="dim">/ 0:14</span></span>
        </div>
        <div class="tb-right">
          <span class="meta-chip">HW·D3D11VA</span>
          <span class="meta-chip">H.264</span>
          <span class="meta-chip">MP3</span>
          <span class="meta-chip">FHD</span>
          <span class="meta-chip">50 fps</span>
          <span style="font-size:11px;color:#ccc">1.0x</span>
          <span class="ctl">${I('volume', 15)}</span>
          <span class="ctl">${I('gear', 15)}</span>
          <span class="ctl">${I('full', 15)}</span>
          <span class="ctl">${I('list', 15)}</span>
        </div>
      </div>
    </div>`;
  }
  return `
  <div class="transport">
    <div class="progress">
      <div class="buf" style="width:58%"></div>
      <div class="played" style="width:42%"></div>
      <div class="knob" style="left:42%"></div>
    </div>
    <div class="transport-row">
      <div class="tb-left">
        <span class="chip" style="height:22px;font-size:10px;border-color:#2b6b92;background:#17324b;color:#d9f2ff">点播</span>
        <span class="ctl">${I('prev', 15)}</span>
        <span class="ctl">${I('pause', 15)}</span>
        <span class="ctl">${I('stop', 13)}</span>
        <span class="ctl">${I('next', 15)}</span>
        <span class="time">0:18:42 <span class="dim">/ 0:45:00</span></span>
      </div>
      <div class="tb-right">
        <span class="meta-chip">1080P</span>
        <span class="meta-chip">H.264</span>
        <span style="font-size:11px;color:#ccc">1.0x</span>
        <span class="ctl">${I('volume', 15)}</span>
        <span class="ctl">${I('full', 15)}</span>
        <span class="btn small">${I('chevdown', 11)} 返回直播</span>
      </div>
    </div>
  </div>`;
}

function shell({ video = 'live', dock = 'collapsed', drawer = 'channels', dim = false, extra = '' } = {}) {
  const v = video === 'vod' ? videoVod() : videoLive();
  const d = dock === 'expanded' ? dockExpanded() : dock === 'playing' ? dockPlaying() : dock === 'none' ? '' : dockCollapsed();
  const dr = drawer === 'vod' ? drawerVod() : drawerChannels();
  const t = transport(video === 'vod' ? 'vod' : 'live');
  return `
  <div class="app${dim ? ' is-dim' : ''}">
    ${titleBar()}
    <div class="shell">
      ${epgPanel()}
      <main class="center">${v}${d}${t}</main>
      ${dr}
    </div>
    ${extra}
  </div>`;
}

/* ---------------- scenes ---------------- */

function sceneLiveCollapsed() {
  return shell({ dock: 'collapsed' });
}

function sceneLiveExpanded() {
  return shell({ dock: 'expanded' });
}

function scenePlaying() {
  return shell({ video: 'vod', dock: 'playing', drawer: 'channels' });
}

function sceneDrawerTab() {
  return shell({ dock: 'none', drawer: 'vod' });
}

function sceneDetail() {
  const eps = EPISODES.map((n) =>
    `<div class="ep${n === 5 ? ' active' : ''}${n > 5 ? '' : ''}">${String(n).padStart(2, '0')}</div>`).join('');
  const win = `
  <div class="overlay">
    <div class="window detail">
      <div class="win-head">
        <span class="wt">点播详情</span>
        <span class="grow"></span>
        <span style="color:#9a9a9a">${I('close', 14)}</span>
      </div>
      <div class="detail-body">
        <div>
          <div class="detail-poster" style="background-image:radial-gradient(120% 70% at 12% 6%, rgba(255,255,255,.18), rgba(255,255,255,0) 55%),linear-gradient(160deg,#2b4150,#16232c 55%,#0b1116)">
            <span class="ptag" style="position:absolute;left:10px;top:10px;font-size:10px;color:#e9eef2;background:rgba(0,0,0,.5);border:1px solid rgba(255,255,255,.16);border-radius:2px;padding:0 4px;line-height:15px">4K</span>
            <div class="ptitle">三体</div>
          </div>
          <div class="facts">
            <b>导演</b><span>杨磊</span>
            <b>主演</b><span>张鲁一 / 于和伟</span>
            <b>类型</b><span>科幻 · 悬疑</span>
            <b>地区</b><span>中国大陆</span>
            <b>更新</b><span>全 30 集</span>
            <b>来源</b><span style="color:#b9e9c9">巨量资源站（主源）</span>
          </div>
        </div>
        <div class="detail-main">
          <div class="detail-title"><h1>三体</h1><span class="score">9.1</span><span class="badge src">剧集</span><span class="badge">4K</span></div>
          <div class="detail-meta"><span>2023</span><span>·</span><span>全 30 集</span><span>·</span><span>每集 45 分钟</span><span>·</span><span>更新至第 30 集</span></div>
          <div class="desc">纳米科学家汪淼进入《三体》游戏，在倒计时与宇宙闪烁之间，被迫加入一个试图揭开三体文明真相的秘密组织；他与刑警史强一起，在现实与游戏之间寻找答案。</div>

          <div class="sect">
            <div class="sect-h"><span>播放来源</span><span class="line"></span><span style="color:#7d7d7d;font-size:10px">同一条目自动聚合多个采集站，主源优先</span></div>
            <div class="src-tabs">
              <div class="src-tab active"><span class="star">${I('star', 10)}</span>巨量资源站 · 主源<span style="color:#7a93a8;font-size:10px">30 集</span></div>
              <div class="src-tab">星河影库<span style="color:#7a93a8;font-size:10px">30 集</span></div>
              <div class="src-tab">枫叶影视<span style="color:#7a93a8;font-size:10px">24 集</span></div>
            </div>
            <div class="lines">
              <div class="line-chip active">智能线路（M3U8 · 内置播放器）</div>
              <div class="line-chip">备用线路 2</div>
              <div class="line-chip">播放器页（浏览器打开）</div>
            </div>
          </div>

          <div class="sect">
            <div class="sect-h"><span>选集</span><span class="line"></span><span style="color:#7d7d7d;font-size:10px">上次看到第 05 集</span></div>
            <div class="eps">${eps}</div>
          </div>

          <div class="detail-actions">
            <span class="btn primary">${I('play', 13)} 播放第 05 集</span>
            <span class="btn">${I('ext', 12)} 在巨量播放器打开</span>
            <span class="btn ghost">${I('folder', 12)} 加入收藏</span>
            <span class="grow"></span>
            <span class="btn ghost small">${I('clock', 12)} 刷新来源</span>
          </div>
          <div class="detail-note"><b>播放说明：</b>默认使用内置 mpv 直连采集站返回的智能 M3U8；线路失效时按采集站顺序自动切换。<br>采集站由其运营方提供内容，SrcBox 不内置站点、不代理媒体流、不存储影视文件。</div>
        </div>
      </div>
    </div>
  </div>`;
  return shell({ dock: 'expanded', dim: true, extra: win });
}

function sceneSettings() {
  const nav = [
    ['tv', '应用'], ['film', '视频'], ['volume', '声音'], ['play', '播放'], ['list', '频道'],
    ['clock', '录制'], ['gear', '网络'], ['ext', '远程控制'], ['search', '点播'], ['info', '关于'],
  ].map(([ic, label]) => `<div class="nav-item${label === '点播' ? ' active' : ''}">${I(ic, 14)}${label}</div>`).join('');

  const siteRow = (on, name, url, fmt, pri) => `
    <div class="st-row">
      <div><span class="sw${on ? ' on' : ''}"></span></div>
      <div class="nm">${name}</div>
      <div class="url">${url}</div>
      <div style="color:#b9b9b9">${fmt}</div>
      <div>${pri ? '<span class="badge primary">主源</span>' : '<span style="color:#6f6f6f">—</span>'}</div>
      <div class="ops">
        <span>上移</span><span>下移</span><span>测试</span><span class="on">编辑</span>
      </div>
    </div>`;

  const win = `
  <div class="overlay">
    <div class="window settings">
      <div class="win-head"><span class="wt">设置</span><span class="grow"></span><span style="color:#9a9a9a">${I('close', 14)}</span></div>
      <div class="set-body">
        <div class="set-nav">${nav}</div>
        <div class="set-main">
          <div class="set-title">点播资源</div>
          <div class="set-sub">添加 AppleCMS 采集站（JSON / XML / RSS），在播放器下方聚合搜索点播内容。SrcBox 只做本地索引与播放，不内置站点、不存储任何影视文件。</div>

          <div class="set-sect">
            <div class="set-sect-head"><span>采集站</span><span class="line"></span><span class="hint">上移 / 下移 = 搜索与播放优先级</span></div>
            <div class="site-table">
              <div class="st-row head"><div>启用</div><div>名称</div><div>接口地址</div><div>协议</div><div>主源</div><div style="text-align:right">操作</div></div>
              ${siteRow(true, '巨量资源站', 'https://api.juliang.live/api/provide/vod', 'JSON', true)}
              ${siteRow(true, '星河影库', 'https://api.example-vod.com/api.php/provide/vod', 'XML', false)}
              ${siteRow(true, '枫叶影视', 'https://rss.example-film.cn/feed/vod', 'RSS', false)}            </div>
            <div style="display:flex;align-items:center;gap:8px;margin-top:8px">
              <span class="btn small">${I('plus', 12)} 添加采集站</span>
              <span class="btn ghost small">从链接导入</span>
              <span class="btn ghost small">${I('down', 12)} 导出配置</span>
              <span style="margin-left:auto;font-size:11px;color:#7d7d7d">未启用任何站点时，资源坞不会出现</span>
            </div>
          </div>

          <div class="set-sect">
            <div class="set-sect-head"><span>显示</span><span class="line"></span></div>
            <div class="field-row"><span>启用点播资源坞</span><div class="ctl-cell"><span class="sw on"></span><span style="font-size:11px;color:#8a8a8a">显示在播放器下方，可随时收起为 44px 工具条</span></div></div>
            <div class="field-row"><span>显示位置</span><div class="ctl-cell"><span class="select">底部资源坞（播放器下方）${I('chevdown', 11)}</span></div></div>
            <div class="field-row"><span>每页结果条数</span><div class="ctl-cell"><span class="select" style="min-width:120px">20 ${I('chevdown', 11)}</span></div></div>
            <div class="field-row"><span>默认展开资源坞</span><div class="ctl-cell"><span class="sw"></span><span style="font-size:11px;color:#8a8a8a">关闭时保持 44px 工具条，输入关键词自动展开</span></div></div>
            <div class="field-row"><span>仅显示主源</span><div class="ctl-cell"><span class="sw"></span><span style="font-size:11px;color:#8a8a8a">只列主源站点的结果，不把同名条目合并</span></div></div>
            <div class="field-row"><span>结果排序</span><div class="ctl-cell"><span class="select" style="min-width:150px">最近更新 ${I('chevdown', 11)}</span></div></div>
          </div>

          <div class="set-sect">
            <div class="set-sect-head"><span>播放</span><span class="line"></span></div>
            <div class="field-row"><span>默认播放方式</span><div class="ctl-cell"><span class="select">内置播放器 · 智能 M3U8 ${I('chevdown', 11)}</span></div></div>
            <div class="field-row"><span>线路失败自动切源</span><div class="ctl-cell"><span class="sw on"></span><span style="font-size:11px;color:#8a8a8a">按采集站顺序回退，最多尝试 3 个源</span></div></div>
            <div class="field-row"><span>请求超时</span><div class="ctl-cell"><span class="select" style="min-width:110px">8 秒 ${I('chevdown', 11)}</span></div></div>
            <div class="field-row"><span>播放器页打开方式</span><div class="ctl-cell"><span class="select" style="min-width:170px">系统默认浏览器 ${I('chevdown', 11)}</span></div></div>
          </div>

          <div class="legal">采集站内容由其运营方提供。请只添加你信任的站点，并自行确认使用场景的合法性；SrcBox 不提供、不缓存、不分发影视文件，也不绕过任何站点的播放限制。</div>
        </div>
      </div>
      <div class="set-foot"><span class="btn ghost small">恢复默认</span><span class="grow"></span><span class="btn ghost small">取消</span><span class="btn primary small">完成</span></div>
    </div>
  </div>`;
  return shell({ dock: 'expanded', dim: true, extra: win });
}

/* ---------------- boot ---------------- */

const SCENES = {
  'live-collapsed': sceneLiveCollapsed,
  'live-expanded': sceneLiveExpanded,
  detail: sceneDetail,
  playing: scenePlaying,
  settings: sceneSettings,
  'drawer-tab': sceneDrawerTab,
};

const scene = new URLSearchParams(location.search).get('scene') || 'live-collapsed';
document.getElementById('root').innerHTML = (SCENES[scene] || sceneLiveCollapsed)();
