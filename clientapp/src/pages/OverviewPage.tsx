import React, { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { apiFetch, downloadBinary, fmtDate, fmtMoney, fmtProvider, statusBadgeInfo } from '../api/client';

interface OverviewPageProps {
  authenticated: boolean;
  sessionLoaded: boolean;
  onFlash: (t: string, ok?: boolean) => void;
  refreshTick: number;
}

export const OverviewPage: React.FC<OverviewPageProps> = ({ authenticated, sessionLoaded, onFlash, refreshTick }) => {
  const [settlement, setSettlement] = useState<any>(null);
  const [summary, setSummary] = useState<any>(null);
  const [payments, setPayments] = useState<any[]>([]);
  const [bi, setBi] = useState<any>(null);
  const [authRequired, setAuthRequired] = useState(false);

  useEffect(() => {
    if (!sessionLoaded) return;
    if (!authenticated) {
      setAuthRequired(true);
      return;
    }
    let active = true;
    (async () => {
      try {
        const [stl, sum, payRes, biRes] = await Promise.all([
          apiFetch<any>('/api/spa/settlement'),
          apiFetch<any>('/api/reconcile/summary'),
          apiFetch<any>('/api/v1/payments?page=1&pageSize=15'),
          apiFetch<any>('/api/v1/reports/bi'),
        ]);
        if (!active) return;
        setSettlement(stl);
        setSummary(sum);
        setPayments(payRes.items || []);
        setBi(biRes);
        setAuthRequired(false);
      } catch (e: any) {
        if (!active) return;
        if (e?.status === 401) setAuthRequired(true);
      }
    })();
    return () => {
      active = false;
    };
  }, [authenticated, sessionLoaded, refreshTick]);

  if (authRequired) {
    return (
      <div className="card">
        <h3 className="card-title">Yêu cầu xác thực phiên làm việc</h3>
        <p className="muted" style={{ marginTop: 8 }}>
          Vui lòng bấm nút <strong>Đăng nhập</strong> ở góc trên bên phải để xem dữ liệu giao dịch thanh toán, đối soát ngân hàng và báo cáo tài chính.
        </p>
      </div>
    );
  }

  const maxChannelGross = Math.max(1, ...(bi?.channelBreakdown || []).map((c: any) => c.grossVolume || 0));

  return (
    <>
      <div className="grid-4">
        <div className="kpi teal">
          <div className="kpi-lbl">Gross Volume (GMV)</div>
          <div className="kpi-val">{fmtMoney(bi?.grossVolume ?? settlement?.grossPaid)}</div>
          <div className="kpi-sub">{settlement?.paidCount ?? 0} giao dịch đã thu thành công</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Net Settled (Sau MDR &amp; Hoàn)</div>
          <div className="kpi-val">{fmtMoney(bi?.netSettledAfterFee ?? settlement?.netSettled)}</div>
          <div className="kpi-sub">Phí MDR + VAT: {fmtMoney(bi?.totalMdrAndVat ?? settlement?.totalFees)}</div>
        </div>
        <div className="kpi warn">
          <div className="kpi-lbl">Chờ thanh toán / Ủy quyền</div>
          <div className="kpi-val">{fmtMoney(settlement?.pendingAmount)}</div>
          <div className="kpi-sub">{settlement?.pendingCount ?? 0} giao dịch đang xử lý</div>
        </div>
        <div className="kpi info">
          <div className="kpi-lbl">Tỷ lệ khớp Sao kê NH</div>
          <div className="kpi-val">{summary?.matchRatePercent ?? 0}%</div>
          <div className="kpi-sub">
            {summary?.matchedCount ?? 0} / {summary?.totalRecords ?? 0} dòng ({summary?.totalBatches ?? 0} đợt)
          </div>
        </div>
      </div>

      <div className="grid-4">
        <div className="kpi teal">
          <div className="kpi-lbl">Tài khoản Đảm bảo (Escrow)</div>
          <div className="kpi-val">{fmtMoney(bi?.escrowBalance)}</div>
          <div className="kpi-sub">Tách bạch tiền giữ hộ TT 40/2024</div>
        </div>
        <div className="kpi ok">
          <div className="kpi-lbl">Số dư Khả dụng (Available)</div>
          <div className="kpi-val">{fmtMoney(bi?.availableBalance)}</div>
          <div className="kpi-sub">Sẵn sàng cắt phiên Quyết toán T+N</div>
        </div>
        <div className="kpi warn">
          <div className="kpi-lbl">Ký quỹ Dự phòng (Reserve)</div>
          <div className="kpi-val">{fmtMoney(bi?.reserveBalance)}</div>
          <div className="kpi-sub">Giữ 30 ngày phòng ngừa rủi ro</div>
        </div>
        <div className="kpi err">
          <div className="kpi-lbl">Phong tỏa Tranh chấp</div>
          <div className="kpi-val">{fmtMoney(bi?.disputeHoldBalance)}</div>
          <div className="kpi-sub">Tỷ lệ hoàn: {bi?.refundRatioPercent ?? 0}% · CB: {bi?.disputeRatioPercent ?? 0}%</div>
        </div>
      </div>

      <div className="grid-2">
        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Phân bổ Volume &amp; Phí theo Kênh Thanh toán</h3>
            <Link to="/bi-reports" className="btn ghost xs">Xem chi tiết BI →</Link>
          </div>
          <svg width="100%" height="200" viewBox="0 0 520 200" role="img" aria-label="Biểu đồ kênh thanh toán">
            {(bi?.channelBreakdown || []).slice(0, 5).map((ch: any, idx: number) => {
              const y = 16 + idx * 36;
              const barW = Math.max(8, Math.round((ch.grossVolume / maxChannelGross) * 280));
              return (
                <g key={ch.label}>
                  <text x="4" y={y + 16} fontSize="11.5" fontWeight="600" fill="#334155">
                    {ch.label}
                  </text>
                  <rect x="128" y={y + 3} width="280" height="18" rx="4" fill="#f1f5f9" />
                  <rect x="128" y={y + 3} width={barW} height="18" rx="4" fill="#0f766e" />
                  <text x="416" y={y + 16} fontSize="11" fontWeight="700" fill="#0f172a">
                    {fmtMoney(ch.grossVolume)} ({ch.successRate}%)
                  </text>
                </g>
              );
            })}
          </svg>
        </div>

        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Đợt Đối soát Ngân hàng Gần đây</h3>
            <Link to="/reconcile" className="btn ghost xs">Mở đối soát →</Link>
          </div>
          <div className="table-wrap">
            <table className="tbl">
              <thead>
                <tr>
                  <th>Mã đợt</th>
                  <th>NH</th>
                  <th className="num">Khớp / Tổng</th>
                  <th>Trạng thái</th>
                </tr>
              </thead>
              <tbody>
                {(summary?.recentBatches || []).map((b: any) => {
                  const st = statusBadgeInfo(b.status);
                  return (
                    <tr key={b.id}>
                      <td><span className="txn-code">{b.batchCode}</span></td>
                      <td>{b.BankCode ?? b.bankCode}</td>
                      <td className="num">{b.matchedCount} / {b.totalRecords}</td>
                      <td><span className={st.cls}>{st.label}</span></td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h3 className="card-title">Giao dịch Thanh toán Gần nhất</h3>
          <div className="row">
            <button
              type="button"
              className="btn ghost sm"
              onClick={() => downloadBinary('/api/v1/export/payments.xlsx', 'minipay-giao-dich.xlsx').catch((e) => onFlash(e.message, false))}
            >
              Xuất Excel (.xlsx)
            </button>
            <button
              type="button"
              className="btn ghost sm"
              onClick={() => downloadBinary('/api/v1/export/payments.pdf', 'minipay-giao-dich.pdf').catch((e) => onFlash(e.message, false))}
            >
              In / Tải PDF
            </button>
            <Link to="/payments" className="btn sm">Quản lý toàn bộ →</Link>
          </div>
        </div>
        <div className="table-wrap">
          <table className="tbl">
            <thead>
              <tr>
                <th>Mã GD</th>
                <th>Mã đơn</th>
                <th>Kênh</th>
                <th>NH</th>
                <th>Nội dung thanh toán</th>
                <th className="num">Số tiền</th>
                <th className="num">Phí MDR</th>
                <th>Trạng thái</th>
                <th>Thời gian</th>
              </tr>
            </thead>
            <tbody>
              {payments.slice(0, 10).map((p: any) => {
                const st = statusBadgeInfo(p.status);
                return (
                  <tr key={p.id}>
                    <td><span className="txn-code">{p.txnRef}</span></td>
                    <td><span className="mono nowrap">{p.orderId}</span></td>
                    <td>{fmtProvider(p.provider)}</td>
                    <td>{p.bankCode || '—'}</td>
                    <td style={{ maxWidth: 260, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }} title={p.orderInfo}>
                      {p.orderInfo}
                    </td>
                    <td className="num"><strong>{fmtMoney(p.amount)}</strong></td>
                    <td className="num muted">{fmtMoney((p.platformFeeAmount || 0) + (p.vatOnFeeAmount || 0))}</td>
                    <td><span className={st.cls}>{st.label}</span></td>
                    <td className="nowrap muted">{fmtDate(p.createdAt)}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </div>
    </>
  );
};
