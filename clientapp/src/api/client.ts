const TOKEN_KEY = 'minipay_access_token';
const APIKEY_KEY = 'minipay_apikey';
const DEFAULT_APIKEY = 'demo-pay';

export function getAccessToken(): string {
  return sessionStorage.getItem(TOKEN_KEY) || '';
}

export function setAccessToken(token: string) {
  if (token) sessionStorage.setItem(TOKEN_KEY, token);
  else sessionStorage.removeItem(TOKEN_KEY);
}

export function getApiKey(): string {
  return sessionStorage.getItem(APIKEY_KEY) || DEFAULT_APIKEY;
}

export function setApiKey(key: string) {
  sessionStorage.setItem(APIKEY_KEY, key || DEFAULT_APIKEY);
}

export interface ApiError extends Error {
  status?: number;
}

export async function apiFetch<T>(url: string, options: RequestInit & { noReplay?: boolean } = {}): Promise<T> {
  const headers: Record<string, string> = {
    'X-Api-Key': getApiKey(),
    ...(options.headers as Record<string, string> | undefined),
  };
  const tok = getAccessToken();
  if (tok && !headers['Authorization']) {
    headers['Authorization'] = `Bearer ${tok}`;
  }
  if (options.body && !(options.body instanceof FormData) && !headers['Content-Type']) {
    headers['Content-Type'] = 'application/json';
  }

  const { noReplay, ...fetchOptions } = options;
  const method = (fetchOptions.method || 'GET').toUpperCase();
  const maxAttempts = noReplay ? 1 : method === 'GET' ? 3 : 2;
  // Explicit one-shot caller: prevent both our retry and VinaTopbarHub's
  // 401 refresh/replay or a native 307/308 redirect. Legacy defaults unchanged.
  const request: RequestInit & { _vcRefreshRetried?: boolean } = {
    ...fetchOptions, credentials: 'include', headers,
    ...(noReplay ? { _vcRefreshRetried: true, redirect: 'error' as const } : {})
  };
  let res: Response | null = null;
  let lastNetErr: unknown = null;

  for (let attempt = 0; attempt < maxAttempts; attempt++) {
    try {
      res = await fetch(url, request);
      if (res.status !== 502 && res.status !== 503 && res.status !== 504) break;
    } catch (netErr) {
      lastNetErr = netErr;
      res = null;
    }
    if (attempt < maxAttempts - 1) {
      await new Promise((r) => setTimeout(r, 900 * (attempt + 1)));
    }
  }

  if (!res) {
    const err = new Error('Không thể kết nối máy chủ MiniPay. Vui lòng thử lại sau vài giây.') as ApiError;
    err.status = 502;
    throw lastNetErr instanceof Error ? Object.assign(err, { cause: lastNetErr }) : err;
  }

  if (!res.ok) {
    let msg = res.status === 403 ? 'Tài khoản này không có quyền thực hiện thao tác đó. Hãy nhờ Kế toán, Quản lý hoặc Quản trị.' : `Lỗi HTTP ${res.status}`;
    try {
      const data = await res.json();
      msg = data.error || data.message || msg;
    } catch (parseErr) {
      console.warn('[MiniPay] Error JSON parse fallback:', parseErr);
    }
    const err = new Error(msg) as ApiError;
    err.status = res.status;
    throw err;
  }

  const ct = res.headers.get('content-type') || '';
  if (ct.includes('application/json')) {
    return (await res.json()) as T;
  }
  return (await res.text()) as unknown as T;
}

export async function downloadBinary(url: string, fallbackName: string, beforeDownload?: () => boolean | Promise<boolean>): Promise<void> {
  const headers: Record<string, string> = {
    'X-Api-Key': getApiKey(),
  };
  const tok = getAccessToken();
  if (tok) headers['Authorization'] = `Bearer ${tok}`;

  const res = await fetch(url, { credentials: 'include', headers });
  if (!res.ok) {
    let msg = `Không thể tải tệp (HTTP ${res.status})`;
    try {
      const d = await res.json();
      if (d?.error) msg = d.error;
    } catch (parseErr) {
      console.warn('[MiniPay] Download error JSON parse fallback:', parseErr);
    }
    throw new Error(msg);
  }
  const blob = await res.blob();
  if (beforeDownload && !await beforeDownload()) throw new Error('Phien hoac bo loc da thay doi.');
  const objUrl = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = objUrl;
  const cd = res.headers.get('content-disposition') || '';
  const match = cd.match(/filename\*?=(?:UTF-8'')?"?([^";\n]+)"?/i);
  a.download = match ? decodeURIComponent(match[1]) : fallbackName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(objUrl);
}

export function slugifyVietnamese(input: string): string {
  return (input || 'bao-cao')
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/đ/g, 'd')
    .replace(/Đ/g, 'D')
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '') || 'bao-cao';
}

