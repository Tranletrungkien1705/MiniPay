import React, { useEffect, useState } from 'react';
import { apiFetch, downloadBinary, fmtMoney } from '../api/client';

export const BiReportsPage: React.FC<{ onFlash: (t: string, ok?: boolean) => void; refreshTick: number }> = ({
  onFlash,
  refreshTick,
}) => {
  const [bi, setBi] = useState<any>(null);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    setLoading(true);
    apiFetch<any>('/api/v1/reports/bi')
      .then(setBi)
      .catch((e) => onFlash(e.message, false))
      .finally(() => setLoading(false));
  }, [refreshTick]);

  if (loading && !bi) {
    return <div className="card">Đang tổng hợp dữ liệu phân tích BI &amp; Dòng tiền...</div>;
  }
  if (!bi) {
    return <div className="card">Vui lòng đăng nhập để xem báo cáo BI &amp; Dòng tiền.</div>;
  }

  const daily = bi.dailySeries || [];
  const maxDayGross = Math.max(1, ...daily.map((d: any) => d.gross || 0));
  const channels = bi.channelBreakdown || [];
  const maxChGross = Math.max(1, ...channels.map((c: any) => c.grossVolume || 0));

  return (
    <>
      <div className="card">
        <div className="card-header">
          <div>
            <h3 className="card-title">Báo cáo Quản trị Dòng tiền, Phí MDR &amp; Sức khỏe Kênh (BI)</h3>
            <div className="muted">
              Đối chiếu Gross Volume vs Net Settled sau phí MDR/VAT · Tỷ lệ hoàn &amp; Chargeback · Tuổi nợ quyết toán &amp; đối soát
            </div>
          </div>
          <div className="row">
            <button
              type="button"
              className="btn ghost sm"
              onClick={() => downloadBinary('/api/v1/reports/bi/export.xlsx', 'minipay-bi-cashflow.xlsx').catch((e) => onFlash(e.message, false))}
            >
              Xuất Excel (.xlsx)
            </button>
            <button
              type="button"
              className="btn ghost sm"
              onClick={() => downloadBinary('/api/v1/reports/bi/export.pdf', 'minipay-bi-cashflow.pdf').catch((e) => onFlash(e.message, false))}
            >
              In / Tải PDF
            </button>
          </div>
        </div>

        <div className="grid-4" style={{ marginBottom: 0 }}>
          <div className="kpi teal">
            <div className="kpi-lbl">Gross Volume (GMV)</div>
            <div className="kpi-val">{fmtMoney(bi.grossVolume)}</div>
            <div className="kpi-sub">{bi.paidTxCount} / {bi.totalTxCount} GD thành công ({bi.successRatePercent}%)</div>
          </div>
          <div className="kpi ok">
            <div className="kpi-lbl">Net Settled (Sau MDR &amp; Hoàn)</div>
            <div className="kpi-val">{fmtMoney(bi.netSettledAfterFee)}</div>
            <div className="kpi-sub">Phí MDR + VAT: {fmtMoney(bi.totalMdrAndVat)}</div>
          </div>
          <div className="kpi info">
            <div className="kpi-lbl">Biên Lợi nhuận Phí Cổng</div>
            <div className="kpi-val">{fmtMoney(bi.estimatedFeeMargin)}</div>
            <div className="kpi-sub">Sau khấu trừ giá vốn NH/Ví</div>
          </div>
          <div className="kpi err">
            <div className="kpi-lbl">Tỷ lệ Hoàn &amp; Tranh chấp</div>
            <div className="kpi-val">{bi.refundRatioPercent}% / {bi.disputeRatioPercent}%</div>
            <div className="kpi-sub">Hoàn: {fmtMoney(bi.refundedTotal)} · CB: {fmtMoney(bi.disputeTotal)}</div>
          </div>
        </div>
        <div className="flash ok" style={{ marginTop: 14, marginBottom: 0, background: '#f0fdfa', borderColor: '#99f6e4', color: '#0f172a' }}>
          <span>
            <strong>Cân đối Escrow Thông tư 40/2024:</strong> Tài sản giữ hộ <strong>{fmtMoney(bi.escrowBalance)}</strong> = Khả dụng ({fmtMoney(bi.availableBalance)}) + Dự phòng Reserve ({fmtMoney(bi.reserveBalance)}) + Phong tỏa Dispute ({fmtMoney(bi.disputeHoldBalance)}) · <strong>Take Rate</strong> = {bi.grossVolume > 0 ? ((bi.totalMdrAndVat * 100) / bi.grossVolume).toFixed(2) : '0.00'}% trên GMV.
          </span>
        </div>
      </div>

      <div className="grid-2">
        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Biến động Gross Volume vs Net Settled (7 ngày gần nhất)</h3>
          </div>
          <svg width="100%" height="230" viewBox="0 0 540 230" role="img" aria-label="Gross vs Net 7 ngày">
            {daily.map((d: any, i: number) => {
              const x = 24 + i * 72;
              const gH = Math.max(4, Math.round((d.gross / maxDayGross) * 150));
              const nH = Math.max(4, Math.round((d.net / maxDayGross) * 150));
              return (
                <g key={d.day}>
                  <rect x={x} y={180 - gH} width="22" height={gH} rx="3" fill="#0f766e" />
                  <rect x={x + 25} y={180 - nH} width="22" height={nH} rx="3" fill="#14b8a6" />
                  <text x={x + 23} y="200" textAnchor="middle" fontSize="11" fill="#475569" fontWeight="600">
                    {d.day}
                  </text>
                  <text x={x + 23} y="216" textAnchor="middle" fontSize="10" fill="#64748b">
                    {d.count} GD
                  </text>
                </g>
              );
            })}
            <rect x="24" y="8" width="12" height="10" rx="2" fill="#0f766e" />
            <text x="42" y="17" fontSize="11" fill="#334155" fontWeight="600">Gross Volume</text>
            <rect x="145" y="8" width="12" height="10" rx="2" fill="#14b8a6" />
            <text x="163" y="17" fontSize="11" fill="#334155" fontWeight="600">Net Settled</text>
          </svg>
        </div>

        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Tỷ lệ Thành công &amp; Sức khỏe theo Kênh</h3>
          </div>
          <svg width="100%" height="230" viewBox="0 0 540 230" role="img" aria-label="Phân bổ theo kênh">
            {channels.map((ch: any, i: number) => {
              const y = 18 + i * 40;
              const w = Math.max(8, Math.round((ch.grossVolume / maxChGross) * 260));
              return (
                <g key={ch.label}>
                  <text x="4" y={y + 16} fontSize="11.5" fontWeight="600" fill="#1e293b">{ch.label}</text>
                  <rect x="132" y={y + 4} width="260" height="18" rx="4" fill="#f1f5f9" />
                  <rect x="132" y={y + 4} width={w} height="18" rx="4" fill="#0284c7" />
                  <text x="400" y={y + 17} fontSize="11" fontWeight="700" fill="#0f172a">
                    {ch.successRate}% ({ch.successCount}/{ch.totalCount})
                  </text>
                </g>
              );
            })}
          </svg>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h3 className="card-title">Bảng Chi tiết Hiệu quả &amp; Phí MDR theo Kênh</h3>
        </div>
        <div className="table-wrap">
          <table className="tbl">
            <thead>
              <tr>
                <th>Kênh thanh toán</th>
                <th className="num">Tổng GD</th>
                <th className="num">Thành công</th>
                <th className="num">Thất bại / Hủy</th>
                <th className="num">Tỷ lệ TC</th>
                <th className="num">Gross Volume</th>
                <th className="num">Phí MDR + VAT</th>
                <th className="num">Net Settled</th>
              </tr>
            </thead>
            <tbody>
              {channels.map((c: any) => (
                <tr key={c.label}>
                  <td><strong>{c.label}</strong></td>
                  <td className="num">{c.totalCount}</td>
                  <td className="num" style={{ color: '#059669', fontWeight: 600 }}>{c.successCount}</td>
                  <td className="num" style={{ color: '#dc2626' }}>{c.failedCount}</td>
                  <td className="num"><span className="badge ok">{c.successRate}%</span></td>
                  <td className="num"><strong>{fmtMoney(c.grossVolume)}</strong></td>
                  <td className="num muted">{fmtMoney(c.feeTotal)}</td>
                  <td className="num" style={{ color: '#0f766e', fontWeight: 700 }}>{fmtMoney(c.netVolume)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      <div className="grid-2">
        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Tuổi nợ Giao dịch Chờ Quyết toán (Settlement Aging)</h3>
          </div>
          <div className="table-wrap">
            <table className="tbl">
              <thead>
                <tr>
                  <th>Nhóm tuổi nợ</th>
                  <th className="num">Số GD</th>
                  <th className="num">Giá trị chờ quyết toán</th>
                </tr>
              </thead>
              <tbody>
                {(bi.settlementAging || []).map((a: any) => (
                  <tr key={a.bucket}>
                    <td><strong>{a.bucket}</strong></td>
                    <td className="num">{a.count}</td>
                    <td className="num"><strong>{fmtMoney(a.amount)}</strong></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>

        <div className="card">
          <div className="card-header">
            <h3 className="card-title">Tuổi nợ Sai lệch Đối soát (Reconcile Aging SLA)</h3>
          </div>
          <div className="table-wrap">
            <table className="tbl">
              <thead>
                <tr>
                  <th>Nhóm SLA</th>
                  <th className="num">Số dòng lệch</th>
                  <th className="num">Giá trị treo</th>
                </tr>
              </thead>
              <tbody>
                {(bi.reconcileAging || []).map((a: any) => (
                  <tr key={a.bucket}>
                    <td><strong>{a.bucket}</strong></td>
                    <td className="num">{a.count}</td>
                    <td className="num"><strong style={{ color: a.count > 0 ? '#dc2626' : '#059669' }}>{fmtMoney(a.amount)}</strong></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      </div>
    </>
  );
};
