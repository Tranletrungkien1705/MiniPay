import React, { useEffect, useState } from 'react';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, statusBadgeInfo } from '../api/client';

interface ReconcilePageProps {
  onFlash: (t: string, ok?: boolean) => void;
  refreshTick: number;
  onChanged: () => void;
  openUploadSignal: number;
}

export const ReconcilePage: React.FC<ReconcilePageProps> = ({
  onFlash,
  refreshTick,
  onChanged,
  openUploadSignal,
}) => {
  const [batches, setBatches] = useState<any[]>([]);
  const [bankFilter, setBankFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [selectedBatch, setSelectedBatch] = useState<any>(null);
  const [uploadOpen, setUploadOpen] = useState(false);
  const [bankCode, setBankCode] = useState('VCB');
  const [accountNo, setAccountNo] = useState('0011004123456');
  const [note, setNote] = useState('');
  const [file, setFile] = useState<File | null>(null);
  const [jsonItems, setJsonItems] = useState(
    '[\n  {"bankTxnNo": "VCB-99001", "txnRef": "TXN-REC-202502", "amount": 3200000, "remark": "CT DEN TXN-REC-202502"}\n]'
  );
  const [busy, setBusy] = useState(false);

  const load = async () => {
    try {
      const sp = new URLSearchParams();
      if (bankFilter) sp.set('bankCode', bankFilter);
      if (statusFilter) sp.set('status', statusFilter);
      const list = await apiFetch<any[]>(`/api/reconcile/batches?${sp.toString()}`);
      setBatches(list || []);
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  useEffect(() => {
    load();
  }, [bankFilter, statusFilter, refreshTick]);

  useEffect(() => {
    if (openUploadSignal > 0) setUploadOpen(true);
  }, [openUploadSignal]);

  const openBatch = async (id: number) => {
    try {
      const res = await apiFetch<any>(`/api/reconcile/batches/${id}`);
      setSelectedBatch(res);
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const reRun = async (id: number) => {
    setBusy(true);
    try {
      await apiFetch(`/api/reconcile/batches/${id}/re-run`, { method: 'POST' });
      onFlash('Đã chạy lại đối soát sao kê.', true);
      await load();
      await openBatch(id);
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const resolveDetail = async (batchId: number, detailId: number) => {
    const action = window.prompt('Chọn hành động xử lý (LinkPayment / ManualReceipt / FeeAdjustment / SuspenseHold):', 'FeeAdjustment');
    if (action === null) return;
    const reason = window.prompt('Diễn giải kế toán:', 'Đã đối chiếu chứng từ ngân hàng');
    if (reason === null) return;
    try {
      const res = await apiFetch<any>(`/api/v1/reconcile/batches/${batchId}/details/${detailId}/resolve`, {
        method: 'POST',
        body: JSON.stringify({ resolutionAction: action, note: reason }),
      });
      onFlash(res.msg, true);
      await openBatch(batchId);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const submitStatement = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    try {
      if (file) {
        const fd = new FormData();
        fd.append('file', file);
        fd.append('bankCode', bankCode);
        fd.append('accountNo', accountNo);
        fd.append('note', note || `Nạp sao kê ${file.name}`);
        await apiFetch('/api/v1/reconcile/upload-statement', { method: 'POST', body: fd });
      } else {
        const items = JSON.parse(jsonItems);
        await apiFetch('/api/reconcile/batches', {
          method: 'POST',
          body: JSON.stringify({ bankCode, accountNo, note, items }),
        });
      }
      onFlash('Đã nạp sao kê & chạy đối soát tự động thành công.', true);
      setUploadOpen(false);
      setFile(null);
      await load();
      onChanged();
    } catch (err: any) {
      onFlash(err.message, false);
    } finally {
      setBusy(false);
    }
  };

  const totalCount = batches.length;
  const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));
  const safePage = Math.min(page, totalPages);
  const pagedBatches = batches.slice((safePage - 1) * pageSize, safePage * pageSize);

  return (
    <>
      <div className="card">
        <div className="card-header">
          <div className="row">
            <h3 className="card-title">Lịch sử Đợt Đối soát Sao kê Ngân hàng</h3>
            <select className="select" value={bankFilter} onChange={(e) => setBankFilter(e.target.value)}>
              <option value="">Tất cả ngân hàng</option>
              <option value="VCB">VCB</option>
              <option value="TCB">TCB</option>
              <option value="MB">MB</option>
              <option value="BIDV">BIDV</option>
            </select>
            <select className="select" value={statusFilter} onChange={(e) => setStatusFilter(e.target.value)}>
              <option value="">Tất cả trạng thái</option>
              <option value="Completed">Khớp hoàn toàn</option>
              <option value="Discrepant">Có sai lệch</option>
              <option value="Pending">Chờ xử lý</option>
            </select>
          </div>
          <div className="row">
            <button
              type="button"
              className="btn ghost sm"
              onClick={() => downloadBinary('/api/v1/reconcile/batches/export.xlsx', 'minipay-doi-soat.xlsx').catch((e) => onFlash(e.message, false))}
            >
              Xuất Excel (.xlsx)
            </button>
            <button
              type="button"
              className="btn ghost sm"
              onClick={() => downloadBinary('/api/v1/reconcile/batches/export.pdf', 'minipay-doi-soat.pdf').catch((e) => onFlash(e.message, false))}
            >
              In / Tải PDF
            </button>
            <button type="button" className="btn sm" onClick={() => setUploadOpen(true)}>
              + Nạp Sao kê (.xlsx / .csv / JSON)
            </button>
          </div>
        </div>

        <div className="table-wrap">
          <table className="tbl">
            <thead>
              <tr>
                <th>Mã đợt đối soát</th>
                <th>NH</th>
                <th>Số TK</th>
                <th>Nguồn</th>
                <th>Ngày sao kê</th>
                <th className="num">Tổng / Khớp / Lệch</th>
                <th className="num">Tổng sao kê</th>
                <th className="num">Đã khớp</th>
                <th>Trạng thái</th>
                <th>Thao tác</th>
              </tr>
            </thead>
            <tbody>
              {pagedBatches.map((b) => {
                const st = statusBadgeInfo(b.status);
                return (
                  <tr key={b.id} onClick={() => openBatch(b.id)} style={{ cursor: 'pointer' }}>
                    <td><span className="txn-code">{b.batchCode}</span></td>
                    <td><strong>{b.bankCode}</strong></td>
                    <td className="mono">{b.accountNo || '—'}</td>
                    <td><span className="badge">{b.sourceType || 'JSON'}</span></td>
                    <td className="nowrap">{fmtDate(b.statementDate).slice(0, 10)}</td>
                    <td className="num">{b.totalRecords} / {b.matchedCount} / {b.mismatchedCount + b.unmatchedCount}</td>
                    <td className="num"><strong>{fmtMoney(b.totalAmount)}</strong></td>
                    <td className="num" style={{ color: '#059669', fontWeight: 700 }}>{fmtMoney(b.matchedAmount)}</td>
                    <td><span className={st.cls}>{st.label}</span></td>
                    <td onClick={(e) => e.stopPropagation()}>
                      <button type="button" className="btn ghost xs" onClick={() => openBatch(b.id)}>Chi tiết</button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
        <div className="pagination-bar">
          <div>
            Trang <strong>{safePage}</strong> / <strong>{totalPages}</strong> · Tổng <strong>{totalCount}</strong> bản ghi
          </div>
          <div className="row">
            <label style={{ fontSize: 12 }}>Hiển thị:</label>
            <select
              className="select"
              value={pageSize}
              onChange={(e) => { setPageSize(Number(e.target.value)); setPage(1); }}
            >
              <option value={15}>15 dòng/trang</option>
              <option value={25}>25 dòng/trang</option>
              <option value={50}>50 dòng/trang</option>
            </select>
            <button type="button" className="btn gray sm" disabled={safePage <= 1} onClick={() => setPage((p) => p - 1)}>← Trước</button>
            <button type="button" className="btn gray sm" disabled={safePage >= totalPages} onClick={() => setPage((p) => p + 1)}>Sau →</button>
          </div>
        </div>
      </div>

      {selectedBatch && (
        <div className="drawer-bg" onClick={() => setSelectedBatch(null)}>
          <div className="drawer" style={{ width: 'min(780px, 96vw)' }} onClick={(e) => e.stopPropagation()}>
            <div className="drawer-head">
              <div>
                <h2>Đợt đối soát <span className="txn-code">{selectedBatch.batchCode}</span></h2>
                <div className="muted">
                  NH {selectedBatch.bankCode} · TK {selectedBatch.accountNo || '—'} · Khớp {selectedBatch.matchedCount}/{selectedBatch.totalRecords}
                </div>
              </div>
              <button type="button" className="btn gray sm" onClick={() => setSelectedBatch(null)}>Đóng</button>
            </div>
            <div className="drawer-body">
              <div className="table-wrap">
                <table className="tbl">
                  <thead>
                    <tr>
                      <th>Mã GD NH</th>
                      <th>Mã GD Hệ thống</th>
                      <th className="num">Sao kê</th>
                      <th className="num">Hệ thống</th>
                      <th>Kết quả</th>
                      <th>Diễn giải</th>
                      <th>Xử lý</th>
                    </tr>
                  </thead>
                  <tbody>
                    {(selectedBatch.details || []).map((d: any) => {
                      const st = statusBadgeInfo(d.matchStatus);
                      return (
                        <tr key={d.id}>
                          <td><span className="txn-code">{d.bankTxnNo}</span></td>
                          <td><span className="txn-code">{d.txnRef || '—'}</span></td>
                          <td className="num"><strong>{fmtMoney(d.amount)}</strong></td>
                          <td className="num">{d.systemAmount ? fmtMoney(d.systemAmount) : '—'}</td>
                          <td><span className={st.cls}>{st.label}</span></td>
                          <td style={{ maxWidth: 220, fontSize: 12 }}>{d.discrepancyReason}</td>
                          <td>
                            {d.matchStatus !== 'Matched' && (
                              <button type="button" className="btn ok xs" onClick={() => resolveDetail(selectedBatch.id, d.id)}>
                                Xử lý lệch
                              </button>
                            )}
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
            </div>
            <div className="drawer-foot">
              <button type="button" className="btn ghost sm" disabled={busy} onClick={() => reRun(selectedBatch.id)}>
                Chạy lại đối soát (Re-run)
              </button>
              <button type="button" className="btn sm" onClick={() => setSelectedBatch(null)}>Đóng</button>
            </div>
          </div>
        </div>
      )}

      {uploadOpen && (
        <div className="modal-bg" onClick={() => setUploadOpen(false)}>
          <div className="modal" onClick={(e) => e.stopPropagation()}>
            <div className="modal-head">
              <h3>Nạp Sao kê Ngân hàng (.xlsx / .csv / JSON)</h3>
              <button type="button" className="btn gray xs" onClick={() => setUploadOpen(false)}>Đóng</button>
            </div>
            <form onSubmit={submitStatement}>
              <div className="modal-body">
                <div className="form-grid">
                  <div className="field">
                    <label>Ngân hàng</label>
                    <select className="select" value={bankCode} onChange={(e) => setBankCode(e.target.value)}>
                      <option value="VCB">VCB — Vietcombank</option>
                      <option value="TCB">TCB — Techcombank</option>
                      <option value="MB">MB — MB Bank</option>
                      <option value="BIDV">BIDV</option>
                    </select>
                  </div>
                  <div className="field">
                    <label>Số tài khoản nhận</label>
                    <input type="text" className="input" value={accountNo} onChange={(e) => setAccountNo(e.target.value)} />
                  </div>
                  <div className="field full">
                    <label>Tải file sao kê (.xlsx hoặc .csv — cột: BankTxnNo, TxnRef, Amount, Remark, SenderAccount)</label>
                    <input type="file" accept=".xlsx,.csv" className="input" onChange={(e) => setFile(e.target.files?.[0] || null)} />
                  </div>
                  {!file && (
                    <div className="field full">
                      <label>Hoặc dán nhanh dữ liệu JSON sao kê</label>
                      <textarea rows={5} className="textarea mono" value={jsonItems} onChange={(e) => setJsonItems(e.target.value)} />
                    </div>
                  )}
                  <div className="field full">
                    <label>Ghi chú đợt đối soát</label>
                    <input type="text" className="input" value={note} onChange={(e) => setNote(e.target.value)} placeholder="Sao kê cuối ngày..." />
                  </div>
                </div>
              </div>
              <div className="modal-foot">
                <button type="button" className="btn gray sm" onClick={() => setUploadOpen(false)}>Hủy</button>
                <button type="submit" className="btn sm" disabled={busy}>
                  {busy ? 'Đang đối soát...' : 'Chạy Đối soát Tự động'}
                </button>
              </div>
            </form>
          </div>
        </div>
      )}
    </>
  );
};
