import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { apiFetch, exportCurrentTable } from '../api/client';
import {
  useVinaPageExport,
  VinaAuditDiffDrawer,
  VinaEmptyState,
  VinaFloatingBulkBar,
  VinaKpiStrip,
  VinaListToolbar,
  VinaSavedViewsBar,
  VinaSkeletonTable,
} from '../vinacore-ui';

const APP_CODE = 'MiniPay';
const PAGE_SUBTITLE =
  'Giám sát sổ giao nhận webhook thanh toán/Escrow, kiểm định chữ ký HMAC-SHA256 (X-VinaCore-Signature), test ping endpoint và phát lại hàng đợi lỗi DLQ.';

export interface WebhookAttemptEntry {
  attemptNo: number;
  timestampUtc: string;
  httpStatusCode: number;
  status: string;
  latencyMs: number;
  signatureHeader: string;
  responseBody: string;
  error: string;
  actor: string;
  note: string;
}

export interface WebhookDeliveryRecord {
  id: string;
  appCode: string;
  deliveryCode: string;
  eventType: string;
  targetUrl: string;
  status: 'Delivered' | 'Retrying' | 'DLQ_Failed' | string;
  httpStatusCode: number;
  latencyMs: number;
  retryCount: number;
  maxRetries: number;
  signingSecretHint: string;
  signatureHeader: string;
  requestPayloadJson: string;
  responsePayloadJson: string;
  attemptHistoryJson: string;
  lastError: string;
  createdAtUtc: string;
  lastAttemptAtUtc: string;
  replayedAtUtc: string | null;
}

export interface WebhookEndpointSummary {
  id: string;
  targetUrl: string;
  host: string;
  totalDeliveries: number;
  deliveredCount: number;
  failedCount: number;
  avgLatencyMs: number;
  lastAttemptAtUtc: string;
}

interface WebhookSummary {
  total: number;
  delivered: number;
  retrying: number;
  dlqFailed: number;
  avgLatencyMs: number;
  successRatePct: number;
}

interface HmacVerifyResult {
  valid: boolean;
  algorithm: string;
  headerName: string;
  computedSignature: string;
  providedSignature: string;
  payloadBytes: number;
  verifiedAtUtc: string;
  message: string;
}

const STATUS_META: Record<string, { label: string; bg: string; color: string; border: string }> = {
  Delivered: { label: 'Thành công', bg: '#dcfce7', color: '#166534', border: '#86efac' },
  Retrying: { label: 'Đang thử lại', bg: '#fef3c7', color: '#92400e', border: '#fcd34d' },
  DLQ_Failed: { label: 'Hàng đợi DLQ', bg: '#fee2e2', color: '#991b1b', border: '#fca5a5' },
};

const EVENT_LABELS: Record<string, string> = {
  'payment.vietqr.settled': 'VietQR đã quyết toán',
  'payment.refund.completed': 'Hoàn tiền hoàn tất',
  'settlement.batch.disbursed': 'Chi trả lô quyết toán đối tác',
  'merchant.kyc.approved': 'Phê duyệt hồ sơ eKYC đối tác',
  'chargeback.dispute.opened': 'Mở hồ sơ tra soát / tranh chấp',
  'webhook.test.ping': 'Kiểm tra kết nối Test Ping',
};

const DIFF_FIELD_LABELS: Record<string, string> = {
  status: 'Trạng thái giao nhận',
  httpStatusCode: 'Mã phản hồi HTTP',
  retryCount: 'Số lần thử lại',
  latencyMs: 'Độ trễ phản hồi (ms)',
  signatureHeader: 'Chữ ký X-VinaCore-Signature',
  lastError: 'Chi tiết lỗi gần nhất',
  lastAttemptAtUtc: 'Thời điểm thực thi (UTC)',
  responsePayloadJson: 'Nội dung JSON phản hồi',
};

function fmtDateVi(iso?: string | null): string {
  if (!iso) return '—';
  try {
    return new Date(iso).toLocaleString('vi-VN', {
      day: '2-digit',
      month: '2-digit',
      year: 'numeric',
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
    });
  } catch (err) {
    console.warn('[MiniPay] Date format fallback:', err);
    return iso;
  }
}

function parseAttempts(jsonStr?: string): WebhookAttemptEntry[] {
  try {
    const arr = JSON.parse(jsonStr || '[]');
    return Array.isArray(arr) ? (arr as WebhookAttemptEntry[]) : [];
  } catch (err) {
    console.warn('[MiniPay] Attempt history parse fallback:', err);
    return [];
  }
}

function prettyJson(raw: string): string {
  try {
    return JSON.stringify(JSON.parse(raw), null, 2);
  } catch {
    return raw || '';
  }
}

function buildAuditEntries(row: WebhookDeliveryRecord | null) {
  if (!row) return [];
  const attempts = parseAttempts(row.attemptHistoryJson);
  if (attempts.length >= 2) {
    const entries = [];
    for (let i = attempts.length - 1; i >= 1; i -= 1) {
      const prev = attempts[i - 1];
      const curr = attempts[i];
      entries.push({
        id: `${row.id}-att-${curr.attemptNo}`,
        actionLabel: `Phát lại lần #${curr.attemptNo} (${prev.status} → ${curr.status})`,
        actor: curr.actor || 'Thủ quỹ MiniPay',
        actorRole: 'DLQ Replay',
        timestamp: curr.timestampUtc,
        note: curr.note || '',
        before: {
          status: prev.status,
          httpStatusCode: prev.httpStatusCode,
          retryCount: prev.attemptNo,
          latencyMs: prev.latencyMs,
          signatureHeader: prev.signatureHeader,
          lastError: prev.error || 'Không có lỗi',
          lastAttemptAtUtc: prev.timestampUtc,
          responsePayloadJson: prev.responseBody,
        },
        after: {
          status: curr.status,
          httpStatusCode: curr.httpStatusCode,
          retryCount: curr.attemptNo,
          latencyMs: curr.latencyMs,
          signatureHeader: curr.signatureHeader,
          lastError: curr.error || 'Không có lỗi',
          lastAttemptAtUtc: curr.timestampUtc,
          responsePayloadJson: curr.responseBody,
        },
      });
    }
    return entries;
  }
  const first = attempts[0];
  return [
    {
      id: `${row.id}-initial`,
      actionLabel: `Lần gửi #${row.retryCount} (${row.status})`,
      actor: first?.actor || 'Pay-WebhookWorker',
      actorRole: 'Webhook Worker',
      timestamp: row.lastAttemptAtUtc,
      note: row.lastError || first?.note || 'Bản ghi gửi webhook gốc chưa qua phát lại',
      before: {
        status: 'Queued',
        httpStatusCode: 0,
        retryCount: Math.max(0, row.retryCount - 1),
        latencyMs: 0,
        signatureHeader: 'Chưa ký phát lại',
        lastError: '—',
        lastAttemptAtUtc: row.createdAtUtc,
        responsePayloadJson: row.requestPayloadJson,
      },
      after: {
        status: row.status,
        httpStatusCode: row.httpStatusCode,
        retryCount: row.retryCount,
        latencyMs: row.latencyMs,
        signatureHeader: row.signatureHeader,
        lastError: row.lastError || 'Không có lỗi',
        lastAttemptAtUtc: row.lastAttemptAtUtc,
        responsePayloadJson: row.responsePayloadJson,
      },
    },
  ];
}

