import React, { useCallback, useEffect, useRef, useState } from 'react';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, statusBadgeInfo } from '../api/client';
import { BackdropModal } from '../components/BackdropModal';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';
import { useVinaPageExport } from '../vinacore-ui';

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
  const [debouncedQ, setDebouncedQ] = useState('');
  const [status, setStatus] = useState('');
  const [loading, setLoading] = useState(false);
  const reqSeqRef = useRef(0);
  const mountedRef = useRef(true);
  const [evidenceCase, setEvidenceCase] = useState<any>(null);
  const [evidences, setEvidences] = useState<any[]>([]);
  const [evForm, setEvForm] = useState({ documentType: 'InvoiceTT78', fileName: '', summary: '' });

  const openEvidencePack = async (cb: any) => {
    setEvidenceCase(cb);
    try {
      const res = await apiFetch<any>(`/api/v1/chargebacks/${cb.id}/evidences`);
      setEvidences(res.items || []);
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const addEvidence = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!evidenceCase) return;
    try {
      const res = await apiFetch<any>(`/api/v1/chargebacks/${evidenceCase.id}/evidences`, {
        method: 'POST',
        body: JSON.stringify(evForm),
      });
      onFlash(res.msg, true);
      setEvForm({ documentType: 'InvoiceTT78', fileName: '', summary: '' });
      await openEvidencePack(evidenceCase);
    } catch (err: any) {
      onFlash(err.message, false);
    }
  };

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
      reqSeqRef.current += 1;
    };
  }, []);

  useEffect(() => {
    if (q === debouncedQ) return;
    const t = setTimeout(() => {
      setDebouncedQ(q);
      setPage(1);
    }, 220);
    return () => clearTimeout(t);
  }, [q, debouncedQ]);

  const load = useCallback(async () => {
    const reqId = ++reqSeqRef.current;
    setLoading(true);
    try {
      const sp = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      if (debouncedQ.trim()) sp.set('q', debouncedQ.trim());
      if (status) sp.set('status', status);
      const res = await apiFetch<any>(`/api/v1/chargebacks?${sp.toString()}`);
      if (!mountedRef.current || reqId !== reqSeqRef.current) return;
      setItems(res.items || []);
      setTotalCount(res.totalCount || 0);
      setTotalPages(res.totalPages || 1);
    } catch (e: any) {
      if (!mountedRef.current || reqId !== reqSeqRef.current) return;
      onFlash(e.message, false);
    } finally {
      if (mountedRef.current && reqId === reqSeqRef.current) {
        setLoading(false);
      }
    }
  }, [page, pageSize, debouncedQ, status, onFlash]);

  useEffect(() => {
    load();
    return () => {
      reqSeqRef.current += 1;
    };
  }, [load, refreshTick]);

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
          <button type="button" className="btn ghost xs" onClick={() => openEvidencePack(r)}>Evidence Pack</button>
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

  useVinaPageExport(
    {
      title: 'Khiếu nại & Tranh chấp (Chargebacks)',
      onExportExcel: () => downloadBinary('/api/v1/chargebacks/export.xlsx', 'minipay-chargebacks.xlsx'),
      onExportPdf: () => downloadBinary('/api/v1/chargebacks/export.pdf', 'minipay-chargebacks.pdf'),
    },
    []
  );

  return (
    <>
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
    {evidenceCase && (
      <BackdropModal variant="drawer" onClose={() => setEvidenceCase(null)}>
        <div className="drawer">
          <div className="drawer-head">
            <div>
              <h2>Bộ Chứng từ Kháng cáo — <span className="txn-code">{evidenceCase.caseCode}</span></h2>
              <div className="muted">Mã tra soát: {evidenceCase.networkCaseRef} · Giá trị: {fmtMoney(evidenceCase.disputeAmount)}</div>
            </div>
            <button type="button" className="btn gray sm" onClick={() => setEvidenceCase(null)}>Đóng</button>
          </div>
          <div className="drawer-body">
            <form onSubmit={addEvidence} className="form-grid" style={{ marginBottom: 16 }}>
              <div className="field">
                <label>Loại chứng từ</label>
                <select className="select" value={evForm.documentType} onChange={(e) => setEvForm({ ...evForm, documentType: e.target.value })}>
                  <option value="InvoiceTT78">Hóa đơn điện tử TT78</option>
                  <option value="DeliveryPOD">Biên bản Giao nhận (POD)</option>
                  <option value="Contract">Hợp đồng / Phiếu đặt cọc</option>
                  <option value="IpDeviceLog">IP &amp; Device Fingerprint Log</option>
                  <option value="CustomerChat">Lịch sử Xác nhận Khách hàng</option>
                </select>
              </div>
              <div className="field">
                <label>Tên tệp đính kèm *</label>
                <input className="input" required placeholder="VD: VanDon_GHN_8891.pdf" value={evForm.fileName} onChange={(e) => setEvForm({ ...evForm, fileName: e.target.value })} />
              </div>
              <div className="field full">
                <label>Tóm tắt nội dung chứng minh</label>
                <input className="input" placeholder="Khách đã ký nhận hàng lúc..." value={evForm.summary} onChange={(e) => setEvForm({ ...evForm, summary: e.target.value })} />
              </div>
              <div className="field full">
                <button type="submit" className="btn sm">+ Đính kèm Chứng từ vào Evidence Pack</button>
              </div>
            </form>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr><th>Mã</th><th>Loại</th><th>Tệp đính kèm</th><th>Nội dung</th><th>Ngày nộp</th></tr>
                </thead>
                <tbody>
                  {evidences.map((ev) => (
                    <tr key={ev.id}>
                      <td><span className="txn-code">{ev.evidenceCode}</span></td>
                      <td><span className="badge info">{ev.documentType}</span></td>
                      <td className="mono">{ev.fileName}</td>
                      <td>{ev.summary}</td>
                      <td className="nowrap muted">{fmtDate(ev.uploadedAt)}</td>
                    </tr>
                  ))}
                  {evidences.length === 0 && (
                    <tr><td colSpan={5} className="muted" style={{ textAlign: 'center', padding: 16 }}>Chưa có chứng từ nào trong hồ sơ.</td></tr>
                  )}
                </tbody>
              </table>
            </div>
          </div>
          <div className="drawer-foot">
            <button
              type="button"
              className="btn ghost sm"
              onClick={() => downloadBinary(`/api/v1/chargebacks/${evidenceCase.id}/evidence-pack.pdf`, `evidence-pack-${evidenceCase.caseCode}.pdf`).catch((e) => onFlash(e.message, false))}
            >
              Tải Bộ Hồ sơ Evidence Pack (.pdf)
            </button>
            <button type="button" className="btn gray sm" onClick={() => setEvidenceCase(null)}>Đóng</button>
          </div>
        </div>
      </BackdropModal>
    )}
    </>
  );
};
