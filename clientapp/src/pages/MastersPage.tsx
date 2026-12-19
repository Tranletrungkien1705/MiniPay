import React, { useCallback, useEffect, useRef, useState } from 'react';
import { apiFetch, downloadBinary, fmtMoney, statusBadgeInfo } from '../api/client';
import { BackdropModal } from '../components/BackdropModal';
import { ColumnDef, DataTablePaged } from '../components/DataTablePaged';
import { useVinaPageExport } from '../vinacore-ui';

export type MasterKey =
  | 'merchants'
  | 'bank-accounts'
  | 'channels'
  | 'fee-schedules'
  | 'settlement-schedules'
  | 'bank-parsers'
  | 'reason-codes'
  | 'risk-rules';

interface FieldSpec {
  name: string;
  label: string;
  type?: 'text' | 'number' | 'select' | 'checkbox';
  options?: string[];
  required?: boolean;
  nullable?: boolean;
  defaultValue?: any;
}

interface MasterSpec {
  title: string;
  endpoint: string;
  filterParam?: string;
  filterOptions?: string[];
  columns: ColumnDef<any>[];
  fields: FieldSpec[];
}

const MASTER_SPECS: Record<MasterKey, MasterSpec> = {
  merchants: {
    title: 'Master 1: Hồ sơ Merchant & Định danh KYB',
    endpoint: '/api/v1/masters/merchants',
    filterParam: 'kybStatus',
    filterOptions: ['Pending', 'Verified', 'Suspended', 'Rejected'],
    columns: [
      { key: 'merchantCode', label: 'Mã MC', render: (r) => <span className="txn-code">{r.merchantCode}</span> },
      { key: 'name', label: 'Tên giao dịch', render: (r) => <strong>{r.name}</strong> },
      { key: 'legalName', label: 'Tên pháp lý ĐKKD', render: (r) => r.legalName },
      { key: 'taxCode', label: 'MST', render: (r) => <span className="mono">{r.taxCode}</span> },
      { key: 'mccCode', label: 'MCC', render: (r) => r.mccCode },
      { key: 'representativeName', label: 'Đại diện PL', render: (r) => `${r.representativeName} (${r.representativeIdNo})` },
      { key: 'kybStatus', label: 'KYB', render: (r) => { const s = statusBadgeInfo(r.kybStatus); return <span className={s.cls}>{s.label}</span>; } },
      { key: 'riskTier', label: 'Rủi ro', render: (r) => <span className={`badge ${r.riskTier === 'High' ? 'err' : r.riskTier === 'Medium' ? 'warn' : 'ok'}`}>{r.riskTier}</span> },
      { key: 'rollingReservePercent', label: 'Reserve %', align: 'right', render: (r) => `${r.rollingReservePercent}% (${r.reserveHoldDays}d)` },
      { key: 'dailyPayInLimit', label: 'Hạn mức Thu/ngày', align: 'right', render: (r) => fmtMoney(r.dailyPayInLimit) },
      { key: 'apiKeyMasked', label: 'API Key', render: (r) => <span className="mono">{r.apiKeyMasked}</span> },
    ],
    fields: [
      { name: 'merchantCode', label: 'Mã Merchant', defaultValue: '' },
      { name: 'name', label: 'Tên giao dịch *', required: true },
      { name: 'legalName', label: 'Tên pháp lý trên ĐKKD' },
      { name: 'tradeName', label: 'Tên thương hiệu (TradeName)' },
      { name: 'taxCode', label: 'Mã số thuế (10/13 số) *', required: true },
      { name: 'businessLicenseNo', label: 'Số ĐKKD' },
      { name: 'mccCode', label: 'Mã ngành MCC', defaultValue: '5999' },
      { name: 'representativeName', label: 'Người đại diện PL', defaultValue: '' },
      { name: 'representativeIdNo', label: 'Số CCCD/CMND đại diện PL', defaultValue: '' },
      { name: 'kybStatus', label: 'Trạng thái KYB', type: 'select', options: ['Verified', 'Pending', 'Suspended', 'Rejected'], defaultValue: 'Verified' },
      { name: 'riskTier', label: 'Hạng Rủi ro', type: 'select', options: ['Low', 'Medium', 'High'], defaultValue: 'Low' },
      { name: 'rollingReservePercent', label: '% Rolling Reserve', type: 'number', defaultValue: 2 },
      { name: 'reserveHoldDays', label: 'Số ngày giữ Reserve', type: 'number', defaultValue: 30 },
      { name: 'dailyPayInLimit', label: 'Hạn mức Thu/ngày (VND)', type: 'number', defaultValue: 2000000000 },
      { name: 'dailyPayoutLimit', label: 'Hạn mức Chi/ngày (VND)', type: 'number', defaultValue: 1000000000 },
      { name: 'webhookUrl', label: 'Webhook URL', defaultValue: '' },
    ],
  },
  'bank-accounts': {
    title: 'Master 2: Tài khoản Ngân hàng Escrow & Thụ hưởng',
    endpoint: '/api/v1/masters/bank-accounts',
    filterParam: 'purpose',
    filterOptions: ['Escrow', 'Payout', 'Collection', 'FeeRevenue'],
    columns: [
      { key: 'accountCode', label: 'Mã TK', render: (r) => <span className="txn-code">{r.accountCode}</span> },
      { key: 'ownerType', label: 'Sở hữu', render: (r) => r.ownerType },
      { key: 'bankCode', label: 'NH', render: (r) => <strong>{r.bankCode}</strong> },
      { key: 'bankBin', label: 'BIN', render: (r) => <span className="mono">{r.bankBin}</span> },
      { key: 'accountNumber', label: 'Số tài khoản', render: (r) => <span className="txn-code">{r.accountNumber}</span> },
      { key: 'accountHolderName', label: 'Chủ tài khoản', render: (r) => r.accountHolderName },
      { key: 'branchName', label: 'Chi nhánh', render: (r) => r.branchName },
      { key: 'purpose', label: 'Mục đích', render: (r) => <span className="badge primary">{r.purpose}</span> },
      { key: 'verificationStatus', label: 'Xác thực', render: (r) => <span className="badge ok">{r.verificationStatus}</span> },
    ],
    fields: [
      { name: 'accountCode', label: 'Mã Tài khoản' },
      { name: 'ownerType', label: 'Loại sở hữu', type: 'select', options: ['MerchantPayout', 'PlatformEscrow', 'PlatformFeeRevenue'], defaultValue: 'MerchantPayout' },
      { name: 'bankCode', label: 'Mã Ngân hàng *', type: 'select', options: ['VCB', 'TCB', 'MB', 'BIDV', 'ACB', 'VPBank', 'TPB'], defaultValue: 'VCB' },
      { name: 'bankBin', label: 'NAPAS BIN *', defaultValue: '970436', required: true },
      { name: 'accountNumber', label: 'Số tài khoản *', required: true },
      { name: 'accountHolderName', label: 'Tên chủ TK (IN HOA KHÔNG DẤU) *', required: true },
      { name: 'branchName', label: 'Chi nhánh', defaultValue: 'Hà Nội' },
      { name: 'purpose', label: 'Mục đích', type: 'select', options: ['Payout', 'Escrow', 'Collection', 'FeeRevenue'], defaultValue: 'Payout' },
      { name: 'vietQrTemplate', label: 'Mẫu VietQR', type: 'select', options: ['compact2', 'qr_only', 'print'], defaultValue: 'compact2' },
      { name: 'verificationStatus', label: 'Xác thực', type: 'select', options: ['PennyDropVerified', 'NapasNameMatched', 'Unverified'], defaultValue: 'PennyDropVerified' },
      { name: 'isDefault', label: 'Tài khoản mặc định', type: 'checkbox', defaultValue: false },
      { name: 'isActive', label: 'Đang hoạt động', type: 'checkbox', defaultValue: true },
    ],
  },
  channels: {
    title: 'Master 3: Cấu hình Kênh & Cổng Thanh toán',
    endpoint: '/api/v1/masters/channels',
    filterParam: 'channelCode',
    filterOptions: ['VIETQR', 'VNPAY', 'MOMO', 'NAPAS_PAYOUT'],
    columns: [
      { key: 'configCode', label: 'Mã cấu hình', render: (r) => <span className="txn-code">{r.configCode}</span> },
      { key: 'channelCode', label: 'Kênh', render: (r) => <span className="badge primary">{r.channelCode}</span> },
      { key: 'displayName', label: 'Tên hiển thị', render: (r) => <strong>{r.displayName}</strong> },
      { key: 'methodType', label: 'Phương thức', render: (r) => r.methodType },
      { key: 'environment', label: 'Môi trường', render: (r) => <span className={`badge ${r.environment === 'Production' ? 'ok' : 'warn'}`}>{r.environment}</span> },
      { key: 'partnerOrTmnCode', label: 'TMN / Partner', render: (r) => <span className="mono">{r.partnerOrTmnCode}</span> },
      { key: 'paymentTimeoutMinutes', label: 'Timeout', align: 'right', render: (r) => `${r.paymentTimeoutMinutes} phút` },
      { key: 'maxSingleTxAmount', label: 'Trần 1 GD', align: 'right', render: (r) => fmtMoney(r.maxSingleTxAmount) },
      { key: 'routingPriority', label: 'Ưu tiên', align: 'right', render: (r) => r.routingPriority },
    ],
    fields: [
      { name: 'configCode', label: 'Mã cấu hình' },
      { name: 'channelCode', label: 'Kênh', type: 'select', options: ['VIETQR', 'VNPAY', 'MOMO', 'NAPAS_PAYOUT'], defaultValue: 'VIETQR' },
      { name: 'displayName', label: 'Tên hiển thị *', required: true },
      { name: 'methodType', label: 'Phương thức', type: 'select', options: ['QR', 'DomesticATM', 'CreditCard', 'EWallet', 'Bank247'], defaultValue: 'QR' },
      { name: 'environment', label: 'Môi trường', type: 'select', options: ['Sandbox', 'Production'], defaultValue: 'Sandbox' },
      { name: 'partnerOrTmnCode', label: 'Partner / TmnCode *', required: true },
      { name: 'accessKey', label: 'Access Key', defaultValue: 'ACCESS-KEY' },
      { name: 'endpointUrl', label: 'Endpoint URL', defaultValue: 'https://sandbox.vnpayment.vn' },
      { name: 'returnUrl', label: 'Return URL', defaultValue: '' },
      { name: 'ipnUrl', label: 'IPN / Webhook URL', defaultValue: '' },
      { name: 'paymentTimeoutMinutes', label: 'Timeout (phút)', type: 'number', defaultValue: 15 },
      { name: 'maxSingleTxAmount', label: 'Trần 1 GD (VND)', type: 'number', defaultValue: 499999999 },
      { name: 'routingPriority', label: 'Thứ tự ưu tiên', type: 'number', defaultValue: 1 },
      { name: 'isMaintenance', label: 'Đang bảo trì', type: 'checkbox', defaultValue: false },
      { name: 'isActive', label: 'Đang bật', type: 'checkbox', defaultValue: true },
    ],
  },
  'fee-schedules': {
    title: 'Master 4: Bảng Biểu phí MDR & Chiết khấu Kênh',
    endpoint: '/api/v1/masters/fee-schedules',
    filterParam: 'channelCode',
    filterOptions: ['VIETQR', 'VNPAY', 'MOMO', 'BANK_TRANSFER', 'NAPAS_PAYOUT'],
    columns: [
      { key: 'feeCode', label: 'Mã Biểu phí', render: (r) => <span className="txn-code">{r.feeCode}</span> },
      { key: 'feeName', label: 'Tên gói phí', render: (r) => <strong>{r.feeName}</strong> },
      { key: 'channelCode', label: 'Kênh', render: (r) => <span className="badge primary">{r.channelCode}</span> },
      { key: 'txType', label: 'Loại GD', render: (r) => r.txType },
      { key: 'calcMode', label: 'Cách tính', render: (r) => r.calcMode },
      { key: 'mdrPercent', label: 'MDR %', align: 'right', render: (r) => <strong>{r.mdrPercent}%</strong> },
      { key: 'fixedFeeVnd', label: 'Phí cố định', align: 'right', render: (r) => fmtMoney(r.fixedFeeVnd) },
      { key: 'costRatePercent', label: 'Giá vốn %', align: 'right', render: (r) => `${r.costRatePercent}%` },
      { key: 'vatPercent', label: 'VAT %', align: 'right', render: (r) => `${r.vatPercent}%` },
      { key: 'refundFeePolicy', label: 'Hoàn phí', render: (r) => r.refundFeePolicy },
    ],
    fields: [
      { name: 'feeCode', label: 'Mã Biểu phí' },
      { name: 'feeName', label: 'Tên gói biểu phí *', required: true },
      { name: 'channelCode', label: 'Kênh', type: 'select', options: ['VIETQR', 'VNPAY', 'MOMO', 'BANK_TRANSFER', 'NAPAS_PAYOUT'], defaultValue: 'VIETQR' },
      { name: 'txType', label: 'Loại GD', type: 'select', options: ['PayIn', 'Refund', 'Payout', 'ChargebackPenalty'], defaultValue: 'PayIn' },
      { name: 'calcMode', label: 'Cách tính', type: 'select', options: ['Hybrid', 'PercentageOnly', 'FixedOnly'], defaultValue: 'Hybrid' },
      { name: 'mdrPercent', label: 'Tỷ lệ MDR (%)', type: 'number', defaultValue: 1.1 },
      { name: 'fixedFeeVnd', label: 'Phí cố định (VND)', type: 'number', defaultValue: 1100 },
      { name: 'minFeeVnd', label: 'Sàn tối thiểu (VND)', type: 'number', defaultValue: 1100 },
      { name: 'maxFeeVnd', label: 'Trần phí tối đa (VND)', type: 'number', nullable: true, defaultValue: '' },
      { name: 'costRatePercent', label: 'Giá vốn (%)', type: 'number', defaultValue: 0.65 },
      { name: 'costFixedVnd', label: 'Giá vốn cố định (VND)', type: 'number', defaultValue: 500 },
      { name: 'vatPercent', label: 'VAT (%)', type: 'number', defaultValue: 10 },
      { name: 'feeBearer', label: 'Bên chịu phí', type: 'select', options: ['Merchant', 'EndUser'], defaultValue: 'Merchant' },
      { name: 'refundFeePolicy', label: 'Chính sách hoàn phí', type: 'select', options: ['KeepFee', 'ReturnFullFee', 'ReturnPartial'], defaultValue: 'KeepFee' },
      { name: 'isActive', label: 'Đang áp dụng', type: 'checkbox', defaultValue: true },
    ],
  },
  'settlement-schedules': {
    title: 'Master 5: Lịch Cắt phiên & Chu kỳ Quyết toán',
    endpoint: '/api/v1/masters/settlement-schedules',
    columns: [
      { key: 'scheduleCode', label: 'Mã Lịch', render: (r) => <span className="txn-code">{r.scheduleCode}</span> },
      { key: 'scheduleName', label: 'Tên chu kỳ', render: (r) => <strong>{r.scheduleName}</strong> },
      { key: 'frequency', label: 'Tần suất', render: (r) => <span className="badge primary">{r.frequency}</span> },
      { key: 'settlementLagDays', label: 'Chu kỳ T+N', align: 'right', render: (r) => `T+${r.settlementLagDays}` },
      { key: 'cutOffTime', label: 'Giờ Cut-off', render: (r) => <span className="mono">{r.cutOffTime}</span> },
      { key: 'payoutExecutionTime', label: 'Giờ Chi hộ', render: (r) => <span className="mono">{r.payoutExecutionTime}</span> },
      { key: 'minPayoutThresholdVnd', label: 'Ngưỡng chi tối thiểu', align: 'right', render: (r) => fmtMoney(r.minPayoutThresholdVnd) },
      { key: 'autoGenerateSettlement', label: 'Auto tạo lô', render: (r) => r.autoGenerateSettlement ? <span className="badge ok">Tự động</span> : 'Thủ công' },
    ],
    fields: [
      { name: 'scheduleCode', label: 'Mã lịch' },
      { name: 'scheduleName', label: 'Tên chu kỳ quyết toán *', required: true },
      { name: 'frequency', label: 'Tần suất', type: 'select', options: ['Realtime_T0', 'Daily_T1', 'Batch_T3', 'Weekly', 'Monthly'], defaultValue: 'Daily_T1' },
      { name: 'settlementLagDays', label: 'Số ngày trễ T+N', type: 'number', defaultValue: 1 },
      { name: 'cutOffTime', label: 'Giờ Cut-off (HH:mm)', defaultValue: '17:00' },
      { name: 'payoutExecutionTime', label: 'Giờ chạy chi hộ (HH:mm)', defaultValue: '09:30' },
      { name: 'minPayoutThresholdVnd', label: 'Ngưỡng chi tối thiểu (VND)', type: 'number', defaultValue: 100000 },
      { name: 'skipWeekends', label: 'Bỏ qua T7 / CN', type: 'checkbox', defaultValue: true },
      { name: 'skipVnHolidays', label: 'Bỏ qua Lễ Tết VN', type: 'checkbox', defaultValue: true },
      { name: 'autoGenerateSettlement', label: 'Tự động tạo lô', type: 'checkbox', defaultValue: true },
      { name: 'autoTriggerPayout', label: 'Tự động chi hộ (Auto Payout)', type: 'checkbox', defaultValue: false },
      { name: 'isActive', label: 'Đang hoạt động', type: 'checkbox', defaultValue: true },
    ],
  },
  'bank-parsers': {
    title: 'Master 6: Danh mục Ngân hàng NAPAS & Quy tắc Parser Sao kê',
    endpoint: '/api/v1/masters/bank-parsers',
    columns: [
      { key: 'bankCode', label: 'Mã NH', render: (r) => <strong>{r.bankCode}</strong> },
      { key: 'napasBin', label: 'NAPAS BIN', render: (r) => <span className="mono">{r.napasBin}</span> },
      { key: 'shortName', label: 'Tên ngắn', render: (r) => r.shortName },
      { key: 'fullNameVi', label: 'Tên Ngân hàng đầy đủ', render: (r) => r.fullNameVi },
      { key: 'statementFileFormat', label: 'File Sao kê', render: (r) => <span className="badge info">{r.statementFileFormat}</span> },
      { key: 'headerRowIndex', label: 'Dòng Header', align: 'right', render: (r) => r.headerRowIndex },
      { key: 'colBankTxnNo', label: 'Cột Mã GD', render: (r) => <span className="mono">{r.colBankTxnNo}</span> },
      { key: 'max247SingleLimit', label: 'Trần 24/7', align: 'right', render: (r) => fmtMoney(r.max247SingleLimit) },
    ],
    fields: [
      { name: 'bankCode', label: 'Mã Ngân hàng *', required: true },
      { name: 'napasBin', label: 'NAPAS BIN 6 số *', required: true },
      { name: 'shortName', label: 'Tên ngắn *', required: true },
      { name: 'fullNameVi', label: 'Tên tiếng Việt đầy đủ *', required: true },
      { name: 'statementFileFormat', label: 'Định dạng sao kê', type: 'select', options: ['XLSX', 'CSV', 'MT940', 'CAMT053'], defaultValue: 'XLSX' },
      { name: 'headerRowIndex', label: 'Dòng tiêu đề', type: 'number', defaultValue: 1 },
      { name: 'colBankTxnNo', label: 'Cột Mã GD NH', defaultValue: 'BankTxnNo' },
      { name: 'colCreditAmount', label: 'Cột Tiền Ghi Có', defaultValue: 'CreditAmount' },
      { name: 'colRemark', label: 'Cột Nội dung CK', defaultValue: 'Remark' },
      { name: 'max247SingleLimit', label: 'Trần chuyển nhanh 24/7', type: 'number', defaultValue: 499999999 },
      { name: 'isActive', label: 'Đang hỗ trợ', type: 'checkbox', defaultValue: true },
    ],
  },
  'reason-codes': {
    title: 'Master 7: Danh mục Mã Lý do Hoàn tiền & Tranh chấp',
    endpoint: '/api/v1/masters/reason-codes',
    filterParam: 'category',
    filterOptions: ['Refund', 'Chargeback', 'DiscrepancyAdjust'],
    columns: [
      { key: 'code', label: 'Mã lý do', render: (r) => <span className="txn-code">{r.code}</span> },
      { key: 'category', label: 'Nhóm', render: (r) => <span className={`badge ${r.category === 'Chargeback' ? 'err' : 'primary'}`}>{r.category}</span> },
      { key: 'networkScheme', label: 'Mạng / Tổ chức', render: (r) => r.networkScheme },
      { key: 'titleVi', label: 'Tên lý do', render: (r) => <strong>{r.titleVi}</strong> },
      { key: 'slaResponseDays', label: 'SLA', align: 'right', render: (r) => `${r.slaResponseDays} ngày` },
      { key: 'requireEvidenceAttachment', label: 'Chứng từ', render: (r) => r.requireEvidenceAttachment ? <span className="badge warn">Bắt buộc</span> : 'Tùy chọn' },
      { key: 'defaultPenaltyFeeVnd', label: 'Phí phạt', align: 'right', render: (r) => fmtMoney(r.defaultPenaltyFeeVnd) },
    ],
    fields: [
      { name: 'code', label: 'Mã lý do *', required: true },
      { name: 'category', label: 'Nhóm', type: 'select', options: ['Refund', 'Chargeback', 'DiscrepancyAdjust'], defaultValue: 'Refund' },
      { name: 'networkScheme', label: 'Tổ chức / Mạng', type: 'select', options: ['Internal', 'Domestic_NAPAS', 'Visa', 'Mastercard', 'EWallet'], defaultValue: 'Internal' },
      { name: 'titleVi', label: 'Tên lý do tiếng Việt *', required: true },
      { name: 'descriptionVi', label: 'Hướng dẫn nghiệp vụ & chứng từ' },
      { name: 'slaResponseDays', label: 'Số ngày SLA', type: 'number', defaultValue: 3 },
      { name: 'defaultPenaltyFeeVnd', label: 'Phí phạt mặc định (VND)', type: 'number', defaultValue: 0 },
      { name: 'requireEvidenceAttachment', label: 'Bắt buộc đính kèm chứng từ', type: 'checkbox', defaultValue: false },
      { name: 'requireCheckerApproval', label: 'Bắt buộc Checker duyệt', type: 'checkbox', defaultValue: true },
      { name: 'isActive', label: 'Đang sử dụng', type: 'checkbox', defaultValue: true },
    ],
  },
  'risk-rules': {
    title: 'Master 8: Quy tắc Kiểm soát Rủi ro & Cảnh báo Gian lận',
    endpoint: '/api/v1/masters/risk-rules',
    filterParam: 'severity',
    filterOptions: ['Low', 'Medium', 'High', 'Critical'],
    columns: [
      { key: 'ruleCode', label: 'Mã luật', render: (r) => <span className="txn-code">{r.ruleCode}</span> },
      { key: 'ruleName', label: 'Tên quy tắc', render: (r) => <strong>{r.ruleName}</strong> },
      { key: 'ruleType', label: 'Loại kiểm soát', render: (r) => r.ruleType },
      { key: 'targetFlow', label: 'Luồng', render: (r) => <span className="badge info">{r.targetFlow}</span> },
      { key: 'thresholdValue', label: 'Ngưỡng', align: 'right', render: (r) => fmtMoney(r.thresholdValue ?? 0).replace(' đ', '') },
      { key: 'windowMinutes', label: 'Cửa sổ', align: 'right', render: (r) => `${r.windowMinutes ?? 0} phút` },
      { key: 'action', label: 'Hành động', render: (r) => <span className="mono">{r.action}</span> },
      { key: 'severity', label: 'Mức độ', render: (r) => <span className={`badge ${r.severity === 'Critical' || r.severity === 'High' ? 'err' : 'warn'}`}>{r.severity}</span> },
      { key: 'hitCount', label: 'Hits', align: 'right', render: (r) => r.hitCount ?? 0 },
    ],
    fields: [
      { name: 'ruleCode', label: 'Mã quy tắc *', required: true },
      { name: 'ruleName', label: 'Tên quy tắc tiếng Việt *', required: true },
      { name: 'ruleType', label: 'Loại', type: 'select', options: ['SingleTxCap', 'VelocityCount', 'DailyMerchantCap', 'NightHighValue', 'DuplicateTxWindow', 'BlacklistAccount'], defaultValue: 'SingleTxCap' },
      { name: 'targetFlow', label: 'Luồng áp dụng', type: 'select', options: ['All', 'PayIn', 'Refund', 'Payout'], defaultValue: 'All' },
      { name: 'channelFilter', label: 'Kênh áp dụng', defaultValue: 'ALL' },
      { name: 'thresholdValue', label: 'Ngưỡng giá trị / số lượt *', type: 'number', defaultValue: 10000000 },
      { name: 'windowMinutes', label: 'Cửa sổ thời gian (phút)', type: 'number', defaultValue: 5 },
      { name: 'action', label: 'Hành động', type: 'select', options: ['RequireMakerChecker2FA', 'FlagForReview', 'AllowAndLog', 'AutoBlock'], defaultValue: 'FlagForReview' },
      { name: 'severity', label: 'Mức độ', type: 'select', options: ['Low', 'Medium', 'High', 'Critical'], defaultValue: 'High' },
      { name: 'isActive', label: 'Đang kích hoạt', type: 'checkbox', defaultValue: true },
    ],
  },
};