export const PayloadJsonViewer: React.FC<{
  title: string;
  jsonText: string;
  onInspectHmac?: () => void;
}> = ({ title, jsonText, onInspectHmac }) => {
  const [rawMode, setRawMode] = useState(false);
  const [copied, setCopied] = useState(false);

  const formatted = useMemo(
    () => (rawMode ? jsonText : prettyJson(jsonText)),
    [jsonText, rawMode]
  );

  const handleCopy = async () => {
    try {
      await navigator.clipboard.writeText(formatted);
      setCopied(true);
      setTimeout(() => setCopied(false), 1800);
    } catch (err) {
      console.warn('[MiniPay] Clipboard write failed:', err);
    }
  };

  return (
    <div style={{ border: '1px solid #cbd5e1', borderRadius: 10, overflow: 'hidden', background: '#0f172a' }}>
      <div
        style={{
          display: 'flex',
          flexWrap: 'wrap',
          justifyContent: 'space-between',
          alignItems: 'center',
          gap: 8,
          padding: '8px 12px',
          background: '#1e293b',
          borderBottom: '1px solid #334155',
          color: '#e2e8f0',
          fontSize: 12,
        }}
      >
        <strong style={{ fontFamily: 'monospace' }}>{title}</strong>
        <div style={{ display: 'flex', gap: 6, flexWrap: 'wrap' }}>
          <button
            type="button"
            className="btn xs gray"
            onClick={() => setRawMode((v) => !v)}
          >
            {rawMode ? 'Định dạng Pretty' : 'Xem Raw'}
          </button>
          <button
            type="button"
            className="btn xs gray"
            onClick={handleCopy}
          >
            {copied ? 'Đã sao chép ✓' : 'Sao chép JSON'}
          </button>
          {onInspectHmac && (
            <button type="button" className="btn xs" onClick={onInspectHmac}>
              Kiểm HMAC
            </button>
          )}
        </div>
      </div>
      <pre
        style={{
          margin: 0,
          padding: 12,
          fontFamily: "'JetBrains Mono', ui-monospace, Consolas, monospace",
          fontSize: 12,
          lineHeight: 1.5,
          color: '#a7f3d0',
          overflowX: 'auto',
          maxHeight: 240,
          whiteSpace: rawMode ? 'pre-wrap' : 'pre',
          wordBreak: 'break-word',
        }}
      >
        {formatted || '{}'}
      </pre>
    </div>
  );
};

export const WebhookReplayButton: React.FC<{
  delivery: WebhookDeliveryRecord;
  busy: boolean;
  onReplay: (row: WebhookDeliveryRecord) => Promise<void> | void;
  size?: 'xs' | 'sm';
  label?: string;
}> = ({ delivery, busy, onReplay, size = 'sm', label }) => (
  <button
    type="button"
    className={`btn ${size}`}
    disabled={busy}
    onClick={() => onReplay(delivery)}
  >
    {busy ? 'Đang phát lại...' : label || 'Phát lại'}
  </button>
);

export const BulkReplayBar: React.FC<{
  selectedCount: number;
  totalCount: number;
  batchBusy: boolean;
  onClearSelection: () => void;
  onSelectAll: () => void;
  onReplayBatch: () => Promise<void> | void;
  onSelectDlqOnly: () => void;
}> = ({
  selectedCount,
  totalCount,
  batchBusy,
  onClearSelection,
  onSelectAll,
  onReplayBatch,
  onSelectDlqOnly,
}) => (
  <VinaFloatingBulkBar
    selectedCount={selectedCount}
    totalCount={totalCount}
    unitLabel="webhook"
    onClearSelection={onClearSelection}
    onSelectAll={onSelectAll}
    actions={[
      {
        key: 'batch-replay',
        label: 'Phát lại DLQ hàng loạt',
        loadingLabel: 'Đang phát lại...',
        variant: 'primary',
        loading: batchBusy,
        onClick: onReplayBatch,
      },
      {
        key: 'select-dlq',
        label: 'Chỉ chọn hàng đợi DLQ',
        onClick: onSelectDlqOnly,
      },
    ]}
  />
);

