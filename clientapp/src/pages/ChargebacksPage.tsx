import React, { useEffect, useState } from 'react';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, statusBadgeInfo } from '../api/client';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';

export const ChargebacksPage: React.FC<{ onFlash: (t: string, ok?: boolean) => void; refreshTick: number; onChanged: () => void }> = ({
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

  const load = async () => {
    setLoading(true);
    try {
      const sp = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      if (q.trim()) sp.set('q', q.trim());
      if (status) sp.set('status', status);
      const res = await apiFetch<any>(`/api/v1/chargebacks?${sp.toString()}`);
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
    return () => clearTimeout(t);
  }, [q]);

  const submitEvidence = async (cb: any) => {
    const summary = window.prompt('Nhập tóm tắt chứng từ giao hàng / hóa đơn nộp ngân hàng:', cb.evidenceSummary || 'Đã đính kèm hóa đơn GTGT + biên bản giao nhận có chữ ký');
    if (summary === null) return;
    try {
      const res = await apiFetch<any>(`/api/v1/chargebacks/${cb.id}/submit-evidence`, {
        method: 'POST',
        body: JSON.stringify({ evidenceSummary: summary }),
      });
      onFlash(res.msg, true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const resolveCase = async (cb: any, won: boolean) => {
    const note = window.prompt(won ? 'Xác nhận Thắng kiện & giải tỏa DisputeHold:' : 'Xác nhận Thua kiện & khấu trừ phí:', '');
    if (note === null) return;
    try {
      const res = await apiFetch<any>(`/api/v1/chargebacks/${cb.id}/resolve`, {
        method: 'POST',
        body: JSON.stringify({ won, note }),
      });
      onFlash(res.msg, true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const columns: ColumnDef<any>[] = [
    { key: 'caseCode', label: 'Mã Hồ sơ', render: (r) => <span className="txn-code">{r.caseCode}</span> },
    { key: 'networkCaseRef', label: 'Mã Tra soát NH', render: (r) => <span className="mono nowrap">{r.networkCaseRef}</span> },
    { key: 'txnRef', label: 'Mã GD Gốc', render: (r) => <span className="txn-code">{r.txnRef}</span> },
    { key: 'reasonCode', label: 'Mã lý do', render: (r) => <span className="badge warn">{r.reasonCode}</span> },
    { key: 'disputeAmount', label: 'Số tiền tranh chấp', align: 'right', render: (r) => <strong>{fmtMoney(r.disputeAmount)}</strong> },
    { key: 'slaDeadlineAt', label: 'Hạn SLA', render: (r) => <span className="nowrap">{fmtDate(r.slaDeadlineAt)}</span> },
    { key: 'evidenceSummary', label: 'Chứng từ đối kháng', render: (r) => <span className="muted">{r.evidenceSummary || '—'}</span> },
    {
      key: 'status',
      label: 'Trạng thái',
      render: (r) => {
        const st = statusBadgeInfo(r.status);
        return <span className={st.cls}>{st.label}</span>;
      },
    },
    {
      key: 'actions',
      label: 'Xử lý Dispute',
      render: (r) => (
        <div className="row">
          {(r.status === 'Opened' || r.status === 'EvidenceRequested') && (
            <button type="button" className="btn ghost xs" onClick={() => submitEvidence(r)}>Nộp chứng từ</button>
          )}
          {(r.status === 'EvidenceRequested' || r.status === 'SubmittedToIssuer') && (
            <>
              <button type="button" className="btn ok xs" onClick={() => resolveCase(r, true)}>Thắng (Won)</button>
              <button type="button" className="btn danger xs" onClick={() => resolveCase(r, false)}>Thua (Lost)</button>
            </>
          )}
        </div>
      ),
    },
  ];

  return (
    <DataTablePaged
      title="Hàng đợi Khiếu nại & Tranh chấp (Chargeback / Dispute Queue)"
      columns={columns}
      items={items}
      totalCount={totalCount}
      page={page}
      pageSize={pageSize}
      totalPages={totalPages}
      loading={loading}
      search={q}
      onSearchChange={setQ}
      searchPlaceholder="Tìm Mã hồ sơ, Mã NH, Mã GD..."
      onPageChange={setPage}
      onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
      rowKey={(r) => r.id}
      onExportExcel={() => downloadBinary('/api/v1/chargebacks/export.xlsx', 'minipay-chargebacks.xlsx').catch((e) => onFlash(e.message, false))}
      onExportPdf={() => downloadBinary('/api/v1/chargebacks/export.pdf', 'minipay-chargebacks.pdf').catch((e) => onFlash(e.message, false))}
      filters={
        <select className="select" value={status} onChange={(e) => { setStatus(e.target.value); setPage(1); }}>
          <option value="">Tất cả trạng thái</option>
          <option value="Opened">Mới mở</option>
          <option value="EvidenceRequested">Chờ chứng từ</option>
          <option value="SubmittedToIssuer">Đã nộp NH</option>
          <option value="Won">Thắng kiện</option>
          <option value="Lost">Thua kiện</option>
        </select>
      }
    />
  );
};
