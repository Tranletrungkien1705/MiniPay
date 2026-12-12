import React from 'react';
import { QRCodeSVG } from 'qrcode.react';
import { fmtMoney } from '../api/client';

interface VietQrCardProps {
  payload: string;
  txnRef: string;
  amount: number;
  bankCode?: string | null;
  mdrFee?: number;
  vatFee?: number;
  netAmount?: number;
  onCopy?: () => void;
}

export const VietQrCard: React.FC<VietQrCardProps> = ({
  payload,
  txnRef,
  amount,
  bankCode,
  mdrFee = 0,
  vatFee = 0,
  netAmount,
  onCopy,
}) => {
  const copyPayload = () => {
    navigator.clipboard?.writeText(payload);
    onCopy?.();
  };

  return (
    <div className="qr-box">
      <div
        className="qr-svg-box"
        data-zoomable="1"
        data-zoom-title={`VietQR EMVCo — ${txnRef}`}
        data-zoom-subtitle={`${fmtMoney(amount)} · Ngân hàng ${bankCode || 'VCB'} · NAPAS 24/7`}
        title="Nhấn để phóng to mã VietQR tương phản cao"
        style={{
          background: '#ffffff',
          padding: 12,
          borderRadius: 12,
          border: '2px solid #00703c',
          display: 'inline-flex',
          flexDirection: 'column',
          alignItems: 'center',
          gap: 6,
          cursor: 'zoom-in',
          boxShadow: '0 4px 12px rgba(0, 112, 60, 0.12)',
        }}
      >
        <QRCodeSVG
          value={payload || txnRef}
          size={156}
          level="M"
          bgColor="#ffffff"
          fgColor="#000000"
          includeMargin={true}
          data-zoomable="1"
          data-zoom-title={`VietQR EMVCo — ${txnRef}`}
          data-zoom-subtitle={`${fmtMoney(amount)} · Ngân hàng ${bankCode || 'VCB'} · NAPAS 24/7`}
        />
        <span style={{ fontSize: 10.5, fontWeight: 700, color: '#00703c' }}>
          Nhấn để phóng to quét QR
        </span>
      </div>
      <div style={{ flex: 1, minWidth: 220 }}>
        <div className="badge primary" style={{ marginBottom: 6 }}>
          VietQR EMVCo CRC16 · NAPAS 24/7
        </div>
        <div style={{ fontSize: 18, fontWeight: 800, color: '#0f766e' }}>{fmtMoney(amount)}</div>
        <div className="muted" style={{ marginTop: 4 }}>
          Mã GD: <span className="txn-code">{txnRef}</span> · NH: <strong>{bankCode || 'VCB'}</strong>
        </div>
        {(mdrFee > 0 || netAmount !== undefined) && (
          <div className="muted" style={{ marginTop: 4 }}>
            Phí MDR + VAT: <strong>{fmtMoney(mdrFee + vatFee)}</strong> · Thực nhận dự kiến:{' '}
            <strong style={{ color: '#059669' }}>{fmtMoney(netAmount ?? amount - mdrFee - vatFee)}</strong>
          </div>
        )}
        <div
          className="mono"
          style={{
            marginTop: 8,
            padding: '6px 8px',
            background: '#fff',
            border: '1px solid #cbd5e1',
            borderRadius: 6,
            fontSize: 10.5,
            wordBreak: 'break-all',
            maxHeight: 54,
            overflow: 'hidden',
          }}
        >
          {payload}
        </div>
        <div className="row" style={{ marginTop: 8 }}>
          <button type="button" className="btn ghost xs" onClick={copyPayload}>
            Sao chép chuỗi EMVCo QR
          </button>
        </div>
      </div>
    </div>
  );
};
