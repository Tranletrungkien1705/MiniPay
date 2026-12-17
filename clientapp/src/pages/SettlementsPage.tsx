import React, { useEffect, useState } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, statusBadgeInfo } from '../api/client';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';
import { useVinaPageExport } from '../vinacore-ui';

export const SettlementsPage: React.FC<{ onFlash: (t: string, ok?: boolean) => void; refreshTick: number; onChanged: () => void }> = ({
  onFlash,
  refreshTick,
  onChanged,
}) => {
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const initialTab = searchParams.get('tab');
  const validTab = initialTab && ['batches', 'payouts', 'ledger', 'split', 'escrow'].includes(initialTab)
    ? (initialTab as 'batches' | 'payouts' | 'ledger' | 'split' | 'escrow')
    : 'batches';
  const [subTab, setSubTab] = useState<'batches' | 'payouts' | 'ledger' | 'split' | 'escrow'>(validTab);

  useEffect(() => {
    const t = searchParams.get('tab');
    if (t && ['batches', 'payouts', 'ledger', 'split', 'escrow'].includes(t)) {
      setSubTab(t as 'batches' | 'payouts' | 'ledger' | 'split' | 'escrow');
      setPage(1);
    }
  }, [searchParams]);
  const [batches, setBatches] = useState<any>({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 });
  const [payouts, setPayouts] = useState<any>({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 });
  const [ledger, setLedger] = useState<any>({ accounts: [], entries: { items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 } });
  const [splits, setSplits] = useState<any>({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 });
  const [splitRules, setSplitRules] = useState<any[]>([]);
  const [splitForm, setSplitForm] = useState({ ruleCode: 'SPL-DROPSHIP-85', grossAmount: 25000000, sourceRefCode: 'TXN-NEW-SPLIT', executeNow: true });
  const [escrowData, setEscrowData] = useState<any>({ summary: {}, reserves: { items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 } });
  const [bankClosingInput, setBankClosingInput] = useState(252640000);
  const [reconcileVerdict, setReconcileVerdict] = useState<any>(null);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [busy, setBusy] = useState(false);

  const load = async () => {
    try {
      if (subTab === 'batches') {
        setBatches(await apiFetch(`/api/v1/settlements?page=${page}&pageSize=${pageSize}`));
      } else if (subTab === 'payouts') {
        setPayouts(await apiFetch(`/api/v1/payouts?page=${page}&pageSize=${pageSize}`));
      } else if (subTab === 'ledger') {
        setLedger(await apiFetch(`/api/v1/ledger?page=${page}&pageSize=${pageSize}`));
      } else if (subTab === 'split') {
        const [spRes, rRes] = await Promise.all([
          apiFetch(`/api/v1/split-payouts?page=${page}&pageSize=${pageSize}`),
          apiFetch<any>('/api/v1/split-payouts/rules?page=1&pageSize=50'),
        ]);
        setSplits(spRes);
        setSplitRules(rRes.items || []);
      } else {
        const esc = await apiFetch<any>(`/api/v1/escrow/reserves?page=${page}&pageSize=${pageSize}`);
        setEscrowData(esc);
        if (esc?.summary?.escrowAsset) setBankClosingInput(esc.summary.escrowAsset);
      }
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  useEffect(() => {
    load();
  }, [subTab, page, pageSize, refreshTick]);

  const generateBatch = async () => {
    setBusy(true);
    try {
      const res = await apiFetch<any>('/api/v1/settlements/generate', { method: 'POST' });
      onFlash(res.msg, true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const batchAction = async (id: number, action: 'approve' | 'payout') => {
    setBusy(true);
    try {
      const res = await apiFetch<any>(`/api/v1/settlements/${id}/${action}`, { method: 'POST' });
      onFlash(res.msg, true);
      await load();
      onChanged();
    } catch (e: any) {
      onFlash(e.message, false);
    } finally {
      setBusy(false);
    }
  };

  const batchCols: ColumnDef<any>[] = [
    { key: 'settlementCode', label: 'Mã Kỳ Quyết toán', render: (r) => <span className="link-code">{r.settlementCode}</span> },
    { key: 'txCount', label: 'Số GD', align: 'right', render: (r) => r.txCount },
    { key: 'grossAmount', label: 'Gross Volume', align: 'right', render: (r) => fmtMoney(r.grossAmount) },
    { key: 'mdrFeeTotal', label: 'MDR + VAT', align: 'right', render: (r) => fmtMoney((r.mdrFeeTotal || 0) + (r.vatTotal || 0)) },
    { key: 'reserveHeld', label: 'Rolling Reserve', align: 'right', render: (r) => fmtMoney(r.reserveHeld) },
    { key: 'netPayoutAmount', label: 'Thực nhận (Net)', align: 'right', render: (r) => <strong style={{ color: '#0f766e' }}>{fmtMoney(r.netPayoutAmount)}</strong> },
    { key: 'status', label: 'Trạng thái', render: (r) => { const st = statusBadgeInfo(r.status); return <span className={st.cls}>{st.label}</span>; } },
    { key: 'createdAt', label: 'Ngày tạo', render: (r) => <span className="nowrap muted">{fmtDate(r.createdAt)}</span> },
    {
      key: 'actions',
      label: 'Phê duyệt & Chi hộ',
      render: (r) => (
        <div className="row" onClick={(e) => e.stopPropagation()} onDoubleClick={(e) => e.stopPropagation()}>
          <button type="button" className="btn ghost xs" onClick={() => navigate(`/settlements/${r.id}`)}>Chi tiết</button>
          {(r.status === 'PendingReview' || r.status === 'Open') && (
            <button type="button" className="btn ok xs" disabled={busy} onClick={() => batchAction(r.id, 'approve')}>Duyệt QT</button>
          )}
          {r.status === 'Approved' && (
            <button type="button" className="btn xs" disabled={busy} onClick={() => batchAction(r.id, 'payout')}>Giải ngân 24/7</button>
          )}
          {r.status === 'Settled' && <span className="muted">✓ {fmtDate(r.settledAt)}</span>}
        </div>
      ),
    },
  ];

  const payoutCols: ColumnDef<any>[] = [
    { key: 'payoutCode', label: 'Mã Lệnh Chi', render: (r) => <span className="txn-code">{r.payoutCode}</span> },
    { key: 'payoutType', label: 'Loại', render: (r) => r.payoutType },
    { key: 'channel', label: 'Kênh', render: (r) => <span className="badge primary">{r.channel}</span> },
    { key: 'destBankCode', label: 'NH Nhận', render: (r) => <strong>{r.destBankCode}</strong> },
    { key: 'destAccountNo', label: 'Số TK Nhận', render: (r) => <span className="mono">{r.destAccountNo}</span> },
    { key: 'amount', label: 'Số tiền Chi', align: 'right', render: (r) => <strong>{fmtMoney(r.amount)}</strong> },
    { key: 'requiresTwoFactor', label: '2FA QĐ2345', render: (r) => r.requiresTwoFactor ? <span className="badge warn">Bắt buộc 2FA</span> : <span className="muted">Không</span> },
    { key: 'bankTraceNo', label: 'Trace NH', render: (r) => <span className="mono">{r.bankTraceNo || '—'}</span> },
    { key: 'status', label: 'Trạng thái', render: (r) => { const st = statusBadgeInfo(r.status); return <span className={st.cls}>{st.label}</span>; } },
  ];

  const ledgerCols: ColumnDef<any>[] = [
    { key: 'journalBatchId', label: 'Mã Lô Bút toán', render: (r) => <span className="txn-code">{r.journalBatchId}</span> },
    { key: 'direction', label: 'Ghi Nợ / Có', render: (r) => <span className={`badge ${r.direction === 'Credit' ? 'ok' : 'warn'}`}>{r.direction}</span> },
    { key: 'amount', label: 'Số tiền', align: 'right', render: (r) => <strong>{fmtMoney(r.amount)}</strong> },
    { key: 'balanceAfter', label: 'Số dư sau GD', align: 'right', render: (r) => fmtMoney(r.balanceAfter) },
    { key: 'refId', label: 'Chứng từ', render: (r) => <span className="txn-code">{r.refId}</span> },
    { key: 'description', label: 'Diễn giải Sổ cái', render: (r) => r.description },
    { key: 'createdAt', label: 'Thời gian', render: (r) => <span className="nowrap muted">{fmtDate(r.createdAt)}</span> },
  ];

  const splitCols: ColumnDef<any>[] = [
    { key: 'splitBatchCode', label: 'Mã Lô Chia', render: (r) => <span className="txn-code">{r.splitBatchCode}</span> },
    { key: 'ruleCode', label: 'Quy tắc', render: (r) => <span className="badge primary">{r.ruleCode}</span> },
    { key: 'sourceRefCode', label: 'Chứng từ nguồn', render: (r) => <span className="mono">{r.sourceRefCode}</span> },
    { key: 'grossAmount', label: 'Gross', align: 'right', render: (r) => fmtMoney(r.grossAmount) },
    { key: 'primaryMerchantAmount', label: 'Merchant chính', align: 'right', render: (r) => <strong style={{ color: '#0f766e' }}>{fmtMoney(r.primaryMerchantAmount)}</strong> },
    { key: 'partnerShareAmount', label: 'Đối tác phụ', align: 'right', render: (r) => <strong>{fmtMoney(r.partnerShareAmount)}</strong> },
    { key: 'platformFeeAmount', label: 'Phí sàn', align: 'right', render: (r) => fmtMoney(r.platformFeeAmount) },
    { key: 'partnerName', label: 'Đối tác thụ hưởng', render: (r) => r.partnerName },
    { key: 'status', label: 'Trạng thái', render: (r) => <span className={`badge ${r.status === 'Disbursed' ? 'ok' : 'warn'}`}>{r.status}</span> },
  ];

  const reserveCols: ColumnDef<any>[] = [
    { key: 'holdCode', label: 'Mã Ký quỹ', render: (r) => <span className="txn-code">{r.holdCode}</span> },
    { key: 'settlementBatchCode', label: 'Kỳ Quyết toán', render: (r) => <span className="mono">{r.settlementBatchCode}</span> },
    { key: 'holdAmount', label: 'Số tiền giữ', align: 'right', render: (r) => <strong>{fmtMoney(r.holdAmount)}</strong> },
    { key: 'reservePercent', label: '% Reserve', align: 'right', render: (r) => `${r.reservePercent}% (${r.holdDays}d)` },
    { key: 'releaseDueAt', label: 'Ngày đáo hạn', render: (r) => <span className="nowrap">{fmtDate(r.releaseDueAt)}</span> },
    { key: 'status', label: 'Trạng thái', render: (r) => <span className={`badge ${r.status === 'Released' ? 'ok' : r.status === 'Matured' ? 'err' : 'warn'}`}>{r.status}</span> },
    {
      key: 'actions',
      label: 'Giải tỏa',
      render: (r) =>
        r.status !== 'Released' ? (
          <button
            type="button"
            className="btn ok xs"
            disabled={busy}
            onClick={async () => {
              setBusy(true);
              try {
                const res = await apiFetch<any>(`/api/v1/escrow/reserves/${r.id}/release`, { method: 'POST' });
                onFlash(res.msg, true);
                await load();
                onChanged();
              } catch (e: any) { onFlash(e.message, false); } finally { setBusy(false); }
            }}
          >
            Giải tỏa về Available
          </button>
        ) : (
          <span className="muted">✓ {fmtDate(r.releasedAt)}</span>
        ),
    },
  ];

  const runSplitPayout = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    try {
      const res = await apiFetch<any>('/api/v1/split-payouts/calculate-and-disburse', {
        method: 'POST',
        body: JSON.stringify({
          ruleCode: splitForm.ruleCode,
          grossAmount: Number(splitForm.grossAmount),
          sourceRefType: 'PaymentIntent',
          sourceRefCode: splitForm.sourceRefCode,
          executeNow: splitForm.executeNow,
        }),
      });
      onFlash(res.msg, true);
      await load();
      onChanged();
    } catch (err: any) {
      onFlash(err.message, false);
    } finally {
      setBusy(false);
    }
  };

  const exportMap: Record<'batches' | 'payouts' | 'ledger' | 'split' | 'escrow', { title: string; xlsx: string; pdf: string; slug: string }> = {
    batches: { title: 'Kỳ Quyết toán T+N', xlsx: '/api/v1/settlements/export.xlsx', pdf: '/api/v1/settlements/export.pdf', slug: 'minipay-quyet-toan' },
    payouts: { title: 'Lệnh Chi hộ NAPAS 24/7 & CITAD', xlsx: '/api/v1/payouts/export.xlsx', pdf: '/api/v1/payouts/export.pdf', slug: 'minipay-chi-ho' },
    ledger: { title: 'Sổ cái Kép Escrow (Double-Entry)', xlsx: '/api/v1/ledger/export.xlsx', pdf: '/api/v1/ledger/export.pdf', slug: 'minipay-so-cai' },
    split: { title: 'Chia tiền Marketplace (Split Payouts)', xlsx: '/api/v1/split-payouts/export.xlsx', pdf: '/api/v1/split-payouts/export.pdf', slug: 'minipay-split-payouts' },
    escrow: { title: 'Ký quỹ Rolling Reserve & Escrow', xlsx: '/api/v1/escrow/reserves/export.xlsx', pdf: '/api/v1/escrow/reserves/export.pdf', slug: 'minipay-rolling-reserve' },
  };
  const activeExp = exportMap[subTab];

  useVinaPageExport(
    {
      title: activeExp.title,
      onExportExcel: () => downloadBinary(activeExp.xlsx, `${activeExp.slug}.xlsx`),
      onExportPdf: () => downloadBinary(activeExp.pdf, `${activeExp.slug}.pdf`),
    },
    [subTab]
  );

  return (
    <>
      <div className="card" style={{ padding: '10px 16px' }}>
        <div className="row">
          <button type="button" className={`btn sm ${subTab === 'batches' ? '' : 'gray'}`} onClick={() => { setSubTab('batches'); setPage(1); }}>
            Kỳ Quyết toán T+N
          </button>
          <button type="button" className={`btn sm ${subTab === 'payouts' ? '' : 'gray'}`} onClick={() => { setSubTab('payouts'); setPage(1); }}>
            Lệnh Chi hộ NAPAS 24/7
          </button>
          <button type="button" className={`btn sm ${subTab === 'split' ? '' : 'gray'}`} onClick={() => { setSubTab('split'); setPage(1); }}>
            Chia tiền Marketplace (Split)
          </button>
          <button type="button" className={`btn sm ${subTab === 'escrow' ? '' : 'gray'}`} onClick={() => { setSubTab('escrow'); setPage(1); }}>
            Ký quỹ Reserve &amp; Escrow
          </button>
          <button type="button" className={`btn sm ${subTab === 'ledger' ? '' : 'gray'}`} onClick={() => { setSubTab('ledger'); setPage(1); }}>
            Sổ cái Kép (Ledger)
          </button>
          <div className="spacer" />
          <button type="button" className="btn ok sm" disabled={busy} onClick={generateBatch}>
            + Cut-off Tạo Kỳ Quyết toán Mới
          </button>
        </div>
      </div>

      {subTab === 'batches' && (
        <DataTablePaged
          title="Danh sách Kỳ Quyết toán T+N (Settlement Batches)"
          columns={batchCols}
          items={batches.items || []}
          totalCount={batches.totalCount || 0}
          page={page}
          pageSize={pageSize}
          totalPages={batches.totalPages || 1}
          onPageChange={setPage}
          onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
          onRowClick={(r) => navigate(`/settlements/${r.id}`)}
          onRowDoubleClick={(r) => navigate(`/settlements/${r.id}`)}
          noRowDetail={true}
          rowKey={(r) => r.id}
        />
      )}

      {subTab === 'payouts' && (
        <DataTablePaged
          title="Lệnh Chi hộ Giải ngân (NAPAS 24/7 & CITAD)"
          columns={payoutCols}
          items={payouts.items || []}
          totalCount={payouts.totalCount || 0}
          page={page}
          pageSize={pageSize}
          totalPages={payouts.totalPages || 1}
          onPageChange={setPage}
          onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
          rowKey={(r) => r.id}
        />
      )}

      {subTab === 'ledger' && (
        <>
          <div className="grid-4">
            {(ledger.accounts || []).map((a: any) => (
              <div key={a.id} className="kpi teal">
                <div className="kpi-lbl">{a.bucket}</div>
                <div className="kpi-val">{fmtMoney(a.balance)}</div>
                <div className="kpi-sub mono">{a.accountNo}</div>
              </div>
            ))}
          </div>
          <DataTablePaged
            title="Nhật ký Bút toán Sổ cái Kép (Double-Entry Journal)"
            columns={ledgerCols}
            items={ledger.entries?.items || []}
            totalCount={ledger.entries?.totalCount || 0}
            page={page}
            pageSize={pageSize}
            totalPages={ledger.entries?.totalPages || 1}
            onPageChange={setPage}
            onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
            rowKey={(r) => r.id}
          />
        </>
      )}

      {subTab === 'split' && (
        <>
          <div className="card">
            <div className="card-header">
              <h3 className="card-title">Tính &amp; Giải ngân Chia tiền Đa bên Marketplace (Split Disbursement)</h3>
            </div>
            <form onSubmit={runSplitPayout} className="form-grid">
              <div className="field">
                <label>Quy tắc chia tiền (Platform / Merchant / Đối tác)</label>
                <select className="select" value={splitForm.ruleCode} onChange={(e) => setSplitForm({ ...splitForm, ruleCode: e.target.value })}>
                  {splitRules.length === 0 && <option value="">-- Chưa có quy tắc chia tiền --</option>}
                  {splitRules.map((r) => (
                    <option key={r.ruleCode} value={r.ruleCode}>{r.ruleCode} — {r.ruleName}</option>
                  ))}
                </select>
              </div>
              <div className="field">
                <label>Tổng tiền cần chia (Gross VND)</label>
                <input type="number" className="input" min={10000} required value={splitForm.grossAmount} onChange={(e) => setSplitForm({ ...splitForm, grossAmount: Number(e.target.value) })} />
              </div>
              <div className="field">
                <label>Mã chứng từ nguồn (TxnRef / Settlement)</label>
                <input className="input" required value={splitForm.sourceRefCode} onChange={(e) => setSplitForm({ ...splitForm, sourceRefCode: e.target.value })} />
              </div>
              <div className="field" style={{ justifyContent: 'flex-end' }}>
                <button type="submit" className="btn sm" disabled={busy}>Tính &amp; Giải ngân Split NAPAS 24/7</button>
              </div>
            </form>
          </div>
          <DataTablePaged
            title="Lịch sử Chia tiền & Giải ngân Marketplace (Split Payouts)"
            columns={splitCols}
            items={splits.items || []}
            totalCount={splits.totalCount || 0}
            page={page}
            pageSize={pageSize}
            totalPages={splits.totalPages || 1}
            onPageChange={setPage}
            onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
            rowKey={(r) => r.id}
          />
        </>
      )}

      {subTab === 'escrow' && (
        <>
          <div className="grid-4">
            <div className="kpi teal">
              <div className="kpi-lbl">Tài sản Đảm bảo (Escrow)</div>
              <div className="kpi-val">{fmtMoney(escrowData.summary?.escrowAsset)}</div>
              <div className="kpi-sub">TT 40/2024/TT-NHNN</div>
            </div>
            <div className="kpi ok">
              <div className="kpi-lbl">Khả dụng (Available)</div>
              <div className="kpi-val">{fmtMoney(escrowData.summary?.availableBalance)}</div>
              <div className="kpi-sub">Sẵn sàng giải ngân</div>
            </div>
            <div className="kpi warn">
              <div className="kpi-lbl">Ký quỹ đang giữ (Held)</div>
              <div className="kpi-val">{fmtMoney(escrowData.summary?.heldTotal)}</div>
              <div className="kpi-sub">Sổ cái Reserve: {fmtMoney(escrowData.summary?.rollingReserveBalance)}</div>
            </div>
            <div className="kpi err">
              <div className="kpi-lbl">Đáo hạn Chờ giải tỏa</div>
              <div className="kpi-val">{fmtMoney(escrowData.summary?.maturedTotal)}</div>
              <div className="kpi-sub">{escrowData.summary?.maturedCount || 0} khoản đến hạn</div>
            </div>
          </div>
          <div className="card">
            <div className="row" style={{ justifyContent: 'space-between' }}>
              <div className="row">
                <label style={{ fontWeight: 600 }}>Số dư cuối ngày Sao kê NH Escrow (VND):</label>
                <input type="number" className="input" style={{ width: 200 }} value={bankClosingInput} onChange={(e) => setBankClosingInput(Number(e.target.value))} />
                <button
                  type="button"
                  className="btn ghost sm"
                  onClick={async () => {
                    try {
                      const res = await apiFetch<any>('/api/v1/escrow/reconcile-statement', {
                        method: 'POST',
                        body: JSON.stringify({ actualBankClosingBalance: Number(bankClosingInput) }),
                      });
                      setReconcileVerdict(res);
                      onFlash(res.verdict, res.compliant);
                    } catch (e: any) { onFlash(e.message, false); }
                  }}
                >
                  Kiểm chứng Cân đối Escrow
                </button>
              </div>
              <button
                type="button"
                className="btn ok sm"
                disabled={busy}
                onClick={async () => {
                  setBusy(true);
                  try {
                    const res = await apiFetch<any>('/api/v1/escrow/reserves/release-matured', { method: 'POST' });
                    onFlash(res.msg, true);
                    await load();
                    onChanged();
                  } catch (e: any) { onFlash(e.message, false); } finally { setBusy(false); }
                }}
              >
                Giải tỏa Tất cả Khoản Đáo hạn
              </button>
            </div>
            {reconcileVerdict && (
              <div className={`flash ${reconcileVerdict.compliant ? 'ok' : 'err'}`} style={{ marginTop: 10, marginBottom: 0 }}>
                <span>{reconcileVerdict.verdict} (Chênh lệch: {fmtMoney(reconcileVerdict.variance)})</span>
              </div>
            )}
          </div>
          <DataTablePaged
            title="Sổ theo dõi Khoản ký quỹ Rolling Reserve (Escrow Ledger)"
            columns={reserveCols}
            items={escrowData.reserves?.items || []}
            totalCount={escrowData.reserves?.totalCount || 0}
            page={page}
            pageSize={pageSize}
            totalPages={escrowData.reserves?.totalPages || 1}
            onPageChange={setPage}
            onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
            rowKey={(r) => r.id}
          />
        </>
      )}
    </>
  );
};