export const MastersPage: React.FC<{ masterKey: MasterKey; onFlash: (t: string, ok?: boolean) => void }> = ({
  masterKey,
  onFlash,
}) => {
  const spec = MASTER_SPECS[masterKey];
  const [items, setItems] = useState<any[]>([]);
  const [totalCount, setTotalCount] = useState(0);
  const [totalPages, setTotalPages] = useState(1);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [q, setQ] = useState('');
  const [debouncedQ, setDebouncedQ] = useState('');
  const [filterVal, setFilterVal] = useState('');
  const [loading, setLoading] = useState(false);

  const [modalOpen, setModalOpen] = useState(false);
  const [editing, setEditing] = useState<any>(null);
  const [formState, setFormState] = useState<Record<string, any>>({});
  const reqSeqRef = useRef(0);
  const mountedRef = useRef(true);

  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
      reqSeqRef.current += 1;
    };
  }, []);

  useEffect(() => {
    reqSeqRef.current += 1;
    setItems([]);
    setTotalCount(0);
    setPage(1);
    setQ('');
    setDebouncedQ('');
    setFilterVal('');
    setModalOpen(false);
    setEditing(null);
  }, [masterKey]);

  useEffect(() => {
    const t = setTimeout(() => {
      setDebouncedQ(q);
      setPage(1);
    }, 220);
    return () => clearTimeout(t);
  }, [q]);

  const load = useCallback(async () => {
    const reqId = ++reqSeqRef.current;
    setLoading(true);
    try {
      const sp = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      if (debouncedQ.trim()) sp.set('q', debouncedQ.trim());
      if (spec.filterParam && filterVal) sp.set(spec.filterParam, filterVal);
      const res = await apiFetch<any>(`${spec.endpoint}?${sp.toString()}`);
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
  }, [spec.endpoint, spec.filterParam, page, pageSize, debouncedQ, filterVal, onFlash]);

  useEffect(() => {
    load();
    return () => {
      reqSeqRef.current += 1;
    };
  }, [load]);

  const openModal = (row?: any) => {
    setEditing(row || null);
    const init: Record<string, any> = {};
    for (const f of spec.fields) {
      init[f.name] = row ? (row[f.name] ?? f.defaultValue ?? '') : (f.defaultValue ?? '');
    }
    setFormState(init);
    setModalOpen(true);
  };

  const saveForm = async (e: React.FormEvent) => {
    e.preventDefault();
    try {
      const payload: Record<string, any> = {};
      for (const f of spec.fields) {
        let v = formState[f.name];
        if (f.type === 'number') {
          v = f.nullable && (v === '' || v === null || v === undefined) ? null : Number(v || 0);
        }
        if (f.type === 'checkbox') v = Boolean(v);
        payload[f.name] = v;
      }
      if (editing) {
        await apiFetch(`${spec.endpoint}/${editing.id}`, { method: 'PUT', body: JSON.stringify(payload) });
        onFlash('Đã cập nhật bản ghi thành công.', true);
      } else {
        await apiFetch(spec.endpoint, { method: 'POST', body: JSON.stringify(payload) });
        onFlash('Đã thêm mới bản ghi thành công.', true);
      }
      setModalOpen(false);
      await load();
    } catch (err: any) {
      onFlash(err.message, false);
    }
  };

  const removeRow = async (row: any) => {
    if (!window.confirm('Xác nhận xóa bản ghi này?')) return;
    try {
      await apiFetch(`${spec.endpoint}/${row.id}`, { method: 'DELETE' });
      onFlash('Đã xóa bản ghi.', true);
      await load();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const rotateKey = async (row: any) => {
    try {
      const res = await apiFetch<any>(`${spec.endpoint}/${row.id}/rotate-key`, { method: 'POST' });
      onFlash(`Đã cấp API Key mới: ${res.apiKey}`, true);
      await load();
    } catch (e: any) {
      onFlash(e.message, false);
    }
  };

  const allCols: ColumnDef<any>[] = [
    ...spec.columns,
    {
      key: '_ops',
      label: 'Thao tác',
      render: (r) => (
        <div className="row">
          <button type="button" className="btn ghost xs" onClick={() => openModal(r)}>Sửa</button>
          {masterKey === 'merchants' && (
            <button type="button" className="btn gray xs" onClick={() => rotateKey(r)}>Đổi Key</button>
          )}
          <button type="button" className="btn danger xs" onClick={() => removeRow(r)}>Xóa</button>
        </div>
      ),
    },
  ];

  useVinaPageExport(
    {
      title: spec.title,
      onExportExcel: () => downloadBinary(`${spec.endpoint}/export.xlsx`, `minipay-${masterKey}.xlsx`),
      onExportPdf: () => downloadBinary(`${spec.endpoint}/export.pdf`, `minipay-${masterKey}.pdf`),
    },
    [masterKey, spec]
  );

  return (
    <>
      <DataTablePaged
        title={spec.title}
        columns={allCols}
        items={items}
        totalCount={totalCount}
        page={page}
        pageSize={pageSize}
        totalPages={totalPages}
        loading={loading}
        search={q}
        onSearchChange={setQ}
        searchPlaceholder="Tìm kiếm danh mục..."
        onPageChange={setPage}
        onPageSizeChange={(s) => { setPageSize(s); setPage(1); }}
        rowKey={(r) => r.id}
        filters={
          spec.filterOptions && (
            <select className="select" value={filterVal} onChange={(e) => { setFilterVal(e.target.value); setPage(1); }}>
              <option value="">Tất cả phân loại</option>
              {spec.filterOptions.map((o) => <option key={o} value={o}>{o}</option>)}
            </select>
          )
        }
        actions={
          <button type="button" className="btn sm" onClick={() => openModal()}>
            + Thêm mới
          </button>
        }
      />

      {modalOpen && (
        <BackdropModal onClose={() => setModalOpen(false)}>
          <div className="modal">
            <div className="modal-head">
              <h3>{editing ? 'Cập nhật Bản ghi' : 'Thêm mới Bản ghi'}</h3>
              <button type="button" className="btn gray xs" onClick={() => setModalOpen(false)}>Đóng</button>
            </div>
            <form onSubmit={saveForm}>
              <div className="modal-body">
                <div className="form-grid">
                  {spec.fields.map((f) => (
                    <div key={f.name} className={`field ${f.type === 'checkbox' ? '' : ''}`}>
                      <label>{f.label}</label>
                      {f.type === 'select' ? (
                        <select
                          className="select"
                          value={formState[f.name] ?? ''}
                          onChange={(e) => setFormState((s) => ({ ...s, [f.name]: e.target.value }))}
                        >
                          {(!f.options || f.options.length === 0) && <option value="">-- Chưa có tùy chọn --</option>}
                          {(f.options || []).map((o) => <option key={o} value={o}>{o}</option>)}
                        </select>
                      ) : f.type === 'checkbox' ? (
                        <label className="row" style={{ marginTop: 4, cursor: 'pointer' }}>
                          <input
                            type="checkbox"
                            checked={Boolean(formState[f.name])}
                            onChange={(e) => setFormState((s) => ({ ...s, [f.name]: e.target.checked }))}
                          />
                          <span>Bật / Kích hoạt</span>
                        </label>
                      ) : (
                        <input
                          type={f.type || 'text'}
                          required={f.required}
                          className="input"
                          value={formState[f.name] ?? ''}
                          onChange={(e) => setFormState((s) => ({ ...s, [f.name]: e.target.value }))}
                        />
                      )}
                    </div>
                  ))}
                </div>
              </div>
              <div className="modal-foot">
                <button type="button" className="btn gray sm" onClick={() => setModalOpen(false)}>Hủy</button>
                <button type="submit" className="btn sm">Lưu thay đổi</button>
              </div>
            </form>
          </div>
        </BackdropModal>
      )}
    </>
  );
};
