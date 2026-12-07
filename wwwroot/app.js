(function () {
  const TOKEN_KEY = 'minipay_access_token';
  const APIKEY_KEY = 'minipay_apikey';
  const DEFAULT_APIKEY = 'demo-pay';
  let accessToken = sessionStorage.getItem(TOKEN_KEY) || '';
  let currentSession = null;

  function updateAuthUI() {
    const badge = document.getElementById('userBadge');
    const btnIn = document.getElementById('btnAuthLogin');
    const btnOut = document.getElementById('btnAuthLogout');
    if (currentSession && currentSession.authenticated) {
      const label = currentSession.name || currentSession.email || 'Người dùng';
      if (badge) { badge.textContent = label; badge.style.display = 'inline-flex'; }
      if (btnIn) btnIn.style.display = 'none';
      if (btnOut) btnOut.style.display = 'inline-flex';
    } else {
      if (badge) badge.style.display = 'none';
      if (btnIn) btnIn.style.display = 'inline-flex';
      if (btnOut) btnOut.style.display = 'none';
    }
  }

  function openLoginModal(errMsg) {
    const bg = document.getElementById('loginModalBg');
    const errEl = document.getElementById('loginError');
    if (errMsg) { errEl.textContent = errMsg; errEl.style.display = 'block'; }
    else { errEl.textContent = ''; errEl.style.display = 'none'; }
    bg.style.display = 'flex';
    setTimeout(() => {
      const emailEl = document.getElementById('loginEmail');
      if (emailEl && !emailEl.value) emailEl.focus();
      else document.getElementById('loginPassword')?.focus();
    }, 30);
  }

  function closeLoginModal() {
    document.getElementById('loginModalBg').style.display = 'none';
  }

  async function checkSession() {
    try {
      const r = await fetch('/api/auth/session', { credentials: 'include' });
      if (r.ok) {
        const s = await r.json();
        currentSession = s && s.authenticated ? s : null;
        updateAuthUI();
        return !!currentSession;
      }
    } catch {}
    currentSession = null;
    updateAuthUI();
    return false;
  }

  const MODULES = {
    overview: {
      title: 'Tổng quan',
      items: [
        { id: 'overview', label: 'Bảng điều khiển thanh toán' },
        { id: 'payments', label: 'Giao dịch gần đây' },
        { id: 'reconcile', label: 'Đợt đối soát gần đây' }
      ]
    },
    payments: {
      title: 'Giao dịch & QR',
      items: [
        { id: 'payments', label: 'Danh sách yêu cầu thu tiền' },
        { id: 'newPay', label: 'Tạo yêu cầu & Bank QR', action: 'newPay' }
      ]
    },
    reconcile: {
      title: 'Đối soát ngân hàng',
      items: [
        { id: 'reconcile', label: 'Lịch sử đợt đối soát' },
        { id: 'newBatch', label: 'Nạp sao kê & Đối soát', action: 'newBatch' }
      ]
    },
    settlement: {
      title: 'Bảng kê quyết toán',
      items: [
        { id: 'settlement', label: 'Tổng hợp quyết toán' }
      ]
    }
  };

  let state = {
    tab: 'overview',
    subFilter: '',
    collapsed: false,
    summary: null,
    settlement: null,
    payments: [],
    batches: []
  };

  const fmtMoney = (n) => Number(n || 0).toLocaleString('vi-VN') + 'đ';
  const fmtDate = (s) => s ? String(s).replace('T', ' ').slice(0, 16) : '—';
  const esc = (s) => String(s ?? '').replace(/[&<>"']/g, m => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[m]));

  function flash(text, ok = true) {
    const el = document.getElementById('flashBox');
    el.innerHTML = `<div class="flash ${ok ? 'ok' : 'err'}"><span>${esc(text)}</span></div>`;
    setTimeout(() => { if (el.firstChild) el.innerHTML = ''; }, 4500);
  }

  function downloadCsv(filename, headers, rows) {
    const q = v => `"${String(v ?? '').replace(/"/g, '""')}"`;
    const csv = [headers.map(q).join(','), ...rows.map(r => r.map(q).join(','))].join('\n');
    const blob = new Blob(['\uFEFF' + csv], { type: 'text/csv;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a'); a.href = url; a.download = filename; a.click();
    URL.revokeObjectURL(url);
  }

  function qrSvg(seedStr) {
    let h = 2166136261;
    for (let i = 0; i < seedStr.length; i++) { h ^= seedStr.charCodeAt(i); h = Math.imul(h, 16777619); }
    let cells = '';
    for (let r = 0; r < 11; r++) {
      for (let c = 0; c < 11; c++) {
        const corner = (r < 3 && c < 3) || (r < 3 && c > 7) || (r > 7 && c < 3);
        const bit = corner || (((h >>> ((r * 11 + c) % 24)) ^ (r * 7 + c * 13)) & 1);
        if (bit) cells += `<rect x="${4 + c * 7}" y="${4 + r * 7}" width="6" height="6" rx="1" fill="#0f172a"/>`;
      }
    }
    return `<svg width="86" height="86" viewBox="0 0 86 86" style="background:#fff;border-radius:8px;border:1px solid #cbd5e1;flex-shrink:0;">${cells}</svg>`;
  }

  function payBadge(st) {
    if (st === 'Paid') return '<span class="badge success">Đã thanh toán</span>';
    if (st === 'Pending') return '<span class="badge warning">Chờ thanh toán</span>';
    if (st === 'Refunded') return '<span class="badge info">Đã hoàn tiền</span>';
    return '<span class="badge danger">Thất bại</span>';
  }

  function batchBadge(st) {
    if (st === 'Completed') return '<span class="badge success">Khớp hoàn toàn</span>';
    if (st === 'Discrepant') return '<span class="badge danger">Có sai lệch</span>';
    return '<span class="badge warning">Chờ xử lý</span>';
  }

  async function apiReq(url, opts = {}) {
    const headers = { 'X-Api-Key': localStorage.getItem(APIKEY_KEY) || DEFAULT_APIKEY };
    if (opts.body !== undefined) headers['Content-Type'] = 'application/json';
    if (accessToken) headers['Authorization'] = 'Bearer ' + accessToken;
    const res = await fetch(url, {
      method: opts.method || 'GET',
      credentials: 'include',
      headers,
      body: opts.body !== undefined ? JSON.stringify(opts.body) : undefined
    });
    const text = await res.text();
    let data = null;
    try { data = text ? JSON.parse(text) : null; } catch { data = null; }
    if (res.status === 401) {
      accessToken = '';
      sessionStorage.removeItem(TOKEN_KEY);
      currentSession = null;
      updateAuthUI();
      openLoginModal('Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.');
      throw new Error('Phiên làm việc chưa xác thực.');
    }
    if (!res.ok) throw new Error(data?.error || data?.message || ('Lỗi HTTP ' + res.status));
    return data;
  }

  async function apiGet(url) { return apiReq(url, { method: 'GET' }); }

  async function apiPost(url, body) { return apiReq(url, { method: 'POST', body: body || {} }); }

  async function downloadBinary(url, fallbackFilename, openPreview) {
    const headers = { 'X-Api-Key': localStorage.getItem(APIKEY_KEY) || DEFAULT_APIKEY };
    if (accessToken) headers['Authorization'] = 'Bearer ' + accessToken;
    const res = await fetch(url, { method: 'GET', credentials: 'include', headers });
    if (res.status === 401) {
      accessToken = '';
      sessionStorage.removeItem(TOKEN_KEY);
      currentSession = null;
      updateAuthUI();
      openLoginModal('Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.');
      throw new Error('Phiên làm việc chưa xác thực.');
    }
    if (!res.ok) throw new Error('Không thể xuất tệp (HTTP ' + res.status + ').');

    const blob = await res.blob();
    const disp = res.headers.get('Content-Disposition') || '';
    const m = /filename\*?=(?:UTF-8'')?["']?([^"';\n]+)["']?/i.exec(disp);
    const filename = m ? decodeURIComponent(m[1]) : fallbackFilename;
    const blobUrl = URL.createObjectURL(blob);

    if (openPreview) {
      const win = window.open(blobUrl, '_blank');
      if (!win) {
        const a = document.createElement('a');
        a.href = blobUrl;
        a.download = filename;
        a.click();
      }
      setTimeout(() => URL.revokeObjectURL(blobUrl), 60000);
    } else {
      const a = document.createElement('a');
      a.href = blobUrl;
      a.download = filename;
      a.click();
      setTimeout(() => URL.revokeObjectURL(blobUrl), 10000);
    }
  }

  async function loadAll() {
    const [summary, settlement, payments, batches] = await Promise.all([
      apiGet('/api/reconcile/summary'),
      apiGet('/api/spa/settlement'),
      apiGet('/api/spa/payments'),
      apiGet('/api/reconcile/batches')
    ]);
    state.summary = summary;
    state.settlement = settlement;
    state.payments = payments;
    state.batches = batches;
  }

  function renderSidebar() {
    const mod = MODULES[state.tab] || MODULES.overview;
    document.getElementById('sidebarTitle').textContent = mod.title;
    document.getElementById('bcModule').textContent = mod.title;
    const activeItem = mod.items.find(i => i.id === state.tab) || mod.items[0];
    document.getElementById('bcView').textContent = activeItem ? activeItem.label : mod.title;

    const q = state.subFilter.trim().toLowerCase();
    const list = document.getElementById('subnavList');
    list.innerHTML = mod.items
      .filter(i => i.label.toLowerCase().includes(q))
      .map(i => `<button type="button" class="vc-sublink ${!i.action && i.id === state.tab ? 'active' : ''}" data-sub="${i.id}" data-action="${i.action || ''}">
        <span>${esc(i.label)}</span>
      </button>`).join('');

    list.querySelectorAll('.vc-sublink').forEach(btn => {
      btn.onclick = () => {
        const act = btn.getAttribute('data-action');
        if (act === 'newPay') openNewPayModal();
        else if (act === 'newBatch') openNewBatchModal();
        else switchTab(btn.getAttribute('data-sub'));
      };
    });
  }

  function switchTab(tab) {
    state.tab = tab;
    document.querySelectorAll('.vc-top-tab').forEach(b => b.classList.toggle('active', b.getAttribute('data-tab') === tab));
    renderSidebar();
    renderView();
  }

  function renderView() {
    const el = document.getElementById('mainView');
    if (state.tab === 'overview') renderOverview(el);
    else if (state.tab === 'payments') renderPayments(el);
    else if (state.tab === 'reconcile') renderReconcile(el);
    else if (state.tab === 'settlement') renderSettlement(el);
  }

  function renderOverview(el) {
    const s = state.summary || { totalBatches: 0, totalRecords: 0, matchRatePercent: 0, matchedAmount: 0, matchedCount: 0, mismatchedCount: 0, unmatchedCount: 0 };
    const st = state.settlement || { netSettled: 0, pendingAmount: 0, refundedAmount: 0, paidCount: 0, pendingCount: 0 };
    const maxC = Math.max(1, s.matchedCount || 0, s.mismatchedCount || 0, s.unmatchedCount || 0);

    el.innerHTML = `
      <div class="kpi-grid">
        <div class="kpi">
          <div class="kpi-top"><span class="kpi-label">Doanh thu đã thu ròng</span></div>
          <div class="kpi-val" style="color:var(--ok);">${fmtMoney(st.netSettled)}</div>
          <div class="kpi-sub"><span>${st.paidCount} giao dịch hoàn tất</span><span class="badge success">Đã thanh toán</span></div>
        </div>
        <div class="kpi">
          <div class="kpi-top"><span class="kpi-label">Đang chờ thanh toán</span></div>
          <div class="kpi-val" style="color:var(--warn);">${fmtMoney(st.pendingAmount)}</div>
          <div class="kpi-sub"><span>${st.pendingCount} yêu cầu chờ thu</span><span class="badge warning">Chờ IPN</span></div>
        </div>
        <div class="kpi">
          <div class="kpi-top"><span class="kpi-label">Tỷ lệ khớp sao kê</span></div>
          <div class="kpi-val" style="color:var(--brand);">${s.matchRatePercent}%</div>
          <div class="kpi-sub"><span>${s.matchedCount}/${s.totalRecords} dòng khớp</span><span class="badge primary">${s.totalBatches} đợt</span></div>
        </div>
        <div class="kpi">
          <div class="kpi-top"><span class="kpi-label">Tiền sao kê đã khớp</span></div>
          <div class="kpi-val">${fmtMoney(s.matchedAmount)}</div>
          <div class="kpi-sub"><span>Hoàn tiền: ${fmtMoney(st.refundedAmount)}</span><span class="badge secondary">Đối soát</span></div>
        </div>
      </div>

      <div class="charts-grid">
        <div class="card">
          <div class="card-header">
            <h2 class="card-title">Phân tích kết quả đối soát sao kê</h2>
            <button type="button" class="btn sm" id="ovNewBatch">+ Nạp sao kê mới</button>
          </div>
          <div class="bar-row"><div class="bar-lbl">Khớp chuẩn</div><div class="bar-track"><div class="bar-fill" style="width:${(s.matchedCount / maxC) * 100}%;background:#059669;"></div></div><div class="bar-val">${s.matchedCount} dòng</div></div>
          <div class="bar-row"><div class="bar-lbl">Lệch số tiền</div><div class="bar-track"><div class="bar-fill" style="width:${(s.mismatchedCount / maxC) * 100}%;background:#d97706;"></div></div><div class="bar-val">${s.mismatchedCount} dòng</div></div>
          <div class="bar-row"><div class="bar-lbl">Chưa tìm thấy</div><div class="bar-track"><div class="bar-fill" style="width:${(s.unmatchedCount / maxC) * 100}%;background:#dc2626;"></div></div><div class="bar-val">${s.unmatchedCount} dòng</div></div>
        </div>

        <div class="card">
          <div class="card-header">
            <h2 class="card-title">Giao dịch thanh toán gần đây</h2>
            <button type="button" class="btn ghost sm" id="ovNewPay">+ Tạo QR / Link</button>
          </div>
          <div class="table-wrap">
            <table>
              <thead><tr><th>Mã GD</th><th>Kênh</th><th class="right">Số tiền</th><th>Trạng thái</th></tr></thead>
              <tbody>
                ${state.payments.slice(0, 5).map(p => `
                  <tr class="clickable" data-pay-id="${p.id}">
                    <td class="mono" style="font-weight:700;color:var(--brand);">${esc(p.txnRef)}</td>
                    <td><span class="badge primary">${esc(p.provider.toUpperCase())}</span></td>
                    <td class="right tnum" style="font-weight:700;">${fmtMoney(p.amount)}</td>
                    <td>${payBadge(p.status)}</td>
                  </tr>
                `).join('')}
              </tbody>
            </table>
          </div>
        </div>
      </div>

      <div class="card">
        <div class="card-header">
          <h2 class="card-title">Các đợt đối soát ngân hàng gần nhất</h2>
          <span class="muted">Nhấn vào bất kỳ dòng để xem chi tiết đối soát &amp; xử lý sai lệch</span>
        </div>
        ${batchTableHtml(state.batches.slice(0, 6))}
      </div>
    `;
    document.getElementById('ovNewBatch').onclick = openNewBatchModal;
    document.getElementById('ovNewPay').onclick = openNewPayModal;
    bindRowClicks(el);
  }

  function renderPayments(el) {
    el.innerHTML = `
      <div class="card">
        <div class="card-header">
          <div>
            <h2 class="card-title">Quản lý yêu cầu thanh toán &amp; Bank QR</h2>
            <div class="muted">Nhấn vào giao dịch để xem mã QR chuyển khoản, xác nhận IPN hoặc hoàn tiền</div>
          </div>
          <div class="row">
            <select id="fPayStatus" style="width:165px;">
              <option value="">Tất cả trạng thái</option>
              <option value="Pending">Chờ thanh toán</option>
              <option value="Paid">Đã thanh toán</option>
              <option value="Refunded">Đã hoàn tiền</option>
            </select>
            <button type="button" class="btn sm" id="btnAddPay">+ Tạo yêu cầu thanh toán</button>
          </div>
        </div>
        <div class="table-wrap">
          <table>
            <thead><tr><th>Mã giao dịch</th><th>Mã đơn</th><th>Nội dung</th><th>Kênh</th><th>Ngân hàng</th><th class="right">Số tiền</th><th>Thời gian</th><th>Trạng thái</th><th class="right">Biên lai</th></tr></thead>
            <tbody id="payTbody">
              ${paymentRowsHtml(state.payments)}
            </tbody>
          </table>
        </div>
      </div>
    `;
    document.getElementById('btnAddPay').onclick = openNewPayModal;
    document.getElementById('fPayStatus').onchange = (ev) => {
      const val = ev.target.value;
      const rows = val ? state.payments.filter(p => p.status === val) : state.payments;
      document.getElementById('payTbody').innerHTML = paymentRowsHtml(rows);
      bindRowClicks(el);
    };
    bindRowClicks(el);
  }

  function paymentRowsHtml(rows) {
    if (!rows.length) return '<tr><td colspan="9" class="muted center" style="padding:24px;">Chưa có giao dịch phù hợp.</td></tr>';
    return rows.map(p => `
      <tr class="clickable" data-pay-id="${p.id}">
        <td class="mono" style="font-weight:700;color:var(--brand);">${esc(p.txnRef)}</td>
        <td class="mono">${esc(p.orderId)}</td>
        <td>${esc(p.orderInfo)}</td>
        <td><span class="badge primary">${esc(p.provider.toUpperCase())}</span></td>
        <td class="mono">${esc(p.bankCode || '—')}</td>
        <td class="right tnum" style="font-weight:700;">${fmtMoney(p.amount)}</td>
        <td class="muted">${fmtDate(p.createdAt)}</td>
        <td>${payBadge(p.status)}</td>
        <td class="right"><button type="button" class="btn ghost xs" data-receipt-id="${p.id}">In Biên lai (.pdf)</button></td>
      </tr>
    `).join('');
  }

  function batchTableHtml(rows) {
    if (!rows.length) return '<p class="muted">Chưa có đợt đối soát nào.</p>';
    return `
      <div class="table-wrap">
        <table>
          <thead><tr><th>Mã đợt</th><th>Ngân hàng</th><th>Ngày sao kê</th><th class="center">Tổng GD</th><th class="center">Khớp</th><th class="center">Lệch</th><th class="center">Thiếu</th><th class="right">Tổng tiền</th><th>Trạng thái</th></tr></thead>
          <tbody>
            ${rows.map(b => `
              <tr class="clickable" data-batch-id="${b.id}">
                <td class="mono" style="font-weight:700;color:var(--brand);">${esc(b.batchCode)}</td>
                <td><span class="badge info">${esc(b.bankCode)}</span></td>
                <td>${b.statementDate ? b.statementDate.slice(0, 10) : '—'}</td>
                <td class="center tnum">${b.totalRecords}</td>
                <td class="center tnum" style="color:var(--ok);font-weight:700;">${b.matchedCount}</td>
                <td class="center tnum" style="color:var(--warn);font-weight:700;">${b.mismatchedCount}</td>
                <td class="center tnum" style="color:var(--err);font-weight:700;">${b.unmatchedCount}</td>
                <td class="right tnum" style="font-weight:700;">${fmtMoney(b.totalAmount)}</td>
                <td>${batchBadge(b.status)}</td>
              </tr>
            `).join('')}
          </tbody>
        </table>
      </div>
    `;
  }

  function renderReconcile(el) {
    el.innerHTML = `
      <div class="card">
        <div class="card-header">
          <div>
            <h2 class="card-title">Lịch sử đối soát sao kê ngân hàng</h2>
            <div class="muted">Nhấn vào một đợt đối soát để mở ngăn chi tiết, chạy lại hoặc xử lý dòng sai lệch</div>
          </div>
          <div class="row">
            <button type="button" class="btn ghost sm" id="btnRefreshRec">Làm mới</button>
            <button type="button" class="btn sm" id="btnNewBatch">+ Nạp sao kê &amp; Đối soát</button>
          </div>
        </div>
        ${batchTableHtml(state.batches)}
      </div>
    `;
    document.getElementById('btnRefreshRec').onclick = async () => { await loadAll(); renderView(); flash('Đã cập nhật danh sách đối soát.'); };
    document.getElementById('btnNewBatch').onclick = openNewBatchModal;
    bindRowClicks(el);
  }

  function renderSettlement(el) {
    const st = state.settlement || { grossPaid: 0, refundedAmount: 0, netSettled: 0, pendingAmount: 0, byProvider: [] };
    const settledRows = state.payments.filter(p => p.status === 'Paid' || p.status === 'Refunded');
    el.innerHTML = `
      <div class="kpi-grid">
        <div class="kpi"><div class="kpi-top"><span class="kpi-label">Tổng tiền đã thu (Gross)</span></div><div class="kpi-val">${fmtMoney(st.grossPaid)}</div><div class="kpi-sub"><span>Trước hoàn tiền</span></div></div>
        <div class="kpi"><div class="kpi-top"><span class="kpi-label">Tổng đã hoàn tiền</span></div><div class="kpi-val" style="color:var(--err);">${fmtMoney(st.refundedAmount)}</div><div class="kpi-sub"><span>${st.refundCount || 0} giao dịch hoàn</span></div></div>
        <div class="kpi"><div class="kpi-top"><span class="kpi-label">Thực nhận quyết toán (Net)</span></div><div class="kpi-val" style="color:var(--ok);">${fmtMoney(st.netSettled)}</div><div class="kpi-sub"><span>Sẵn sàng kết chuyển</span></div></div>
        <div class="kpi"><div class="kpi-top"><span class="kpi-label">Chưa thanh toán</span></div><div class="kpi-val" style="color:var(--warn);">${fmtMoney(st.pendingAmount)}</div><div class="kpi-sub"><span>Đang chờ xác nhận</span></div></div>
      </div>

      <div class="card">
        <div class="card-header">
          <h2 class="card-title">Tổng hợp quyết toán theo kênh thanh toán</h2>
          <button type="button" class="btn ghost sm" id="btnExportSettle">Xuất bảng kê CSV</button>
        </div>
        <div class="table-wrap" style="margin-bottom:16px;">
          <table>
            <thead><tr><th>Kênh thanh toán</th><th class="center">Tổng GD</th><th class="center">Thành công</th><th class="center">Hoàn tiền</th><th class="right">Thực nhận ròng</th></tr></thead>
            <tbody>
              ${(st.byProvider || []).map(g => `
                <tr>
                  <td><span class="badge primary">${esc(g.provider.toUpperCase())}</span></td>
                  <td class="center tnum">${g.count}</td>
                  <td class="center tnum">${g.paidCount}</td>
                  <td class="center tnum">${g.refundCount}</td>
                  <td class="right tnum" style="font-weight:700;">${fmtMoney(g.netAmount)}</td>
                </tr>
              `).join('')}
            </tbody>
          </table>
        </div>
        <div class="section-h"><span>Sổ cái quyết toán chi tiết (${settledRows.length} giao dịch)</span></div>
        <div class="table-wrap">
          <table>
            <thead><tr><th>Mã GD</th><th>Mã đơn</th><th>Kênh</th><th class="right">Số tiền</th><th>Ngày thanh toán</th><th>Trạng thái</th></tr></thead>
            <tbody>
              ${settledRows.map(p => `
                <tr class="clickable" data-pay-id="${p.id}">
                  <td class="mono" style="font-weight:700;color:var(--brand);">${esc(p.txnRef)}</td>
                  <td class="mono">${esc(p.orderId)}</td>
                  <td>${esc(p.provider.toUpperCase())}</td>
                  <td class="right tnum" style="font-weight:700;">${fmtMoney(p.amount)}</td>
                  <td class="muted">${fmtDate(p.paidAt || p.createdAt)}</td>
                  <td>${payBadge(p.status)}</td>
                </tr>
              `).join('')}
            </tbody>
          </table>
        </div>
      </div>
    `;
    document.getElementById('btnExportSettle').onclick = () => {
      downloadCsv('bang-ke-quyet-toan.csv', ['MaGD', 'MaDon', 'Kenh', 'SoTien', 'TrangThai', 'NgayTT'],
        settledRows.map(p => [p.txnRef, p.orderId, p.provider, p.amount, p.status, fmtDate(p.paidAt || p.createdAt)]));
    };
    bindRowClicks(el);
  }

  function bindRowClicks(root) {
    root.querySelectorAll('button[data-receipt-id]').forEach(btn => {
      btn.onclick = async (ev) => {
        ev.stopPropagation();
        const pid = btn.getAttribute('data-receipt-id');
        try {
          await downloadBinary(`/api/v1/export/payments/${pid}/receipt.pdf`, `minipay-bien-lai-${pid}.pdf`, true);
        } catch (e) { flash(e.message, false); }
      };
    });
    root.querySelectorAll('tr[data-pay-id]').forEach(tr => {
      tr.onclick = () => openPaymentDrawer(Number(tr.getAttribute('data-pay-id')));
    });
    root.querySelectorAll('tr[data-batch-id]').forEach(tr => {
      tr.onclick = () => openBatchDrawer(Number(tr.getAttribute('data-batch-id')));
    });
  }

  function openDrawer(title, subtitle, bodyHtml, footHtml) {
    document.getElementById('drawerTitle').textContent = title;
    document.getElementById('drawerSub').textContent = subtitle || '';
    document.getElementById('drawerBody').innerHTML = bodyHtml;
    document.getElementById('drawerFoot').innerHTML = footHtml || '';
    document.getElementById('drawerBg').style.display = 'flex';
  }
  function closeDrawer() { document.getElementById('drawerBg').style.display = 'none'; }

  function openModal(title, bodyHtml) {
    document.getElementById('modalTitle').textContent = title;
    document.getElementById('modalBody').innerHTML = bodyHtml;
    document.getElementById('modalBg').style.display = 'flex';
  }
  function closeModal() { document.getElementById('modalBg').style.display = 'none'; }

  function openPaymentDrawer(id) {
    const p = state.payments.find(x => x.id === id);
    if (!p) return;
    const qrText = `VIETQR|0011004123456|${p.bankCode || 'VCB'}|${p.amount}|${p.txnRef}`;
    const body = `
      <div class="dl">
        <div class="dl-item"><span class="k">Mã giao dịch</span><span class="v mono">${esc(p.txnRef)}</span></div>
        <div class="dl-item"><span class="k">Mã đơn hàng</span><span class="v mono">${esc(p.orderId)}</span></div>
        <div class="dl-item"><span class="k">Số tiền</span><span class="v tnum" style="color:var(--brand);">${fmtMoney(p.amount)}</span></div>
        <div class="dl-item"><span class="k">Trạng thái</span><span class="v">${payBadge(p.status)}</span></div>
        <div class="dl-item"><span class="k">Kênh / Ngân hàng</span><span class="v">${esc(p.provider.toUpperCase())} · ${esc(p.bankCode || 'VCB')}</span></div>
        <div class="dl-item"><span class="k">Mã tham chiếu NH</span><span class="v mono">${esc(p.vnpTransactionNo || '—')}</span></div>
      </div>
      <div class="dl-item" style="margin-bottom:12px;"><span class="k">Nội dung thanh toán</span><span class="v">${esc(p.orderInfo)}</span></div>
      ${p.refundReason ? `<div class="flash err">Lý do hoàn tiền (${fmtDate(p.refundedAt)}): ${esc(p.refundReason)}</div>` : ''}
      <div class="qr-card">
        ${qrSvg(qrText)}
        <div>
          <div style="font-weight:700;margin-bottom:4px;">Mã QR Chuyển khoản Nhanh (VietQR)</div>
          <div class="muted">STK: <span class="mono">0011004123456</span> · Ngân hàng: <b>${esc(p.bankCode || 'VCB')}</b></div>
          <div class="muted">Nội dung CK: <span class="mono">${esc(p.txnRef)}</span></div>
        </div>
      </div>
    `;

    let foot = `<span class="muted">Tạo lúc: ${fmtDate(p.createdAt)}</span><div class="row">`;
    foot += `<button type="button" class="btn ghost sm" id="btnPrintReceipt">In Biên lai (.pdf)</button>`;
    if (p.status === 'Pending') {
      foot += `<button type="button" class="btn success sm" id="btnConfirmPay">Xác nhận đã thu (IPN)</button>`;
    } else if (p.status === 'Paid') {
      foot += `<button type="button" class="btn danger sm" id="btnRefundPay">Hoàn tiền giao dịch</button>`;
    }
    foot += `</div>`;

    openDrawer(`Giao dịch ${p.txnRef}`, `Đơn hàng ${p.orderId} · ${p.provider.toUpperCase()}`, body, foot);

    const btnReceipt = document.getElementById('btnPrintReceipt');
    if (btnReceipt) btnReceipt.onclick = async () => {
      try {
        await downloadBinary(`/api/v1/export/payments/${p.id}/receipt.pdf`, `minipay-bien-lai-${p.txnRef}.pdf`, true);
      } catch (e) { flash(e.message, false); }
    };

    const btnConfirm = document.getElementById('btnConfirmPay');
    if (btnConfirm) btnConfirm.onclick = async () => {
      try {
        const res = await apiPost(`/api/spa/payments/${p.id}/confirm`, { bankCode: p.bankCode || 'VCB' });
        await loadAll(); renderView(); openPaymentDrawer(p.id);
        flash(res.msg || 'Đã xác nhận thanh toán.');
      } catch (e) { flash(e.message, false); }
    };

    const btnRefund = document.getElementById('btnRefundPay');
    if (btnRefund) btnRefund.onclick = async () => {
      try {
        const res = await apiPost(`/api/spa/payments/${p.id}/refund`, { reason: 'Hoàn tiền theo yêu cầu đối tác' });
        await loadAll(); renderView(); openPaymentDrawer(p.id);
        flash(res.msg || 'Đã hoàn tiền giao dịch.');
      } catch (e) { flash(e.message, false); }
    };
  }

  async function openBatchDrawer(id) {
    try {
      const b = await apiGet(`/api/reconcile/batches/${id}`);
      const stIdx = b.status === 'Completed' ? 2 : 1;
      const body = `
        <div class="stepper">
          <div class="step-node done"><div class="step-dot">✓</div><div class="step-label">Nạp sao kê</div><div class="step-line"></div></div>
          <div class="step-node ${stIdx >= 2 ? 'done' : 'active'}"><div class="step-dot">${stIdx >= 2 ? '✓' : '2'}</div><div class="step-label">So khớp hệ thống</div><div class="step-line"></div></div>
          <div class="step-node ${b.status === 'Completed' ? 'done' : 'active'}"><div class="step-dot">${b.status === 'Completed' ? '✓' : '3'}</div><div class="step-label">${b.status === 'Completed' ? 'Hoàn tất' : 'Xử lý sai lệch'}</div></div>
        </div>
        <div class="dl">
          <div class="dl-item"><span class="k">Mã đợt</span><span class="v mono">${esc(b.batchCode)}</span></div>
          <div class="dl-item"><span class="k">Ngân hàng / STK</span><span class="v">${esc(b.bankCode)} · ${esc(b.accountNo || '—')}</span></div>
          <div class="dl-item"><span class="k">Tổng tiền sao kê</span><span class="v tnum">${fmtMoney(b.totalAmount)}</span></div>
          <div class="dl-item"><span class="k">Tiền đã khớp</span><span class="v tnum" style="color:var(--ok);">${fmtMoney(b.matchedAmount)}</span></div>
        </div>
        <div class="section-h"><span>Chi tiết các dòng sao kê (${(b.details || []).length} dòng)</span></div>
        <div class="table-wrap">
          <table>
            <thead><tr><th>Mã NH</th><th>Mã GD</th><th class="right">Sao kê</th><th class="right">Hệ thống</th><th>Kết quả</th><th>Xử lý</th></tr></thead>
            <tbody>
              ${(b.details || []).map(d => {
                const badge = d.matchStatus === 'Matched' ? '<span class="badge success">Khớp chuẩn</span>'
                  : d.matchStatus === 'AmountMismatch' ? '<span class="badge warning">Lệch tiền</span>'
                  : '<span class="badge danger">Chưa thấy</span>';
                return `
                  <tr>
                    <td class="mono">${esc(d.bankTxnNo)}</td>
                    <td class="mono">${esc(d.txnRef || '—')}</td>
                    <td class="right tnum">${fmtMoney(d.amount)}</td>
                    <td class="right tnum">${d.systemAmount ? fmtMoney(d.systemAmount) : '—'}</td>
                    <td>${badge}<div class="muted" style="font-size:11px;">${esc(d.discrepancyReason || '')}</div></td>
                    <td>${d.matchStatus !== 'Matched' ? `<button type="button" class="btn ghost xs" data-resolve-detail="${d.id}">Xử lý khớp</button>` : '—'}</td>
                  </tr>
                `;
              }).join('')}
            </tbody>
          </table>
        </div>
      `;
      const foot = `
        <button type="button" class="btn ghost sm" id="btnCsvBatch">Xuất CSV</button>
        <button type="button" class="btn sm" id="btnRerunBatch">Chạy lại đối soát</button>
      `;
      openDrawer(`Đợt đối soát ${b.batchCode}`, `Ngân hàng ${b.bankCode} · ${b.matchedCount}/${b.totalRecords} dòng khớp`, body, foot);

      document.getElementById('btnCsvBatch').onclick = () => {
        downloadCsv(`${b.batchCode}.csv`, ['MaNH', 'MaGD', 'TienSaoKe', 'TienHeThong', 'TrangThai', 'GhiChu'],
          (b.details || []).map(d => [d.bankTxnNo, d.txnRef || '', d.amount, d.systemAmount || 0, d.matchStatus, d.discrepancyReason || '']));
      };
      document.getElementById('btnRerunBatch').onclick = async () => {
        await apiPost(`/api/reconcile/batches/${b.id}/re-run`);
        await loadAll(); renderView(); openBatchDrawer(b.id);
        flash(`Đã chạy lại đối soát đợt ${b.batchCode}.`);
      };
      document.querySelectorAll('[data-resolve-detail]').forEach(btn => {
        btn.onclick = async () => {
          const did = btn.getAttribute('data-resolve-detail');
          const res = await apiPost(`/api/spa/reconcile/batches/${b.id}/resolve/${did}`, { note: 'Kế toán đối chiếu chứng từ hợp lệ' });
          await loadAll(); renderView(); openBatchDrawer(b.id);
          flash(res.msg || 'Đã xử lý sai lệch.');
        };
      });
    } catch (e) { flash(e.message, false); }
  }

  function openNewPayModal() {
    openModal('Tạo yêu cầu thanh toán & Bank QR', `
      <div style="margin-bottom:10px;"><label>Mã đơn hàng</label><input id="npOrderId" value="ORD-${Math.floor(1000 + Math.random() * 9000)}" /></div>
      <div class="row" style="margin-bottom:10px;">
        <div style="flex:1;"><label>Số tiền (VND) *</label><input type="number" id="npAmount" value="1850000" /></div>
        <div style="flex:1;"><label>Kênh thanh toán</label>
          <select id="npProvider">
            <option value="bank_qr">Chuyển khoản VietQR</option>
            <option value="vnpay">Cổng VNPay</option>
            <option value="momo">Ví MoMo</option>
          </select>
        </div>
        <div style="flex:1;"><label>Ngân hàng</label>
          <select id="npBank">
            <option value="VCB">Vietcombank (VCB)</option>
            <option value="TCB">Techcombank (TCB)</option>
            <option value="MB">MBBank (MB)</option>
          </select>
        </div>
      </div>
      <div style="margin-bottom:14px;"><label>Nội dung thanh toán</label><input id="npInfo" value="Thanh toan hoa don dich vu" /></div>
      <div style="display:flex;justify-content:flex-end;gap:8px;">
        <button type="button" class="btn gray sm" id="npCancel">Hủy</button>
        <button type="button" class="btn sm" id="npSave">Tạo yêu cầu &amp; Sinh mã QR</button>
      </div>
    `);
    document.getElementById('npCancel').onclick = closeModal;
    document.getElementById('npSave').onclick = async () => {
      try {
        const res = await apiPost('/api/spa/payments', {
          orderId: document.getElementById('npOrderId').value,
          amount: Number(document.getElementById('npAmount').value),
          provider: document.getElementById('npProvider').value,
          bankCode: document.getElementById('npBank').value,
          orderInfo: document.getElementById('npInfo').value
        });
        closeModal();
        await loadAll();
        switchTab('payments');
        openPaymentDrawer(res.id);
        flash(`Đã tạo yêu cầu thanh toán ${res.txnRef}.`);
      } catch (e) { flash(e.message, false); }
    };
  }

  function openNewBatchModal() {
    const sample = JSON.stringify([
      { bankTxnNo: 'VCB-' + Math.floor(10000 + Math.random() * 89999), txnRef: 'TXN-REC-202501', amount: 1500000, remark: 'TT HD001 TXN-REC-202501', senderAccount: '190200889988' },
      { bankTxnNo: 'VCB-' + Math.floor(10000 + Math.random() * 89999), txnRef: 'TXN-REC-202503', amount: 750000, remark: 'TT PHI BAO TRI TXN-REC-202503', senderAccount: '045100033221' }
    ], null, 2);
    openModal('Nạp sao kê ngân hàng & Đối soát tức thì', `
      <div class="row" style="margin-bottom:10px;">
        <div style="flex:1;"><label>Mã đợt (trống = tự sinh)</label><input id="nbCode" placeholder="VD: REC-2026-01" /></div>
        <div style="flex:1;"><label>Ngân hàng</label>
          <select id="nbBank"><option value="VCB">Vietcombank</option><option value="TCB">Techcombank</option><option value="MB">MBBank</option></select>
        </div>
        <div style="flex:1;"><label>Số tài khoản</label><input id="nbAcc" value="0011004123456" /></div>
      </div>
      <div style="margin-bottom:14px;"><label>Dữ liệu sao kê (JSON)</label><textarea id="nbItems" rows="7" class="mono">${sample}</textarea></div>
      <div style="display:flex;justify-content:flex-end;gap:8px;">
        <button type="button" class="btn gray sm" id="nbCancel">Hủy</button>
        <button type="button" class="btn sm" id="nbSave">Chạy đối soát tự động</button>
      </div>
    `);
    document.getElementById('nbCancel').onclick = closeModal;
    document.getElementById('nbSave').onclick = async () => {
      try {
        const items = JSON.parse(document.getElementById('nbItems').value);
        const res = await apiPost('/api/reconcile/batches', {
          batchCode: document.getElementById('nbCode').value.trim() || null,
          bankCode: document.getElementById('nbBank').value,
          accountNo: document.getElementById('nbAcc').value.trim(),
          items
        });
        closeModal();
        await loadAll();
        switchTab('reconcile');
        openBatchDrawer(res.id);
        flash(`Đã chạy đối soát lô ${res.batchCode}: ${res.matchedCount}/${res.totalRecords} dòng khớp.`);
      } catch (e) { flash(e.message, false); }
    };
  }

  function openCmd() {
    const bg = document.getElementById('cmdBg');
    const inp = document.getElementById('cmdInput');
    const list = document.getElementById('cmdList');
    const cmds = [
      { label: 'Tổng quan thanh toán & Đối soát', group: 'Tổng quan', fn: () => switchTab('overview') },
      { label: 'Danh sách yêu cầu thu tiền & Bank QR', group: 'Giao dịch', fn: () => switchTab('payments') },
      { label: 'Lịch sử đối soát ngân hàng', group: 'Đối soát', fn: () => switchTab('reconcile') },
      { label: 'Bảng kê quyết toán theo kênh', group: 'Quyết toán', fn: () => switchTab('settlement') },
      { label: 'Tạo yêu cầu thanh toán mới', group: 'Thao tác', fn: openNewPayModal },
      { label: 'Nạp sao kê ngân hàng mới', group: 'Thao tác', fn: openNewBatchModal }
    ];
    const render = (q) => {
      list.innerHTML = cmds.filter(c => c.label.toLowerCase().includes(q.toLowerCase()))
        .map((c, i) => `<button type="button" class="cmd-item" data-ci="${i}"><span>${esc(c.label)}</span><span class="badge secondary">${esc(c.group)}</span></button>`).join('');
      list.querySelectorAll('.cmd-item').forEach(b => {
        b.onclick = () => { bg.style.display = 'none'; cmds[Number(b.getAttribute('data-ci'))].fn(); };
      });
    };
    inp.value = ''; render('');
    bg.style.display = 'flex';
    inp.focus();
    inp.oninput = () => render(inp.value);
  }

  document.querySelectorAll('.vc-top-tab').forEach(b => {
    b.onclick = () => switchTab(b.getAttribute('data-tab'));
  });
  document.getElementById('btnCollapse').onclick = () => {
    state.collapsed = !state.collapsed;
    document.getElementById('vcSidebar').classList.toggle('collapsed', state.collapsed);
  };
  document.getElementById('sidebarSearch').oninput = (e) => { state.subFilter = e.target.value; renderSidebar(); };
  document.getElementById('btnExportXlsx').onclick = async () => {
    try {
      await downloadBinary('/api/v1/export/payments.xlsx', 'minipay-giao-dich-doi-soat.xlsx', false);
      flash('Đã xuất báo cáo Excel (.xlsx) thành công.');
    } catch (e) { flash(e.message, false); }
  };
  document.getElementById('btnExportPdf').onclick = async () => {
    try {
      await downloadBinary('/api/v1/export/payments.pdf', 'minipay-bao-cao-thanh-toan.pdf', true);
    } catch (e) { flash(e.message, false); }
  };
  document.getElementById('btnQuickNewPay').onclick = openNewPayModal;
  document.getElementById('btnQuickNewBatch').onclick = openNewBatchModal;
  document.getElementById('btnCmdOpen').onclick = openCmd;
  document.getElementById('btnAuthLogin').onclick = () => openLoginModal();
  document.getElementById('btnAuthLogout').onclick = async () => {
    try { await fetch('/api/auth/logout', { method: 'POST', credentials: 'include' }); } catch {}
    accessToken = '';
    sessionStorage.removeItem(TOKEN_KEY);
    currentSession = null;
    state.summary = null; state.settlement = null; state.payments = []; state.batches = [];
    updateAuthUI();
    renderView();
    openLoginModal();
  };

  document.querySelectorAll('[data-demo-email]').forEach(btn => {
    btn.onclick = () => {
      const inp = document.getElementById('loginEmail');
      inp.value = btn.getAttribute('data-demo-email') || '';
      document.getElementById('loginPassword')?.focus();
    };
  });

  document.getElementById('btnTogglePwd').onclick = () => {
    const pwd = document.getElementById('loginPassword');
    const isPwd = pwd.type === 'password';
    pwd.type = isPwd ? 'text' : 'password';
  };

  document.getElementById('loginForm').onsubmit = async (e) => {
    e.preventDefault();
    const email = document.getElementById('loginEmail').value.trim();
    const password = document.getElementById('loginPassword').value;
    const errEl = document.getElementById('loginError');
    const btn = document.getElementById('btnLoginSubmit');

    if (!email || !password) {
      errEl.textContent = 'Vui lòng nhập đầy đủ email và mật khẩu.';
      errEl.style.display = 'block';
      return;
    }

    errEl.style.display = 'none';
    btn.disabled = true;
    btn.innerHTML = '<span class="vc-spin"></span> <span>Đang xác thực tài khoản...</span>';

    try {
      const res = await fetch('/api/auth/login', {
        method: 'POST',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email, password })
      });
      const text = await res.text();
      let data = null;
      try { data = text ? JSON.parse(text) : null; } catch {}
      if (!res.ok) {
        errEl.textContent = data?.error || 'Sai email hoặc mật khẩu. Vui lòng kiểm tra lại.';
        errEl.style.display = 'block';
        return;
      }
      if (data?.access_token) {
        accessToken = data.access_token;
        sessionStorage.setItem(TOKEN_KEY, accessToken);
      }
      document.getElementById('loginPassword').value = '';
      closeLoginModal();
      await checkSession();
      await loadAll();
      renderSidebar();
      renderView();
      flash(`Xin chào ${currentSession?.name || email} — Đã đăng nhập thành công.`);
    } catch {
      errEl.textContent = 'Không thể kết nối đến máy chủ. Vui lòng thử lại.';
      errEl.style.display = 'block';
    } finally {
      btn.disabled = false;
      btn.textContent = 'Đăng nhập';
    }
  };

  document.getElementById('drawerClose').onclick = closeDrawer;
  document.getElementById('drawerBg').onclick = (e) => { if (e.target.id === 'drawerBg') closeDrawer(); };
  document.getElementById('modalClose').onclick = closeModal;
  document.getElementById('modalBg').onclick = (e) => { if (e.target.id === 'modalBg') closeModal(); };
  document.getElementById('cmdBg').onclick = (e) => { if (e.target.id === 'cmdBg') e.target.style.display = 'none'; };

  window.addEventListener('keydown', (e) => {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); openCmd(); }
    if (e.key === 'Escape') { closeDrawer(); closeModal(); document.getElementById('cmdBg').style.display = 'none'; }
  });

  checkSession().then(async (ok) => {
    renderSidebar();
    if (ok) {
      try {
        await loadAll();
        renderView();
      } catch (e) {
        renderView();
        flash(e.message, false);
      }
    } else {
      document.getElementById('mainView').innerHTML = `
        <div class="card" style="text-align:center;padding:42px 24px;">
          <h2 class="card-title" style="margin-bottom:8px;">Yêu cầu đăng nhập</h2>
          <p class="muted" style="margin-bottom:16px;">Vui lòng đăng nhập bằng tài khoản MiniSSO để truy cập dữ liệu thanh toán &amp; đối soát.</p>
          <button type="button" class="btn" id="btnPromptLogin">Đăng nhập ngay</button>
        </div>`;
      document.getElementById('btnPromptLogin').onclick = () => openLoginModal();
      openLoginModal();
    }
  });
})();
