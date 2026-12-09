import React, { useEffect, useState } from 'react';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, statusBadgeInfo } from '../api/client';
import { BackdropModal } from '../components/BackdropModal';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';
import { useVinaPageExport } from '../vinacore-ui';

export const RefundsPage: React.FC<{ onFlash: (t: string, ok?: boolean) => void; refreshTick: number; onChanged: () => void }> = ({
  onFlash,
  refreshTick,
  onChanged,
}) => {
  const [items, setItems] = useState<any[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [totalPages, setTotalPages] = useState(1);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [q, setQ] = useState('');
  const [status, setStatus] = useState('');
  const [loading, setLoading] = useState(false);

  const [createOpen, setCreateOpen] = useState(false);
  const [paidOptions, setPaidOptions] = useState<any[]>([]);
  const [selPayId, setSelPayId] = useState('');
  const [amount, setAmount] = useState('');
  const [reasonCode, setReasonCode] = useState('RF-CUST-CANCEL');
  const [reasonNote, setReasonNote] = useState('');

  const load = async () => {
    setLoading(true);
    try {
      const sp = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      if (q.trim()) sp.set('q', q.trim());
      if (status) sp.set('status', status);
      const res = await apiFetch<any>(`/api/v1/refunds?${sp.toString()}`);
      setItems(res.items || []);
      setTotalCount(res.totalCount || 0);
      setTotalPages(res.totalPages || 1);
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    load();
  }, [page, pageSize, status, refreshTick]);

  useEffect(() => {
    const t = setTimeout(() => { setPage(1); load(); }, 220);
    useVinaPageExport(
    {
      title: 'Hoàn tiền Toàn phần & Một phần',
      onExportExcel: () => downloadBinary('/api/v1/refunds/export.xlsx', 'minipay-hoan-tien.xlsx'),
      onExportPdf: () => downloadBinary('/api/v1/refunds/export.pdf', 'minipay-hoan-tien.pdf'),
    },
    []
  );

  return () => clearTimeout(t);
  }, [q]);

  const openCreateModal = async () => {
    try {
      const res = await apiFetch<any>('/api/v1/payments?status=Paid&page=1&pageSize=50');
      const list = res.items || [];
      setPaidOptions(list);
      if (list.length > 0) {
        setSelPayId(String(list[0].id));
        setAmount(String(list[0].amount - (list[0].refundedAmount || 0)));
      }
      setCreateOpen(true);
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const handleAction = async (id: number, act: 'approve' | 'execute' | 'reject') => {
    try {
      const res = await apiFetch<any>(`/api/v1/refunds/${id}/${act}`, {
        method: 'POST',
        body: act === 'reject' ? JSON.stringify({ reason: 'Từ chối yêu cầu hoàn tiền' }) : undefined,
      });
      onFlash(res.msg || 'Đã cập nhật yêu cầu hoàn tiền.', true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const submitCreate = async (e: React.FormEvent) => {
    e.preventDefault();
    try {
      const res = await apiFetch<any>('/api/v1/refunds', {
        method: 'POST',
        body: JSON.stringify({
          paymentIntentId: Number(selPayId),
          amount: Number(amount),
          reasonCode,
          reasonNote: reasonNote || 'Hoàn tiền theo yêu cầu nghiệp vụ',
        }),
      });
      onFlash(res.msg || 'Đã tạo yêu cầu hoàn tiền.', true);
      setCreateOpen(false);
      await load();
      onChanged();
    } catch (err: any) {
      onFlash(err.message, false);
    }
  };

  const columns: ColumnDef<any>[] = [
    { key: 'refundCode', label: 'Mã Hoàn tiền', render: (r) => <span className="txn-code">{r.refundCode}</span> },
    { key: 'txnRef', label: 'Mã GD Gốc', render: (r) => <span className="txn-code">{r.txnRef}</span> },
    {
      key: 'refundType',
      label: 'Loại',
      render: (r) => <span className={`badge ${r.refundType === 'Partial' ? 'warn' : 'primary'}`}>{r.refundType === 'Partial' ? 'Một phần' : 'Toàn phần'}</span>,
    },
    { key: 'amount', label: 'Số tiền hoàn', align: 'right', render: (r) => <strong>{fmtMoney(r.amount)}</strong> },
    { key: 'refundChannel', label: 'Kênh hoàn', render: (r) => r.refundChannel },
    { key: 'reasonCode', label: 'Mã lý do', render: (r) => <span className="mono">{r.reasonCode}</span> },
    { key: 'makerUser', label: 'Maker / Checker', render: (r) => <span className="muted">{r.makerUser}{r.checkerUser ? ` → ${r.checkerUser}` : ''}</span> },
    {
      key: 'status',
      label: 'Trạng thái',
      render: (r) => {
        const st = statusBadgeInfo(r.status);
        return <span className={st.cls}>{st.label}</span>;
      },
    },
    { key: 'createdAt', label: 'Ngày tạo', render: (r) => <span className="nowrap muted">{fmtDate(r.createdAt)}</span> },
    {
      key: 'actions',
      label: 'Phê duyệt Maker-Checker',
      render: (r) => (
        <div className="row">
          {r.status === 'Requested' && (
            <>
              <button type="button" className="btn ok xs" onClick={() => handleAction(r.id, 'approve')}>Duyệt (Approve)</button>
              <button type="button" className="btn danger xs" onClick={() => handleAction(r.id, 'reject')}>Từ chối</button>
            </>
          )}
          {r.status === 'Approved' && (
            <button type="button" className="btn xs" onClick={() => handleAction(r.id, 'execute')}>Giải ngân Hoàn (Refund)</button>
          )}
          {r.status === 'Refunded' && <span className="muted">✓ {r.gatewayRefundRef || 'Hoàn tất'}</span>}
        </div>
      ),
    },
  ];

  useVinaPageExport(
    {
      title: 'Hoàn tiền Toàn phần & Một phần',
      onExportExcel: () => downloadBinary('/api/v1/refunds/export.xlsx', 'minipay-hoan-tien.xlsx'),
      onExportPdf: () => downloadBinary('/api/v1/refunds/export.pdf', 'minipay-hoan-tien.pdf'),
    },
    []
  );

  return (
    <>
      <DataTablePaged
        title="Quy trình Hoàn tiền Toàn phần & Một phần (Requested → Approved → Refunded)"
        columns={columns}
        items={items}
        totalCount={totalCount}
        page={page}
        pageSize={pageSize}
        totalPages={totalPages}
        loading={loading}
        search={q}
        onSearchChange={setQ}
        searchPlaceholder="Tìm Mã hoàn, Mã GD, Lý do..."
        onPageChange={setPage}
        onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
        rowKey={(r) => r.id}
        filters={
          <select className="select" value={status} onChange={(e) => { setStatus(e.target.value); setPage(1); }}>
            <option value="">Tất cả trạng thái</option>
            <option value="Requested">Chờ duyệt (Requested)</option>
            <option value="Approved">Đã duyệt (Approved)</option>
            <option value="Refunded">Đã hoàn tiền (Refunded)</option>
            <option value="Rejected">Từ chối (Rejected)</option>
          </select>
        }
        actions={
          <button type="button" className="btn sm" onClick={openCreateModal}>
            + Tạo Yêu cầu Hoàn tiền
          </button>
        }
      />

      {createOpen && (
        <BackdropModal onClose={() => setCreateOpen(false)}>
          <div className="modal">
            <div className="modal-head">
              <h3>Tạo Yêu cầu Hoàn tiền (Maker)</h3>
              <button type="button" className="btn gray xs" onClick={() => setCreateOpen(false)}>Đóng</button>
            </div>
            <form onSubmit={submitCreate}>
              <div className="modal-body">
                <div className="form-grid">
                  <div className="field full">
                    <label>Chọn giao dịch Paid gốc *</label>
                    <select
                      className="select"
                      value={selPayId}
                      onChange={(e) => {
                        setSelPayId(e.target.value);
                        const found = paidOptions.find((x) => String(x.id) === e.target.value);
                        if (found) setAmount(String(found.amount - (found.refundedAmount || 0)));
                      }}
                    >
                      {paidOptions.map((p) => (
                        <option key={p.id} value={p.id}>
                          {p.txnRef} — {fmtMoney(p.amount)} ({p.orderInfo})
                        </option>
                      ))}
                    </select>
                  </div>
                  <div className="field">
                    <label>Số tiền hoàn (VND) *</label>
                    <input type="number" required min={1000} className="input" value={amount} onChange={(e) => setAmount(e.target.value)} />
                  </div>
                  <div className="field">
                    <label>Mã lý do</label>
                    <select className="select" value={reasonCode} onChange={(e) => setReasonCode(e.target.value)}>
                      <option value="RF-CUST-CANCEL">RF-CUST-CANCEL — Khách hủy đơn</option>
                      <option value="RF-OUT-OF-STOCK">RF-OUT-OF-STOCK — Hết hàng</option>
                      <option value="RF-DUPLICATE-PAY">RF-DUPLICATE-PAY — Thanh toán trùng</option>
                    </select>
                  </div>
                  <div className="field full">
                    <label>Ghi chú nghiệp vụ</label>
                    <input type="text" className="input" value={reasonNote} onChange={(e) => setReasonNote(e.target.value)} placeholder="Nhập chi tiết lý do hoàn một phần / toàn phần..." />
                  </div>
                </div>
              </div>
              <div className="modal-foot">
                <button type="button" className="btn gray sm" onClick={() => setCreateOpen(false)}>Hủy</button>
                <button type="submit" className="btn sm">Gửi Yêu cầu (Requested)</button>
              </div>
            </form>
          </div>
        </BackdropModal>
      )}
    </>
  );
};