export async function exportCurrentTable(
  kind: 'xlsx' | 'pdf',
  title: string,
  columns: string[],
  rows: (string | number | null | undefined)[][],
  fileNameBase?: string
): Promise<void> {
  const headers: Record<string, string> = {
    'X-Api-Key': getApiKey(),
    'Content-Type': 'application/json',
  };
  const tok = getAccessToken();
  if (tok) headers['Authorization'] = `Bearer ${tok}`;

  const slug = slugifyVietnamese(fileNameBase || title);
  const normalizedRows = (rows || []).map((r) => (r || []).map((c) => (c == null ? '' : String(c))));
  const res = await fetch(`/api/v1/export/table.${kind}`, {
    method: 'POST',
    credentials: 'include',
    headers,
    body: JSON.stringify({ title, fileName: slug, columns, rows: normalizedRows }),
  });
  if (!res.ok) {
    let msg = `Không thể xuất tệp (HTTP ${res.status})`;
    try {
      const d = await res.json();
      if (d?.error) msg = d.error;
    } catch (parseErr) {
      console.warn('[MiniPay] Export error JSON parse fallback:', parseErr);
    }
    throw new Error(msg);
  }
  const blob = await res.blob();
  const objUrl = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = objUrl;
  a.download = `${slug}.${kind}`;
  document.body.appendChild(a);
  a.click();
  a.remove();
  URL.revokeObjectURL(objUrl);
}

export function fmtMoney(n: number | null | undefined): string {
  return Number(n || 0).toLocaleString('vi-VN') + ' đ';
}

export function fmtDate(s: string | null | undefined): string {
  if (!s) return '—';
  return String(s).replace('T', ' ').slice(0, 16);
}

export function fmtProvider(p: string | null | undefined): string {
  switch ((p || '').toLowerCase()) {
    case 'vietqr':
    case 'bank_qr':
      return 'VietQR';
    case 'vnpay':
      return 'VNPay';
    case 'momo':
      return 'MoMo';
    case 'bank_transfer':
      return 'Chuyển khoản B2B';
    case 'cod_settlement':
      return 'Đối soát COD';
    case 'internal':
      return 'Nội bộ';
    default:
      return p || '—';
  }
}

export function statusBadgeInfo(status: string): { label: string; cls: string } {
  const s = (status || '').toLowerCase();
  switch (s) {
    case 'paid':
    case 'matched':
    case 'completed':
    case 'settled':
    case 'settledtobank':
    case 'succeeded':
    case 'won':
    case 'verified':
    case 'refunded':
      return {
        label:
          s === 'paid' ? 'Đã thanh toán' :
          s === 'settledtobank' ? 'Đã quyết toán NH' :
          s === 'settled' ? 'Đã giải ngân' :
          s === 'succeeded' ? 'Thành công' :
          s === 'matched' ? 'Khớp chuẩn' :
          s === 'completed' ? 'Khớp hoàn toàn' :
          s === 'won' ? 'Thắng kiện' :
          s === 'verified' ? 'Đã xác thực' :
          s === 'refunded' ? 'Đã hoàn tiền' : status,
        cls: s === 'refunded' ? 'badge info' : 'badge ok',
      };
    case 'pending':
    case 'initiated':
    case 'authorized':
    case 'requested':
    case 'pendingreview':
    case 'pendingmakerchecker':
    case 'evidencerequested':
    case 'opened':
    case 'partiallyrefunded':
    case 'discrepant':
    case 'amountmismatch':
      return {
        label:
          s === 'initiated' ? 'Khởi tạo' :
          s === 'pending' ? 'Chờ thanh toán' :
          s === 'authorized' ? 'Đã ủy quyền' :
          s === 'requested' ? 'Chờ duyệt' :
          s === 'pendingreview' ? 'Chờ duyệt QT' :
          s === 'pendingmakerchecker' ? 'Chờ duyệt 2FA' :
          s === 'evidencerequested' ? 'Chờ chứng từ' :
          s === 'opened' ? 'Mới mở' :
          s === 'partiallyrefunded' ? 'Hoàn một phần' :
          s === 'discrepant' ? 'Có sai lệch' :
          s === 'amountmismatch' ? 'Lệch số tiền' : status,
        cls: 'badge warn',
      };
    case 'approved':
    case 'submittedtoissuer':
    case 'payoutinitiated':
      return {
        label:
          s === 'approved' ? 'Đã duyệt' :
          s === 'submittedtoissuer' ? 'Đã nộp NH' :
          s === 'payoutinitiated' ? 'Đang chi hộ' : status,
        cls: 'badge info',
      };
    case 'failed':
    case 'rejected':
    case 'cancelled':
    case 'expired':
    case 'disputed':
    case 'chargebacklost':
    case 'lost':
    case 'notfound':
      return {
        label:
          s === 'failed' ? 'Thất bại' :
          s === 'rejected' ? 'Từ chối' :
          s === 'cancelled' ? 'Đã hủy' :
          s === 'expired' ? 'Hết hạn' :
          s === 'disputed' ? 'Tranh chấp' :
          s === 'chargebacklost' ? 'Thua Chargeback' :
          s === 'lost' ? 'Thua kiện' :
          s === 'notfound' ? 'Chưa thấy' : status,
        cls: 'badge err',
      };
    default:
      return { label: status || '—', cls: 'badge' };
  }
}