export const WebhookDeliveryDrawer: React.FC<{
  delivery: WebhookDeliveryRecord | null;
  busy: boolean;
  onClose: () => void;
  onReplay: (row: WebhookDeliveryRecord) => Promise<void>;
  onOpenHmac: (row: WebhookDeliveryRecord) => void;
  onOpenDiff: (row: WebhookDeliveryRecord) => void;
}> = ({ delivery, busy, onClose, onReplay, onOpenHmac, onOpenDiff }) => {
  if (!delivery) return null;
  const st = STATUS_META[delivery.status] || { label: delivery.status, bg: '#f1f5f9', color: '#334155', border: '#cbd5e1' };
  const attempts = parseAttempts(delivery.attemptHistoryJson);

  return (
    <div
      role="dialog"
      aria-modal="true"
      aria-label={`Chi tiết Webhook ${delivery.deliveryCode}`}
      onClick={onClose}
      style={{
        position: 'fixed',
        inset: 0,
        background: 'rgba(15, 23, 42, 0.48)',
        zIndex: 1180,
        display: 'flex',
        justifyContent: 'flex-end',
      }}
    >
      <aside
        onClick={(e) => e.stopPropagation()}
        style={{
          width: 'min(620px, 100vw)',
          maxWidth: '100vw',
          height: '100%',
          background: '#fff',
          boxShadow: '-12px 0 32px rgba(15, 23, 42, 0.2)',
          display: 'flex',
          flexDirection: 'column',
          overflow: 'hidden',
        }}
      >
        <div
          style={{
            padding: '14px 18px',
            borderBottom: '1px solid #e2e8f0',
            display: 'flex',
            justifyContent: 'space-between',
            alignItems: 'center',
            gap: 10,
          }}
        >
          <div style={{ minWidth: 0 }}>
            <div style={{ fontSize: 11, fontWeight: 700, textTransform: 'uppercase', color: '#00703c' }}>
              Webhook Delivery Inspector
            </div>
            <h3 style={{ margin: '2px 0 0', fontSize: 16, fontFamily: 'monospace' }}>
              {delivery.deliveryCode}
            </h3>
            <div style={{ fontSize: 12, color: '#64748b', wordBreak: 'break-all' }}>
              {delivery.eventType} → {delivery.targetUrl}
            </div>
          </div>
          <button type="button" className="btn ghost sm" onClick={onClose}>Đóng</button>
        </div>

        <div style={{ padding: 18, overflowY: 'auto', flex: 1, display: 'flex', flexDirection: 'column', gap: 14 }}>
          <div className="kv-grid" style={{ gridTemplateColumns: 'repeat(2, minmax(0, 1fr))' }}>
            <div className="kv-item">
              <span className="kv-lbl">Trạng thái</span>
              <span className="kv-val">
                <span
                  style={{
                    display: 'inline-flex',
                    padding: '2px 8px',
                    borderRadius: 999,
                    fontSize: 12,
                    fontWeight: 700,
                    background: st.bg,
                    color: st.color,
                    border: `1px solid ${st.border}`,
                  }}
                >
                  {st.label}
                </span>
              </span>
            </div>
            <div className="kv-item">
              <span className="kv-lbl">HTTP &amp; Độ trễ</span>
              <span className="kv-val">HTTP {delivery.httpStatusCode} · {delivery.latencyMs} ms</span>
            </div>
            <div className="kv-item">
              <span className="kv-lbl">Số lần thử</span>
              <span className="kv-val">{delivery.retryCount} / {delivery.maxRetries}</span>
            </div>
            <div className="kv-item">
              <span className="kv-lbl">Lần thử gần nhất</span>
              <span className="kv-val">{fmtDateVi(delivery.lastAttemptAtUtc)}</span>
            </div>
          </div>

          <div style={{ padding: 10, borderRadius: 8, background: '#f8fafc', border: '1px solid #e2e8f0', fontSize: 12 }}>
            <div style={{ fontWeight: 700, marginBottom: 4 }}>Chữ ký X-VinaCore-Signature</div>
            <div className="mono" style={{ wordBreak: 'break-all', color: '#334155' }}>{delivery.signatureHeader}</div>
            {delivery.lastError && (
              <div style={{ marginTop: 6, color: '#b91c1c', fontWeight: 600 }}>Lỗi: {delivery.lastError}</div>
            )}
          </div>

          <PayloadJsonViewer
            title="Request Payload (JSON)"
            jsonText={delivery.requestPayloadJson}
            onInspectHmac={() => onOpenHmac(delivery)}
          />

          <PayloadJsonViewer
            title="Response Payload (JSON)"
            jsonText={delivery.responsePayloadJson}
          />

          <div>
            <h4 style={{ margin: '0 0 8px', fontSize: 13.5 }}>Lịch sử các lần thử ({attempts.length})</h4>
            <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
              {attempts.map((a) => (
                <div
                  key={`${delivery.id}-${a.attemptNo}`}
                  style={{
                    padding: 10,
                    borderRadius: 8,
                    border: '1px solid #e2e8f0',
                    background: '#f8fafc',
                    fontSize: 12,
                  }}
                >
                  <div style={{ display: 'flex', justifyContent: 'space-between', marginBottom: 4 }}>
                    <strong>Lần #{a.attemptNo} · HTTP {a.httpStatusCode} ({a.status})</strong>
                    <span className="muted">{fmtDateVi(a.timestampUtc)} · {a.latencyMs} ms</span>
                  </div>
                  <div className="muted">{a.note || a.error || '—'} · Actor: {a.actor}</div>
                </div>
              ))}
            </div>
          </div>
        </div>

        <div
          style={{
            padding: '12px 18px',
            borderTop: '1px solid #e2e8f0',
            background: '#f8fafc',
            display: 'flex',
            flexWrap: 'wrap',
            justifyContent: 'flex-end',
            gap: 8,
          }}
        >
          <button type="button" className="btn ghost sm" onClick={() => onOpenHmac(delivery)}>
            Kiểm tra HMAC
          </button>
          <button type="button" className="btn ghost sm" onClick={() => onOpenDiff(delivery)}>
            So sánh Diff
          </button>
          <WebhookReplayButton delivery={delivery} busy={busy} onReplay={onReplay} label="Phát lại ngay" />
        </div>
      </aside>
    </div>
  );
};

