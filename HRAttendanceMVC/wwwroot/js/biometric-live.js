let state = {
  requireSetup: true,
  employees: [],
  machines: [],
  punches: [],
  serverInfo: null,
  syncedAt: null,
  dbAvailable: false,
  dbError: null
};

let autoTimer = null;

function getAntiforgeryToken() {
  const input = document.querySelector('#bioAntiforgeryForm input[name="__RequestVerificationToken"]');
  return input ? input.value : '';
}

function authHeaders(extra = {}) {
  const headers = { ...extra };
  const token = getAntiforgeryToken();
  if (token) headers['RequestVerificationToken'] = token;
  return headers;
}

function esc(v) {
  return String(v ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');
}

function localDateOffsetStr(daysOffset = 0) {
  const d = new Date();
  d.setDate(d.getDate() + daysOffset);
  const pad = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

function todayStr() {
  return localDateOffsetStr(0);
}

function formatDateDisplay(yyyyMmDd) {
  const m = String(yyyyMmDd || '').match(/^(\d{4})-(\d{2})-(\d{2})/);
  return m ? `${m[3]}-${m[2]}-${m[1]}` : String(yyyyMmDd || '-');
}

function formatTime12(hhmmss) {
  const m = String(hhmmss || '').match(/^(\d{2}):(\d{2})(?::(\d{2}))?/);
  if (!m) return String(hhmmss || '-');
  let h = Number(m[1]);
  const ampm = h >= 12 ? 'PM' : 'AM';
  h = h % 12 || 12;
  return `${String(h).padStart(2, '0')}:${m[2]}:${m[3] || '00'} ${ampm}`;
}

function formatDateTime12(dt) {
  const s = String(dt || '').trim();
  const m = s.match(/^(\d{4}-\d{2}-\d{2})[ T](\d{2}:\d{2}:\d{2})/);
  if (!m) return s || '-';
  return `${formatDateDisplay(m[1])}, ${formatTime12(m[2])}`;
}

function formatNow12() {
  const d = new Date();
  const pad = (n) => String(n).padStart(2, '0');
  const datePart = `${pad(d.getDate())}-${pad(d.getMonth() + 1)}-${d.getFullYear()}`;
  const timePart = formatTime12(`${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`);
  return `${datePart}, ${timePart}`;
}

function showToast(msg) {
  const el = document.getElementById('toast');
  if (!el) return;
  el.textContent = msg;
  el.classList.remove('bio-hidden');
  clearTimeout(el._timer);
  el._timer = setTimeout(() => el.classList.add('bio-hidden'), 3200);
}

function switchTab(name) {
  document.querySelectorAll('.bio-tab').forEach((b) => b.classList.toggle('active', b.dataset.tab === name));
  document.querySelectorAll('.bio-panel').forEach((p) => p.classList.toggle('active', p.id === `tab-${name}`));
}

document.querySelectorAll('.bio-tab').forEach((btn) => {
  btn.addEventListener('click', () => switchTab(btn.dataset.tab));
});

document.getElementById('btnQuickConnect').addEventListener('click', () => switchTab('machines'));

document.getElementById('summaryDate').value = todayStr();
document.getElementById('customDate').value = todayStr();

document.getElementById('dateFilter').addEventListener('change', (e) => {
  document.getElementById('customDate').classList.toggle('bio-hidden', e.target.value !== 'custom');
  renderPunches();
});
document.getElementById('customDate').addEventListener('change', renderPunches);
document.getElementById('searchPunch').addEventListener('input', renderPunches);
document.getElementById('machineFilter').addEventListener('change', renderPunches);
document.getElementById('summaryDate').addEventListener('change', renderSummary);
document.getElementById('searchSummary').addEventListener('input', renderSummary);
document.getElementById('btnSummaryToday').addEventListener('click', () => {
  document.getElementById('summaryDate').value = todayStr();
  renderSummary();
});
document.getElementById('searchEmp').addEventListener('input', renderEmployees);

document.getElementById('btnSyncNow').addEventListener('click', async () => {
  const btn = document.getElementById('btnSyncNow');
  btn.disabled = true;
  btn.textContent = 'Syncing...';
  try {
    const res = await fetch('/api/biometric-live/sync', {
      method: 'POST',
      headers: authHeaders()
    });
    const data = await res.json();
    applyData(data);
    showToast(data.syncNote || 'Synced');
    if (data.syncNote && data.syncNote.includes('Bridge')) {
      setTimeout(() => loadDashboard(true), 11000);
    }
  } catch {
    showToast('Sync failed');
  } finally {
    btn.disabled = false;
    btn.textContent = 'Sync Now';
  }
});

document.getElementById('autoRefresh').addEventListener('change', setupAutoRefresh);

function setupAutoRefresh() {
  clearInterval(autoTimer);
  if (document.getElementById('autoRefresh').checked) {
    autoTimer = setInterval(() => loadDashboard(false), 10000);
  }
}

async function loadDashboard(force = false) {
  try {
    const res = await fetch(force ? '/api/biometric-live/dashboard?force=1' : '/api/biometric-live/dashboard');
    if (!res.ok) throw new Error('HTTP ' + res.status);
    const data = await res.json();
    applyData(data);
  } catch {
    document.getElementById('syncStatusText').textContent = 'Server disconnected';
    document.getElementById('syncDot').classList.remove('online');
  }
}

function updateHeaderClock() {
  const dot = document.getElementById('syncDot');
  const txt = document.getElementById('syncStatusText');
  if (!state || !state.ok) return;
  const nowStr = formatNow12();
  if (state.requireSetup) {
    dot.classList.remove('online');
    txt.textContent = `Time: ${nowStr}  •  Machine Setup Required`;
  } else {
    const anyConnected = (state.machines || []).some((m) => m.enabled !== false && /^Connected|^Online/i.test(m.lastStatus || ''));
    dot.classList.toggle('online', anyConnected);
    txt.textContent = anyConnected
      ? `Time: ${nowStr}  •  Connected (Last Sync: ${formatDateTime12(state.syncedAt)})`
      : `Time: ${nowStr}  •  Not Connected / Waiting for Machine Data`;
  }
}

function mountSetupCard(isFirstSetup) {
  const card = document.getElementById('setupCard');
  const firstMount = document.getElementById('firstSetupMount');
  const tabMount = document.getElementById('tabSetupMount');
  const dash = document.getElementById('dashboardView');
  const actions = document.getElementById('topbarActions');

  card.classList.remove('bio-hidden');
  if (isFirstSetup) {
    firstMount.classList.remove('bio-hidden');
    dash.classList.add('bio-hidden');
    actions.classList.add('bio-hidden');
    if (card.parentElement !== firstMount) firstMount.appendChild(card);
  } else {
    firstMount.classList.add('bio-hidden');
    dash.classList.remove('bio-hidden');
    actions.classList.remove('bio-hidden');
    if (card.parentElement !== tabMount) tabMount.appendChild(card);
  }
}

function applyData(data) {
  if (!data || !data.ok) return;
  state = data;
  updateHeaderClock();
  mountSetupCard(Boolean(data.requireSetup));
  renderServerHint();

  if (data.requireSetup) return;

  const today = todayStr();
  const punches = data.punches || [];
  const employees = data.employees || [];
  const machines = data.machines || [];
  const todayPunches = punches.filter((p) => String(p.punchTime || '').startsWith(today));
  const presentSet = new Set(todayPunches.map((p) => p.cardNo || p.shortId));
  const activeCount = machines.filter((m) => m.enabled !== false).length;

  document.getElementById('statTodayPunches').textContent = todayPunches.length;
  document.getElementById('statPresentToday').textContent = presentSet.size;
  document.getElementById('statEmployees').textContent = employees.length;
  document.getElementById('statMachines').textContent = activeCount;

  populateMachineFilter();
  renderPunches();
  renderSummary();
  renderEmployees();
  renderMachines();
}

function renderServerHint() {
  const info = state.serverInfo;
  if (!info) return;
  const isLocal = /^(localhost|127\.0\.0\.1)$/i.test(window.location.hostname);
  const origin = isLocal && info.localIPs && info.localIPs[0]
    ? `http://${info.localIPs[0].address}:${window.location.port || info.httpPort}`
    : window.location.origin;
  const host = new URL(origin).hostname;
  document.getElementById('serverHintLine').innerHTML =
    `Remote / Deployed connect ke liye machine me Server URL: <code>${esc(origin)}/iclock/cdata</code> ya Push API <code>${esc(origin)}/api/push</code> (Host: <code>${esc(host)}</code>) daalein.`;
}

function populateMachineFilter() {
  const sel = document.getElementById('machineFilter');
  const current = sel.value;
  const opts = ['<option value="all">All Machines</option>'];
  const seen = new Set();
  for (const m of (state.machines || [])) {
    if (m.enabled === false) continue;
    const label = `${m.name} (${m.serialNo})`;
    if (!seen.has(m.serialNo)) {
      seen.add(m.serialNo);
      opts.push(`<option value="${esc(m.serialNo)}">${esc(label)}</option>`);
    }
  }
  sel.innerHTML = opts.join('');
  if ([...sel.options].some((o) => o.value === current)) sel.value = current;
}

function getFilteredPunches() {
  const q = document.getElementById('searchPunch').value.trim().toLowerCase();
  const df = document.getElementById('dateFilter').value;
  const custom = document.getElementById('customDate').value;
  const mf = document.getElementById('machineFilter').value;
  const today = todayStr();
  const sevenDaysAgo = localDateOffsetStr(-6);

  return (state.punches || []).filter((p) => {
    const dt = String(p.punchTime || '').slice(0, 10);
    if (df === 'today' && dt !== today) return false;
    if (df === '7days' && dt < sevenDaysAgo) return false;
    if (df === 'custom' && custom && dt !== custom) return false;
    if (mf !== 'all' && p.serialNo !== mf) return false;
    if (q) {
      const hay = `${p.empName} ${p.cardNo} ${p.shortId} ${p.serialNo} ${p.machineName} ${p.location} ${p.department}`.toLowerCase();
      if (!hay.includes(q)) return false;
    }
    return true;
  });
}

function renderPunches() {
  const list = getFilteredPunches();
  const body = document.getElementById('punchTableBody');
  const shown = list.slice(0, 300);

  if (!shown.length) {
    body.innerHTML = '<tr><td colspan="8" style="text-align:center;color:#64748b;padding:24px;">Waiting for punch data from your connected machine...</td></tr>';
  } else {
    body.innerHTML = shown
      .map((p, i) => {
        const ioClass = p.inout === 'OUT' ? 'bio-badge-out' : 'bio-badge-in';
        return `<tr>
          <td>${i + 1}</td>
          <td><strong>${esc(formatDateTime12(p.punchTime))}</strong></td>
          <td>${esc(p.cardNo)}</td>
          <td>${esc(p.empName)}</td>
          <td>${esc(p.department)}</td>
          <td>${esc(p.machineName)} <span style="color:#64748b;font-size:12px;">(${esc(p.serialNo)})</span></td>
          <td><span class="bio-badge ${ioClass}">${esc(p.inout)}</span></td>
          <td><span class="bio-badge bio-badge-src">${esc(p.source)}</span></td>
        </tr>`;
      })
      .join('');
  }
  document.getElementById('punchCountInfo').textContent = `Showing ${shown.length} of ${list.length} records`;
}

function renderSummary() {
  const dateVal = document.getElementById('summaryDate').value || todayStr();
  const q = document.getElementById('searchSummary').value.trim().toLowerCase();
  const dayPunches = (state.punches || []).filter((p) => String(p.punchTime || '').startsWith(dateVal));

  const byEmp = new Map();
  for (const p of dayPunches) {
    const key = p.cardNo || p.shortId;
    if (!byEmp.has(key)) byEmp.set(key, { cardNo: p.cardNo, empName: p.empName, times: [] });
    byEmp.get(key).times.push(String(p.punchTime).slice(11, 19));
  }

  let rows = [...byEmp.values()].map((r) => {
    const sorted = [...r.times].sort();
    const first = sorted[0];
    const last = sorted[sorted.length - 1];
    let dur = '-';
    if (sorted.length > 1) {
      const [h1, m1] = first.split(':').map(Number);
      const [h2, m2] = last.split(':').map(Number);
      const mins = (h2 * 60 + m2) - (h1 * 60 + m1);
      if (mins >= 0) dur = `${Math.floor(mins / 60)}h ${mins % 60}m`;
    }
    return { ...r, first: formatTime12(first), last: sorted.length > 1 ? formatTime12(last) : '-', count: sorted.length, dur };
  });

  if (q) rows = rows.filter((r) => `${r.cardNo} ${r.empName}`.toLowerCase().includes(q));

  const body = document.getElementById('summaryTableBody');
  if (!rows.length) {
    body.innerHTML = '<tr><td colspan="8" style="text-align:center;color:#64748b;padding:24px;">No attendance punches on this date.</td></tr>';
    return;
  }
  body.innerHTML = rows
    .map((r, i) => `<tr>
      <td>${i + 1}</td>
      <td>${esc(formatDateDisplay(dateVal))}</td>
      <td>${esc(r.cardNo)}</td>
      <td><strong>${esc(r.empName)}</strong></td>
      <td><span class="bio-badge bio-badge-in">${esc(r.first)}</span></td>
      <td>${r.last !== '-' ? `<span class="bio-badge bio-badge-out">${esc(r.last)}</span>` : '-'}</td>
      <td>${r.count}</td>
      <td>${esc(r.dur)}</td>
    </tr>`)
    .join('');
}

function renderEmployees() {
  const q = document.getElementById('searchEmp').value.trim().toLowerCase();
  const list = (state.employees || []).filter((e) => !q || `${e.EmpName} ${e.SerialNumber || ''} ${e.CardNo || ''} ${e.Dept_Names || ''}`.toLowerCase().includes(q));
  const body = document.getElementById('empTableBody');
  if (!list.length) {
    body.innerHTML = '<tr><td colspan="6" style="text-align:center;color:#64748b;padding:24px;">No employees found.</td></tr>';
    return;
  }
  body.innerHTML = list
    .map((e, i) => `<tr>
      <td>${i + 1}</td>
      <td>${esc(e.SerialNumber || e.EmpCode || '-')}</td>
      <td>${esc(e.CardNo || '-')}</td>
      <td><strong>${esc(e.EmpName)}</strong></td>
      <td>${esc(e.Dept_Names || '-')}</td>
      <td>${esc(e.Desig_names || '-')}</td>
    </tr>`)
    .join('');
}

function renderMachines() {
  const box = document.getElementById('machineCards');
  box.innerHTML = (state.machines || [])
    .map((m) => {
      const st = String(m.lastStatus || 'Not Connected');
      const badgeCls = /^Connected|^Online/i.test(st) ? 'bio-badge-in' : (/^Waiting/i.test(st) ? 'bio-badge-out' : 'bio-badge-err');
      return `<div class="bio-machine-card">
        <div class="bio-machine-top">
          <div>
            <strong>${esc(m.brand || '')} ${esc(m.model || '')}</strong> • ${esc(m.location)}
          </div>
          <span class="bio-badge ${badgeCls}">${esc(st)}</span>
        </div>
        <div class="bio-machine-meta">
          <span>Serial: <strong>${esc(m.serialNo)}</strong></span>
          ${m.ip ? `<span>IP: ${esc(m.ip)}</span>` : ''}
          <span>Punches: <strong>${m.punchCount || 0}</strong></span>
          ${m.lastPunch ? `<span>Last: ${esc(formatDateTime12(m.lastPunch))}</span>` : ''}
        </div>
        <div class="bio-machine-actions">
          ${m.ip ? `<button type="button" class="bio-btn bio-btn-sm bio-btn-primary" onclick="pullMachine('${esc(m.id)}','${esc(m.ip)}',${Number(m.port) || 5005},'${esc(m.serialNo)}')">Pull Data Now</button>` : ''}
          <button type="button" class="bio-btn bio-btn-sm bio-btn-danger" onclick="deleteMachine('${esc(m.id)}')">Remove</button>
        </div>
      </div>`;
    })
    .join('');
}

window.pullMachine = async (id, ip, port, serialNo) => {
  showToast(`Pulling data from ${ip}...`);
  const res = await fetch('/api/biometric-live/machines/pull', {
    method: 'POST',
    headers: authHeaders({ 'Content-Type': 'application/json' }),
    body: JSON.stringify({ id, ip, port, serialNo })
  });
  const data = await res.json();
  showToast(data.ok ? `Pulled ${data.totalOnDevice} logs (${data.added} new)` : (data.error || 'Pull failed'));
  loadDashboard(true);
};

window.deleteMachine = async (id) => {
  await fetch(`/api/biometric-live/machines?id=${encodeURIComponent(id)}`, {
    method: 'DELETE',
    headers: authHeaders()
  });
  showToast('Machine removed');
  loadDashboard(true);
};

document.getElementById('mBrand').addEventListener('change', (e) => {
  document.getElementById('otherBrandWrap').classList.toggle('bio-hidden', e.target.value !== 'Other');
});

document.getElementById('machineForm').addEventListener('submit', async (e) => {
  e.preventDefault();
  const submitBtn = e.target.querySelector('button[type="submit"]');
  const prevText = submitBtn.textContent;
  submitBtn.disabled = true;
  submitBtn.textContent = 'Checking Machine...';

  try {
    const brandSel = document.getElementById('mBrand').value;
    const brand = brandSel === 'Other' ? (document.getElementById('mBrandOther').value.trim() || 'Biometric') : brandSel;
    const model = document.getElementById('mModel').value.trim();
    const serialNo = document.getElementById('mSerial').value.trim();
    const ip = document.getElementById('mIp').value.trim();
    const location = document.getElementById('mLocation').value.trim();
    const port = brand.toLowerCase().includes('realtime') ? 5005 : 4370;

    const res = await fetch('/api/biometric-live/machines', {
      method: 'POST',
      headers: authHeaders({ 'Content-Type': 'application/json' }),
      body: JSON.stringify({
        brand,
        model,
        serialNo,
        ip,
        port,
        location,
        name: `${brand} ${model} (${location})`,
        mode: 'auto'
      })
    });
    const data = await res.json();
    if (data.ok) {
      e.target.reset();
      document.getElementById('otherBrandWrap').classList.add('bio-hidden');
      showToast(data.message || (data.connected ? 'Machine connected!' : 'Saved'));
      await loadDashboard(true);
      switchTab(data.connected ? 'punches' : 'machines');
    } else {
      showToast(data.error || 'Could not save machine');
    }
  } finally {
    submitBtn.disabled = false;
    submitBtn.textContent = prevText;
  }
});

document.getElementById('btnExportCsv').addEventListener('click', () => {
  const list = getFilteredPunches();
  const header = ['Date Time', 'Card No', 'Employee Name', 'Department', 'Machine', 'Serial No', 'In/Out', 'Source'];
  const lines = [header.join(',')];
  for (const p of list) {
    const row = [formatDateTime12(p.punchTime), p.cardNo, p.empName, p.department, p.machineName, p.serialNo, p.inout, p.source]
      .map((v) => `"${String(v ?? '').replace(/"/g, '""')}"`);
    lines.push(row.join(','));
  }
  const blob = new Blob([lines.join('\n')], { type: 'text/csv;charset=utf-8;' });
  const a = document.createElement('a');
  a.href = URL.createObjectURL(blob);
  a.download = `biometric-punches-${todayStr()}.csv`;
  a.click();
});

loadDashboard(true);
setupAutoRefresh();
setInterval(updateHeaderClock, 1000);
