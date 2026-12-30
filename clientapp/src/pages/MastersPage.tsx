import React, { useCallback, useEffect, useRef, useState } from 'react';
import { apiFetch, downloadBinary, fmtMoney, getAccessToken, getApiKey, statusBadgeInfo } from '../api/client';
import { ownerOf, mayWrite, recordId, maskedValue, validatePage, buildDraft, checkMasterDraft, hasWriteHold, beginWriteHold, clearWriteHold } from './masterWorkspaceState.mjs';
import type { ColumnDef } from '../components/DataTablePaged';
import { useVinaPageExport } from '../vinacore-ui';
import './master-workspace.css';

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
  type?: 'text' | 'number' | 'select' | 'checkbox' | 'date';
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
      { key: 'representativeName', label: 'Đại diện PL', render: (r) => `${r.representativeName} (${maskedValue(r.representativeIdNo)})` },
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
      { name: 'kybStatus', label: 'Trạng thái KYB', type: 'select', options: ['Verified', 'Pending', 'Suspended', 'Rejected'], defaultValue: 'Pending' },
      { name: 'riskTier', label: 'Hạng Rủi ro', type: 'select', options: ['Low', 'Medium', 'High'], defaultValue: 'Low' },
      { name: 'rollingReservePercent', label: '% Rolling Reserve', type: 'number', defaultValue: 2 },
      { name: 'reserveHoldDays', label: 'Số ngày giữ Reserve', type: 'number', defaultValue: 30 },
      { name: 'dailyPayInLimit', label: 'Hạn mức Thu/ngày (VND)', type: 'number', defaultValue: '' },
      { name: 'dailyPayoutLimit', label: 'Hạn mức Chi/ngày (VND)', type: 'number', defaultValue: '' },
      { name: 'webhookUrl', nullable: true, label: 'Webhook URL', defaultValue: '' },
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
      { key: 'accountNumber', label: 'Số tài khoản', render: (r) => <span className="txn-code">{maskedValue(r.accountNumber)}</span> },
      { key: 'accountHolderName', label: 'Chủ tài khoản', render: (r) => r.accountHolderName },
      { key: 'branchName', label: 'Chi nhánh', render: (r) => r.branchName },
      { key: 'purpose', label: 'Mục đích', render: (r) => <span className="badge primary">{r.purpose}</span> },
      { key: 'verificationStatus', label: 'Xác thực', render: (r) => <span className={`badge ${["PennyDropVerified","NapasNameMatched"].includes(r.verificationStatus)?"ok":r.verificationStatus==="Unverified"?"warn":""}`}>{r.verificationStatus}</span> },
    ],
    fields: [
      { name: 'accountCode', label: 'Mã Tài khoản' },
      { name: 'ownerType', label: 'Loại sở hữu', type: 'select', options: ['MerchantPayout', 'PlatformEscrow', 'PlatformFeeRevenue'], defaultValue: 'MerchantPayout' },
      { name: 'bankCode', label: 'Mã Ngân hàng *', type: 'select', options: ['VCB', 'TCB', 'MB', 'BIDV', 'ACB', 'VPBank', 'TPB'], defaultValue: 'VCB' },
      { name: 'bankBin', label: 'NAPAS BIN *', defaultValue: '', required: true },
      { name: 'accountNumber', label: 'Số tài khoản *', required: true },
      { name: 'accountHolderName', label: 'Tên chủ TK (IN HOA KHÔNG DẤU) *', required: true },
      { name: 'branchName', label: 'Chi nhánh', defaultValue: 'Hà Nội' },
      { name: 'purpose', label: 'Mục đích', type: 'select', options: ['Payout', 'Escrow', 'Collection', 'FeeRevenue'], defaultValue: 'Payout' },
      { name: 'vietQrTemplate', label: 'Mẫu VietQR', type: 'select', options: ['compact2', 'qr_only', 'print'], defaultValue: 'compact2' },
      { name: 'verificationStatus', label: 'Xác thực', type: 'select', options: ['PennyDropVerified', 'NapasNameMatched', 'Unverified'], defaultValue: 'Unverified' },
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
      { name: 'accessKey', label: 'Access Key', defaultValue: '' },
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
      { name: 'channelFilter', nullable: true, label: 'Kênh áp dụng', defaultValue: 'ALL' },
      { name: 'thresholdValue', label: 'Ngưỡng giá trị / số lượt *', type: 'number', defaultValue: 10000000 },
      { name: 'windowMinutes', label: 'Cửa sổ thời gian (phút)', type: 'number', defaultValue: 5 },
      { name: 'action', label: 'Hành động', type: 'select', options: ['RequireMakerChecker2FA', 'FlagForReview', 'AllowAndLog', 'AutoBlock'], defaultValue: 'FlagForReview' },
      { name: 'severity', label: 'Mức độ', type: 'select', options: ['Low', 'Medium', 'High', 'Critical'], defaultValue: 'High' },
      { name: 'isActive', label: 'Đang kích hoạt', type: 'checkbox', defaultValue: true },
    ],
  },
};