export const DlqInspectorPage: React.FC<{
  onFlash?: (text: string, ok?: boolean) => void;
  refreshTick?: number;
}> = ({ onFlash, refreshTick = 0 }) => {
  const [items, setItems] = useState<WebhookDeliveryRecord[]>([]);
  const [endpoints, setEndpoints] = useState<WebhookEndpointSummary[]>([]);
  const [summary, setSummary] = useState<WebhookSummary>({
    total: 0,
    delivered: 0,
    retrying: 0,
    dlqFailed: 0,
    avgLatencyMs: 0,
    successRatePct: 0,
  });
  const [eventTypes, setEventTypes] = useState<string[]>([]);
  const [signingSecretHint, setSigningSecretHint] = useState('');
  const [loading, setLoading] = useState(true);
  const [busyId, setBusyId] = useState('');
  const [pingingId, setPingingId] = useState('');
  const [batchBusy, setBatchBusy] = useState(false);
  const [localFlash, setLocalFlash] = useState<{ ok: boolean; text: string } | null>(null);

  const [q, setQ] = useState('');
  const [statusFilter, setStatusFilter] = useState('all');
  const [eventFilter, setEventFilter] = useState('all');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(10);
  const [selectedIds, setSelectedIds] = useState<string[]>([]);

  const [inspectTarget, setInspectTarget] = useState<WebhookDeliveryRecord | null>(null);
  const [diffTarget, setDiffTarget] = useState<WebhookDeliveryRecord | null>(null);

  const [hmacOpen, setHmacOpen] = useState(false);
  const [hmacRowCode, setHmacRowCode] = useState('');
  const [hmacPayload, setHmacPayload] = useState('');
  const [hmacSecret, setHmacSecret] = useState('');
  const [hmacSignature, setHmacSignature] = useState('');
  const [hmacResult, setHmacResult] = useState<HmacVerifyResult | null>(null);
  const [hmacBusy, setHmacBusy] = useState(false);

  const notify = useCallback(
    (ok: boolean, text: string) => {
      setLocalFlash({ ok, text });
      if (typeof onFlash === 'function') onFlash(text, ok);
    },
    [onFlash]
  );

  const loadData = useCallback(async () => {
    setLoading(true);
    try {
      const sp = new URLSearchParams();
      if (q.trim()) sp.set('q', q.trim());
      if (statusFilter && statusFilter !== 'all') sp.set('status', statusFilter);
      if (eventFilter && eventFilter !== 'all') sp.set('eventType', eventFilter);
      const qs = sp.toString() ? `?${sp.toString()}` : '';
      const data = await apiFetch<{
        items?: WebhookDeliveryRecord[];
        summary?: WebhookSummary;
        eventTypes?: string[];
        endpoints?: WebhookEndpointSummary[];
        signingSecretHint?: string;
      }>(`/api/v1/webhooks/deliveries${qs}`);
      setItems(Array.isArray(data?.items) ? data.items : []);
      if (data?.summary) setSummary(data.summary);
      if (Array.isArray(data?.eventTypes)) setEventTypes(data.eventTypes);
      if (Array.isArray(data?.endpoints)) setEndpoints(data.endpoints);
      if (data?.signingSecretHint) setSigningSecretHint(data.signingSecretHint);
    } catch (err: unknown) {
      notify(false, (err as Error)?.message || 'Không thể tải Sổ Webhook & DLQ.');
    } finally {
      setLoading(false);
    }
  }, [q, statusFilter, eventFilter, notify]);

  useEffect(() => {
    loadData();
  }, [loadData, refreshTick]);

  useEffect(() => {
    setPage(1);
  }, [q, statusFilter, eventFilter, pageSize]);

  useVinaPageExport(
    {
      title: 'Sổ Giao nhận Webhook & Hàng đợi DLQ (MiniPay)',
      onExportExcel: () =>
        exportCurrentTable(
          'xlsx',
          'Sổ Webhook & Hàng đợi DLQ (MiniPay)',
          ['Mã Webhook', 'Loại sự kiện', 'URL đích', 'Trạng thái', 'HTTP', 'Độ trễ (ms)', 'Retry', 'Cập nhật UTC'],
          items.map((x) => [
            x.deliveryCode,
            x.eventType,
            x.targetUrl,
            x.status,
            x.httpStatusCode,
            x.latencyMs,
            `${x.retryCount}/${x.maxRetries}`,
            x.lastAttemptAtUtc,
          ]),
          'minipay-webhook-dlq'
        ),
      onExportPdf: () =>
        exportCurrentTable(
          'pdf',
          'Sổ Webhook & Hàng đợi DLQ (MiniPay)',
          ['Mã Webhook', 'Loại sự kiện', 'URL đích', 'Trạng thái', 'HTTP', 'Độ trễ (ms)', 'Retry', 'Cập nhật UTC'],
          items.map((x) => [
            x.deliveryCode,
            x.eventType,
            x.targetUrl,
            x.status,
            x.httpStatusCode,
            x.latencyMs,
            `${x.retryCount}/${x.maxRetries}`,
            x.lastAttemptAtUtc,
          ]),
          'minipay-webhook-dlq'
        ),
    },
    [items]
  );

  const totalPages = Math.max(1, Math.ceil(items.length / pageSize));
  const safePage = Math.min(page, totalPages);
  const pagedItems = useMemo(
    () => items.slice((safePage - 1) * pageSize, safePage * pageSize),
    [items, safePage, pageSize]
  );

  const openHmacForRow = (row?: WebhookDeliveryRecord) => {
    setHmacRowCode(row?.deliveryCode || 'Payload tùy chỉnh');
    setHmacPayload(row?.requestPayloadJson || '{"txnRef":"TXN-VQR-20261217-001","amount":4850000,"bankCode":"VCB"}');
    setHmacSecret('');
    setHmacSignature(row?.signatureHeader || '');
    setHmacResult(null);
    setHmacOpen(true);
  };

  const runVerifyHmac = async (overridePayload?: string, overrideSecret?: string, overrideSig?: string) => {
    setHmacBusy(true);
    try {
      const res = await apiFetch<HmacVerifyResult>('/api/v1/webhooks/verify-hmac', {
        method: 'POST',
        body: JSON.stringify({
          payload: overridePayload ?? hmacPayload,
          secret: overrideSecret ?? hmacSecret,
          signature: overrideSig ?? hmacSignature,
        }),
      });
      setHmacResult(res);
    } catch (err: unknown) {
      notify(false, (err as Error)?.message || 'Lỗi kiểm tra chữ ký HMAC-SHA256.');
    } finally {
      setHmacBusy(false);
    }
  };

  const replayOne = async (row: WebhookDeliveryRecord) => {
    setBusyId(row.id);
    try {
      const res = await apiFetch<{ item?: WebhookDeliveryRecord; message?: string }>(
        `/api/v1/webhooks/deliveries/${encodeURIComponent(row.id)}/replay`,
        {
          method: 'POST',
          body: JSON.stringify({ note: `Phát lại từ Sổ Webhook & DLQ (${row.status} → Delivered)` }),
        }
      );
      notify(true, res?.message || `Đã phát lại thành công ${row.deliveryCode}.`);
      setSelectedIds((prev) => prev.filter((x) => x !== row.id));
      await loadData();
      if (res?.item) {
        setInspectTarget(res.item);
        setDiffTarget(res.item);
      }
    } catch (err: unknown) {
      notify(false, (err as Error)?.message || 'Phát lại webhook thất bại.');
    } finally {
      setBusyId('');
    }
  };

  const replayBatch = async () => {
    if (selectedIds.length === 0) return;
    setBatchBusy(true);
    try {
      const res = await apiFetch<{ replayedCount?: number; message?: string }>('/api/v1/webhooks/dlq/replay-batch', {
        method: 'POST',
        body: JSON.stringify({
          ids: selectedIds,
          note: `Phát lại DLQ hàng loạt (${selectedIds.length} bản ghi)`,
        }),
      });
      notify(true, res?.message || `Đã phát lại hàng loạt ${res?.replayedCount || selectedIds.length} bản ghi.`);
      setSelectedIds([]);
      await loadData();
    } catch (err: unknown) {
      notify(false, (err as Error)?.message || 'Phát lại hàng loạt thất bại.');
    } finally {
      setBatchBusy(false);
    }
  };

  const handleTestPing = async (ep: WebhookEndpointSummary) => {
    setPingingId(ep.id);
    try {
      const res = await apiFetch<{ message?: string; item?: WebhookDeliveryRecord }>(
        `/api/v1/webhooks/endpoints/${encodeURIComponent(ep.id)}/test-ping`,
        {
          method: 'POST',
          body: JSON.stringify({ targetUrl: ep.targetUrl }),
        }
      );
      notify(true, res?.message || `Test Ping thành công tới ${ep.targetUrl}.`);
      await loadData();
      if (res?.item) setInspectTarget(res.item);
    } catch (err: unknown) {
      notify(false, (err as Error)?.message || 'Test Ping endpoint thất bại.');
    } finally {
      setPingingId('');
    }
  };

  const toggleSelect = (id: string) => {
    setSelectedIds((prev) => (prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]));
  };

  const toggleSelectPage = () => {
    const pageIds = pagedItems.map((x) => x.id);
    const allChecked = pageIds.length > 0 && pageIds.every((id) => selectedIds.includes(id));
    if (allChecked) setSelectedIds((prev) => prev.filter((id) => !pageIds.includes(id)));
    else setSelectedIds((prev) => Array.from(new Set([...prev, ...pageIds])));
  };

  const selectAllDlq = () => {
    const dlqIds = items.filter((x) => x.status === 'DLQ_Failed').map((x) => x.id);
    setSelectedIds(dlqIds);
    if (dlqIds.length === 0) notify(true, 'Hiện không có bản ghi nào ở trạng thái Hàng đợi DLQ.');
  };

  const kpiItems = useMemo(
    () => [
      { key: 'all', label: 'Tổng Webhook', value: summary.total, tone: 'brand', subtext: `Độ trễ TB ${summary.avgLatencyMs} ms` },
      { key: 'Delivered', label: 'Thành công', value: summary.delivered, tone: 'ok', delta: `${summary.successRatePct}%`, deltaType: 'up', subtext: 'HTTP 200 OK' },
      { key: 'Retrying', label: 'Đang thử lại', value: summary.retrying, tone: 'warn', subtext: 'HTTP 502 / 504 backoff' },
      { key: 'DLQ_Failed', label: 'Hàng đợi DLQ', value: summary.dlqFailed, tone: 'danger', subtext: 'HTTP 408 / 500 cần phát lại' },
    ],
    [summary]
  );

  const defaultViews = useMemo(
    () => [
      { id: 'dlq-queue', name: 'Hàng đợi DLQ cần xử lý', filters: { status: 'DLQ_Failed', eventType: 'all', q: '' }, count: summary.dlqFailed },
      { id: 'retrying-5xx', name: 'Đang thử lại (502/504)', filters: { status: 'Retrying', eventType: 'all', q: '' }, count: summary.retrying },
      { id: 'delivered-ok', name: 'Đã giao thành công', filters: { status: 'Delivered', eventType: 'all', q: '' }, count: summary.delivered },
      { id: 'vietqr-settled', name: 'VietQR đã quyết toán', filters: { status: 'all', eventType: 'payment.vietqr.settled', q: '' } },
    ],
    [summary]
  );

  const currentFilters = useMemo(
    () => ({ status: statusFilter, eventType: eventFilter, q }),
    [statusFilter, eventFilter, q]
  );

  const pageAllChecked = pagedItems.length > 0 && pagedItems.every((x) => selectedIds.includes(x.id));

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 14, maxWidth: '100%', overflowX: 'hidden' }}>
      <div className="card" style={{ padding: '14px 16px', marginBottom: 0 }}>
        <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 10 }}>
          <div style={{ minWidth: 0 }}>
            <h2 style={{ margin: 0, fontSize: 18, fontWeight: 700 }}>Sổ Webhook &amp; Hàng đợi DLQ (Replay Inspector)</h2>
            <div className="muted" style={{ fontSize: 13, marginTop: 3 }}>{PAGE_SUBTITLE}</div>
          </div>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
            <button type="button" className="btn ghost sm" onClick={selectAllDlq}>
              Chọn tất cả DLQ ({summary.dlqFailed})
            </button>
            <button type="button" className="btn sm" onClick={() => openHmacForRow(items[0])}>
              Kiểm tra chữ ký HMAC-SHA256
            </button>
          </div>
        </div>
      </div>

      {localFlash && (
        <div
          role="status"
          style={{
            padding: '10px 14px',
            borderRadius: 10,
            border: `1px solid ${localFlash.ok ? '#86efac' : '#fca5a5'}`,
            background: localFlash.ok ? '#f0fdf4' : '#fef2f2',
            color: localFlash.ok ? '#166534' : '#991b1b',
            display: 'flex',
            justifyContent: 'space-between',
            alignItems: 'center',
            gap: 10,
            fontSize: 13,
            fontWeight: 600,
          }}
        >
          <span>{localFlash.text}</span>
          <button
            type="button"
            onClick={() => setLocalFlash(null)}
            style={{ border: 'none', background: 'transparent', cursor: 'pointer', color: 'inherit', fontWeight: 700, fontSize: 16 }}
            aria-label="Đóng thông báo"
          >
            ×
          </button>
        </div>
      )}

      <VinaKpiStrip
        items={kpiItems}
        activeKey={statusFilter}
        loading={loading && items.length === 0}
        onSelect={(key: string) => setStatusFilter(String(key))}
      />

      {/* Registered Endpoints & Test Ping */}
      {endpoints.length > 0 && (
        <div className="card" style={{ marginBottom: 0 }}>
          <div className="card-header">
            <div>
              <h3 className="card-title">Danh sách Webhook Endpoints Đối tác &amp; Test Ping</h3>
              <div className="muted">Kiểm tra kết nối trực tiếp và xác nhận chữ ký HMAC-SHA256 tới từng endpoint đích</div>
            </div>
            <span className="badge primary">{endpoints.length} endpoints</span>
          </div>
          <div className="table-wrap">
            <table className="tbl">
              <thead>
                <tr>
                  <th>Endpoint ID</th>
                  <th>URL Đích</th>
                  <th className="num">Thành công / Lỗi</th>
                  <th className="num">Độ trễ TB</th>
                  <th style={{ textAlign: 'right' }}>Kiểm tra kết nối</th>
                </tr>
              </thead>
              <tbody>
                {endpoints.slice(0, 6).map((ep) => (
                  <tr key={ep.id}>
                    <td><span className="txn-code">{ep.id}</span></td>
                    <td><span className="mono" style={{ fontSize: 12 }}>{ep.targetUrl}</span></td>
                    <td className="num">
                      <span className="badge ok">{ep.deliveredCount} OK</span>{' '}
                      {ep.failedCount > 0 && <span className="badge err">{ep.failedCount} Lỗi</span>}
                    </td>
                    <td className="num">{ep.avgLatencyMs} ms</td>
                    <td style={{ textAlign: 'right' }}>
                      <button
                        type="button"
                        className="btn xs ghost"
                        disabled={pingingId === ep.id}
                        onClick={() => handleTestPing(ep)}
                      >
                        {pingingId === ep.id ? 'Đang Ping...' : 'Test Ping'}
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      <VinaSavedViewsBar
        appCode={APP_CODE}
        screenKey="webhook-dlq"
        apiBaseUrl="/api/v1/saved-views"
        currentFilters={currentFilters}
        defaultViews={defaultViews}
        allLabel="Tất cả sự kiện"
        onApplyView={(f: { status?: string; eventType?: string; q?: string }) => {
          setStatusFilter(f?.status || 'all');
          setEventFilter(f?.eventType || 'all');
          setQ(f?.q || '');
        }}
        onResetFilters={() => {
          setStatusFilter('all');
          setEventFilter('all');
          setQ('');
        }}
      />

      <VinaListToolbar
        searchValue={q}
        onSearchChange={setQ}
        searchPlaceholder="Tìm mã webhook, loại sự kiện, URL đích, nội dung JSON..."
        filters={[
          { key: 'all', label: 'Tất cả', count: summary.total, active: statusFilter === 'all', onClick: () => setStatusFilter('all') },
          { key: 'Delivered', label: 'Thành công', count: summary.delivered, active: statusFilter === 'Delivered', onClick: () => setStatusFilter('Delivered') },
          { key: 'Retrying', label: 'Đang thử lại', count: summary.retrying, active: statusFilter === 'Retrying', onClick: () => setStatusFilter('Retrying') },
          { key: 'DLQ_Failed', label: 'Hàng đợi DLQ', count: summary.dlqFailed, active: statusFilter === 'DLQ_Failed', onClick: () => setStatusFilter('DLQ_Failed') },
        ]}
        extra={
          <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 8 }}>
            <select
              aria-label="Lọc theo loại sự kiện webhook"
              value={eventFilter}
              onChange={(e) => setEventFilter(e.target.value)}
              style={{ padding: '7px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 13, background: '#fff', maxWidth: '100%' }}
            >
              <option value="all">Tất cả loại sự kiện</option>
              {eventTypes.map((et) => (
                <option key={et} value={et}>{et}</option>
              ))}
            </select>
            <button type="button" className="btn ghost sm" onClick={loadData} disabled={loading}>
              Làm mới
            </button>
          </div>
        }
        primaryAction={{
          label: 'Kiểm tra HMAC',
          onClick: () => openHmacForRow(items[0]),
        }}
      />

      <div className="card" style={{ padding: 0, overflow: 'hidden', marginBottom: 0 }}>
        {loading && items.length === 0 ? (
          <div style={{ padding: 14 }}>
            <VinaSkeletonTable rows={6} columns={7} />
          </div>
        ) : pagedItems.length === 0 ? (
          <VinaEmptyState
            title="Không tìm thấy bản ghi webhook phù hợp"
            description="Thử xóa từ khóa tìm kiếm hoặc chuyển sang chế độ xem Tất cả sự kiện."
            action={{
              label: 'Đặt lại bộ lọc',
              onClick: () => {
                setQ('');
                setStatusFilter('all');
                setEventFilter('all');
              },
            }}
          />
        ) : (
          <div style={{ width: '100%', maxWidth: '100%', overflowX: 'auto' }}>
            <table style={{ width: '100%', borderCollapse: 'collapse', fontSize: 13 }}>
              <thead>
                <tr style={{ background: '#f8fafc', borderBottom: '1px solid #e2e8f0', textAlign: 'left' }}>
                  <th style={{ padding: '10px 12px', width: 36 }}>
                    <input
                      type="checkbox"
                      aria-label="Chọn tất cả trên trang"
                      checked={pageAllChecked}
                      onChange={toggleSelectPage}
                    />
                  </th>
                  <th style={{ padding: '10px 12px' }}>Mã Webhook &amp; Sự kiện</th>
                  <th style={{ padding: '10px 12px' }}>Đích nhận &amp; Chữ ký HMAC</th>
                  <th style={{ padding: '10px 12px' }}>Trạng thái</th>
                  <th style={{ padding: '10px 12px' }}>HTTP / Độ trễ</th>
                  <th style={{ padding: '10px 12px' }}>Số lần thử</th>
                  <th style={{ padding: '10px 12px' }}>Cập nhật gần nhất</th>
                  <th style={{ padding: '10px 12px', textAlign: 'right' }}>Thao tác</th>
                </tr>
              </thead>
              <tbody>
                {pagedItems.map((row) => {
                  const st = STATUS_META[row.status] || { label: row.status, bg: '#f1f5f9', color: '#334155', border: '#cbd5e1' };
                  const checked = selectedIds.includes(row.id);
                  const attemptsCount = parseAttempts(row.attemptHistoryJson).length;
                  return (
                    <tr
                      key={row.id}
                      style={{
                        borderBottom: '1px solid #e2e8f0',
                        background: checked ? '#eff6ff' : '#fff',
                      }}
                    >
                      <td style={{ padding: '10px 12px' }}>
                        <input
                          type="checkbox"
                          aria-label={`Chọn ${row.deliveryCode}`}
                          checked={checked}
                          onChange={() => toggleSelect(row.id)}
                        />
                      </td>
                      <td style={{ padding: '10px 12px', minWidth: 210 }}>
                        <button
                          type="button"
                          className="link-code"
                          style={{ border: 'none', background: 'transparent', padding: 0, cursor: 'pointer', fontWeight: 700 }}
                          onClick={() => setInspectTarget(row)}
                        >
                          {row.deliveryCode}
                        </button>
                        <div style={{ marginTop: 3 }}>
                          <span style={{ display: 'inline-block', padding: '2px 7px', borderRadius: 6, background: '#eef2ff', color: '#3730a3', fontSize: 11, fontFamily: 'monospace', fontWeight: 600 }}>
                            {row.eventType}
                          </span>
                        </div>
                        {EVENT_LABELS[row.eventType] && (
                          <div style={{ fontSize: 11, color: '#64748b', marginTop: 2 }}>{EVENT_LABELS[row.eventType]}</div>
                        )}
                      </td>
                      <td style={{ padding: '10px 12px', maxWidth: 280 }}>
                        <div style={{ fontFamily: 'monospace', fontSize: 12, color: '#1e293b', wordBreak: 'break-all' }}>{row.targetUrl}</div>
                        <div style={{ fontFamily: 'monospace', fontSize: 11, color: '#64748b', marginTop: 3 }} title={row.signatureHeader}>
                          X-VinaCore-Signature: {String(row.signatureHeader || '').slice(0, 26)}…
                        </div>
                        {row.lastError && (
                          <div style={{ fontSize: 11, color: '#b91c1c', marginTop: 3 }}>{row.lastError}</div>
                        )}
                      </td>
                      <td style={{ padding: '10px 12px', whiteSpace: 'nowrap' }}>
                        <span
                          style={{
                            display: 'inline-flex',
                            alignItems: 'center',
                            padding: '3px 9px',
                            borderRadius: 999,
                            fontSize: 12,
                            fontWeight: 700,
                            background: st.bg,
                            color: st.color,
                            border: `1px solid ${st.border}`,
                          }}
                        >
                          {st.label}
                        </span>
                      </td>
                      <td style={{ padding: '10px 12px', whiteSpace: 'nowrap', fontVariantNumeric: 'tabular-nums' }}>
                        <strong style={{ color: row.httpStatusCode === 200 ? '#15803d' : '#b91c1c' }}>
                          HTTP {row.httpStatusCode}
                        </strong>
                        <div style={{ fontSize: 11, color: '#64748b' }}>{row.latencyMs} ms</div>
                      </td>
                      <td style={{ padding: '10px 12px', whiteSpace: 'nowrap', fontVariantNumeric: 'tabular-nums' }}>
                        <strong>{row.retryCount}</strong> / {row.maxRetries}
                        <div style={{ fontSize: 11, color: '#64748b' }}>{attemptsCount} bản ghi thử</div>
                      </td>
                      <td style={{ padding: '10px 12px', whiteSpace: 'nowrap', fontSize: 12, color: '#475569' }}>
                        <div>{fmtDateVi(row.lastAttemptAtUtc)}</div>
                        {row.replayedAtUtc && (
                          <div style={{ fontSize: 11, color: '#15803d', fontWeight: 600 }}>Đã phát lại</div>
                        )}
                      </td>
                      <td style={{ padding: '10px 12px', whiteSpace: 'nowrap', textAlign: 'right' }}>
                        <div style={{ display: 'inline-flex', gap: 6, flexWrap: 'wrap', justifyContent: 'flex-end' }}>
                          <button type="button" className="btn ghost sm" onClick={() => setInspectTarget(row)}>
                            Chi tiết JSON
                          </button>
                          <button type="button" className="btn ghost sm" onClick={() => setDiffTarget(row)}>
                            Diff
                          </button>
                          <WebhookReplayButton delivery={row} busy={busyId === row.id} onReplay={replayOne} />
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}

        {items.length > 0 && (
          <div
            style={{
              display: 'flex',
              flexWrap: 'wrap',
              justifyContent: 'space-between',
              alignItems: 'center',
              gap: 10,
              padding: '10px 14px',
              borderTop: '1px solid #e2e8f0',
              background: '#f8fafc',
              fontSize: 12,
            }}
          >
            <span>
              Trang <strong>{safePage}</strong> / <strong>{totalPages}</strong> · Tổng <strong>{items.length}</strong> bản ghi
            </span>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
              <select
                aria-label="Số dòng mỗi trang"
                value={pageSize}
                onChange={(e) => setPageSize(Number(e.target.value))}
                style={{ padding: '4px 8px', borderRadius: 6, border: '1px solid #cbd5e1', background: '#fff' }}
              >
                <option value={10}>10 dòng/trang</option>
                <option value={20}>20 dòng/trang</option>
                <option value={50}>50 dòng/trang</option>
              </select>
              <button type="button" className="btn ghost sm" disabled={safePage <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>
                Trước
              </button>
              <button type="button" className="btn ghost sm" disabled={safePage >= totalPages} onClick={() => setPage((p) => Math.min(totalPages, p + 1))}>
                Sau
              </button>
            </div>
          </div>
        )}
      </div>

      <BulkReplayBar
        selectedCount={selectedIds.length}
        totalCount={items.length}
        batchBusy={batchBusy}
        onClearSelection={() => setSelectedIds([])}
        onSelectAll={() => setSelectedIds(items.map((x) => x.id))}
        onReplayBatch={replayBatch}
        onSelectDlqOnly={selectAllDlq}
      />

      <WebhookDeliveryDrawer
        delivery={inspectTarget}
        busy={Boolean(inspectTarget && busyId === inspectTarget.id)}
        onClose={() => setInspectTarget(null)}
        onReplay={replayOne}
        onOpenHmac={(row) => {
          setInspectTarget(null);
          openHmacForRow(row);
        }}
        onOpenDiff={(row) => {
          setInspectTarget(null);
          setDiffTarget(row);
        }}
      />

      <VinaAuditDiffDrawer
        open={Boolean(diffTarget)}
        onClose={() => setDiffTarget(null)}
        title={diffTarget ? `Đối chiếu phát lại · ${diffTarget.deliveryCode}` : 'Đối chiếu phát lại Webhook'}
        subtitle={diffTarget ? `${diffTarget.eventType} → ${diffTarget.targetUrl}` : ''}
        entries={buildAuditEntries(diffTarget)}
        fieldLabels={DIFF_FIELD_LABELS}
        initialChangedOnly={false}
      />

      {hmacOpen && (
        <div
          role="dialog"
          aria-modal="true"
          aria-label="Bộ kiểm tra chữ ký HMAC-SHA256"
          onClick={() => setHmacOpen(false)}
          style={{
            position: 'fixed',
            inset: 0,
            background: 'rgba(15, 23, 42, 0.48)',
            zIndex: 1200,
            display: 'flex',
            justifyContent: 'flex-end',
          }}
        >
          <aside
            onClick={(e) => e.stopPropagation()}
            style={{
              width: 'min(540px, 100vw)',
              maxWidth: '100vw',
              height: '100%',
              background: '#fff',
              boxShadow: '-12px 0 32px rgba(15, 23, 42, 0.2)',
              display: 'flex',
              flexDirection: 'column',
              overflow: 'hidden',
            }}
          >
            <div style={{ padding: '14px 18px', borderBottom: '1px solid #e2e8f0', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 10 }}>
              <div>
                <div style={{ fontSize: 11, fontWeight: 700, textTransform: 'uppercase', color: '#2563eb' }}>Xác thực mật mã học</div>
                <h3 style={{ margin: '2px 0 0', fontSize: 16 }}>Bộ kiểm tra chữ ký HMAC-SHA256</h3>
                <div style={{ fontSize: 12, color: '#64748b' }}>Bản ghi: {hmacRowCode}</div>
              </div>
              <button type="button" className="btn ghost sm" onClick={() => setHmacOpen(false)}>Đóng</button>
            </div>

            <div style={{ padding: 18, overflowY: 'auto', flex: 1, display: 'flex', flexDirection: 'column', gap: 12 }}>
              <div>
                <label style={{ display: 'block', fontSize: 12, fontWeight: 700, marginBottom: 4 }}>
                  Khóa bí mật ký Webhook (Signing Secret)
                </label>
                <input
                  type="text"
                  value={hmacSecret}
                  placeholder={signingSecretHint ? `Để trống dùng secret server (${signingSecretHint})` : 'Để trống dùng secret mặc định trên server'}
                  onChange={(e) => setHmacSecret(e.target.value)}
                  style={{ width: '100%', boxSizing: 'border-box', padding: '8px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontFamily: 'monospace', fontSize: 13 }}
                />
              </div>

              <div>
                <label style={{ display: 'block', fontSize: 12, fontWeight: 700, marginBottom: 4 }}>
                  Header chữ ký cần kiểm tra (X-VinaCore-Signature)
                </label>
                <input
                  type="text"
                  value={hmacSignature}
                  onChange={(e) => setHmacSignature(e.target.value)}
                  placeholder="sha256=..."
                  style={{ width: '100%', boxSizing: 'border-box', padding: '8px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontFamily: 'monospace', fontSize: 12 }}
                />
              </div>

              <div>
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 4 }}>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>Nội dung JSON Payload gốc (Raw Body)</label>
                  <button
                    type="button"
                    className="btn ghost sm"
                    onClick={() => setHmacPayload((prev) => (prev.endsWith(' ') ? prev.trimEnd() : `${prev} `))}
                  >
                    Thử làm lệch 1 byte
                  </button>
                </div>
                <textarea
                  rows={7}
                  value={hmacPayload}
                  onChange={(e) => setHmacPayload(e.target.value)}
                  style={{ width: '100%', boxSizing: 'border-box', padding: '8px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontFamily: 'monospace', fontSize: 12 }}
                />
              </div>

              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
                <button type="button" className="btn sm" disabled={hmacBusy} onClick={() => runVerifyHmac()}>
                  {hmacBusy ? 'Đang tính toán...' : 'Xác thực chữ ký HMAC-SHA256'}
                </button>
                <button type="button" className="btn ghost sm" onClick={() => setHmacPayload(prettyJson(hmacPayload))}>
                  Định dạng JSON
                </button>
              </div>

              {hmacResult && (
                <div
                  role="status"
                  style={{
                    padding: 14,
                    borderRadius: 10,
                    border: `1px solid ${hmacResult.valid ? '#86efac' : '#fca5a5'}`,
                    background: hmacResult.valid ? '#f0fdf4' : '#fef2f2',
                    color: hmacResult.valid ? '#166534' : '#991b1b',
                    display: 'flex',
                    flexDirection: 'column',
                    gap: 8,
                    fontSize: 12,
                  }}
                >
                  <div style={{ fontWeight: 700, fontSize: 14 }}>
                    {hmacResult.valid ? '✓ HỢP LỆ — Chữ ký HMAC-SHA256 khớp tuyệt đối' : '✕ KHÔNG KHỚP — Phát hiện sai lệch chữ ký hoặc payload'}
                  </div>
                  <div>{hmacResult.message}</div>
                  <div style={{ fontFamily: 'monospace', wordBreak: 'break-all', background: 'rgba(255,255,255,0.75)', padding: 8, borderRadius: 6, color: '#0f172a' }}>
                    <div><strong>Thuật toán:</strong> {hmacResult.algorithm} ({hmacResult.payloadBytes} bytes)</div>
                    <div style={{ marginTop: 4 }}><strong>Chữ ký tính được:</strong> {hmacResult.computedSignature}</div>
                  </div>
                  {!hmacResult.valid && hmacResult.computedSignature && (
                    <button
                      type="button"
                      className="btn ghost sm"
                      onClick={() => {
                        setHmacSignature(hmacResult.computedSignature);
                        runVerifyHmac(hmacPayload, hmacSecret, hmacResult.computedSignature);
                      }}
                    >
                      Áp dụng chữ ký tính được &amp; kiểm tra lại
                    </button>
                  )}
                </div>
              )}
            </div>
          </aside>
        </div>
      )}
    </div>
  );
};

export const WebhookDlqPage = DlqInspectorPage;
export default DlqInspectorPage;
