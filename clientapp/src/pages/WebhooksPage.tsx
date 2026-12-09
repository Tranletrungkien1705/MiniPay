import React, { useEffect, useState } from 'react';
import { apiFetch, downloadBinary, fmtDate, statusBadgeInfo } from '../api/client';
import { BackdropModal } from '../components/BackdropModal';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';
import { useVinaPageExport } from '../vinacore-ui';

export const WebhooksPage: React.FC<{ onFlash: (t: string, ok?: boolean) => void; refreshTick: number }> = ({
  onFlash,
  refreshTick,
}) => {
  const [data, setData] = useState<any>({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 });
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [q, setQ] = useState('');
  const [status, setStatus] = useState('');
  const [eventType, setEventType] = useState('');
  const [loading, setLoading] = useState(false);

  const [simOpen, setSimOpen] = useState(false);
  const [simForm, setSimForm] = useState({
    eventType: 'payment.paid',
    refId: 'TXN-HYD-202601',
    targetUrl: 'https://dropshipopsvn.onrender.com/api/webhooks/pay',
    amount: 4850000,
    simulateHttpStatus: 200,
  });
  const [selectedPayload, setSelectedPayload] = useState<any>(null);

  const load = async () => {
    setLoading(true);
    try {
      const sp = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      if (q.trim()) sp.set('q', q.trim());
      if (status) sp.set('status', status);
      if (eventType) sp.set('eventType', eventType);
      setData(await apiFetch(`/api/v1/webhooks/outbound?${sp.toString()}`));
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    load();
  }, [page, pageSize, status, eventType, refreshTick]);

  useEffect(() => {
    const t = setTimeout(() => { setPage(1); load(); }, 220);
    useVinaPageExport(
    {
      title: 'Nhật ký Gửi Outbound Webhook & Retry',
      onExportExcel: () => downloadBinary('/api/v1/webhooks/outbound/export.xlsx', 'minipay-webhooks.xlsx'),
      onExportPdf: () => downloadBinary('/api/v1/webhooks/outbound/export.pdf', 'minipay-webhooks.pdf'),
    },
    []
  );

  return () => clearTimeout(t);
  }, [q]);

  const simulateSend = async (e: React.FormEvent) => {
    e.preventDefault();
    try {
      const res = await apiFetch<any>('/api/v1/webhooks/simulate', {
        method: 'POST',
        body: JSON.stringify({
          ...simForm,
          amount: Number(simForm.amount),
          simulateHttpStatus: Number(simForm.simulateHttpStatus),
        }),
      });
      onFlash(res.msg, Number(simForm.simulateHttpStatus) === 200);
      setSimOpen(false);
      await load();
    } catch (err: any) {
      onFlash(err.message, false);
    }
  };

  const retryWebhook = async (row: any, forceFail = false) => {
    try {
      const res = await apiFetch<any>(`/api/v1/webhooks/outbound/${row.id}/retry`, {
        method: 'POST',
        body: JSON.stringify({ forceFail }),
      });
      onFlash(res.msg, !forceFail);
      await load();
    } catch (err: any) {
      onFlash(err.message, false);
    }
  };

  const columns: ColumnDef<any>[] = [
    { key: 'eventCode', label: 'Mã Sự kiện', render: (r) => <span className="txn-code">{r.eventCode}</span> },
    { key: 'eventType', label: 'Loại Event', render: (r) => <span className="badge primary">{r.eventType}</span> },
    { key: 'refId', label: 'Chứng từ', render: (r) => <span className="mono nowrap">{r.refId}</span> },
    { key: 'targetUrl', label: 'Target URL', render: (r) => <span className="mono muted">{r.targetUrl}</span> },
    { key: 'httpStatusCode', label: 'HTTP / Latency', render: (r) => <span className={`badge ${r.httpStatusCode === 200 ? 'ok' : 'err'}`}>{r.httpStatusCode} · {r.latencyMs}ms</span> },
    { key: 'attemptCount', label: 'Retry', align: 'right', render: (r) => `${r.attemptCount}/${r.maxAttempts}` },
    { key: 'status', label: 'Trạng thái', render: (r) => { const st = statusBadgeInfo(r.status); return <span className={st.cls}>{st.label}</span>; } },
    { key: 'lastAttemptAt', label: 'Thử gần nhất', render: (r) => <span className="nowrap muted">{fmtDate(r.lastAttemptAt || r.createdAt)}</span> },
    {
      key: 'actions',
      label: 'Simulator & Retry',
      render: (r) => (
        <div className="row">
          <button type="button" className="btn ghost xs" onClick={() => setSelectedPayload(r)}>Payload / HMAC</button>
          {r.status !== 'Delivered' && (
            <button type="button" className="btn ok xs" onClick={() => retryWebhook(r, false)}>Retry 200</button>
          )}
        </div>
      ),
    },
  ];

  useVinaPageExport(
    {
      title: 'Nhật ký Gửi Outbound Webhook & Retry',
      onExportExcel: () => downloadBinary('/api/v1/webhooks/outbound/export.xlsx', 'minipay-webhooks.xlsx'),
      onExportPdf: () => downloadBinary('/api/v1/webhooks/outbound/export.pdf', 'minipay-webhooks.pdf'),
    },
    []
  );

  return (
    <>
      <div className="card" style={{ padding: '12px 16px' }}>
        <div className="row" style={{ justifyContent: 'space-between' }}>
          <div>
            <strong>Outbound Webhook Delivery Simulator &amp; Exponential Backoff Retry</strong>
            <div className="muted">Ký HMAC-SHA256 (`X-MiniPay-Signature`) đẩy sang DropshipOpsVN, MiniSales, MiniBooking · Retry 10s → 30s → 2m → 10m → 1h</div>
          </div>
          <button type="button" className="btn sm" onClick={() => setSimOpen(true)}>
            + Gửi Mô phỏng Webhook
          </button>
        </div>
      </div>

      <DataTablePaged
        title="Nhật ký Gửi Outbound Webhook & Hàng đợi Retry"
        columns={columns}
        items={data.items || []}
        totalCount={data.totalCount || 0}
        page={page}
        pageSize={pageSize}
        totalPages={data.totalPages || 1}
        loading={loading}
        search={q}
        onSearchChange={setQ}
        searchPlaceholder="Tìm mã sự kiện, chứng từ, URL..."
        onPageChange={setPage}
        onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
        rowKey={(r) => r.id}
        filters={
          <>
            <select className="select" value={status} onChange={(e) => { setStatus(e.target.value); setPage(1); }}>
              <option value="">Tất cả trạng thái</option>
              <option value="Delivered">Delivered</option>
              <option value="Retrying">Retrying</option>
              <option value="Failed">Failed</option>
              <option value="DeadLetter">DeadLetter</option>
            </select>
            <select className="select" value={eventType} onChange={(e) => { setEventType(e.target.value); setPage(1); }}>
              <option value="">Tất cả sự kiện</option>
              <option value="payment.paid">payment.paid</option>
              <option value="refund.completed">refund.completed</option>
              <option value="payout.succeeded">payout.succeeded</option>
              <option value="chargeback.opened">chargeback.opened</option>
            </select>
          </>
        }
      />

      {simOpen && (
        <BackdropModal onClose={() => setSimOpen(false)}>
          <div className="modal">
            <div className="modal-head">
              <h3>Mô phỏng Bắn Outbound Webhook</h3>
              <button type="button" className="btn gray xs" onClick={() => setSimOpen(false)}>Đóng</button>
            </div>
            <form onSubmit={simulateSend}>
              <div className="modal-body">
                <div className="form-grid">
                  <div className="field">
                    <label>Loại sự kiện</label>
                    <select className="select" value={simForm.eventType} onChange={(e) => setSimForm({ ...simForm, eventType: e.target.value })}>
                      <option value="payment.paid">payment.paid</option>
                      <option value="payment.expired">payment.expired</option>
                      <option value="refund.completed">refund.completed</option>
                      <option value="payout.succeeded">payout.succeeded</option>
                      <option value="chargeback.opened">chargeback.opened</option>
                    </select>
                  </div>
                  <div className="field">
                    <label>Mã tham chiếu (TxnRef / PayoutCode)</label>
                    <input className="input" required value={simForm.refId} onChange={(e) => setSimForm({ ...simForm, refId: e.target.value })} />
                  </div>
                  <div className="field full">
                    <label>URL Webhook Đích</label>
                    <input className="input" required value={simForm.targetUrl} onChange={(e) => setSimForm({ ...simForm, targetUrl: e.target.value })} />
                  </div>
                  <div className="field">
                    <label>Số tiền sự kiện (VND)</label>
                    <input type="number" className="input" value={simForm.amount} onChange={(e) => setSimForm({ ...simForm, amount: Number(e.target.value) })} />
                  </div>
                  <div className="field">
                    <label>Kịch bản HTTP phản hồi</label>
                    <select className="select" value={simForm.simulateHttpStatus} onChange={(e) => setSimForm({ ...simForm, simulateHttpStatus: Number(e.target.value) })}>
                      <option value={200}>200 OK (Giao thành công)</option>
                      <option value={504}>504 Gateway Timeout (Xếp hàng Retry)</option>
                      <option value={500}>500 Server Error (Xếp hàng Retry)</option>
                    </select>
                  </div>
                </div>
              </div>
              <div className="modal-foot">
                <button type="button" className="btn gray sm" onClick={() => setSimOpen(false)}>Hủy</button>
                <button type="submit" className="btn sm">Ký HMAC &amp; Bắn Webhook</button>
              </div>
            </form>
          </div>
        </BackdropModal>
      )}

      {selectedPayload && (
        <BackdropModal onClose={() => setSelectedPayload(null)}>
          <div className="modal">
            <div className="modal-head">
              <h3>Chi tiết Webhook <span className="txn-code">{selectedPayload.eventCode}</span></h3>
              <button type="button" className="btn gray xs" onClick={() => setSelectedPayload(null)}>Đóng</button>
            </div>
            <div className="modal-body">
              <div className="field" style={{ marginBottom: 10 }}>
                <label>X-MiniPay-Signature (HMAC-SHA256)</label>
                <input className="input mono" readOnly value={selectedPayload.signature} />
              </div>
              <div className="field" style={{ marginBottom: 10 }}>
                <label>JSON Payload</label>
                <textarea className="textarea mono" rows={4} readOnly value={selectedPayload.payloadJson} />
              </div>
              <div className="field">
                <label>Response Body</label>
                <input className="input mono" readOnly value={selectedPayload.responseBody} />
              </div>
            </div>
            <div className="modal-foot">
              {selectedPayload.status !== 'Delivered' && (
                <button type="button" className="btn ok sm" onClick={() => { retryWebhook(selectedPayload, false); setSelectedPayload(null); }}>
                  Thử gửi lại ngay (Retry)
                </button>
              )}
              <button type="button" className="btn gray sm" onClick={() => setSelectedPayload(null)}>Đóng</button>
            </div>
          </div>
        </BackdropModal>
      )}
    </>
  );
};