type Session = { authenticated: boolean; revoked?: boolean; userId?: string; tenant?: string; roles?: string[]; appAccess?: string[] };
type Scope = { owner: string; key: string; token: string };
type Snapshot = { owner: string; criteria: string; scope: Scope; rows: any[]; totalCount: number; totalPages: number };
type Action = { kind: 'create' | 'edit' | 'delete' | 'rotate'; id: string | null; label: string; scope: Scope; payload?: Record<string, any>; generation: number };
const scopeMatches = (s: Scope) => s.key === getApiKey() && s.token === getAccessToken();
const capture = (owner: string): Scope => ({ owner, key: getApiKey(), token: getAccessToken() });
const displayValue = (column: ColumnDef<any>, row: any) => {
  const value = row[column.key];
  if (value === undefined || value === null || value === '') return '—';
  if (typeof value === 'object') return '—';
  return column.render(row, 0);
};
const menuLabel: Record<MasterKey, string> = {
  merchants: 'Đối tác & hồ sơ xác minh', 'bank-accounts': 'Tài khoản NH & Escrow',
  channels: 'Kênh & Cổng Thanh toán', 'fee-schedules': 'Biểu phí & chiết khấu',
  'settlement-schedules': 'Lịch Cắt phiên Quyết toán', 'bank-parsers': 'Ngân hàng & mẫu đọc sao kê',
  'reason-codes': 'Mã Lý do Hoàn / Tranh chấp', 'risk-rules': 'Quy tắc Kiểm soát Rủi ro',
};
const sensitiveField = (name: string) => ['accessKey','representativeIdNo','accountNumber'].includes(name);
const reviewValue = (f: FieldSpec, value: any) =>
  sensitiveField(f.name) ? maskedValue(value) : value === null || value === undefined || value === '' ? '—' : typeof value === 'boolean' ? (value ? 'Có' : 'Không') : String(value);

