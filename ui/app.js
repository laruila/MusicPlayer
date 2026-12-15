(function () {
  'use strict';

  var $ = function (id) { return document.getElementById(id); };
  var audio = $('audio');
  var native = (window.chrome && window.chrome.webview) ? window.chrome.webview : null;

  var LS = {
    favs: 'lm.favs', lastPath: 'lm.lastPath', lastPos: 'lm.lastPos', volume: 'lm.volume',
    loop: 'lm.loop', sort: 'lm.sort', layout: 'lm.layout', nowHidden: 'lm.nowHidden'
  };

  function readLS(key, fallback) {
    try { var v = localStorage.getItem(key); return v === null ? fallback : JSON.parse(v); }
    catch (e) { return fallback; }
  }
  function writeLS(key, value) {
    try { localStorage.setItem(key, JSON.stringify(value)); } catch (e) { }
  }

  var state = {
    songs: [],
    byId: {},
    roots: [],
    view: { kind: 'all', value: '', label: '全部歌曲' },
    history: [],
    search: '',
    sort: readLS(LS.sort, 'default'),
    layout: readLS(LS.layout, 'list'),
    currentId: null,
    queue: [],
    queuePos: -1,
    favs: {},
    loop: readLS(LS.loop, 'list'),
    volume: readLS(LS.volume, 80),
    muted: false,
    lrc: [],
    lrcIndex: -1,
    ready: false,
    scanning: false,
    lastScan: 0,
    pollTimer: null,
    loadSeq: 0,
    seeking: false,
    mode: 'normal',
    lastCoverError: {}
  };

  var favArray = readLS(LS.favs, []);
  if (Object.prototype.toString.call(favArray) === '[object Array]') {
    favArray.forEach(function (p) { state.favs[p] = true; });
  }

  /* ---------------- 基础工具 ---------------- */

  function esc(s) {
    return String(s == null ? '' : s).replace(/&/g, '&amp;').replace(/</g, '&lt;')
      .replace(/>/g, '&gt;').replace(/"/g, '&quot;');
  }

  function fmtTime(sec) {
    if (!isFinite(sec) || sec < 0) return '0:00';
    sec = Math.floor(sec);
    var m = Math.floor(sec / 60), s = sec % 60;
    return m + ':' + (s < 10 ? '0' : '') + s;
  }

  function hue(text) {
    var h = 0, s = String(text || '');
    for (var i = 0; i < s.length; i++) h = (h * 31 + s.charCodeAt(i)) % 360;
    return h;
  }

  function gradient(text) {
    var h = hue(text);
    return 'linear-gradient(135deg, hsl(' + h + ', 24%, 31%), hsl(' + ((h + 42) % 360) + ', 22%, 14%))';
  }

  function albumKey(s) { return s.artist + '\u0001' + s.album; }

  function fmtSize(n) {
    if (!n) return '';
    if (n > 1024 * 1024) return (n / 1048576).toFixed(1) + ' MB';
    return Math.round(n / 1024) + ' KB';
  }

  function toast(msg) {
    var t = $('toast');
    t.textContent = msg;
    t.classList.add('show');
    clearTimeout(toast.timer);
    toast.timer = setTimeout(function () { t.classList.remove('show'); }, 2200);
  }

  function post(type, payload) {
    if (!native) return;
    var m = { type: type };
    if (payload) for (var k in payload) m[k] = payload[k];
    try { native.postMessage(m); } catch (e) { }
  }

  function fetchJSON(url) {
    return fetch(url, { cache: 'no-store' }).then(function (r) {
      if (!r.ok) throw new Error('HTTP ' + r.status);
      return r.json();
    });
  }

  function postState() {
    var s = currentSong();
    post('state', {
      lastPath: s ? s.path : '',
      lastPosition: audio.currentTime || 0,
      volume: state.volume,
      loopMode: state.loop
    });
    writeLS(LS.lastPath, s ? s.path : '');
    writeLS(LS.lastPos, audio.currentTime || 0);
    writeLS(LS.volume, state.volume);
    writeLS(LS.loop, state.loop);
  }

  /* ---------------- 数据加载 ---------------- */

  function loadSongs(silent) {
    var seq = ++state.loadSeq;
    return fetchJSON('/api/songs').then(function (data) {
      if (seq !== state.loadSeq) return;
      applyData(data);
      if (!data.ready || data.scanning) pollStatus();
    }).catch(function () {
      if (!silent) toast('无法连接本地音乐服务');
      setTimeout(function () { if (!state.ready) loadSongs(true); }, 1200);
    });
  }

  function applyData(data) {
    var wasEmpty = state.songs.length === 0;
    state.songs = data.songs || [];
    state.byId = {};
    for (var i = 0; i < state.songs.length; i++) state.byId[state.songs[i].id] = state.songs[i];
    state.roots = data.roots || [];
    state.ready = !!data.ready;
    state.scanning = !!data.scanning;

    if (state.currentId !== null && !state.byId[state.currentId]) {
      state.currentId = null;
      state.queue = [];
      state.queuePos = -1;
    }

    renderAll();
    updateScanInfo();

    if (wasEmpty && state.songs.length && state.currentId === null) {
      restoreLast();
    }
  }

  function pollStatus() {
    if (state.pollTimer) return;
    $('scanProgress').hidden = false;
    state.pollTimer = setInterval(function () {
      fetchJSON('/api/status').then(function (st) {
        updateScanInfo(st);
        if (st.ready && !st.scanning) {
          clearInterval(state.pollTimer);
          state.pollTimer = null;
          $('scanProgress').hidden = true;
          loadSongs(true);
        }
      }).catch(function () { });
    }, 450);
  }

  function updateScanInfo(st) {
    if (!st) st = { ready: state.ready, scanning: state.scanning, total: state.songs.length, totalFiles: 0, scannedFiles: 0 };
    state.scanning = !!st.scanning;
    var info = $('scanInfo');
    var btn = $('refreshBtn');
    if (st.scanning) {
      info.textContent = '正在扫描 ' + (st.scannedFiles || 0) + ' / ' + (st.totalFiles || 0);
      btn.classList.add('spinning');
      $('scanProgress').hidden = false;
      var pct = st.totalFiles ? Math.min(100, Math.round(st.scannedFiles / st.totalFiles * 100)) : 0;
      $('scanProgress').querySelector('.bar i').style.width = pct + '%';
      $('scanProgress').querySelector('span').textContent = pct + '%';
    } else {
      btn.classList.remove('spinning');
      $('scanProgress').hidden = true;
      info.textContent = (st.total || state.songs.length) + ' 首歌曲 · ' + state.roots.length + ' 个文件夹';
    }
    if (st.error) info.textContent += ' · ' + st.error;
  }

  /* ---------------- 视图与筛选 ---------------- */

  function baseList() {
    var s = state.songs;
    switch (state.view.kind) {
      case 'fav':
        return s.filter(function (x) { return !!state.favs[x.path]; });
      case 'recent':
        return s.slice().sort(function (a, b) { return b.mtime - a.mtime; }).slice(0, 150);
      case 'artist':
        return s.filter(function (x) { return x.artist === state.view.value; });
      case 'album':
        return s.filter(function (x) { return albumKey(x) === state.view.value; });
      case 'folder':
        return s.filter(function (x) {
          var p = x.path.toLowerCase(), f = String(state.view.value || '').toLowerCase().replace(/\\+$/, '');
          return p === f || p.indexOf(f + '\\') === 0 || p.indexOf(f + '/') === 0;
        });
      default:
        return s;
    }
  }

  function sortList(list) {
    var arr = list.slice();
    var mode = state.sort;
    if (state.view.kind === 'recent' && mode === 'default') mode = 'newest';
    switch (mode) {
      case 'title':
        arr.sort(function (a, b) { return String(a.title).localeCompare(String(b.title), 'zh-Hans-CN'); });
        break;
      case 'artist':
        arr.sort(function (a, b) { return String(a.artist).localeCompare(String(b.artist), 'zh-Hans-CN') || String(a.album).localeCompare(String(b.album), 'zh-Hans-CN') || a.track - b.track; });
        break;
      case 'album':
        arr.sort(function (a, b) { return String(a.album).localeCompare(String(b.album), 'zh-Hans-CN') || a.track - b.track; });
        break;
      case 'duration':
        arr.sort(function (a, b) { return b.duration - a.duration; });
        break;
      case 'newest':
        arr.sort(function (a, b) { return b.mtime - a.mtime; });
        break;
      case 'track':
        arr.sort(function (a, b) { return String(a.artist).localeCompare(String(b.artist), 'zh-Hans-CN') || String(a.album).localeCompare(String(b.album), 'zh-Hans-CN') || a.track - b.track; });
        break;
      default:
        break;
    }
    return arr;
  }

  function visibleList() {
    var list = baseList();
    if (state.search) {
      var q = state.search.toLowerCase();
      list = list.filter(function (s) {
        return (s.title + ' ' + s.artist + ' ' + s.album).toLowerCase().indexOf(q) >= 0;
      });
    }
    return sortList(list);
  }

  function currentSong() {
    return state.currentId === null ? null : (state.byId[state.currentId] || null);
  }

  function setView(kind, value, label, push) {
    if (push !== false) {
      state.history.push({ kind: state.view.kind, value: state.view.value, label: state.view.label });
      if (state.history.length > 40) state.history.shift();
    }
    state.view = { kind: kind, value: value || '', label: label || '全部歌曲' };
    state.search = '';
    $('searchInput').value = '';
    renderAll();
    $('content').scrollTop = 0;
  }

  function goBack() {
    var prev = state.history.pop();
    if (!prev) return;
    state.view = prev;
    state.search = '';
    $('searchInput').value = '';
    renderAll();
  }

  /* ---------------- 渲染 ---------------- */

  function renderAll() {
    renderSidebar();
    renderHeader();
    if (!state.ready && !state.songs.length) {
      $('content').innerHTML = '<div class="loading"><div class="loader"><span></span><span></span><span></span></div><p>正在扫描本机音乐…</p></div>';
      return;
    }
    if (state.view.kind === 'artists' && !state.search) { renderArtists(); return; }
    if (state.view.kind === 'albums' && !state.search) { renderAlbums(); return; }
    if (state.view.kind === 'folders' && !state.search) { renderFolders(); return; }
    renderSongs();
    updatePlayingRows();
  }

  function renderSidebar() {
    $('countAll').textContent = state.songs.length;
    $('countRecent').textContent = Math.min(150, state.songs.length);
    var favCount = 0;
    for (var i = 0; i < state.songs.length; i++) if (state.favs[state.songs[i].path]) favCount++;
    $('countFav').textContent = favCount;
    $('countAlbums').textContent = albumGroups().length;
    $('countArtists').textContent = artistGroups().length;
    $('countRoots').textContent = state.roots.length;

    var items = $('nav').querySelectorAll('.nav-item');
    for (var n = 0; n < items.length; n++) {
      items[n].classList.toggle('active', items[n].getAttribute('data-view') === state.view.kind);
    }

    var groups = artistGroups().slice(0, 9);
    var html = '';
    groups.forEach(function (g) {
      html += '<button class="artist-chip" data-artist="' + esc(g.name) + '">' +
        '<i class="avatar" style="background:' + gradient(g.name) + '">' + esc(g.name.slice(0, 1)) + '</i>' +
        '<span>' + esc(g.name) + '</span></button>';
    });
    if (!groups.length) html = '<div class="scan-info" style="padding:0 10px">暂无歌手</div>';
    $('artistNav').innerHTML = html;
    $('artistNav').style.display = state.view.kind === 'artists' ? 'none' : '';
  }

  function renderHeader() {
    var list = visibleList();
    var title = state.search ? '搜索“' + state.search + '”' : state.view.label;
    $('viewTitle').textContent = title;
    var sub = list.length + ' 首歌曲';
    if (state.view.kind === 'album' && list.length) sub = list[0].artist + ' · ' + list[0].album + ' · ' + list.length + ' 首';
    if (state.view.kind === 'artist' && list.length) sub = list[0].artist + ' · ' + list.length + ' 首';
    if (state.view.kind === 'album' && list.length) { }
    $('viewSub').textContent = sub;
    $('backBtn').classList.toggle('on', state.history.length > 0);
    $('layoutBtn').style.display = (state.view.kind === 'artists' || state.view.kind === 'albums' || state.view.kind === 'folders') ? 'none' : '';
    var sortLabels = { default: '默认', title: '歌名', artist: '歌手', album: '专辑', duration: '时长', newest: '最近添加', track: '专辑顺序' };
    $('sortBtn').textContent = '排序：' + (sortLabels[state.sort] || '默认');
  }

  function renderSongs() {
    var list = visibleList();
    if (!list.length) {
      $('content').innerHTML = emptyState(state.search ? '没有找到匹配的歌曲' : '这里还没有歌曲',
        state.search ? '换个关键词试试' : '点击左侧「刷新音乐库」或添加音乐文件夹');
      return;
    }
    if (state.layout === 'grid' && state.view.kind !== 'folders') { renderSongGrid(list); return; }

    var html = '<div class="song-head"><span>#</span><span>歌曲</span><span class="col-artist">歌手</span><span class="col-album">专辑</span><span class="col-dur" style="text-align:right">时长</span><span></span></div>';
    for (var i = 0; i < list.length; i++) {
      var s = list[i];
      var isCur = s.id === state.currentId;
      var fav = !!state.favs[s.path];
      html += '<div class="song-row' + (isCur ? ' playing' + (audio.paused ? ' paused' : '') : '') + '" data-id="' + s.id + '">' +
        '<div class="idx"><span class="num">' + (i + 1) + '</span><span class="bars"><i></i><i></i><i></i></span></div>' +
        '<div class="song-main"><div class="row-cover" style="background:' + gradient(s.album) + '"><svg class="i"><use href="#i-note"/></svg></div>' +
        '<div class="song-name"><div class="t" title="' + esc(s.title) + '">' + esc(s.title) + '</div>' +
        '<div class="s">' + esc(s.ext.toUpperCase()) + (s.year ? ' · ' + s.year : '') + '</div></div></div>' +
        '<div class="song-artist" title="' + esc(s.artist) + '">' + esc(s.artist) + '</div>' +
        '<div class="song-album" title="' + esc(s.album) + '">' + esc(s.album) + '</div>' +
        '<div class="song-dur">' + fmtTime(s.duration) + '</div>' +
        '<div class="row-actions">' +
        '<button class="icon-btn' + (fav ? ' faved' : '') + '" data-action="fav" title="收藏"><svg class="i"><use href="' + (fav ? '#i-heart-fill' : '#i-heart') + '"/></svg></button>' +
        '<button class="icon-btn" data-action="more" title="更多"><svg class="i"><use href="#i-more"/></svg></button>' +
        '</div></div>';
    }
    $('content').innerHTML = html;
    updatePlayingRows();
    if (state.currentId !== null) scrollToCurrent();
  }

  function renderSongGrid(list) {
    var html = '<div class="grid">';
    for (var i = 0; i < list.length; i++) {
      var s = list[i];
      html += '<div class="card song-card" data-id="' + s.id + '">' +
        '<div class="card-cover" style="background:' + gradient(s.album) + '">' +
        '<div class="card-fallback"><svg class="i"><use href="#i-note"/></svg></div>' +
        '<div class="card-play"><svg class="i"><use href="#i-play"/></svg></div></div>' +
        '<div class="card-title" title="' + esc(s.title) + '">' + esc(s.title) + '</div>' +
        '<div class="card-sub" title="' + esc(s.artist + ' · ' + s.album) + '">' + esc(s.artist) + ' · ' + esc(s.album) + '</div></div>';
    }
    html += '</div>';
    $('content').innerHTML = html;
  }

  function artistGroups() {
    var map = {}, arr = [];
    state.songs.forEach(function (s) {
      var k = s.artist || '未知歌手';
      if (!map[k]) { map[k] = { name: k, count: 0, albums: {}, coverId: 0 }; arr.push(map[k]); }
      map[k].count++;
      map[k].albums[s.album] = 1;
      if (!map[k].coverId && s.cover) map[k].coverId = s.id;
    });
    arr.forEach(function (g) { g.albumCount = Object.keys(g.albums).length; });
    arr.sort(function (a, b) { return b.count - a.count; });
    return arr;
  }

  function albumGroups() {
    var map = {}, arr = [];
    state.songs.forEach(function (s) {
      var k = albumKey(s);
      if (!map[k]) { map[k] = { key: k, artist: s.artist, album: s.album, count: 0, coverId: 0, year: s.year, mtime: s.mtime, id: s.id }; arr.push(map[k]); }
      map[k].count++;
      if (s.cover && !map[k].coverId) map[k].coverId = s.id;
      if (s.mtime > map[k].mtime) map[k].mtime = s.mtime;
    });
    arr.sort(function (a, b) { return String(a.artist).localeCompare(String(b.artist), 'zh-Hans-CN') || String(a.album).localeCompare(String(b.album), 'zh-Hans-CN'); });
    return arr;
  }

  function coverTag(id, cls) {
    if (!id) return '';
    return '<img src="/api/cover?id=' + id + '" loading="lazy" alt="" onerror="this.style.display=\'none\'">';
  }

  function renderArtists() {
    var groups = artistGroups();
    if (!groups.length) { $('content').innerHTML = emptyState('还没有歌手', '添加音乐后会自动按歌手归类'); return; }
    var html = '<div class="grid">';
    groups.forEach(function (g) {
      html += '<div class="card artist-card" data-artist="' + esc(g.name) + '">' +
        '<div class="card-cover" style="background:' + (g.coverId ? '#1c2027' : gradient(g.name)) + '">' +
        '<div class="card-fallback">' + esc(g.name.slice(0, 1)) + '</div>' + (g.coverId ? coverTag(g.coverId) : '') +
        '<div class="card-play" data-action="play-artist"><svg class="i"><use href="#i-play"/></svg></div></div>' +
        '<div class="card-title">' + esc(g.name) + '</div>' +
        '<div class="card-sub">' + g.count + ' 首 · ' + g.albumCount + ' 张专辑</div></div>';
    });
    html += '</div>';
    $('content').innerHTML = html;
  }

  function renderAlbums() {
    var groups = albumGroups();
    if (!groups.length) { $('content').innerHTML = emptyState('还没有专辑', '添加音乐后会自动按专辑归类'); return; }
    var html = '<div class="grid">';
    groups.forEach(function (g) {
      html += '<div class="card" data-album="' + esc(encodeURIComponent(g.key)) + '">' +
        '<div class="card-cover" style="background:' + (g.coverId ? '#1c2027' : gradient(g.album)) + '">' +
        '<div class="card-fallback"><svg class="i"><use href="#i-disc"/></svg></div>' + (g.coverId ? coverTag(g.coverId) : '') +
        '<div class="card-play" data-action="play-album"><svg class="i"><use href="#i-play"/></svg></div></div>' +
        '<div class="card-title" title="' + esc(g.album) + '">' + esc(g.album) + '</div>' +
        '<div class="card-sub" title="' + esc(g.artist) + '">' + esc(g.artist) + ' · ' + g.count + ' 首</div></div>';
    });
    html += '</div>';
    $('content').innerHTML = html;
  }

  function renderFolders() {
    var html = '<div class="root-list">';
    state.roots.forEach(function (root) {
      var count = state.songs.filter(function (s) {
        var p = s.path.toLowerCase(), f = root.toLowerCase().replace(/\\+$/, '');
        return p.indexOf(f + '\\') === 0 || p.indexOf(f + '/') === 0;
      }).length;
      html += '<div class="root-item" data-root="' + esc(root) + '">' +
        '<div class="root-icon"><svg class="i"><use href="#i-folder"/></svg></div>' +
        '<div class="root-info"><div class="root-name">' + esc(root.split(/[\\/]/).pop() || root) + '</div>' +
        '<div class="root-path">' + esc(root) + '</div></div>' +
        '<div class="root-count">' + count + ' 首</div>' +
        '<button class="icon-btn" data-action="open-root" title="在资源管理器中打开"><svg class="i"><use href="#i-folder"/></svg></button>' +
        '<button class="icon-btn" data-action="remove-root" title="从音乐库移除"><svg class="i"><use href="#i-close"/></svg></button></div>';
    });
    html += '<button class="root-item" data-action="add-root" style="cursor:pointer"><div class="root-icon"><svg class="i"><use href="#i-plus"/></svg></div>' +
      '<div class="root-info"><div class="root-name">添加音乐文件夹</div><div class="root-path">把其他位置的音乐也加入音乐库</div></div></div>';
    html += '</div>';
    $('content').innerHTML = html;
  }

  function emptyState(title, sub) {
    return '<div class="empty"><svg class="i"><use href="#i-note"/></svg><h3>' + esc(title) + '</h3><p>' + esc(sub) + '</p></div>';
  }

  // 只在指定容器内部滚动，避免 scrollIntoView 触发文档级滚动、把顶栏推出视口
  function scrollInBox(box, el, center) {
    if (!box || !el) return;
    var br = box.getBoundingClientRect();
    var er = el.getBoundingClientRect();
    if (!center && er.top >= br.top && er.bottom <= br.bottom) return;
    var rel = er.top - br.top + box.scrollTop;
    var top = rel - (box.clientHeight - el.offsetHeight) / 2;
    box.scrollTo({ top: Math.max(0, top), behavior: 'smooth' });
  }

  function scrollToCurrent() {
    var row = $('content').querySelector('.song-row[data-id="' + state.currentId + '"]');
    scrollInBox($('content'), row, false);
  }

  /* ---------------- 播放控制 ---------------- */

  function playById(id) {
    var s = state.byId[id];
    if (!s) return;
    if (id === state.currentId) { togglePlay(); return; }
    var list = visibleList();
    var idx = -1;
    for (var i = 0; i < list.length; i++) if (list[i].id === id) { idx = i; break; }
    if (idx < 0) list = [s];
    state.queue = list.map(function (x) { return x.id; });
    state.queuePos = idx;
    playSong(s);
  }

  function playList(list, index) {
    if (!list || !list.length) return;
    state.queue = list.map(function (x) { return x.id; });
    state.queuePos = Math.max(0, Math.min(list.length - 1, index || 0));
    playSong(list[state.queuePos]);
  }

  function playSong(song) {
    if (!song) return;
    state.currentId = song.id;
    audio.src = '/audio?id=' + song.id;
    audio.play().catch(function () { /* 用户点击后可播放，忽略策略错误 */ });
    updateNowUI(song);
    loadLyrics(song);
    updatePlayingRows();
    renderHeader();
    var q = state.queue;
    var pos = q.indexOf(song.id);
    if (pos >= 0) state.queuePos = pos;
    postState();
    setMediaSession(song);
  }

  function togglePlay() {
    if (state.currentId === null) {
      var list = visibleList();
      if (list.length) playList(list, 0);
      return;
    }
    if (audio.paused) audio.play().catch(function () { toast('无法播放该文件'); });
    else audio.pause();
  }

  function queueList() {
    if (state.queue.length && state.queue.indexOf(state.currentId) >= 0) return state.queue;
    var list = visibleList();
    if (!list.length) list = state.songs;
    return list.map(function (x) { return x.id; });
  }

  function step(delta, auto) {
    var q = queueList();
    if (!q.length) return;
    var pos = q.indexOf(state.currentId);
    if (pos < 0) pos = 0;
    var next = pos + delta;
    if (next < 0) next = q.length - 1;
    if (next >= q.length) {
      if (state.loop === 'none' && auto) { stopAtEnd(); return; }
      next = 0;
    }
    if (state.loop === 'shuffle' && q.length > 1) {
      var r = pos;
      while (r === pos) r = Math.floor(Math.random() * q.length);
      next = r;
    }
    state.queue = q;
    state.queuePos = next;
    playSong(state.byId[q[next]]);
  }

  function stopAtEnd() {
    audio.pause();
    audio.currentTime = 0;
    updatePlayUI();
    toast('播放列表已结束');
  }

  function handleEnded() {
    if (state.loop === 'one') {
      audio.currentTime = 0;
      audio.play().catch(function () { });
      return;
    }
    step(1, true);
  }

  function updatePlayUI() {
    var playing = !audio.paused && state.currentId !== null;
    $('playIcon').innerHTML = '<use href="' + (playing ? '#i-pause' : '#i-play') + '"/>';
    $('miniPlayIcon').innerHTML = '<use href="' + (playing ? '#i-pause' : '#i-play') + '"/>';
    $('bubbleState').innerHTML = '<svg class="i"><use href="' + (playing ? '#i-pause' : '#i-play') + '"/></svg>';
    $('bubbleView').classList.toggle('playing', playing);
    updatePlayingRows();
  }

  function updatePlayingRows() {
    var rows = $('content').querySelectorAll('.song-row');
    for (var i = 0; i < rows.length; i++) {
      var id = Number(rows[i].getAttribute('data-id'));
      var isCur = id === state.currentId;
      rows[i].classList.toggle('playing', isCur);
      rows[i].classList.toggle('paused', isCur && audio.paused);
    }
    var cards = $('content').querySelectorAll('.song-card');
    for (var j = 0; j < cards.length; j++) {
      cards[j].classList.toggle('playing', Number(cards[j].getAttribute('data-id')) === state.currentId);
    }
  }

  function updateNowUI(song) {
    var coverUrl = song && song.cover ? '/api/cover?id=' + song.id : '';
    setCover($('pCover'), coverUrl, song);
    setCover($('nowCover'), coverUrl, song);
    setCover($('miniCover'), coverUrl, song);
    setBubbleCover(coverUrl, song);

    $('pTitle').textContent = song ? song.title : '未在播放';
    $('pArtist').textContent = song ? song.artist : '选择一首歌开始';
    $('nowTitle').textContent = song ? song.title : '未在播放';
    $('nowArtist').textContent = song ? song.artist : '从列表中选择一首歌曲';
    $('nowAlbum').textContent = song ? song.album : '';
    $('nowFormat').textContent = song ? (song.ext ? song.ext.toUpperCase() : '') + (song.duration ? ' · ' + fmtTime(song.duration) : '') : '';
    $('miniTitle').textContent = song ? song.title : '未在播放';
    $('miniArtist').textContent = song ? song.artist : '选择一首歌曲';
    $('miniDur').textContent = song ? fmtTime(song.duration) : '0:00';
    $('durTime').textContent = song ? fmtTime(song.duration) : '0:00';

    var fav = song && state.favs[song.path];
    $('favBtn').classList.toggle('on', !!fav);
    $('favBtn').innerHTML = '<svg class="i"><use href="' + (fav ? '#i-heart-fill' : '#i-heart') + '"/></svg>';
    document.title = song ? song.title + ' · ' + song.artist : '本地音乐库';
  }

  function setCover(el, url, song) {
    if (!el) return;
    if (url) {
      el.innerHTML = '<img src="' + url + '" alt="" onerror="this.remove()"><div class="cover-fallback"><svg class="i"><use href="#i-note"/></svg></div>';
      el.style.background = gradient(song ? song.album : '');
    } else {
      el.innerHTML = '<div class="cover-fallback"><svg class="i"><use href="#i-note"/></svg></div>';
      el.style.background = gradient(song ? song.album : '');
    }
  }

  function setBubbleCover(url, song) {
    var el = $('bubbleCover');
    if (url) {
      el.innerHTML = '<img src="' + url + '" alt="" onerror="this.remove()"><svg class="i bubble-note"><use href="#i-note"/></svg>';
      el.style.background = gradient(song ? song.album : '');
    } else {
      el.innerHTML = '<svg class="i bubble-note"><use href="#i-note"/></svg>';
      el.style.background = 'radial-gradient(circle at 35% 28%, #3d434f, #161920 70%)';
    }
  }

  function setMediaSession(song) {
    if (!song || !('mediaSession' in navigator)) return;
    try {
      navigator.mediaSession.metadata = new MediaMetadata({
        title: song.title, artist: song.artist, album: song.album,
        artwork: song.cover ? [{ src: '/api/cover?id=' + song.id, sizes: '512x512' }] : []
      });
    } catch (e) { }
  }

  /* ---------------- 收藏 ---------------- */

  function toggleFav(song) {
    if (!song) return;
    if (state.favs[song.path]) delete state.favs[song.path];
    else state.favs[song.path] = true;
    var arr = Object.keys(state.favs);
    writeLS(LS.favs, arr);
    updateNowUI(song);
    if (state.view.kind === 'fav') renderAll();
    else {
      renderSidebar();
      updateRowFav(song);
    }
    toast(state.favs[song.path] ? '已加入收藏' : '已取消收藏');
  }

  function updateRowFav(song) {
    var rows = $('content').querySelectorAll('.song-row[data-id="' + song.id + '"]');
    for (var i = 0; i < rows.length; i++) {
      var b = rows[i].querySelector('[data-action="fav"]');
      if (!b) continue;
      var on = !!state.favs[song.path];
      b.classList.toggle('faved', on);
      b.innerHTML = '<svg class="i"><use href="' + (on ? '#i-heart-fill' : '#i-heart') + '"/></svg>';
    }
  }

  /* ---------------- 歌词 ---------------- */

  function parseLrc(text) {
    if (!text) return [];
    var offset = 0;
    var om = text.match(/\[offset:\s*(-?\d+)\s*\]/i);
    if (om) offset = parseInt(om[1], 10) || 0;
    var out = [];
    var re = /\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]/g;
    text.split(/\r?\n/).forEach(function (line) {
      var times = [], m;
      re.lastIndex = 0;
      while ((m = re.exec(line))) {
        var frac = m[3] ? (m[3] + '000').slice(0, 3) : '0';
        times.push(parseInt(m[1], 10) * 60 + parseInt(m[2], 10) + parseInt(frac, 10) / 1000);
      }
      if (!times.length) return;
      var content = line.replace(re, '').trim();
      if (!content) return;
      times.forEach(function (t) { out.push({ t: t + offset / 1000, text: content }); });
    });
    out.sort(function (a, b) { return a.t - b.t; });
    return out;
  }

  function loadLyrics(song) {
    state.lrc = [];
    state.lrcIndex = -1;
    $('lyrics').innerHTML = '<div class="lyric-empty">加载歌词…</div>';
    $('miniLyric').textContent = '—';
    if (!song) { $('lyrics').innerHTML = '<div class="lyric-empty">暂无歌词</div>'; return; }
    fetch('/api/lyrics?id=' + song.id, { cache: 'no-store' }).then(function (r) { return r.text(); }).then(function (text) {
      if (state.currentId !== song.id) return;
      state.lrc = parseLrc(text);
      if (!state.lrc.length) {
        $('lyrics').innerHTML = '<div class="lyric-empty">暂无歌词</div>';
        return;
      }
      var html = '';
      state.lrc.forEach(function (l, i) {
        html += '<div class="lyric-line" data-i="' + i + '" data-t="' + l.t + '">' + esc(l.text) + '</div>';
      });
      $('lyrics').innerHTML = html;
      syncLyrics(audio.currentTime);
    }).catch(function () {
      $('lyrics').innerHTML = '<div class="lyric-empty">暂无歌词</div>';
    });
  }

  function syncLyrics(time) {
    if (!state.lrc.length) return;
    var idx = -1;
    for (var i = 0; i < state.lrc.length; i++) {
      if (state.lrc[i].t <= time + 0.12) idx = i; else break;
    }
    if (idx === state.lrcIndex) return;
    var prev = $('lyrics').querySelector('.lyric-line.active');
    if (prev) prev.classList.remove('active');
    state.lrcIndex = idx;
    if (idx < 0) { $('miniLyric').textContent = '—'; return; }
    var el = $('lyrics').querySelector('.lyric-line[data-i="' + idx + '"]');
    if (el) {
      el.classList.add('active');
      scrollInBox($('lyrics'), el, true);
    }
    var cur = state.lrc[idx] ? state.lrc[idx].text : '';
    var next = state.lrc[idx + 1] ? state.lrc[idx + 1].text : '';
    $('miniLyric').textContent = cur + (next ? '  ·  ' + next : '');
  }

  function seekTo(t) {
    if (!isFinite(audio.duration)) return;
    audio.currentTime = Math.max(0, Math.min(audio.duration - 0.05, t));
  }

  /* ---------------- 播放模式/音量 ---------------- */

  var MODES = {
    list: { label: '列表循环', icon: '#i-repeat' },
    one: { label: '单曲循环', icon: '#i-repeat1' },
    shuffle: { label: '随机播放', icon: '#i-shuffle' },
    none: { label: '顺序播放', icon: '#i-repeat' }
  };

  function applyLoop() {
    var m = MODES[state.loop] || MODES.list;
    $('modeIcon').innerHTML = '<use href="' + m.icon + '"/>';
    $('modeBtn').title = m.label + '（点击切换）';
    $('modeBtn').classList.toggle('on', state.loop !== 'none');
    $('shuffleBtn').classList.toggle('on', state.loop === 'shuffle');
    writeLS(LS.loop, state.loop);
  }

  function cycleLoop() {
    var order = ['list', 'one', 'shuffle', 'none'];
    state.loop = order[(order.indexOf(state.loop) + 1) % 4];
    applyLoop();
    postState();
    toast(MODES[state.loop].label);
  }

  function applyVolume() {
    audio.volume = state.muted ? 0 : state.volume / 100;
    $('volume').value = state.volume;
    setRangeFill($('volume'), state.volume);
    $('muteBtn').innerHTML = '<svg class="i"><use href="' + (state.muted || state.volume === 0 ? '#i-mute' : '#i-volume') + '"/></svg>';
    writeLS(LS.volume, state.volume);
  }

  function setRangeFill(input, pct) {
    if (!input) return;
    input.style.setProperty('--fill', Math.max(0, Math.min(100, pct)) + '%');
  }

  /* ---------------- 时间/进度 ---------------- */

  function updateProgress() {
    var dur = audio.duration;
    var cur = audio.currentTime;
    var pct = isFinite(dur) && dur > 0 ? cur / dur * 1000 : 0;
    if (!state.seeking) $('progress').value = pct;
    setRangeFill($('progress'), pct / 10);
    $('curTime').textContent = fmtTime(cur);
    $('durTime').textContent = fmtTime(isFinite(dur) ? dur : (currentSong() ? currentSong().duration : 0));
    $('miniProgress').value = pct;
    setRangeFill($('miniProgress'), pct / 10);
    $('miniCur').textContent = fmtTime(cur);
    $('miniDur').textContent = fmtTime(isFinite(dur) ? dur : (currentSong() ? currentSong().duration : 0));
    var bubble = $('bubbleRing');
    if (bubble) bubble.style.setProperty('--p', (pct / 10).toFixed(2));
    syncLyrics(cur);
  }

  /* ---------------- 菜单 ---------------- */

  function hideMenu() {
    $('contextMenu').hidden = true;
  }

  function showMenu(x, y, items) {
    var menu = $('contextMenu');
    var html = '';
    items.forEach(function (it) {
      if (it.sep) { html += '<div class="sep"></div>'; return; }
      html += '<button data-menu="' + it.id + '" class="' + (it.danger ? 'danger' : '') + '">' +
        (it.icon ? '<svg class="i"><use href="' + it.icon + '"/></svg>' : '') + '<span>' + esc(it.label) + '</span></button>';
    });
    menu.innerHTML = html;
    menu.hidden = false;
    var w = menu.offsetWidth, h = menu.offsetHeight;
    menu.style.left = Math.max(8, Math.min(window.innerWidth - w - 8, x)) + 'px';
    menu.style.top = Math.max(8, Math.min(window.innerHeight - h - 8, y)) + 'px';
    menu.onclick = function (e) {
      var b = e.target.closest('[data-menu]');
      if (!b) return;
      var id = b.getAttribute('data-menu');
      hideMenu();
      var item = items.filter(function (i) { return i.id === id; })[0];
      if (item && item.run) item.run();
    };
  }

  function showSongMenu(x, y, song) {
    var fav = !!state.favs[song.path];
    showMenu(x, y, [
      { id: 'play', label: '播放', icon: '#i-play', run: function () { playById(song.id); } },
      { id: 'next', label: '下一首播放', icon: '#i-next', run: function () { playNext(song); } },
      { id: 'fav', label: fav ? '取消收藏' : '加入收藏', icon: fav ? '#i-heart-fill' : '#i-heart', run: function () { toggleFav(song); } },
      { sep: true },
      { id: 'reveal', label: '在资源管理器中显示', icon: '#i-folder', run: function () { post('reveal', { path: song.path }); } },
      { id: 'folder', label: '打开所在文件夹', icon: '#i-folder', run: function () { post('openFolder', { path: song.folder }); } },
      { id: 'copy', label: '复制歌曲信息', icon: '#i-note', run: function () { copyText(song.artist + ' - ' + song.title); } }
    ]);
  }

  function playNext(song) {
    var q = queueList().slice();
    var pos = q.indexOf(state.currentId);
    if (pos < 0) pos = -1;
    q = q.filter(function (id) { return id !== song.id; });
    q.splice(pos + 1, 0, song.id);
    state.queue = q;
    state.queuePos = q.indexOf(state.currentId);
    toast('已加入下一首：' + song.title);
  }

  function copyText(text) {
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(function () { toast('已复制'); }, function () { toast('复制失败'); });
    } else {
      toast(text);
    }
  }

  function showSortMenu() {
    var opts = [
      ['default', '默认排序'], ['title', '按歌名'], ['artist', '按歌手'],
      ['album', '按专辑'], ['track', '按专辑顺序'], ['duration', '按时长'],
      ['newest', '按最近添加']
    ];
    var rect = $('sortBtn').getBoundingClientRect();
    showMenu(rect.left, rect.bottom + 6, opts.map(function (o) {
      return {
        id: o[0], label: o[1], icon: state.sort === o[0] ? '#i-check' : '', run: function () {
          state.sort = o[0]; writeLS(LS.sort, state.sort); renderAll();
        }
      };
    }));
  }

  /* ---------------- 迷你/悬浮球 ---------------- */

  function setMode(mode, notify) {
    state.mode = mode;
    document.body.classList.remove('mode-normal', 'mode-mini', 'mode-bubble');
    document.body.classList.add('mode-' + mode);
    if (notify !== false) post('mode', { mode: mode });
    if (mode === 'bubble') updateBubble();
    if (mode === 'mini') updateProgress();
  }

  function updateBubble() {
    var song = currentSong();
    var url = song && song.cover ? '/api/cover?id=' + song.id : '';
    setBubbleCover(url, song);
    var playing = !audio.paused && state.currentId !== null;
    $('bubbleView').classList.toggle('playing', playing);
    $('bubbleState').innerHTML = '<svg class="i"><use href="' + (playing ? '#i-pause' : '#i-play') + '"/></svg>';
  }

  /* ---------------- 恢复与刷新 ---------------- */

  function restoreLast() {
    var lastPath = readLS(LS.lastPath, '');
    var lastPos = readLS(LS.lastPos, 0);
    state.volume = readLS(LS.volume, 80);
    state.loop = readLS(LS.loop, 'list');
    applyLoop(); applyVolume();

    var song = null;
    for (var i = 0; i < state.songs.length; i++) if (state.songs[i].path === lastPath) { song = state.songs[i]; break; }
    if (!song && state.songs.length) song = state.songs[0];
    if (!song) return;

    state.currentId = song.id;
    state.queue = state.songs.map(function (x) { return x.id; });
    state.queuePos = state.queue.indexOf(song.id);
    audio.src = '/audio?id=' + song.id;
    audio.addEventListener('loadedmetadata', function once() {
      audio.removeEventListener('loadedmetadata', once);
      if (lastPos > 0 && lastPos < audio.duration - 1) {
        audio.currentTime = lastPos;
        updateProgress();
      }
    });
    updateNowUI(song);
    loadLyrics(song);
    updatePlayUI();
    renderHeader();
    updateProgress();
  }

  function refreshLibrary() {
    $('refreshBtn').classList.add('spinning');
    fetch('/api/rescan', { cache: 'no-store' }).then(function () {
      state.ready = false;
      pollStatus();
      setTimeout(function () { $('refreshBtn').classList.remove('spinning'); }, 1200);
    }).catch(function () { toast('刷新失败'); });
  }

  /* ---------------- 事件绑定 ---------------- */

  function bind() {
    // 窗口
    $('winMin').onclick = function () { post('minimize'); };
    $('winMax').onclick = function () { post('maximize'); };
    $('winClose').onclick = function () { post('close'); };
    $('miniClose').onclick = function () { post('close'); };
    var titlebar = $('titlebar');
    titlebar.addEventListener('mousedown', function (e) {
      if (e.button !== 0) return;
      if (e.target.closest('button,input')) return;
      post('drag');
    });
    titlebar.addEventListener('dblclick', function (e) {
      if (e.target.closest('button,input')) return;
      post('maximize');
    });
    var miniHead = document.querySelector('.mini-head');
    miniHead.addEventListener('mousedown', function (e) {
      if (e.button !== 0 || e.target.closest('button')) return;
      post('drag');
    });

    // 导航
    $('nav').addEventListener('click', function (e) {
      var b = e.target.closest('[data-view]');
      if (!b) return;
      var v = b.getAttribute('data-view');
      var map = { all: '全部歌曲', recent: '最近添加', fav: '我的收藏', albums: '专辑', artists: '歌手', folders: '音乐文件夹' };
      setView(v, '', map[v] || '音乐库');
    });
    $('backBtn').onclick = goBack;
    $('artistNav').addEventListener('click', function (e) {
      var b = e.target.closest('[data-artist]');
      if (b) setView('artist', b.getAttribute('data-artist'), b.getAttribute('data-artist'));
    });
    $('allArtistsBtn').onclick = function () { setView('artists', '', '歌手'); };

    // 搜索
    var input = $('searchInput');
    var timer = null;
    input.addEventListener('input', function () {
      clearTimeout(timer);
      timer = setTimeout(function () {
        state.search = input.value.trim();
        renderAll();
      }, 110);
    });
    input.addEventListener('keydown', function (e) {
      if (e.key === 'Escape') { input.value = ''; state.search = ''; renderAll(); input.blur(); }
      if (e.key === 'Enter') { clearTimeout(timer); state.search = input.value.trim(); renderAll(); }
    });

    // 排序/布局/刷新
    $('sortBtn').onclick = showSortMenu;
    $('layoutBtn').onclick = function () {
      state.layout = state.layout === 'list' ? 'grid' : 'list';
      writeLS(LS.layout, state.layout);
      $('layoutBtn').innerHTML = '<svg class="i"><use href="' + (state.layout === 'list' ? '#i-grid' : '#i-list') + '"/></svg>';
      renderAll();
    };
    $('refreshBtn').onclick = refreshLibrary;
    $('playAllBtn').onclick = function () {
      var list = visibleList();
      if (list.length) playList(list, 0);
    };

    // 内容区
    var content = $('content');
    content.addEventListener('click', function (e) {
      var action = e.target.closest('[data-action]');
      if (action) {
        var act = action.getAttribute('data-action');
        if (act === 'fav') {
          e.stopPropagation();
          var row = action.closest('[data-id]');
          if (row) { var s = state.byId[Number(row.getAttribute('data-id'))]; if (s) toggleFav(s); }
          return;
        }
        if (act === 'more') {
          e.stopPropagation();
          var r2 = action.closest('[data-id]');
          if (r2) {
            var s2 = state.byId[Number(r2.getAttribute('data-id'))];
            var rect = action.getBoundingClientRect();
            if (s2) showSongMenu(rect.left - 150, rect.bottom + 4, s2);
          }
          return;
        }
        if (act === 'add-root') { post('addFolder'); return; }
        if (act === 'open-root') {
          var rootEl = action.closest('[data-root]');
          if (rootEl) post('openFolder', { path: rootEl.getAttribute('data-root') });
          return;
        }
        if (act === 'remove-root') {
          var rootEl2 = action.closest('[data-root]');
          if (rootEl2) removeRoot(rootEl2.getAttribute('data-root'));
          return;
        }
        if (act === 'play-artist') {
          e.stopPropagation();
          var acard = action.closest('[data-artist]');
          if (acard) playArtist(acard.getAttribute('data-artist'));
          return;
        }
        if (act === 'play-album') {
          e.stopPropagation();
          var card = action.closest('[data-album]');
          if (card) playAlbum(decodeURIComponent(card.getAttribute('data-album')));
          return;
        }
      }

      var artistCard = e.target.closest('[data-artist]');
      if (artistCard) {
        var name = artistCard.getAttribute('data-artist');
        setView('artist', name, name);
        return;
      }
      var albumCard = e.target.closest('[data-album]');
      if (albumCard) {
        var key = decodeURIComponent(albumCard.getAttribute('data-album'));
        var parts = key.split('\u0001');
        setView('album', key, parts[1] || '专辑');
        return;
      }
      var rootItem = e.target.closest('[data-root]');
      if (rootItem) {
        var rr = rootItem.getAttribute('data-root');
        setView('folder', rr, rr.split(/[\\/]/).pop() || rr);
        return;
      }
      var songRow = e.target.closest('[data-id]');
      if (songRow) { playById(Number(songRow.getAttribute('data-id'))); return; }
    });
    content.addEventListener('contextmenu', function (e) {
      var row = e.target.closest('[data-id]');
      if (!row) return;
      var s = state.byId[Number(row.getAttribute('data-id'))];
      if (!s) return;
      e.preventDefault();
      showSongMenu(e.clientX, e.clientY, s);
    });

    // 收藏
    $('favBtn').onclick = function () { var s = currentSong(); if (s) toggleFav(s); };

    // 播放控制
    $('playBtn').onclick = togglePlay;
    $('miniPlay').onclick = togglePlay;
    $('prevBtn').onclick = function () { if (audio.currentTime > 3) { audio.currentTime = 0; } else step(-1, false); };
    $('nextBtn').onclick = function () { step(1, false); };
    $('miniPrev').onclick = $('prevBtn').onclick;
    $('miniNext').onclick = $('nextBtn').onclick;
    $('modeBtn').onclick = cycleLoop;
    $('shuffleBtn').onclick = function () {
      state.loop = state.loop === 'shuffle' ? 'list' : 'shuffle';
      applyLoop(); postState();
      toast(MODES[state.loop].label);
    };

    // 进度
    var progress = $('progress');
    progress.addEventListener('input', function () {
      state.seeking = true;
      var t = progress.value / 1000 * (audio.duration || 0);
      $('curTime').textContent = fmtTime(t);
      setRangeFill(progress, progress.value / 10);
    });
    progress.addEventListener('change', function () {
      if (isFinite(audio.duration)) audio.currentTime = progress.value / 1000 * audio.duration;
      state.seeking = false;
      postState();
    });
    var miniProgress = $('miniProgress');
    miniProgress.addEventListener('input', function () {
      state.seeking = true;
      var t = miniProgress.value / 1000 * (audio.duration || 0);
      $('miniCur').textContent = fmtTime(t);
      setRangeFill(miniProgress, miniProgress.value / 10);
    });
    miniProgress.addEventListener('change', function () {
      if (isFinite(audio.duration)) audio.currentTime = miniProgress.value / 1000 * audio.duration;
      state.seeking = false;
      postState();
    });

    // 音量
    $('volume').addEventListener('input', function () {
      state.volume = Number($('volume').value);
      state.muted = false;
      audio.volume = state.volume / 100;
      setRangeFill($('volume'), state.volume);
      $('muteBtn').innerHTML = '<svg class="i"><use href="' + (state.volume === 0 ? '#i-mute' : '#i-volume') + '"/></svg>';
      postState();
    });
    $('muteBtn').onclick = function () {
      state.muted = !state.muted;
      audio.volume = state.muted ? 0 : state.volume / 100;
      $('muteBtn').innerHTML = '<svg class="i"><use href="' + (state.muted || state.volume === 0 ? '#i-mute' : '#i-volume') + '"/></svg>';
    };

    // 面板/模式
    $('hideNow').onclick = function () {
      document.body.classList.add('now-hidden');
      writeLS(LS.nowHidden, true);
    };
    $('nowToggle').onclick = function () {
      document.body.classList.toggle('now-hidden');
      writeLS(LS.nowHidden, document.body.classList.contains('now-hidden'));
    };
    $('miniBtn').onclick = function () { setMode('mini'); };
    $('bubbleBtn').onclick = function () { setMode('bubble'); };
    $('miniExpand').onclick = function () { setMode('normal'); };
    $('miniOpen').onclick = function () { setMode('normal'); };
    $('miniBubble').onclick = function () { setMode('bubble'); };

    // 歌词
    $('lyrics').addEventListener('click', function (e) {
      var line = e.target.closest('.lyric-line');
      if (!line) return;
      var t = parseFloat(line.getAttribute('data-t'));
      if (isFinite(t)) seekTo(t);
    });
    $('lyricsBack').onclick = function () {
      if (state.lrcIndex >= 0) {
        var el = $('lyrics').querySelector('.lyric-line[data-i="' + state.lrcIndex + '"]');
        scrollInBox($('lyrics'), el, true);
      }
    };

    // 音频事件
    audio.addEventListener('play', updatePlayUI);
    audio.addEventListener('pause', function () { updatePlayUI(); postState(); });
    audio.addEventListener('ended', handleEnded);
    audio.addEventListener('timeupdate', updateProgress);
    audio.addEventListener('loadedmetadata', function () {
      if (currentSong() && currentSong().duration === 0) {
        currentSong().duration = audio.duration;
        $('durTime').textContent = fmtTime(audio.duration);
        $('miniDur').textContent = fmtTime(audio.duration);
      }
      updateProgress();
    });
    audio.addEventListener('error', function () {
      if (state.currentId !== null) toast('播放失败：' + (currentSong() ? currentSong().title : '未知文件'));
    });
    audio.addEventListener('seeked', postState);
    // 定时保存播放进度，避免异常退出时丢失位置
    setInterval(function () { if (!audio.paused) postState(); }, 5000);
    document.addEventListener('visibilitychange', function () { if (document.hidden) postState(); });

    // 悬浮球
    bindBubble();

    // 键盘
    document.addEventListener('keydown', function (e) {
      var tag = (e.target.tagName || '').toLowerCase();
      if (tag === 'input' || tag === 'textarea' || e.target.isContentEditable) {
        if (e.key === 'Escape') e.target.blur();
        return;
      }
      if (e.key === ' ' || e.code === 'Space') { e.preventDefault(); togglePlay(); }
      else if (e.key === 'ArrowLeft' && !e.ctrlKey) { e.preventDefault(); if (isFinite(audio.duration)) audio.currentTime = Math.max(0, audio.currentTime - 5); }
      else if (e.key === 'ArrowRight' && !e.ctrlKey) { e.preventDefault(); if (isFinite(audio.duration)) audio.currentTime = Math.min(audio.duration, audio.currentTime + 5); }
      else if (e.ctrlKey && e.key.toLowerCase() === 'f') { e.preventDefault(); $('searchInput').focus(); $('searchInput').select(); }
      else if (e.key === '/') { e.preventDefault(); $('searchInput').focus(); }
      else if (e.key === 'Escape') { hideMenu(); }
    });

    window.addEventListener('blur', postState);
    window.addEventListener('beforeunload', postState);

    // 点击空白关闭菜单
    document.addEventListener('mousedown', function (e) {
      var menu = $('contextMenu');
      if (!menu.hidden && !e.target.closest('#contextMenu') && !e.target.closest('#sortBtn')) hideMenu();
    }, true);
    window.addEventListener('resize', hideMenu);

    // 原生事件
    if (native) {
      native.addEventListener('message', function (e) {
        var m = e.data || {};
        if (m.type === 'mode') setMode(m.mode, false);
        else if (m.type === 'scanDone') { loadSongs(true); toast('音乐库已更新'); }
        else if (m.type === 'rootsChanged') loadSongs(true);
        else if (m.type === 'windowState') updateMaxIcon(m.maximized);
      });
    }

    // 定时检查扫描结果变化
    setInterval(function () {
      fetchJSON('/api/status').then(function (st) {
        if (st.scanning) updateScanInfo(st);
        if (st.lastScan && st.lastScan !== state.lastScan && st.ready) {
          state.lastScan = st.lastScan;
          loadSongs(true);
        }
      }).catch(function () { });
    }, 45000);
  }

  function bindBubble() {
    var ring = $('bubbleRing');
    var down = false, sx = 0, sy = 0, moved = false, clickTimer = null, clickCount = 0;
    ring.addEventListener('pointerdown', function (e) {
      if (e.button !== 0) return;
      down = true; moved = false; sx = e.clientX; sy = e.clientY;
      try { ring.setPointerCapture(e.pointerId); } catch (err) { }
    });
    ring.addEventListener('pointermove', function (e) {
      if (!down) return;
      var dx = e.clientX - sx, dy = e.clientY - sy;
      if (!moved && (Math.abs(dx) > 5 || Math.abs(dy) > 5)) {
        moved = true;
        down = false;
        post('drag');
      }
    });
    ring.addEventListener('pointerup', function (e) {
      if (!down) return;
      down = false;
      if (moved) return;
      clickCount++;
      clearTimeout(clickTimer);
      if (clickCount >= 2) {
        clickCount = 0;
        setMode('mini');
      } else {
        clickTimer = setTimeout(function () {
          clickCount = 0;
          togglePlay();
        }, 300);
      }
    });
    ring.addEventListener('dblclick', function () {
      clearTimeout(clickTimer);
      clickCount = 0;
      setMode('mini');
    });
    ring.addEventListener('contextmenu', function (e) {
      e.preventDefault();
      post('bubbleMenu');
    });
  }

  function updateMaxIcon(max) {
    $('maxIcon').innerHTML = '<use href="' + (max ? '#i-restore' : '#i-max') + '"/>';
    $('winMax').title = max ? '还原' : '最大化';
  }

  function removeRoot(root) {
    if (!confirm('从音乐库移除这个文件夹？\n（不会删除磁盘上的文件）')) return;
    fetch('/api/removeroot?path=' + encodeURIComponent(root)).then(function (r) { return r.json(); }).then(function (res) {
      if (res.ok) { toast('已移除文件夹'); setTimeout(function () { loadSongs(true); }, 400); }
      else toast('移除失败');
    }).catch(function () { toast('移除失败'); });
  }

  function playArtist(name) {
    var list = sortList(state.songs.filter(function (s) { return s.artist === name; }));
    if (list.length) playList(list, 0);
  }

  function playAlbum(key) {
    var list = state.songs.filter(function (s) { return albumKey(s) === key; });
    list = sortList(list);
    if (list.length) playList(list, 0);
  }

  /* ---------------- 启动 ---------------- */

  function init() {
    if (state.layout === 'grid') $('layoutBtn').innerHTML = '<svg class="i"><use href="#i-list"/></svg>';
    if (readLS(LS.nowHidden, false)) document.body.classList.add('now-hidden');
    applyLoop();
    applyVolume();
    bind();
    loadSongs(false);
    updateNowUI(null);
    updateProgress();
    try {
      var mode = new URLSearchParams(location.search).get('mode');
      if (mode === 'mini' || mode === 'bubble') setTimeout(function () { setMode(mode, false); }, 350);
    } catch (e) { }
  }

  init();
})();
