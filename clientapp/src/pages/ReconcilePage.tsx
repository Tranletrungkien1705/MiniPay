import React, { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, statusBadgeInfo } from '../api/client';
import { BackdropModal } from '../components/BackdropModal';
import { useVinaPageExport } from '../vinacore-ui';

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
  const navigate = useNavigate();
  const [batches, setBatches] = useState<any[]>([]);
  const [bankFilter, setBankFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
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

  const openBatch = (id: number) => {
    navigate(`/reconcile/${id}`);
  };

  const submitStatement = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    try {
      let createdId: number | undefined;
      if (file) {
        const fd = new FormData();
        fd.append('file', file);
        fd.append('bankCode', bankCode);
        fd.append('accountNo', accountNo);
        fd.append('note', note || `Nạp sao kê ${file.name}`);
        const res = await apiFetch<any>('/api/v1/reconcile/upload-statement', { method: 'POST', body: fd });
        createdId = res?.id;
      } else {
        const items = JSON.parse(jsonItems);
        const res = await apiFetch<any>('/api/reconcile/batches', {
          method: 'POST',
          body: JSON.stringify({ bankCode, accountNo, note, items }),
        });
        createdId = res?.id;
      }
      onFlash('Đã nạp sao kê & chạy đối soát tự động thành công.', true);
      setUploadOpen(false);
      setFile(null);
      await load();
      onChanged();
      if (createdId) navigate(`/reconcile/${createdId}`);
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

  useVinaPageExport(
    {
      title: 'Đối soát Sao kê Ngân hàng',
      onExportExcel: () => downloadBinary('/api/v1/reconcile/batches/export.xlsx', 'minipay-doi-soat.xlsx'),
      onExportPdf: () => downloadBinary('/api/v1/reconcile/batches/export.pdf', 'minipay-doi-soat.pdf'),
    },
    []
  );

  return (
    <>
      <div className="card" data-no-row-detail="true">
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
            <button type="button" className="btn sm" onClick={() => setUploadOpen(true)}>
              + Nạp Sao kê (.xlsx / .csv / JSON)
            </button>
          </div>
        </div>

        <div className="table-wrap" data-no-row-detail="true">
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
                  <tr
                    key={b.id}
                    onClick={() => openBatch(b.id)}
                    onDoubleClick={() => openBatch(b.id)}
                    style={{ cursor: 'pointer' }}
                  >
                    <td><span className="link-code">{b.batchCode}</span></td>
                    <td><strong>{b.bankCode}</strong></td>
                    <td className="mono">{b.accountNo || '—'}</td>
                    <td><span className="badge">{b.sourceType || 'JSON'}</span></td>
                    <td className="nowrap">{fmtDate(b.statementDate).slice(0, 10)}</td>
                    <td className="num">{b.totalRecords} / {b.matchedCount} / {b.mismatchedCount + b.unmatchedCount}</td>
                    <td className="num"><strong>{fmtMoney(b.totalAmount)}</strong></td>
                    <td className="num" style={{ color: '#059669', fontWeight: 700 }}>{fmtMoney(b.matchedAmount)}</td>
                    <td><span className={st.cls}>{st.label}</span></td>
                    <td onClick={(e) => e.stopPropagation()} onDoubleClick={(e) => e.stopPropagation()}>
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

      {uploadOpen && (
        <BackdropModal onClose={() => setUploadOpen(false)}>
          <div className="modal">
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
        </BackdropModal>
      )}
    </>
  );
};