export const MastersPage: React.FC<{ masterKey: MasterKey; session: Session | null; onFlash: (t: string, ok?: boolean) => void }> = ({
  masterKey, session, onFlash,
}) => {
  const spec = MASTER_SPECS[masterKey];
  const owner = ownerOf(session);
  const canWrite = mayWrite(masterKey, session);
  const [snapshot, setSnapshot] = useState<Snapshot | null>(null);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(15);
  const [q, setQ] = useState('');
  const [debouncedQ, setDebouncedQ] = useState('');
  const [filterVal, setFilterVal] = useState('');
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [editing, setEditing] = useState<any>(null);
  const [formOpen, setFormOpen] = useState(false);
  const [formState, setFormState] = useState<Record<string, any>>({});
  const [formError, setFormError] = useState('');
  const [action, setAction] = useState<Action | null>(null);
  const [busy, setBusy] = useState(false);
  const [uncertain, setUncertain] = useState(()=>hasWriteHold(sessionStorage));
  const [revealedKey, setRevealedKey] = useState('');
  const [exportBusy, setExportBusy] = useState(false);
  const reqSeq = useRef(0);
  const mounted = useRef(true);
  const writeLock = useRef(false);
  const exportLock = useRef(false);
  const currentOwner = useRef(owner);
  currentOwner.current = owner;
  const dialog = useRef<HTMLDialogElement>(null);
  const dialogReturn = useRef<HTMLElement | null>(null);
  const detailHeading = useRef<HTMLHeadingElement>(null);
  const pickedButton = useRef<HTMLButtonElement | null>(null);
  const routeRef = useRef(masterKey);
  routeRef.current = masterKey;
  const criteria = JSON.stringify([masterKey, page, pageSize, q.trim(), filterVal]);
  const queryCriteria = JSON.stringify([masterKey, page, pageSize, debouncedQ.trim(), filterVal]);
  const latestCriteria = useRef(criteria);
  latestCriteria.current = criteria;
  const valid = !!owner && snapshot?.owner === owner && snapshot.criteria === criteria && scopeMatches(snapshot.scope);
  const selected = valid ? snapshot!.rows.find(r => recordId(masterKey, r.id) === selectedId) : null;
  const ready = valid && !loading && !error;
  const rows = ready ? snapshot!.rows : [];
  const totalPages = ready ? snapshot!.totalPages : 1;

  useEffect(() => { mounted.current = true; return () => { mounted.current = false; reqSeq.current++; }; }, []);
  useEffect(() => {
    const t = window.setTimeout(() => setDebouncedQ(q), 220);
    return () => window.clearTimeout(t);
  }, [q]);

  const load = useCallback(async () => {
    const generation = ++reqSeq.current;
    setSnapshot(null); setSelectedId(null); setError(''); setLoading(true);
    if (!owner) { setLoading(false); setError('Chưa xác định được phiên đăng nhập.'); return; }
    if (criteria !== queryCriteria) return;
    const scope = capture(owner);
    const stillCurrent = () => mounted.current && reqSeq.current === generation &&
      currentOwner.current === owner && latestCriteria.current === queryCriteria && scopeMatches(scope);
    try {
      const sp = new URLSearchParams({ page: String(page), pageSize: String(pageSize) });
      if (debouncedQ.trim()) sp.set('q', debouncedQ.trim());
      if (spec.filterParam && filterVal) sp.set(spec.filterParam, filterVal);
      const result = await apiFetch<any>(spec.endpoint + '?' + sp, { cache: 'no-store' });
      if (!stillCurrent()) return;
      if (!validatePage(masterKey, result) || result.pageSize !== pageSize) throw Error('Phản hồi danh mục không hợp lệ.');
      if (result.page !== page) { setPage(result.page); return; }
      setSnapshot({ owner, scope, criteria: queryCriteria, rows: result.items, totalCount: result.totalCount, totalPages: result.totalPages });
    } catch {
      if (stillCurrent()) setError('Không tải được danh mục. Vui lòng kiểm tra phiên và thử lại.');
    } finally {
      if (stillCurrent()) setLoading(false);
    }
  }, [owner, criteria, queryCriteria, spec.endpoint, spec.filterParam, page, pageSize, debouncedQ, filterVal, masterKey]);
  useEffect(() => { void load(); return () => { reqSeq.current++; }; }, [load]);
  useEffect(() => {
    const invalidate = () => { if (!writeLock.current) { setFormOpen(false); setAction(null); setRevealedKey(''); void load(); } };
    const onFocus = () => { if (snapshot && !scopeMatches(snapshot.scope)) invalidate(); };
    window.addEventListener('vina:auth-changed', invalidate);
    window.addEventListener('storage', onFocus);
    window.addEventListener('focus', onFocus);
    return () => { window.removeEventListener('vina:auth-changed',invalidate); window.removeEventListener('storage',onFocus); window.removeEventListener('focus',onFocus); };
  }, [load, snapshot]);
  // A new route/actor/criteria invalidates the draft rather than switching its target.
  useEffect(() => {
    if (!writeLock.current) { setFormOpen(false); setAction(null); setEditing(null); setRevealedKey(''); setFormError(''); }
  }, [owner, criteria]);

  const popupOpen = formOpen || action !== null || revealedKey !== '';
  useEffect(() => {
    if (!popupOpen) return;
    const el = dialog.current;
    if (!el) return;
    dialogReturn.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    if (!el.open) el.showModal();
    return () => {
      if (el.open) el.close();
      if (dialogReturn.current?.isConnected) dialogReturn.current.focus({ preventScroll: true });
    };
  }, [popupOpen]);
  useEffect(() => {
    if (!popupOpen || !action && !revealedKey) return;
    dialog.current?.querySelector<HTMLElement>('#pmw-dialog-title')?.focus({preventScroll:true});
  }, [popupOpen, action, revealedKey]);
  const closePopup = () => { if (writeLock.current) return; setFormOpen(false); setAction(null); setEditing(null); setRevealedKey(''); setFormError(''); };

  const freshScope = async (scope: Scope) => {
    if (!mounted.current || routeRef.current !== masterKey || currentOwner.current !== scope.owner || !scopeMatches(scope)) return false;
    try {
      const actual = await apiFetch<Session>('/api/auth/session', { cache: 'no-store', noReplay: true });
      return mounted.current && routeRef.current === masterKey && currentOwner.current === scope.owner &&
        ownerOf(actual) === scope.owner && scopeMatches(scope);
    } catch { return false; }
  };
  const createExtra: Partial<Record<MasterKey, FieldSpec[]>> = {
    'fee-schedules': [{name:'effectiveFrom',label:'Ngày hiệu lực *',type:'date',required:true},{name:'effectiveTo',label:'Ngày kết thúc (nếu có)',type:'date',nullable:true}],
    'bank-parsers': [{name:'supportVietQr247',label:'Hỗ trợ VietQR 247',type:'checkbox'},{name:'supportPayout247',label:'Hỗ trợ chi 247',type:'checkbox'},{name:'colTxnTime',label:'Cột thời gian *',required:true},{name:'colDebitAmount',label:'Cột ghi nợ *',required:true},{name:'colCounterpartyAcc',label:'Cột tài khoản đối ứng *',required:true},{name:'txnRefExtractRegex',label:'Quy tắc trích mã giao dịch *',required:true}],
  };
  const activeFields = editing ? spec.fields : [...spec.fields, ...(createExtra[masterKey] || [])];
  const recordLabel = (row: any) => String(row?.[spec.columns[0].key] ?? 'Bản ghi') + ' · ' + String(row?.id ?? '—');
  const pick = (row: any, target: HTMLButtonElement) => {
    const id = recordId(masterKey, row.id);
    if (!id || !ready) return;
    pickedButton.current = target; setSelectedId(id);
    if (window.matchMedia('(max-width: 760px)').matches) requestAnimationFrame(() => {
      detailHeading.current?.focus({preventScroll:true}); detailHeading.current?.scrollIntoView({block:'start',behavior:window.matchMedia('(prefers-reduced-motion: reduce)').matches?'auto':'smooth'});
    });
  };
  const openForm = (row?: any) => {
    if (!ready || !canWrite || busy || uncertain) return;
    if (row && (!snapshot!.rows.includes(row) || !recordId(masterKey,row.id))) return;
    const init: Record<string, any> = {};
    const fields = row ? spec.fields : [...spec.fields, ...(createExtra[masterKey] || [])];
    if (row && fields.some(f=>!Object.prototype.hasOwnProperty.call(row,f.name) || row[f.name] === undefined)) { onFlash('Bản ghi thiếu trường dữ liệu cần cập nhật; chưa thể sửa an toàn.',false); return; }
    for (const f of fields) {
      // Editing must not substitute a default over a value omitted by the server.
      init[f.name] = row ? row[f.name] : (f.type === 'checkbox' ? undefined : f.nullable && f.type!=='number' && f.type!=='date' ? null : '');
    }
    setEditing(row || null); setFormState(init); setFormError(''); setFormOpen(true);
  };
  const reviewForm = (e: React.FormEvent) => {
    e.preventDefault();
    if (!ready || !canWrite || busy || uncertain) return;
    const normalized = {...formState};
    for(const f of activeFields) if (f.type==='date' && f.nullable && normalized[f.name]==='') normalized[f.name]=null;
    const result = buildDraft(activeFields, normalized);
    if (result.error || !result.payload) { setFormError(result.error || 'Chưa đủ dữ liệu.'); return; }
    const invalid = checkMasterDraft(masterKey, result.payload, editing); if(invalid){setFormError(invalid);return;}
    const id = editing ? recordId(masterKey, editing.id) : null;
    if (editing && (!id || !snapshot!.rows.includes(editing))) { setFormError('Bản ghi đã thay đổi. Hãy tải lại.'); return; }
    setFormError('');
    setAction({kind: editing?'edit':'create',id,label:editing?recordLabel(editing):menuLabel[masterKey],payload:result.payload,scope:snapshot!.scope,generation:reqSeq.current});
  };
  const reviewSelected = (kind: 'delete' | 'rotate') => {
    if (!ready || !canWrite || !selected || busy || uncertain || (kind==='rotate' && masterKey!=='merchants')) return;
    const id = recordId(masterKey,selected.id);
    if (!id) return;
    setAction({kind,id,label:recordLabel(selected),scope:snapshot!.scope,generation:reqSeq.current});
  };
  const applyAction = async () => {
    if (!action || writeLock.current || busy || uncertain || !ready || !canWrite) return;
    const a = action;
    if (a.generation !== reqSeq.current || (a.id !== null && !snapshot!.rows.some(r=>recordId(masterKey,r.id)===a.id))) {
      setFormError('Danh mục đã thay đổi. Hãy hủy và tải lại.'); return;
    }
    writeLock.current = true; setBusy(true); setFormError('');
    let sent = false;
    try {
      if (!await freshScope(a.scope) || a.generation !== reqSeq.current) throw Error('SCOPE');
      const endpoint = spec.endpoint + (a.id===null?'':'/'+encodeURIComponent(a.id)) + (a.kind==='rotate'?'/rotate-key':'');
      const method = a.kind==='create'||a.kind==='rotate'?'POST':a.kind==='edit'?'PUT':'DELETE';
      if (!beginWriteHold(sessionStorage)) { setUncertain(true); throw Error('HOLD'); }
      sent = true;
      const result = await apiFetch<any>(endpoint,{method, noReplay:true, ...(a.payload ? {body:JSON.stringify(a.payload)} : {})});
      if (!mounted.current) return;
      const safe = await freshScope(a.scope);
      if (!mounted.current) return;
      setAction(null);setFormOpen(false);setEditing(null);
      if (!safe) { setUncertain(true); onFlash('Yêu cầu đã gửi; phiên thay đổi. Kiểm tra lại trước mọi thao tác tiếp theo.',false); setSnapshot(null); return; }
      if (!clearWriteHold(sessionStorage)) setUncertain(true);
      if (a.kind==='rotate' && typeof result?.apiKey==='string' && result.apiKey) setRevealedKey(result.apiKey);
      onFlash('Yêu cầu đã được máy chủ xác nhận.', true);
      await load();
    } catch (err: any) {
      if (!mounted.current) return;
      // No response-status-only proof of pre-mutation rejection in these endpoints.
      // Every sent failure is ambiguous until reconciliation; never clear the hold here.
      if (sent) {
        setUncertain(true); setAction(null); setFormOpen(false); setEditing(null);
        onFlash('Chưa biết kết quả trên máy chủ; không tự gửi lại. Cần đối chiếu trước khi tiếp tục.',false);
        setSnapshot(null);
      } else {
        setFormError('Phiên hoặc danh mục đã thay đổi; chưa gửi yêu cầu.');
      }
    } finally {
      writeLock.current=false;
      if (mounted.current) setBusy(false);
    }
  };

  const exportAll = async (format: 'xlsx'|'pdf') => {
    if (!ready || exportLock.current || !snapshot) throw Error('Chờ danh mục sẵn sàng.');
    const scope = snapshot.scope, gen = reqSeq.current;
    exportLock.current = true; setExportBusy(true);
    const current = async () => reqSeq.current===gen && await freshScope(scope) && reqSeq.current===gen;
    try {
      if (!await current()) throw Error('Phiên hoặc bộ lọc đã thay đổi.');
      await downloadBinary(spec.endpoint + '/export.' + format, 'minipay-' + masterKey + '.' + format, current);
    } finally {
      exportLock.current=false;
      if(mounted.current)setExportBusy(false);
    }
  };
  useVinaPageExport(ready ? {screenKey: 'pay-master:'+masterKey,title: spec.title + ' (toàn danh mục)', onExportExcel:()=>exportAll('xlsx'), onExportPdf:()=>exportAll('pdf')} : null);
  const isWorking = loading || (!valid && !error);
  const actionName = action?.kind==='create'?'Thêm bản ghi':action?.kind==='edit'?'Lưu thay đổi':action?.kind==='delete'?'Xóa bản ghi':'Cấp lại khóa API';

  return (
    <section className="pay-master-workspace" data-master={masterKey} aria-labelledby="pay-master-title">
      <header className="pmw-head">
        <div className="pmw-identity">
          <span className="pmw-index" aria-hidden="true">MP</span>
          <div><span className="pmw-eyebrow">MINIPAY / DANH MỤC ĐIỀU HÀNH</span>
            <h1 id="pay-master-title">{menuLabel[masterKey]}</h1>
            <p>{spec.title}</p>
          </div>
        </div>
        <div className="pmw-head-actions">
          <button type="button" className="btn ghost" onClick={()=>void load()} disabled={busy || exportBusy}>↻ Làm mới</button>
          <button type="button" className="btn" onClick={()=>openForm()} disabled={!ready || !canWrite || busy || uncertain}>＋ Thêm mới</button>
        </div>
      </header>
      <div className="pmw-criteria">
        <label>Tìm trong danh mục<input className="input" value={q} placeholder="Mã hoặc từ khóa…" onChange={e=>{setPage(1);setQ(e.target.value);}} /></label>
        {spec.filterOptions && <label>Phân loại<select className="select" value={filterVal} onChange={e=>{setPage(1);setFilterVal(e.target.value);}}><option value="">Tất cả</option>{spec.filterOptions.map(o=><option key={o}>{o}</option>)}</select></label>}
        <label>Số dòng<select className="select" value={pageSize} onChange={e=>{setPageSize(Number(e.target.value));setPage(1);}}>{[15,25,50].map(n=><option value={n} key={n}>{n} dòng</option>)}</select></label>
        <button type="button" className="btn gray" onClick={()=>{setQ('');setDebouncedQ('');setFilterVal('');setPage(1);}} disabled={!q&&!filterVal}>Xóa lọc</button>
      </div>
      <div className={'pmw-signal '+(error?'pmw-error':isWorking?'pmw-pending':'pmw-ready')} role="status" aria-live="polite">
        <span><i aria-hidden="true" />{error || (isWorking?'Đang tải danh mục…':snapshot!.totalCount.toLocaleString('vi-VN')+' bản ghi phù hợp')}</span>
        <span>{canWrite?'Có quyền theo phiên hiện tại':'Chỉ xem'} · Trang {page}{ready?' / '+totalPages:''}</span>
      </div>
      <div className={'pmw-progress '+(isWorking?'is-loading':'')} aria-hidden="true"><i /></div>
      {uncertain && <div className="pmw-note" role="alert">Kết quả ghi chưa xác minh. Đã khóa thao tác ghi danh mục trong phiên tab này, kể cả khi chuyển màn hình. Hãy đối chiếu với người có thẩm quyền; không tự gửi lại.</div>}
      <div className="pmw-body">
        <section className="pmw-list" aria-label="Danh sách bản ghi" aria-busy={isWorking}>
          <div className="pmw-section-title"><strong>Danh sách</strong><span>Chọn một bản ghi để xem chi tiết</span></div>
          <div className="pmw-records">
            {isWorking ? <div className="pmw-placeholder">Đang đồng bộ…</div> : error ? <div className="pmw-placeholder"><button className="btn ghost" type="button" onClick={()=>void load()}>Thử tải lại</button></div> : !rows.length ? <div className="pmw-placeholder">Không có bản ghi phù hợp.</div> :
              <ul>{rows.map(r=>{
                const id=recordId(masterKey,r.id)!;
                const active = selectedId===id;
                const statusColumn=spec.columns.find(c=>c.key===spec.filterParam);
                const secondary=spec.columns[1];
                return <li key={id}><button type="button" className={'pmw-record '+(active?'is-selected':'')} aria-pressed={active} onClick={e=>pick(r,e.currentTarget)}>
                  <span className="pmw-record-main"><strong>{displayValue(spec.columns[0],r)}</strong><span>{displayValue(secondary,r)}</span></span>
                  <span className="pmw-record-meta">{statusColumn&&statusColumn.key!==secondary.key?displayValue(statusColumn,r):r.isActive===true?'Đang hoạt động':r.isActive===false?'Ngừng hoạt động':''}<span aria-hidden="true" className="pmw-chevron">›</span></span>
                </button></li>;
              })}</ul>}
          </div>
          <footer className="pmw-pagination"><span>Trang {page} / {ready?totalPages:'—'}</span>
            <div><button type="button" className="btn gray" disabled={!ready||page<=1} onClick={()=>setPage(1)} aria-label="Trang đầu">«</button>
            <button type="button" className="btn gray" disabled={!ready||page<=1} onClick={()=>setPage(p=>p-1)}>Trước</button>
            <button type="button" className="btn gray" disabled={!ready||page>=totalPages} onClick={()=>setPage(p=>p+1)}>Sau</button>
            <button type="button" className="btn gray" disabled={!ready||page>=totalPages} onClick={()=>setPage(totalPages)} aria-label="Trang cuối">»</button></div>
          </footer>
        </section>
        <aside className={'pmw-inspector '+(selected?'has-record':'')} aria-label="Chi tiết bản ghi">
          {selected && ready ? <>
            <div className="pmw-inspector-head"><div><span className="pmw-eyebrow">BẢN GHI ĐANG XEM</span><h2 ref={detailHeading} tabIndex={-1}>{displayValue(spec.columns[0],selected)}</h2></div><button type="button" className="btn gray pmw-back" onClick={()=>{pickedButton.current?.focus();pickedButton.current?.scrollIntoView({block:'nearest'});}}>Về danh sách</button></div>
            <div className="pmw-detail" key={selectedId}><dl>{spec.columns.map(c=><div key={c.key}><dt>{c.label}</dt><dd>{displayValue(c,selected)}</dd></div>)}</dl></div>
            <div className="pmw-inspector-actions"><button className="btn ghost" type="button" onClick={()=>openForm(selected)} disabled={!canWrite||busy||uncertain}>Sửa</button>
              {masterKey==='merchants' && <button className="btn gray" type="button" onClick={()=>reviewSelected('rotate')} disabled={!canWrite||busy||uncertain}>Đổi Key</button>}
              <button className="btn danger" type="button" onClick={()=>reviewSelected('delete')} disabled={!canWrite||busy||uncertain}>Xóa</button></div>
          </> : <div className="pmw-empty-inspector"><span aria-hidden="true">◎</span><h2>Chi tiết bản ghi</h2><p>Chọn từ danh sách để đối chiếu các thuộc tính trước khi thao tác.</p></div>}
        </aside>
      </div>
      <footer className="pmw-export-note">Xuất Excel/PDF từ thanh công cụ: toàn danh mục theo phạm vi máy chủ, không phải riêng trang đang lọc.</footer>
      {popupOpen && <dialog className="pmw-dialog" ref={dialog} aria-labelledby="pmw-dialog-title" onCancel={e=>{e.preventDefault();closePopup();}}>
        <header><h2 id="pmw-dialog-title" tabIndex={-1}>{revealedKey?'Khóa mới đã được cấp':action?'Xác nhận · '+actionName:editing?'Cập nhật bản ghi':'Thêm bản ghi'}</h2><button className="btn gray" type="button" disabled={busy} onClick={closePopup}>Đóng</button></header>
        {revealedKey ? <div className="pmw-dialog-content"><p>Khóa được máy chủ trả về. Đóng cửa sổ sẽ xóa khóa khỏi phần hiển thị này.</p><label>API Key mới<input readOnly className="input" value={revealedKey} autoComplete="off" /></label></div> :
        action ? <>
          <div className="pmw-dialog-content">
            <div className="pmw-confirm"><span>THẺ XÁC NHẬN</span><h3>{actionName}</h3><p>{action.label}</p><p>Phiên đăng nhập: {session?.tenant || '—'}</p><p>{action.kind==='delete'?'Yêu cầu xóa bản ghi trên máy chủ.':action.kind==='rotate'?'Khóa cũ sẽ không còn dùng được.':'Gửi đúng dữ liệu đã xem xét vào danh mục hiện tại.'}</p></div>
            {action.payload && <dl className="pmw-review">{activeFields.map(f=><div key={f.name}><dt>{f.label}</dt><dd>{reviewValue(f,action.payload![f.name])}</dd></div>)}</dl>}
            {formError && <p role="alert" className="pmw-note">{formError}</p>}
          </div>
          <footer><button type="button" className="btn gray" disabled={busy} onClick={()=>{setAction(null);setFormError('');}}>Quay lại</button><button type="button" className={'btn '+(action.kind==='delete'?'danger':'')} disabled={busy||uncertain} onClick={()=>void applyAction()}>{busy?'Đang gửi…':'Xác nhận gửi'}</button></footer>
        </> : <form className="pmw-form" onSubmit={reviewForm}>
          <div className="pmw-dialog-content pmw-fields">
            {activeFields.map(f=><label key={f.name}>{f.label}
              {f.type==='checkbox' ? <select className="select" required value={typeof formState[f.name]==='boolean'?String(formState[f.name]):''} onChange={e=>setFormState(s=>({...s,[f.name]:e.target.value==='true'?true:e.target.value==='false'?false:undefined}))}><option value="">Chọn trạng thái</option><option value="true">Bật</option><option value="false">Tắt</option></select> :
              f.type==='select' ? <select className="select" required value={formState[f.name]??''} onChange={e=>setFormState(s=>({...s,[f.name]:e.target.value}))}><option value="">Chọn giá trị</option>{formState[f.name] && !f.options?.includes(formState[f.name]) && <option value={formState[f.name]}>{formState[f.name]} (hiện tại)</option>}{f.options?.map(o=><option key={o}>{o}</option>)}</select> :
              <input className="input" type={f.name==='accessKey'?'password':f.type||'text'} step={f.type==='number'?'any':undefined} required={f.required || f.type === 'date' && !f.nullable} value={formState[f.name]??''} onChange={e=>setFormState(s=>({...s,[f.name]:e.target.value}))} autoComplete={f.name==='accessKey'?'new-password':'off'} />}
            </label>)}
            {formError && <p className="pmw-note" role="alert">{formError}</p>}
          </div>
          <footer><button type="button" className="btn gray" onClick={closePopup}>Hủy</button><button type="submit" className="btn">Xem lại trước khi lưu</button></footer>
        </form>}
      </dialog>}
    </section>
  );
};
