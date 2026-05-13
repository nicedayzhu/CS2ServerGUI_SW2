// CS2ServerGUI Web Frontend
(function() {
'use strict';

let ws = null;
let eventPaused = false;
let selectedEntityPtr = null;
let selectedEventData = null;
let eventFilter = 'all';
let entityFilterText = '';
let eventSearchText = '';
let refreshTimer = null;
let authToken = '';
let latestEventId = 0;

// --- Init ---
function init() {
  authToken = readToken();
  if (location.search.indexOf('token=') !== -1) {
    history.replaceState(null, '', location.pathname);
  }
  setupMenuBar();
  setupPanels();
  setupActions();
  setupEventSearch();
  fetchAll().finally(connectWebSocket);
  fetchStatus();
  refreshTimer = setInterval(() => {
    fetchEntities();
    fetchPlayers();
    fetchEntityClasses();
    fetchConVars();
    fetchCommands();
    fetchStringTables();
    fetchStatus();
  }, 2000);
  showWelcomeIfNeeded();
}

function readToken() {
  const m = /[?&]token=([^&]+)/.exec(location.search);
  if (m) { sessionStorage.setItem('cs2gui_token', decodeURIComponent(m[1])); }
  return sessionStorage.getItem('cs2gui_token') || '';
}

function apiUrl(path, withTokenQ) {
  if (!authToken) return path;
  return path + (path.indexOf('?') >= 0 ? '&' : '?') + 'token=' + encodeURIComponent(authToken);
}

async function apiFetch(path, opts) {
  const resp = await fetch(apiUrl(path), opts);
  if (resp.status === 401) {
    authToken = '';
    sessionStorage.removeItem('cs2gui_token');
    location.reload();
  }
  return resp;
}

// --- Menu Bar ---
function setupMenuBar() {
  document.querySelectorAll('.dropdown-item input[data-panel]').forEach(cb => {
    cb.addEventListener('change', () => {
      const panelId = 'panel-' + cb.dataset.panel;
      const panel = document.getElementById(panelId);
      if (panel) panel.style.display = cb.checked ? '' : 'none';
    });
  });
}

// --- Panel Toggle ---
function setupEventSearch() {
  const filter = document.getElementById('event-filter');
  if (filter) {
    filter.addEventListener('input', () => {
      eventSearchText = filter.value.toLowerCase();
      renderEventLog();
    });
  }
}

function setupPanels() {
  // Entity filter
  const filter = document.getElementById('entity-filter');
  if (filter) {
    filter.addEventListener('input', () => {
      entityFilterText = filter.value.toLowerCase();
      renderEntityList();
    });
  }

  // Dumper tabs
  document.querySelectorAll('#panel-dumper .tab').forEach(tab => {
    tab.addEventListener('click', () => {
      document.querySelectorAll('#panel-dumper .tab').forEach(t => t.classList.remove('active'));
      document.querySelectorAll('#panel-dumper .tab-content').forEach(c => c.classList.remove('active'));
      tab.classList.add('active');
      const target = document.getElementById(tab.dataset.tab);
      if (target) target.classList.add('active');
    });
  });

  // Event tabs
  document.querySelectorAll('#panel-event-logger .tab').forEach(tab => {
    tab.addEventListener('click', () => {
      document.querySelectorAll('#panel-event-logger .tab').forEach(t => t.classList.remove('active'));
      tab.classList.add('active');
      eventFilter = tab.dataset.etab === 'events-all' ? 'all' : 
                    tab.dataset.etab === 'events-incoming' ? 'incoming' : 'outgoing';
      renderEventLog();
    });
  });

  // Event pause/clear
  document.getElementById('event-pause-btn')?.addEventListener('click', toggleEventPause);
  document.getElementById('event-clear-btn')?.addEventListener('click', clearEvents);
}

function setupActions() {
  document.getElementById('action-unlock-commands')?.addEventListener('click', async (e) => {
    e.preventDefault();
    try {
      const resp = await apiFetch('/api/unlock/commands', { method: 'POST' });
      const data = await resp.json();
      alert(data.message || 'Done');
    } catch (err) {
      alert('Error: ' + err.message);
    }
  });

  document.getElementById('action-unlock-convars')?.addEventListener('click', async (e) => {
    e.preventDefault();
    try {
      const resp = await apiFetch('/api/unlock/convars', { method: 'POST' });
      const data = await resp.json();
      alert(data.message || 'Done');
    } catch (err) {
      alert('Error: ' + err.message);
    }
  });

  // Dumper export buttons
  document.getElementById('dump-entity-classes-clipboard')?.addEventListener('click', () => {
    let text = '| Class Name | Designer Name |\n| --- | --- |\n';
    document.querySelectorAll('#dumper-entity-table tbody tr').forEach(row => {
      const cells = row.querySelectorAll('td');
      text += `| ${cells[0]?.textContent || ''} | ${cells[1]?.textContent || ''} |\n`;
    });
    navigator.clipboard.writeText(text).then(() => alert('Copied!'));
  });

  document.getElementById('dump-convars-json')?.addEventListener('click', () => {
    const rows = document.querySelectorAll('#dumper-convars-table tbody tr');
    const data = Array.from(rows).map(row => {
      const cells = row.querySelectorAll('td');
      return { Name: cells[0]?.textContent, Type: cells[1]?.textContent, Default: cells[2]?.textContent, Flags: cells[3]?.textContent, Description: cells[4]?.textContent };
    });
    downloadJSON('convars.json', data);
  });

  document.getElementById('dump-commands-json')?.addEventListener('click', () => {
    const rows = document.querySelectorAll('#dumper-commands-table tbody tr');
    const data = Array.from(rows).map(row => {
      const cells = row.querySelectorAll('td');
      return { Name: cells[0]?.textContent, Flags: cells[1]?.textContent, Description: cells[2]?.textContent };
    });
    downloadJSON('commands.json', data);
  });
}

// --- WebSocket ---
function connectWebSocket() {
  const protocol = location.protocol === 'https:' ? 'wss:' : 'ws:';
  const url = apiUrl(protocol + '//' + location.host + '/ws/events');
  ws = new WebSocket(url);

  ws.onopen = () => {
    setWSStatus(true);
    syncEventsAfter(latestEventId);
  };

  ws.onmessage = (evt) => {
    try {
      const data = JSON.parse(evt.data);
      addEventToLog(data);
    } catch(e) {}
  };

  ws.onclose = () => {
    setWSStatus(false);
    setTimeout(connectWebSocket, 3000);
  };

  ws.onerror = () => {
    setWSStatus(false);
  };
}

function setWSStatus(connected) {
  const el = document.getElementById('ws-status');
  if (el) {
    el.textContent = connected ? 'WS: Connected' : 'WS: Disconnected';
    el.className = connected ? 'connected' : 'disconnected';
  }
}

// --- Data Fetching ---
async function fetchAll() {
  await Promise.all([
    fetchEntities(),
    fetchPlayers(),
    fetchEntityClasses(),
    fetchConVars(),
    fetchCommands(),
    fetchStringTables(),
    fetchEvents()
  ]);
}

async function fetchStatus() {
  try {
    const resp = await apiFetch('/api/status');
    const status = await resp.json();
    const mapEl = document.getElementById('status-map');
    if (mapEl) mapEl.textContent = status.mapName || '-';
  } catch(e) {}
}

async function fetchEntities() {
  try {
    const resp = await apiFetch('/api/entities');
    window._entities = await resp.json();
    renderEntityList();
  } catch(e) { console.error('fetch entities:', e); }
}

async function fetchPlayers() {
  try {
    const resp = await apiFetch('/api/players');
    const players = await resp.json();
    renderPlayerList(players);
  } catch(e) {}
}

async function fetchEntityClasses() {
  try {
    const resp = await apiFetch('/api/entityclasses');
    const classes = await resp.json();
    renderEntityClasses(classes);
  } catch(e) {}
}

async function fetchConVars() {
  try {
    const resp = await apiFetch('/api/convars');
    const convars = await resp.json();
    renderConVars(convars);
  } catch(e) {}
}

async function fetchCommands() {
  try {
    const resp = await apiFetch('/api/commands');
    const commands = await resp.json();
    renderCommands(commands);
  } catch(e) {}
}

async function fetchStringTables() {
  try {
    const resp = await apiFetch('/api/stringtables');
    const tables = await resp.json();
    renderStringTableList(tables);
  } catch(e) {}
}

async function fetchEvents() {
  try {
    const resp = await apiFetch('/api/events');
    const events = await resp.json();
    window._events = events;
    latestEventId = 0;
    for (const evt of events || []) {
      if ((evt.id || 0) > latestEventId) latestEventId = evt.id || 0;
    }
    renderEventLog();
  } catch(e) {}
}

async function syncEventsAfter(lastId) {
  try {
    const resp = await apiFetch('/api/events/after/' + lastId);
    const events = await resp.json();
    for (const evt of events || []) addEventToLog(evt);
  } catch(e) {}
}

// --- Render Functions ---
function renderEntityList() {
  const entities = window._entities || [];
  const tbody = document.querySelector('#entity-table tbody');
  if (!tbody) return;

  let html = '';
  for (const ent of entities) {
    if (entityFilterText && !ent.className.toLowerCase().includes(entityFilterText)) continue;
    const sel = ent.entityPtr === selectedEntityPtr ? ' selected' : '';
    const idx = ent.index || 0;
    html += `<tr class="${sel}" data-ptr="${ent.entityPtr}">
      <td>${idx}</td>
      <td>${esc(ent.className)}</td>
      <td>${esc(ent.designerName)}</td>
    </tr>`;
  }
  tbody.innerHTML = html;

  // Click handler
  tbody.querySelectorAll('tr').forEach(row => {
    row.addEventListener('click', async () => {
      const ptr = row.dataset.ptr;
      selectedEntityPtr = ptr;
      renderEntityList();
      try {
        const resp = await apiFetch('/api/entity/' + ptr);
        const fields = await resp.json();
        renderEntityFields(fields);
      } catch(e) {}
    });
  });
}

function renderEntityFields(fields) {
  const tbody = document.querySelector('#entity-fields-table tbody');
  if (!tbody) return;

  let html = '';
  renderFieldRows(fields, 0, '', (h) => { html += h; });
  tbody.innerHTML = html;

  tbody.querySelectorAll('.expand-toggle').forEach(el => {
    el.addEventListener('click', (e) => {
      e.stopPropagation();
      const rowId = el.dataset.row;
      const parent = document.getElementById(rowId);
      if (!parent) return;
      const isExpanded = parent.dataset.childrenExpanded === '1';
      parent.dataset.childrenExpanded = isExpanded ? '0' : '1';
      el.textContent = isExpanded ? '+' : '-';
      tbody.querySelectorAll('.child-of-' + rowId).forEach(r => {
        r.style.display = isExpanded ? 'none' : '';
      });
    });
  });
}

function renderFieldRows(fields, depth, parentId, add) {
  const indent = depth * 20;
  for (const f of fields || []) {
    const netMark = f.isNetworked ? ' [net]' : '';
    const hasKids = f.children && f.children.length > 0;
    const rowId = 'ef' + (Math.random() * 1e6 | 0);
    const cls = (hasKids ? 'has-children' : '') + (parentId ? ' child-row child-of-' + parentId : '');
    const style = parentId ? 'style="display:none"' : '';
    const expandIcon = hasKids ? '<span class="expand-toggle" data-row="' + rowId + '">+</span> ' : '';
    add(`<tr id="${rowId}" class="${cls}" data-children-expanded="0" ${style}>
      <td style="padding-left:${indent}px">${expandIcon}${esc(f.name)}${netMark}</td>
      <td>${esc(f.type)}</td>
      <td>${f.offset || 0}</td>
      <td class="field-value">${esc(f.value)}</td>
    </tr>`);
    if (hasKids) {
      renderFieldRows(f.children, depth + 1, rowId, add);
    }
  }
}

function renderPlayerList(players) {
  const tbody = document.querySelector('#player-table tbody');
  if (!tbody) return;

  let html = '';
  for (const p of players || []) {
    const ctrlIdx = p.controllerIndex || 0;
    const pawnIdx = p.pawnIndex || 0;
    const ctrlPtr = esc(p.controllerPtr || '');
    const pawnPtr = esc(p.pawnPtr || '');
    const pname = esc(p.name || '');
    html += `<tr data-ctrlptr="${ctrlPtr}" data-pawnptr="${pawnPtr}" data-pname="${pname}">
      <td>${p.slot}</td>
      <td>${p.userId}</td>
      <td>${pname}</td>
      <td>${p.steamId64}</td>
      <td>${esc(p.state)}</td>
      <td>${ctrlIdx}</td>
      <td>${pawnIdx}</td>
    </tr>`;
  }
  tbody.innerHTML = html;

  tbody.querySelectorAll('tr').forEach(row => {
    row.addEventListener('click', async () => {
      var ptr = row.dataset.ctrlptr;
      if (ptr) {
        selectedEntityPtr = ptr;
        document.querySelector('[data-panel="entity-browser"]').checked = true;
        document.getElementById('panel-entity-browser').style.display = '';
        renderEntityList();
        try {
          const resp = await apiFetch('/api/entity/' + ptr);
          const fields = await resp.json();
          renderEntityFields(fields);
        } catch(e) {}
      }
    });
  });
}

function renderStringTableList(tables) {
  const tbody = document.querySelector('#st-list-table tbody');
  if (!tbody) return;

  let html = '';
  for (const t of tables || []) {
    html += `<tr data-name="${esc(t.name)}">
      <td>${t.id}</td>
      <td>${esc(t.name)}</td>
      <td>${t.numStrings}</td>
    </tr>`;
  }
  tbody.innerHTML = html;

  tbody.querySelectorAll('tr').forEach(row => {
    row.addEventListener('click', async () => {
      const name = row.dataset.name;
      try {
        const resp = await apiFetch('/api/stringtables/' + encodeURIComponent(name));
        const strings = await resp.json();
        renderStringTableStrings(strings);
      } catch(e) {}
    });
  });
}

function renderStringTableStrings(strings) {
  const tbody = document.querySelector('#st-strings-table tbody');
  if (!tbody) return;

  let html = '';
  for (const s of strings || []) {
    html += `<tr><td>${s.index}</td><td>${esc(s.value)}</td></tr>`;
  }
  tbody.innerHTML = html;
}

function renderEntityClasses(classes) {
  const tbody = document.querySelector('#dumper-entity-table tbody');
  if (!tbody) return;

  let html = '';
  for (const c of classes || []) {
    html += `<tr><td>${esc(c.className)}</td><td>${esc(c.designerName)}</td></tr>`;
  }
  tbody.innerHTML = html;
}

function renderConVars(convars) {
  const tbody = document.querySelector('#dumper-convars-table tbody');
  if (!tbody) return;

  let html = '';
  for (const c of convars || []) {
    html += `<tr><td>${esc(c.name)}</td><td>${esc(c.type)}</td><td>${esc(c.defaultValue)}</td><td>${esc(c.flags)}</td><td>${esc(c.description)}</td></tr>`;
  }
  tbody.innerHTML = html;
}

function renderCommands(commands) {
  const tbody = document.querySelector('#dumper-commands-table tbody');
  if (!tbody) return;

  let html = '';
  for (const c of commands || []) {
    html += `<tr><td>${esc(c.name)}</td><td>${esc(c.flags)}</td><td>${esc(c.description)}</td></tr>`;
  }
  tbody.innerHTML = html;
}

function renderEventLog() {
  const events = window._events || [];
  const tbody = document.querySelector('#event-log-table tbody');
  if (!tbody) return;

  let filtered = events;
  if (eventFilter === 'incoming') filtered = events.filter(e => e.direction === 'incoming');
  else if (eventFilter === 'outgoing') filtered = events.filter(e => e.direction === 'outgoing');
  if (eventSearchText) filtered = filtered.filter(e => 
    formatEventName(e).toLowerCase().includes(eventSearchText) ||
    (e.data || '').toLowerCase().includes(eventSearchText) ||
    (e.senderName || '').toLowerCase().includes(eventSearchText));

  let html = '';
  for (const e of filtered) {
    const dirClass = e.direction === 'incoming' ? 'dir-in' : 'dir-out';
    const displayName = formatEventName(e);
    html += `<tr data-id="${e.id}">
      <td>${esc(e.timestamp)}</td>
      <td class="${dirClass}">${e.direction === 'incoming' ? 'IN' : 'OUT'}</td>
      <td>${esc(displayName)}</td>
      <td>${esc(e.senderName)}</td>
      <td>${e.size || 0}</td>
    </tr>`;
  }
  tbody.innerHTML = html;

  document.getElementById('event-count').textContent = 'Events: ' + filtered.length;

  tbody.querySelectorAll('tr').forEach(row => {
    row.addEventListener('click', () => {
      const id = parseInt(row.dataset.id);
      const evt = events.find(e => e.id === id);
      if (evt) {
        document.getElementById('event-detail').textContent = evt.data || '(empty)';
      }
    });
  });
}

function formatEventName(evt) {
  const name = evt && evt.name ? String(evt.name) : '';
  const messageId = evt && Number.isInteger(evt.messageId) ? evt.messageId : null;
  if (messageId === null) return name;
  return name ? name + ' [' + messageId + ']' : '[' + messageId + ']';
}

function addEventToLog(evt) {
  if (eventPaused) return;
  if (!window._events) window._events = [];
  if ((evt.id || 0) <= latestEventId && window._events.some(e => e.id === evt.id)) return;
  if ((evt.id || 0) > latestEventId) latestEventId = evt.id || 0;
  window._events.unshift(evt);
  if (window._events.length > 5000) window._events.length = 5000;
  renderEventLog();
}

// --- Event Controls ---
function toggleEventPause() {
  eventPaused = !eventPaused;
  const btn = document.getElementById('event-pause-btn');
  if (btn) btn.textContent = eventPaused ? 'Resume' : 'Pause';

  const url = eventPaused ? '/api/events/pause' : '/api/events/resume';
  apiFetch(url).catch(() => {});
}

function clearEvents() {
  window._events = [];
  latestEventId = 0;
  renderEventLog();
  document.getElementById('event-detail').textContent = 'Select an event to view details...';
  apiFetch('/api/events/clear').catch(() => {});
}

// --- Welcome Modal ---
function showWelcomeIfNeeded() {
  const seen = getCookie('cs2gui_welcome_seen');
  if (!seen) {
    document.getElementById('welcome-modal').style.display = 'flex';
    document.getElementById('welcome-understand').addEventListener('click', () => {
      document.getElementById('welcome-modal').style.display = 'none';
      setCookie('cs2gui_welcome_seen', '1', 365);
    });
  }
}

// --- Helpers ---
function esc(s) {
  if (s === null || s === undefined) return '';
  const div = document.createElement('div');
  div.textContent = String(s);
  return div.innerHTML;
}

function downloadJSON(filename, data) {
  const blob = new Blob([JSON.stringify(data, null, 2)], { type: 'application/json' });
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = filename;
  a.click();
  URL.revokeObjectURL(url);
}

function setCookie(name, value, days) {
  const d = new Date();
  d.setTime(d.getTime() + days * 86400000);
  document.cookie = name + '=' + value + ';expires=' + d.toUTCString() + ';path=/';
}

function getCookie(name) {
  const match = document.cookie.match(new RegExp('(^| )' + name + '=([^;]+)'));
  return match ? match[2] : null;
}

// --- Start ---
document.addEventListener('DOMContentLoaded', init);

})();
