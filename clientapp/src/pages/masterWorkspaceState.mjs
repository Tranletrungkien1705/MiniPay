const moneyRoles = new Set(['admin','superadmin','manager','quanly','quản lý','accountant','ketoan','kế toán','finance','treasury','thuquy','reconciler','doisoat']);
const moneyMasters = new Set(['bank-accounts','channels','fee-schedules','settlement-schedules']);
export function ownerOf(session) {
  if (!session || session.authenticated !== true || session.revoked === true ||
      typeof session.userId !== 'string' || !session.userId.trim() ||
      typeof session.tenant !== 'string' || !session.tenant.trim() ||
      !Array.isArray(session.roles) || !session.roles.every(r => typeof r === 'string')) return null;
  return JSON.stringify([session.userId, session.tenant, [...new Set(session.roles)].sort(), Array.isArray(session.appAccess) ? [...new Set(session.appAccess)].sort() : null]);
}
export function mayWrite(masterKey, session) {
  if (!ownerOf(session)) return false;
  if (masterKey === 'merchants') return session.roles.some(r => r === 'Admin' || r === 'SuperAdmin');
  if (moneyMasters.has(masterKey)) return session.roles.some(r => moneyRoles.has(r.toLowerCase()));
  return ['bank-parsers','reason-codes','risk-rules'].includes(masterKey);
}
export function recordId(masterKey, id) {
  if (masterKey === 'merchants') return typeof id === 'string' &&
    /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i.test(id) ? id : null;
  if (typeof id === 'number') return Number.isSafeInteger(id) && id > 0 ? String(id) : null;
  return typeof id === 'string' && /^[1-9]\d{0,18}$/.test(id) &&
    BigInt(id) <= 9223372036854775807n ? id : null;
}
export function maskedValue(value) {
  if (value === null || value === undefined || value === '') return '—';
  return '••••' + String(value).slice(-4);
}
export function validatePage(masterKey, data) {
  if (!data || !Array.isArray(data.items) || !Number.isSafeInteger(data.totalCount) || data.totalCount < 0 ||
    !Number.isSafeInteger(data.page) || data.page < 1 || !Number.isSafeInteger(data.pageSize) || data.pageSize < 1 ||
    !Number.isSafeInteger(data.totalPages) || data.totalPages < data.page ||
    data.items.length > data.pageSize || data.totalCount < data.items.length) return false;
  const ids = data.items.map(r => r && typeof r === 'object' ? recordId(masterKey,r.id) : null);
  return ids.every(id => id !== null) && new Set(ids).size === ids.length;
}
export function buildDraft(fields, form) {
  const payload = {};
  for (const f of fields) {
    const v = form[f.name];
    if (!Object.prototype.hasOwnProperty.call(form,f.name) || v === undefined) return {error:'Thieu gia tri: '+f.label};
    if (f.type === 'checkbox') {
      if (typeof v !== 'boolean') return {error: 'Cần xác định rõ: ' + f.label};
      payload[f.name] = v;
    } else if (f.type === 'number') {
      if (v === '' || v === null || v === undefined) {
        if (f.nullable) payload[f.name] = null;
        else return {error:'Cần nhập số: ' + f.label};
      } else {
        if ((typeof v !== 'string' && typeof v !== 'number') || !Number.isFinite(Number(v)) ||
          String(v).trim() === '') return {error:'Số không hợp lệ: '+f.label};
        const n = Number(v);
        if (['reserveHoldDays','dailyPayInLimit','dailyPayoutLimit','paymentTimeoutMinutes','maxSingleTxAmount','routingPriority','fixedFeeVnd','minFeeVnd','maxFeeVnd','costFixedVnd','settlementLagDays','minPayoutThresholdVnd','headerRowIndex','max247SingleLimit','slaResponseDays','defaultPenaltyFeeVnd','thresholdValue','windowMinutes'].includes(f.name) && !Number.isSafeInteger(n)) return {error:'Can so nguyen an toan: '+f.label};
        payload[f.name] = n;
      }
    } else {
      if (v !== null && v !== undefined && typeof v !== 'string') return {error:'Giá trị không hợp lệ: '+f.label};
      if (v === null) { if (!f.nullable) return {error:'Gia tri null chua xac dinh: '+f.label}; payload[f.name]=null; continue; }
      const text = v;
      if ((f.required || f.type === 'select' || f.type === 'date') && !text.trim()) return {error:'Cần nhập: '+f.label};
      payload[f.name] = text;
    }
  }
  return {payload};
}

export function checkMasterDraft(key, payload, previous) {
  if (key === 'merchants') {
    for (const f of ['merchantCode','name','legalName','tradeName','taxCode','businessLicenseNo','mccCode','representativeName','representativeIdNo']) {
      if (typeof payload[f] !== 'string' || !payload[f].trim()) return 'Cần xác định rõ trường: '+f;
    }
    for (const f of ['dailyPayInLimit','dailyPayoutLimit','reserveHoldDays'])
      if (!Number.isSafeInteger(payload[f]) || payload[f] <= 0) return 'Cần giá trị nguyên dương: '+f;
  }
  if (key === 'bank-accounts' && (!payload.bankCode || !/^\d{6}$/.test(payload.bankBin||''))) return 'Cần tự đối chiếu mã ngân hàng và BIN 6 số; không dùng mã mặc định.';
  if (key === 'bank-parsers' && !/^\d{6}$/.test(payload.napasBin||'')) return 'Can BIN 6 so da doi chieu.';
  if (key === 'fee-schedules' && previous && previous.maxFeeVnd != null && payload.maxFeeVnd == null) return 'API hiện tại không hỗ trợ bỏ trần phí bằng giá trị rỗng. Cần đối chiếu thủ công.';
  return null;
}
export const writeHoldKey = 'minipay:masters:hold-v2';
export function hasWriteHold(storage) { try { return storage.getItem(writeHoldKey) !== null; } catch { return true; } }
export function beginWriteHold(storage) {
  try { if (hasWriteHold(storage)) return false; storage.setItem(writeHoldKey,'1'); return storage.getItem(writeHoldKey)==='1'; } catch { return false; }
}
export function clearWriteHold(storage) { try { storage.removeItem(writeHoldKey); return !hasWriteHold(storage); } catch { return false; } }