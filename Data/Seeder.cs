using Microsoft.EntityFrameworkCore;
using MiniPay.Models;
using MiniPay.Services;

namespace MiniPay.Data;

public static class Seeder
{
    /// <summary>Webhook URL của merchant đọc từ biến môi trường (không hardcode host). Thiếu env → null (merchant chưa cấu hình webhook).</summary>
    private static string? WebhookTarget(string envKey)
    {
        var v = Environment.GetEnvironmentVariable(envKey);
        return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }

    public static async Task SeedAsync(AppDbContext db)
    {
        var createdNow = await db.Database.EnsureCreatedAsync();
        await VinaCore.Data.VinaEfSchemaHealer.EnsureSchemaAsync(db);
        if (!createdNow)
            await MigrateAutoAsync(db);

        var now = DateTime.Now;
        var orgId = TenantContext.DefaultOrgId;

        // 1. Settlement Schedules
        if (!await db.SettlementSchedules.AnyAsync())
        {
            db.SettlementSchedules.AddRange(
                new SettlementSchedule { ScheduleCode = "STL-T0-RT", ScheduleName = "Quyết toán Tức thì T+0", Frequency = "Realtime_T0", SettlementLagDays = 0, CutOffTime = "23:59", PayoutExecutionTime = "00:15", SkipWeekends = false, SkipVnHolidays = false, MinPayoutThresholdVnd = 50_000, AutoGenerateSettlement = true, AutoTriggerPayout = true },
                new SettlementSchedule { ScheduleCode = "STL-T1-DAILY", ScheduleName = "Quyết toán T+1 Hàng ngày", Frequency = "Daily_T1", SettlementLagDays = 1, CutOffTime = "17:00", PayoutExecutionTime = "09:30", SkipWeekends = true, SkipVnHolidays = true, MinPayoutThresholdVnd = 100_000, AutoGenerateSettlement = true, AutoTriggerPayout = false },
                new SettlementSchedule { ScheduleCode = "STL-T3-BATCH", ScheduleName = "Quyết toán T+3 Rủi ro TB", Frequency = "Batch_T3", SettlementLagDays = 3, CutOffTime = "17:00", PayoutExecutionTime = "10:00", SkipWeekends = true, SkipVnHolidays = true, MinPayoutThresholdVnd = 200_000, AutoGenerateSettlement = true, AutoTriggerPayout = false },
                new SettlementSchedule { ScheduleCode = "STL-WEEKLY", ScheduleName = "Quyết toán Theo tuần (Thứ 5)", Frequency = "Weekly", SettlementLagDays = 7, CutOffTime = "18:00", PayoutExecutionTime = "14:00", SkipWeekends = true, SkipVnHolidays = true, MinPayoutThresholdVnd = 500_000, AutoGenerateSettlement = false, AutoTriggerPayout = false }
            );
            await db.SaveChangesAsync();
        }
        var t1ScheduleId = await db.SettlementSchedules.Where(s => s.ScheduleCode == "STL-T1-DAILY").Select(s => s.Id).FirstOrDefaultAsync();

        // 2. Orgs / Merchants
        var defaultOrg = await db.Orgs.FirstOrDefaultAsync(o => o.Id == orgId);
        if (defaultOrg is null)
        {
            defaultOrg = new Org
            {
                Id = orgId,
                Name = "Doanh nghiệp Chuẩn — Thanh toán",
                ApiKey = "demo-pay",
                MerchantCode = "MC-STD-001",
                LegalName = "Công ty Cổ phần Thương mại & Dịch vụ Chuẩn VN",
                TradeName = "MiniPay Standard Merchant",
                TaxCode = "0108991234",
                BusinessLicenseNo = "0108991234-KD",
                MccCode = "5999",
                RepresentativeName = "Nguyễn Minh Quân",
                RepresentativeIdNo = "***7890",
                KybStatus = KybStatus.Verified,
                RiskTier = RiskTier.Low,
                SettlementScheduleId = t1ScheduleId,
                RollingReservePercent = 2.0m,
                ReserveHoldDays = 30,
                DailyPayInLimit = 5_000_000_000,
                DailyPayoutLimit = 2_000_000_000,
                WebhookUrl = "https://merchant.demo.vn/webhooks/minipay",
                IsActive = true
            };
            db.Orgs.Add(defaultOrg);
            await db.SaveChangesAsync();
        }
        else if (string.IsNullOrWhiteSpace(defaultOrg.MerchantCode))
        {
            defaultOrg.MerchantCode = "MC-STD-001";
            defaultOrg.LegalName = "Công ty Cổ phần Thương mại & Dịch vụ Chuẩn VN";
            defaultOrg.TradeName = "MiniPay Standard Merchant";
            defaultOrg.TaxCode = "0108991234";
            defaultOrg.BusinessLicenseNo = "0108991234-KD";
            defaultOrg.RepresentativeName = "Nguyễn Minh Quân";
            defaultOrg.RepresentativeIdNo = "***7890";
            defaultOrg.SettlementScheduleId = t1ScheduleId;
            defaultOrg.RollingReservePercent = 2.0m;
            defaultOrg.WebhookUrl ??= "https://merchant.demo.vn/webhooks/minipay";
            await db.SaveChangesAsync();
        }

        if (!await db.Orgs.AnyAsync(o => o.MerchantCode == "MC-DS-002"))
        {
            db.Orgs.AddRange(
                new Org
                {
                    Name = "DropshipOps VN Fulfillment",
                    ApiKey = "pay_dropship_demo_02",
                    MerchantCode = "MC-DS-002",
                    LegalName = "Công ty TNHH Vận hành TMĐT Dropship Việt Nam",
                    TradeName = "DropshipOps VN",
                    TaxCode = "0315678901",
                    BusinessLicenseNo = "0315678901",
                    MccCode = "5399",
                    RepresentativeName = "Trần Hoàng Anh",
                    RepresentativeIdNo = "***4412",
                    KybStatus = KybStatus.Verified,
                    RiskTier = RiskTier.Low,
                    SettlementScheduleId = t1ScheduleId,
                    RollingReservePercent = 3.0m,
                    ReserveHoldDays = 30,
                    DailyPayInLimit = 3_000_000_000,
                    DailyPayoutLimit = 1_500_000_000,
                    WebhookUrl = WebhookTarget("PAY_WEBHOOK_URL_DROPSHIP")
                },
                new Org
                {
                    Name = "Showroom Ô tô Thủ Đô",
                    ApiKey = "pay_showroom_demo_03",
                    MerchantCode = "MC-AUTO-003",
                    LegalName = "Công ty Cổ phần Dịch vụ & Phụ tùng Ô tô Thủ Đô",
                    TradeName = "Auto Thủ Đô",
                    TaxCode = "0109223344",
                    BusinessLicenseNo = "0109223344",
                    MccCode = "5511",
                    RepresentativeName = "Lê Văn Đức",
                    RepresentativeIdNo = "***9081",
                    KybStatus = KybStatus.Verified,
                    RiskTier = RiskTier.Medium,
                    SettlementScheduleId = t1ScheduleId,
                    RollingReservePercent = 5.0m,
                    ReserveHoldDays = 45,
                    DailyPayInLimit = 10_000_000_000,
                    DailyPayoutLimit = 5_000_000_000,
                    WebhookUrl = WebhookTarget("PAY_WEBHOOK_URL_SHOWROOM")
                }
            );
            await db.SaveChangesAsync();
        }

        // 3. Bank Catalog & Parsers
        if (!await db.BankCatalogAndParsers.AnyAsync())
        {
            db.BankCatalogAndParsers.AddRange(
                new BankCatalogParser { BankCode = "VCB", NapasBin = "970436", ShortName = "Vietcombank", FullNameVi = "Ngân hàng TMCP Ngoại thương Việt Nam", StatementFileFormat = "XLSX", HeaderRowIndex = 11, ColBankTxnNo = "Mã GD NH", ColTxnTime = "Ngày GD", ColCreditAmount = "Ghi có", ColDebitAmount = "Ghi nợ", ColRemark = "Nội dung", ColCounterpartyAcc = "TK đối ứng" },
                new BankCatalogParser { BankCode = "TCB", NapasBin = "970407", ShortName = "Techcombank", FullNameVi = "Ngân hàng TMCP Kỹ thương Việt Nam", StatementFileFormat = "XLSX", HeaderRowIndex = 8, ColBankTxnNo = "Reference", ColTxnTime = "Value Date", ColCreditAmount = "Credit", ColDebitAmount = "Debit", ColRemark = "Details", ColCounterpartyAcc = "Offset Account" },
                new BankCatalogParser { BankCode = "MB", NapasBin = "970422", ShortName = "MB Bank", FullNameVi = "Ngân hàng TMCP Quân đội", StatementFileFormat = "CSV", HeaderRowIndex = 6, ColBankTxnNo = "FT_CODE", ColTxnTime = "POSTING_DATE", ColCreditAmount = "CREDIT", ColDebitAmount = "DEBIT", ColRemark = "DESCRIPTION", ColCounterpartyAcc = "BEN_ACCT" },
                new BankCatalogParser { BankCode = "BIDV", NapasBin = "970418", ShortName = "BIDV", FullNameVi = "Ngân hàng TMCP Đầu tư và Phát triển Việt Nam", StatementFileFormat = "XLSX", HeaderRowIndex = 10, ColBankTxnNo = "SoThamChieu", ColTxnTime = "NgayHieuLuc", ColCreditAmount = "PhatSinhCo", ColDebitAmount = "PhatSinhNo", ColRemark = "DienGiai", ColCounterpartyAcc = "TKDoiUng" },
                new BankCatalogParser { BankCode = "ACB", NapasBin = "970416", ShortName = "ACB", FullNameVi = "Ngân hàng TMCP Á Châu", StatementFileFormat = "CSV", HeaderRowIndex = 5, ColBankTxnNo = "TxnId", ColTxnTime = "TxnDate", ColCreditAmount = "InAmount", ColDebitAmount = "OutAmount", ColRemark = "Narrative", ColCounterpartyAcc = "FromAcc" },
                new BankCatalogParser { BankCode = "VPBank", NapasBin = "970432", ShortName = "VPBank", FullNameVi = "Ngân hàng TMCP Việt Nam Thịnh Vượng", StatementFileFormat = "XLSX", HeaderRowIndex = 9, ColBankTxnNo = "TraceNo", ColTxnTime = "PostTime", ColCreditAmount = "CreditAmt", ColDebitAmount = "DebitAmt", ColRemark = "Memo", ColCounterpartyAcc = "SenderAcct" },
                new BankCatalogParser { BankCode = "TPB", NapasBin = "970423", ShortName = "TPBank", FullNameVi = "Ngân hàng TMCP Tiên Phong", StatementFileFormat = "MT940", HeaderRowIndex = 1, ColBankTxnNo = "Tag61Ref", ColTxnTime = "Tag61Date", ColCreditAmount = "Tag61C", ColDebitAmount = "Tag61D", ColRemark = "Tag86", ColCounterpartyAcc = "Tag86Acc" }
            );
            await db.SaveChangesAsync();
        }

        // 4. Bank Accounts
        if (!await db.BankAccounts.AnyAsync())
        {
            db.BankAccounts.AddRange(
                new BankAccount { OrgId = null, AccountCode = "BA-ESCROW-VCB-01", OwnerType = "PlatformEscrow", BankCode = "VCB", BankBin = "970436", AccountNumber = "0011004123456", AccountHolderName = "CTY CP TRUNG GIAN THANH TOAN MINIPAY ESCROW", BranchName = "VCB Sở Giao Dịch Hà Nội", Purpose = "Escrow", VietQrTemplate = "compact2", VerificationStatus = "PennyDropVerified", IsDefault = true },
                new BankAccount { OrgId = null, AccountCode = "BA-FEEREV-TCB-01", OwnerType = "PlatformFeeRevenue", BankCode = "TCB", BankBin = "970407", AccountNumber = "19033881122019", AccountHolderName = "CTY CP TRUNG GIAN THANH TOAN MINIPAY FEE", BranchName = "TCB Hoàn Kiếm", Purpose = "FeeRevenue", VietQrTemplate = "compact2", VerificationStatus = "PennyDropVerified", IsDefault = true },
                new BankAccount { OrgId = orgId, AccountCode = "BA-MC-VCB-001", OwnerType = "MerchantPayout", BankCode = "VCB", BankBin = "970436", AccountNumber = "0011008899776", AccountHolderName = "CONG TY CP TM DV CHUAN VN", BranchName = "VCB Thăng Long", Purpose = "Payout", VietQrTemplate = "compact2", VerificationStatus = "NapasNameMatched", IsDefault = true },
                new BankAccount { OrgId = orgId, AccountCode = "BA-MC-BIDV-002", OwnerType = "MerchantPayout", BankCode = "BIDV", BankBin = "970418", AccountNumber = "21510002345678", AccountHolderName = "CONG TY CP TM DV CHUAN VN", BranchName = "BIDV Cầu Giấy", Purpose = "Collection", VietQrTemplate = "qr_only", VerificationStatus = "PennyDropVerified", IsDefault = false }
            );
            await db.SaveChangesAsync();
        }

        // 5. Payment Channel Configs
        if (!await db.PaymentChannelConfigs.AnyAsync())
        {
            db.PaymentChannelConfigs.AddRange(
                new PaymentChannelConfig { OrgId = null, ConfigCode = "CFG-VIETQR-NAPAS", ChannelCode = "VIETQR", DisplayName = "VietQR NAPAS 24/7 (EMVCo)", MethodType = "QR", Environment = "Production", PartnerOrTmnCode = "970436-ESCROW", AccessKey = "QRIBFTTA", SecretKeyMasked = "********", EndpointUrl = "https://api.vietqr.io/v2/generate", ReturnUrl = "/api/pay/return", IpnUrl = "/api/pay/vietqr/ipn", PaymentTimeoutMinutes = 1440, MaxSingleTxAmount = 499_999_999, RoutingPriority = 1 },
                new PaymentChannelConfig { OrgId = null, ConfigCode = "CFG-VNPAY-210", ChannelCode = "VNPAY", DisplayName = "Cổng VNPay v2.1.0 (QR / ATM / Quốc tế)", MethodType = "DomesticATM", Environment = "Sandbox", PartnerOrTmnCode = "2QXUI4J4", AccessKey = "VNP-HMAC-SHA512", SecretKeyMasked = "********", EndpointUrl = "https://sandbox.vnpayment.vn/paymentv2/vpcpay.html", ReturnUrl = "/api/pay/return", IpnUrl = "/api/pay/ipn", PaymentTimeoutMinutes = 15, MaxSingleTxAmount = 200_000_000, RoutingPriority = 2 },
                new PaymentChannelConfig { OrgId = null, ConfigCode = "CFG-MOMO-V2", ChannelCode = "MOMO", DisplayName = "Ví điện tử MoMo v2", MethodType = "EWallet", Environment = "Sandbox", PartnerOrTmnCode = "MOMO", AccessKey = "F8BBA842ECF85", SecretKeyMasked = "********", EndpointUrl = "https://test-payment.momo.vn/v2/gateway/api/create", ReturnUrl = "/api/pay/momo/return", IpnUrl = "/api/pay/momo/ipn", PaymentTimeoutMinutes = 15, MaxSingleTxAmount = 50_000_000, RoutingPriority = 3 },
                new PaymentChannelConfig { OrgId = null, ConfigCode = "CFG-NAPAS-OUT", ChannelCode = "NAPAS_PAYOUT", DisplayName = "Chi hộ NAPAS 24/7 & CITAD", MethodType = "Bank247", Environment = "Production", PartnerOrTmnCode = "MINIPAY-247", AccessKey = "NP247-KEY", SecretKeyMasked = "********", EndpointUrl = "https://payout.napas.com.vn/v1/transfer", ReturnUrl = "", IpnUrl = "/api/payouts/callback", PaymentTimeoutMinutes = 5, MaxSingleTxAmount = 499_999_999, RoutingPriority = 1 }
            );
            await db.SaveChangesAsync();
        }

        // 6. MDR Fee Schedules
        if (!await db.FeeSchedules.AnyAsync())
        {
            db.FeeSchedules.AddRange(
                new FeeSchedule { FeeCode = "FEE-VQR-STD-2026", FeeName = "Biểu phí VietQR EMVCo Chuẩn", ChannelCode = "VIETQR", TxType = "PayIn", CalcMode = "Hybrid", MdrPercent = 0.550m, FixedFeeVnd = 1_100, MinFeeVnd = 1_100, MaxFeeVnd = 22_000, CostRatePercent = 0.250m, CostFixedVnd = 500, VatPercent = 10.0m, FeeBearer = "Merchant", RefundFeePolicy = "KeepFee" },
                new FeeSchedule { FeeCode = "FEE-VNP-STD-2026", FeeName = "Biểu phí VNPay ATM/QR Chuẩn", ChannelCode = "VNPAY", TxType = "PayIn", CalcMode = "Hybrid", MdrPercent = 1.150m, FixedFeeVnd = 1_650, MinFeeVnd = 2_200, MaxFeeVnd = null, CostRatePercent = 0.800m, CostFixedVnd = 800, VatPercent = 10.0m, FeeBearer = "Merchant", RefundFeePolicy = "KeepFee" },
                new FeeSchedule { FeeCode = "FEE-MOMO-STD-2026", FeeName = "Biểu phí Ví MoMo Thương mại", ChannelCode = "MOMO", TxType = "PayIn", CalcMode = "PercentageOnly", MdrPercent = 1.500m, FixedFeeVnd = 0, MinFeeVnd = 1_500, MaxFeeVnd = null, CostRatePercent = 1.050m, CostFixedVnd = 0, VatPercent = 10.0m, FeeBearer = "Merchant", RefundFeePolicy = "ReturnPartial" },
                new FeeSchedule { FeeCode = "FEE-B2B-STD-2026", FeeName = "Biểu phí Chuyển khoản B2B & COD", ChannelCode = "BANK_TRANSFER", TxType = "PayIn", CalcMode = "FixedOnly", MdrPercent = 0m, FixedFeeVnd = 5_500, MinFeeVnd = 5_500, MaxFeeVnd = 55_000, CostRatePercent = 0m, CostFixedVnd = 2_200, VatPercent = 10.0m, FeeBearer = "Merchant", RefundFeePolicy = "KeepFee" },
                new FeeSchedule { FeeCode = "FEE-PAYOUT-247", FeeName = "Phí Chi hộ Quyết toán NAPAS 24/7", ChannelCode = "NAPAS_PAYOUT", TxType = "Payout", CalcMode = "FixedOnly", MdrPercent = 0m, FixedFeeVnd = 3_300, MinFeeVnd = 3_300, MaxFeeVnd = 11_000, CostRatePercent = 0m, CostFixedVnd = 1_650, VatPercent = 10.0m, FeeBearer = "Merchant", RefundFeePolicy = "KeepFee" }
            );
            await db.SaveChangesAsync();
        }

        // 7. Reason Codes
        if (!await db.ReasonCodes.AnyAsync())
        {
            db.ReasonCodes.AddRange(
                new ReasonCode { Code = "RF-CUST-CANCEL", Category = "Refund", NetworkScheme = "Internal", TitleVi = "Khách hàng hủy đơn trước khi giao", DescriptionVi = "Hoàn tiền theo yêu cầu hủy đơn hợp lệ từ sàn/cửa hàng.", SlaResponseDays = 2, RequireEvidenceAttachment = false, RequireCheckerApproval = true, DefaultPenaltyFeeVnd = 0 },
                new ReasonCode { Code = "RF-OUT-OF-STOCK", Category = "Refund", NetworkScheme = "Internal", TitleVi = "Hết hàng / Không thể cung ứng", DescriptionVi = "Merchant hết tồn kho phụ tùng hoặc hàng hóa.", SlaResponseDays = 1, RequireEvidenceAttachment = false, RequireCheckerApproval = true, DefaultPenaltyFeeVnd = 0 },
                new ReasonCode { Code = "RF-DUPLICATE-PAY", Category = "Refund", NetworkScheme = "Domestic_NAPAS", TitleVi = "Thanh toán trùng 2 lần cùng đơn", DescriptionVi = "Khách quét QR hoặc bấm thanh toán 2 lần cho cùng OrderId.", SlaResponseDays = 1, RequireEvidenceAttachment = true, RequireCheckerApproval = true, DefaultPenaltyFeeVnd = 0 },
                new ReasonCode { Code = "CB-10.4", Category = "Chargeback", NetworkScheme = "Visa", TitleVi = "Gian lận thẻ không có mặt (CNP Fraud)", DescriptionVi = "Chủ thẻ khiếu nại giao dịch không phải do mình thực hiện. Cần hóa đơn, IP log, biên bản giao nhận.", SlaResponseDays = 5, RequireEvidenceAttachment = true, RequireCheckerApproval = true, DefaultPenaltyFeeVnd = 250_000 },
                new ReasonCode { Code = "CB-13.1", Category = "Chargeback", NetworkScheme = "Mastercard", TitleVi = "Chưa nhận được hàng hóa / dịch vụ", DescriptionVi = "Người mua báo chưa nhận được hàng. Cần cung cấp mã vận đơn ký nhận.", SlaResponseDays = 7, RequireEvidenceAttachment = true, RequireCheckerApproval = true, DefaultPenaltyFeeVnd = 250_000 },
                new ReasonCode { Code = "REC-FEE-DIFF", Category = "DiscrepancyAdjust", NetworkScheme = "Domestic_NAPAS", TitleVi = "Chênh lệch phí chuyển khoản / làm tròn", DescriptionVi = "Khách hoặc ngân hàng trừ phí chuyển tiền liên ngân hàng.", SlaResponseDays = 2, RequireEvidenceAttachment = false, RequireCheckerApproval = true, DefaultPenaltyFeeVnd = 0 }
            );
            await db.SaveChangesAsync();
        }

        // 8. Risk Rules
        if (!await db.RiskRules.AnyAsync())
        {
            db.RiskRules.AddRange(
                new RiskRule { RuleCode = "RISK-2345-PAYOUT", RuleName = "Xác thực 2FA QĐ 2345 (>= 10 triệu/lệnh)", RuleType = "SingleTxCap", TargetFlow = "Payout", ChannelFilter = "NAPAS_PAYOUT", ThresholdValue = 10_000_000, WindowMinutes = 1440, Action = "RequireMakerChecker2FA", Severity = "High", HitCount = 4 },
                new RiskRule { RuleCode = "RISK-VEL-01", RuleName = "Chặn spam khởi tạo QR > 5 lần / 5 phút", RuleType = "VelocityCount", TargetFlow = "PayIn", ChannelFilter = "ALL", ThresholdValue = 5, WindowMinutes = 5, Action = "FlagForReview", Severity = "Medium", HitCount = 2 },
                new RiskRule { RuleCode = "RISK-CAP-247", RuleName = "Chia lệnh vượt trần NAPAS 24/7 (500M)", RuleType = "SingleTxCap", TargetFlow = "Payout", ChannelFilter = "NAPAS_PAYOUT", ThresholdValue = 499_999_999, WindowMinutes = 60, Action = "RequireMakerChecker2FA", Severity = "Critical", HitCount = 1 },
                new RiskRule { RuleCode = "RISK-NIGHT-HV", RuleName = "Cảnh báo hoàn tiền giá trị cao ban đêm (> 20M)", RuleType = "NightHighValue", TargetFlow = "Refund", ChannelFilter = "ALL", ThresholdValue = 20_000_000, WindowMinutes = 360, Action = "FlagForReview", Severity = "High", HitCount = 0 }
            );
            await db.SaveChangesAsync();
        }

        // 9. Payments (18 base + 8 rich enterprise = 26)
        var seedPayments = new List<PaymentIntent>
        {
            new() { OrgId = orgId, TxnRef = "TXN-REC-202501", OrderId = "ORD-REC-101", Amount = 1_500_000, OrderInfo = "Thanh toán hợp đồng dịch vụ HD001", Status = PayStatus.SettledToBank, Provider = "vnpay", BankCode = "VCB", VnpTransactionNo = "VCB-TXN-88123", CreatedAt = now.AddDays(-12), PaidAt = now.AddDays(-12).AddMinutes(8), SettledAt = now.AddDays(-10), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-REC-202502", OrderId = "ORD-REC-102", Amount = 3_200_000, OrderInfo = "Thanh toán bảo hiểm trách nhiệm BH002", Status = PayStatus.Pending, Provider = "momo", BankCode = "MOMO", CreatedAt = now.AddDays(-10), ExpiresAt = now.AddHours(12) },
            new() { OrgId = orgId, TxnRef = "TXN-REC-202503", OrderId = "ORD-REC-103", Amount = 750_000, OrderInfo = "Thanh toán phí bảo trì hệ thống BT003", Status = PayStatus.Paid, Provider = "vnpay", BankCode = "VCB", VnpTransactionNo = "VCB-202612-018", CreatedAt = now.AddDays(-9), PaidAt = now.AddDays(-2), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202601", OrderId = "ORD-BD-2001", Amount = 4_850_000, OrderInfo = "Thanh toán bảo dưỡng 40.000km Tucson", Status = PayStatus.SettledToBank, Provider = "vnpay", BankCode = "VCB", VnpTransactionNo = "VCB-202612-001", CreatedAt = now.AddDays(-8), PaidAt = now.AddDays(-8).AddMinutes(4), SettledAt = now.AddDays(-6), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202602", OrderId = "ORD-COC-2002", Amount = 48_500_000, OrderInfo = "Đặt cọc mua xe SantaFe Calligraphy HTRAC", Status = PayStatus.SettledToBank, Provider = "bank_qr", BankCode = "TCB", VnpTransactionNo = "TCB-202612-002", CreatedAt = now.AddDays(-7), PaidAt = now.AddDays(-7).AddMinutes(12), SettledAt = now.AddDays(-5), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202603", OrderId = "ORD-BH-2003", Amount = 16_900_000, OrderInfo = "Thanh toán gói bảo hiểm vật chất 1 năm Creta", Status = PayStatus.Paid, Provider = "bank_qr", BankCode = "BIDV", VnpTransactionNo = "BIDV-202612-003", CreatedAt = now.AddDays(-6), PaidAt = now.AddDays(-6).AddMinutes(6), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202604", OrderId = "ORD-PT-2004", Amount = 2_450_000, OrderInfo = "Thay bộ má phanh gốm trước Accent", Status = PayStatus.Paid, Provider = "momo", BankCode = "MB", VnpTransactionNo = "MOMO-202612-004", CreatedAt = now.AddDays(-5), PaidAt = now.AddDays(-5).AddMinutes(2), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202605", OrderId = "ORD-BD-2005", Amount = 1_280_000, OrderInfo = "Bảo dưỡng định kỳ 10.000km Stargazer X", Status = PayStatus.Paid, Provider = "bank_qr", BankCode = "VPBank", VnpTransactionNo = "VPB-202612-005", CreatedAt = now.AddDays(-5), PaidAt = now.AddDays(-5).AddMinutes(9), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202606", OrderId = "ORD-PK-2006", Amount = 6_400_000, OrderInfo = "Lắp đặt camera hành trình & dán phim 3M", Status = PayStatus.Pending, Provider = "bank_qr", BankCode = "ACB", CreatedAt = now.AddDays(-4), ExpiresAt = now.AddHours(18) },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202607", OrderId = "ORD-COC-2007", Amount = 30_000_000, OrderInfo = "Đặt cọc mua xe Palisade Exclusive 7 chỗ", Status = PayStatus.Disputed, Provider = "vnpay", BankCode = "VCB", VnpTransactionNo = "VCB-202612-007", CreatedAt = now.AddDays(-4), PaidAt = now.AddDays(-4).AddMinutes(5), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202608", OrderId = "ORD-DV-2008", Amount = 450_000, OrderInfo = "Phí kiểm tra cân chỉnh góc đặt bánh xe Hunter", Status = PayStatus.Paid, Provider = "momo", BankCode = "MOMO", VnpTransactionNo = "MOMO-202612-008", CreatedAt = now.AddDays(-3), PaidAt = now.AddDays(-3).AddMinutes(3), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202609", OrderId = "ORD-BH-2009", Amount = 12_300_000, OrderInfo = "Gia hạn bảo hiểm thân vỏ xe Custin 1.5T", Status = PayStatus.Refunded, Provider = "vnpay", BankCode = "TCB", VnpTransactionNo = "TCB-202612-009", CreatedAt = now.AddDays(-3), PaidAt = now.AddDays(-3).AddMinutes(7), RefundedAt = now.AddDays(-2), RefundReason = "Khách hàng chuyển sang gói bảo hiểm doanh nghiệp", RefundedAmount = 12_300_000, IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202610", OrderId = "ORD-PT-2010", Amount = 3_850_000, OrderInfo = "Thay ắc quy AGM 60Ah & kiểm tra hệ thống sạc", Status = PayStatus.Paid, Provider = "bank_qr", BankCode = "BIDV", VnpTransactionNo = "BIDV-202612-010", CreatedAt = now.AddDays(-2), PaidAt = now.AddDays(-2).AddMinutes(11), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202611", OrderId = "ORD-DV-2011", Amount = 950_000, OrderInfo = "Vệ sinh kim phun buồng đốt & thay lọc gió", Status = PayStatus.Failed, Provider = "momo", BankCode = "MB", ResponseCode = "24", CreatedAt = now.AddDays(-2) },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202612", OrderId = "ORD-COC-2012", OrderInfo = "Đặt cọc giữ xe Elantra 1.6 Turbo N-Line", Amount = 20_000_000, Status = PayStatus.Paid, Provider = "bank_qr", BankCode = "VCB", VnpTransactionNo = "VCB-202612-012", CreatedAt = now.AddDays(-1), PaidAt = now.AddDays(-1).AddMinutes(15), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-201613", OrderId = "ORD-SC-2013", Amount = 8_750_000, OrderInfo = "Đồng sơn cản trước & đánh bóng toàn xe SantaFe", Status = PayStatus.Authorized, Provider = "vnpay", BankCode = "ACB", CreatedAt = now.AddHours(-18), AuthorizedAt = now.AddHours(-17), ExpiresAt = now.AddHours(6) },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202614", OrderId = "ORD-PK-2014", Amount = 5_600_000, OrderInfo = "Nâng cấp cốp điện thông minh Creta", Status = PayStatus.Refunded, Provider = "bank_qr", BankCode = "VPBank", VnpTransactionNo = "VPB-202612-014", CreatedAt = now.AddHours(-14), PaidAt = now.AddHours(-13), RefundedAt = now.AddHours(-5), RefundReason = "Hoàn tiền do đại lý hết phụ kiện tại kho", RefundedAmount = 5_600_000, IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-HYD-202615", OrderId = "ORD-DV-2015", Amount = 2_150_000, OrderInfo = "Thanh toán gói chăm sóc nội thất da & khử khuẩn", Status = PayStatus.Failed, Provider = "vnpay", BankCode = "BIDV", ResponseCode = "51", CreatedAt = now.AddHours(-6) }
        };

        var extraPayments = new List<PaymentIntent>
        {
            new() { OrgId = orgId, TxnRef = "TXN-DS-202601", OrderId = "ORD-TT-261201", Amount = 2_890_000, OrderInfo = "VietQR đơn TikTok Shop #TT261201 — Đèn màn hình LED Pro (HĐ 1C26TAA-0101)", Status = PayStatus.Paid, Provider = "vietqr", BankCode = "VCB", VnpTransactionNo = "VQR-261201-01", CreatedAt = now.AddDays(-6), PaidAt = now.AddDays(-6).AddMinutes(2), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-DS-202602", OrderId = "ORD-SP-261202", Amount = 1_450_000, OrderInfo = "VNPay đơn Shopee Mall #SP261202 — Hub USB-C 8-in-1 (HĐ 1C26TAA-0102)", Status = PayStatus.Paid, Provider = "vnpay", BankCode = "TCB", VnpTransactionNo = "VNP-261202-02", CreatedAt = now.AddDays(-5), PaidAt = now.AddDays(-5).AddMinutes(3) },
            new() { OrgId = orgId, TxnRef = "TXN-DS-202603", OrderId = "ORD-B2B-261203", Amount = 92_500_000, OrderInfo = "Chuyển khoản B2B HĐ TechCorp — 500 Bộ Quà tặng (HĐ 1C26TAA-0103)", Status = PayStatus.SettledToBank, Provider = "bank_transfer", BankCode = "BIDV", VnpTransactionNo = "BIDV-B2B-03", CreatedAt = now.AddDays(-4), PaidAt = now.AddDays(-4).AddMinutes(14), SettledAt = now.AddDays(-2), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-DS-202604", OrderId = "ORD-GHTK-COD-09", Amount = 34_800_000, OrderInfo = "Đối soát giải ngân COD GHTK kỳ 09/12 — 185 đơn TMĐT (BK-GHTK-09)", Status = PayStatus.Paid, Provider = "cod_settlement", BankCode = "MB", VnpTransactionNo = "GHTK-STL-09", CreatedAt = now.AddDays(-3), PaidAt = now.AddDays(-3).AddMinutes(5), IsReconciled = true },
            new() { OrgId = orgId, TxnRef = "TXN-DS-202605", OrderId = "ORD-MOMO-261205", Amount = 890_000, OrderInfo = "Ví MoMo đơn livestream #MM261205 — Giá đỡ màn hình (HĐ 1C26TAA-0105)", Status = PayStatus.Pending, Provider = "momo", BankCode = "MOMO", CreatedAt = now.AddDays(-2), ExpiresAt = now.AddHours(10) },
            new() { OrgId = orgId, TxnRef = "TXN-DS-202606", OrderId = "ORD-GHN-COD-12", Amount = 19_600_000, OrderInfo = "Chờ đối soát COD Giao Hàng Nhanh đợt 12 (BK-GHN-12)", Status = PayStatus.Authorized, Provider = "cod_settlement", BankCode = "VPBank", CreatedAt = now.AddDays(-1), AuthorizedAt = now.AddHours(-12), ExpiresAt = now.AddHours(24) },
            new() { OrgId = orgId, TxnRef = "TXN-DS-202607", OrderId = "ORD-TT-261207", Amount = 1_650_000, OrderInfo = "Hoàn tiền đơn TikTok #TT261207 — Khách hoàn hàng do đổi size", Status = PayStatus.PartiallyRefunded, Provider = "vietqr", BankCode = "ACB", VnpTransactionNo = "VQR-261207-07", CreatedAt = now.AddDays(-2), PaidAt = now.AddDays(-2).AddMinutes(4), RefundedAt = now.AddHours(-10), RefundReason = "Hoàn 50% theo thỏa thuận giữ sản phẩm", RefundedAmount = 825_000 },
            new() { OrgId = orgId, TxnRef = "TXN-DS-202608", OrderId = "ORD-1688-NK08", Amount = 45_000_000, OrderInfo = "Chuyển khoản ủy thác NK lô LOT-CO-2026-01 — lỗi hạn mức ngày", Status = PayStatus.Failed, Provider = "bank_transfer", BankCode = "VCB", ResponseCode = "51", CreatedAt = now.AddHours(-12) },
            new() { OrgId = orgId, TxnRef = "TXN-OVD-202601", OrderId = "ORD-B2B-OVD01", Amount = 28_500_000, OrderInfo = "Công nợ đối soát B2B Showroom Thủ Đô quá hạn T+18", Status = PayStatus.Pending, Provider = "bank_transfer", BankCode = "VCB", CreatedAt = now.AddDays(-18), ExpiresAt = now.AddDays(-15) },
            new() { OrgId = orgId, TxnRef = "TXN-OVD-202602", OrderId = "ORD-COD-OVD02", Amount = 11_400_000, OrderInfo = "Đơn thu hộ COD DropshipOps VN quá hạn T+6", Status = PayStatus.Expired, Provider = "cod_settlement", BankCode = "TCB", CreatedAt = now.AddDays(-6), ExpiresAt = now.AddDays(-4) }
        };

        var existingRefs = (await db.Payments.Where(p => p.OrgId == orgId).Select(p => p.TxnRef).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var addedPayments = false;
        foreach (var sp in seedPayments.Concat(extraPayments))
        {
            if (!existingRefs.Contains(sp.TxnRef))
            {
                var (mdr, vat, net) = await VietQrService.ComputeMdrAsync(db, orgId, sp.Provider, sp.Amount);
                sp.PlatformFeeAmount = mdr;
                sp.VatOnFeeAmount = vat;
                sp.NetAmount = net;
                sp.ReceivedAmount = sp.Status is PayStatus.Paid or PayStatus.SettledToBank or PayStatus.Refunded or PayStatus.PartiallyRefunded or PayStatus.Disputed ? sp.Amount : 0;
                sp.VietQrPayload = VietQrService.BuildEmvCoPayload("970436", "0011004123456", sp.Amount, sp.TxnRef, "MINIPAY MERCHANT");
                db.Payments.Add(sp);
                existingRefs.Add(sp.TxnRef);
                addedPayments = true;
            }
        }
        if (addedPayments) await db.SaveChangesAsync();

        var payByRef = (await db.Payments.Where(p => p.OrgId == orgId).ToListAsync())
            .GroupBy(p => p.TxnRef, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // 10. Reconcile Batches (4 batches)
        var existingBatches = (await db.ReconcileBatches.Where(b => b.OrgId == orgId).Select(b => b.BatchCode).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!existingBatches.Contains("REC-VCB-20250514-01")
            && payByRef.TryGetValue("TXN-REC-202501", out var p1)
            && payByRef.TryGetValue("TXN-REC-202502", out var p2))
        {
            var b0 = new ReconcileBatch
            {
                OrgId = orgId, BatchCode = "REC-VCB-20250514-01", BankCode = "VCB", AccountNo = "0011004123456",
                StatementDate = DateTime.Today.AddDays(-10), Note = "Sao kê tài khoản Vietcombank đợt nền tảng",
                TotalRecords = 3, MatchedCount = 1, MismatchedCount = 1, UnmatchedCount = 1,
                TotalAmount = 5_250_000, MatchedAmount = 1_500_000, Status = ReconcileStatus.Discrepant,
                CreatedAt = now.AddDays(-10), CompletedAt = now.AddDays(-10).AddHours(1)
            };
            db.ReconcileBatches.Add(b0);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                Detail(b0.Id, orgId, "VCB-TXN-88123", "TXN-REC-202501", 1_500_000, "190200889988", "0011004123456", "CT DEN ORD-REC-101 MA GD TXN-REC-202501", MatchStatus.Matched, p1.Id, 1_500_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-10)),
                Detail(b0.Id, orgId, "VCB-TXN-88124", "TXN-REC-202502", 3_000_000, "045100033221", "0011004123456", "CT HD ORD-REC-102 TXN-REC-202502 NOP THIEU", MatchStatus.AmountMismatch, p2.Id, 3_200_000, "Lệch số tiền: Sao kê 3,000,000 đ, Hệ thống 3,200,000 đ (chênh lệch: -200,000 đ).", null),
                Detail(b0.Id, orgId, "VCB-TXN-88125", "TXN-REC-99999", 750_000, "007100112233", "0011004123456", "Chuyển tiền mua phụ tùng ngoài hệ thống", MatchStatus.NotFound, null, null, "Không tìm thấy giao dịch tương ứng trong hệ thống.", null)
            );
            await db.SaveChangesAsync();
        }

        if (!existingBatches.Contains("REC-VCB-202612-01"))
        {
            var b1 = new ReconcileBatch
            {
                OrgId = orgId, BatchCode = "REC-VCB-202612-01", BankCode = "VCB", AccountNo = "0011004123456",
                StatementDate = DateTime.Today.AddDays(-2), Note = "Sao kê Vietcombank tháng 12/2026 — Đợt 1", SourceType = "XLSX", FileName = "VCB_Statement_20261206.xlsx",
                TotalRecords = 6, MatchedCount = 4, MismatchedCount = 1, UnmatchedCount = 1,
                TotalAmount = 61_650_000, MatchedAmount = 55_600_000, Status = ReconcileStatus.Discrepant,
                CreatedAt = now.AddDays(-2), CompletedAt = now.AddDays(-2).AddMinutes(25)
            };
            db.ReconcileBatches.Add(b1);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                Detail(b1.Id, orgId, "VCB-202612-001", "TXN-HYD-202601", 4_850_000, "1029384756", "0011004123456", "BD 40000km Tucson TXN-HYD-202601", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202601")?.Id, 4_850_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-2)),
                Detail(b1.Id, orgId, "VCB-202612-007", "TXN-HYD-202607", 30_000_000, "001100998877", "0011004123456", "Dat coc Palisade TXN-HYD-202607", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202607")?.Id, 30_000_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-2)),
                Detail(b1.Id, orgId, "VCB-202612-012", "TXN-HYD-202612", 20_000_000, "045100112233", "0011004123456", "Dat coc Elantra N-Line TXN-HYD-202612", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202612")?.Id, 20_000_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-2)),
                Detail(b1.Id, orgId, "VCB-202612-018", "TXN-REC-202503", 750_000, "007100556677", "0011004123456", "TT phi bao tri TXN-REC-202503", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-REC-202503")?.Id, 750_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-2)),
                Detail(b1.Id, orgId, "VCB-202612-019", "TXN-HYD-202606", 5_400_000, "002100445566", "0011004123456", "Camera hanh trinh TXN-HYD-202606", MatchStatus.AmountMismatch, payByRef.GetValueOrDefault("TXN-HYD-202606")?.Id, 6_400_000, "Lệch số tiền: Sao kê 5,400,000 đ, Hệ thống 6,400,000 đ (chênh lệch: -1,000,000 đ).", null),
                Detail(b1.Id, orgId, "VCB-202612-020", "TXN-EXT-77101", 650_000, "034100889911", "0011004123456", "Thu phi dang kiem ho khach le", MatchStatus.NotFound, null, null, "Không tìm thấy giao dịch tương ứng trong hệ thống.", null)
            );
            await db.SaveChangesAsync();
        }

        if (!existingBatches.Contains("REC-TCB-202612-02"))
        {
            var b2 = new ReconcileBatch
            {
                OrgId = orgId, BatchCode = "REC-TCB-202612-02", BankCode = "TCB", AccountNo = "19033881122019",
                StatementDate = DateTime.Today.AddDays(-1), Note = "Sao kê Techcombank tháng 12/2026 — Đợt 2", SourceType = "XLSX", FileName = "TCB_Statement_20261207.xlsx",
                TotalRecords = 5, MatchedCount = 5, MismatchedCount = 0, UnmatchedCount = 0,
                TotalAmount = 64_980_000, MatchedAmount = 64_980_000, Status = ReconcileStatus.Completed,
                CreatedAt = now.AddDays(-1), CompletedAt = now.AddDays(-1).AddMinutes(15), ApprovedBy = "approver@minipay.vn", ApprovedAt = now.AddDays(-1).AddMinutes(30)
            };
            db.ReconcileBatches.Add(b2);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                Detail(b2.Id, orgId, "TCB-202612-002", "TXN-HYD-202602", 48_500_000, "190221133445", "19033881122019", "Coc xe SantaFe Calligraphy TXN-HYD-202602", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202602")?.Id, 48_500_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1)),
                Detail(b2.Id, orgId, "TCB-202612-009", "TXN-HYD-202609", 12_300_000, "190887766554", "19033881122019", "Bao hiem than vo Custin TXN-HYD-202609", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202609")?.Id, 12_300_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1)),
                Detail(b2.Id, orgId, "TCB-202612-014", "TXN-HYD-202604", 2_450_000, "190554433221", "19033881122019", "Thay ma phanh Accent TXN-HYD-202604", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202604")?.Id, 2_450_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1)),
                Detail(b2.Id, orgId, "TCB-202612-015", "TXN-HYD-202605", 1_280_000, "190998811223", "19033881122019", "Bao duong 10000km Stargazer TXN-HYD-202605", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202605")?.Id, 1_280_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1)),
                Detail(b2.Id, orgId, "TCB-202612-016", "TXN-HYD-202608", 450_000, "190334455667", "19033881122019", "Can chinh goc dat banh xe TXN-HYD-202608", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202608")?.Id, 450_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1))
            );
            await db.SaveChangesAsync();
        }

        if (!existingBatches.Contains("REC-BIDV-202612-03"))
        {
            var b3 = new ReconcileBatch
            {
                OrgId = orgId, BatchCode = "REC-BIDV-202612-03", BankCode = "BIDV", AccountNo = "21510002345678",
                StatementDate = DateTime.Today, Note = "Sao kê BIDV tháng 12/2026 — Đợt 3", SourceType = "CSV", FileName = "BIDV_20261208.csv",
                TotalRecords = 5, MatchedCount = 3, MismatchedCount = 1, UnmatchedCount = 1,
                TotalAmount = 36_300_000, MatchedAmount = 26_350_000, Status = ReconcileStatus.Discrepant,
                CreatedAt = now.AddHours(-5), CompletedAt = now.AddHours(-4)
            };
            db.ReconcileBatches.Add(b3);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                Detail(b3.Id, orgId, "BIDV-202612-003", "TXN-HYD-202603", 16_900_000, "215100098765", "21510002345678", "Bao hiem vat chat Creta TXN-HYD-202603", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202603")?.Id, 16_900_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddHours(-4)),
                Detail(b3.Id, orgId, "BIDV-202612-010", "TXN-HYD-202610", 3_850_000, "215100076543", "21510002345678", "Thay ac quy AGM TXN-HYD-202610", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202610")?.Id, 3_850_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddHours(-4)),
                Detail(b3.Id, orgId, "BIDV-202612-014", "TXN-HYD-202614", 5_600_000, "215100054321", "21510002345678", "Cop dien Creta TXN-HYD-202614", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202614")?.Id, 5_600_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddHours(-4)),
                Detail(b3.Id, orgId, "BIDV-202612-021", "TXN-HYD-201613", 8_500_000, "215100011223", "21510002345678", "Dong son SantaFe TXN-HYD-201613", MatchStatus.AmountMismatch, payByRef.GetValueOrDefault("TXN-HYD-201613")?.Id, 8_750_000, "Lệch số tiền: Sao kê 8,500,000 đ, Hệ thống 8,750,000 đ (chênh lệch: -250,000 đ).", null),
                Detail(b3.Id, orgId, "BIDV-202612-022", "TXN-EXT-88205", 1_450_000, "215100033445", "21510002345678", "Chuyen khoan nham tai khoan xuong dich vu", MatchStatus.NotFound, null, null, "Không tìm thấy giao dịch tương ứng trong hệ thống.", null)
            );
            await db.SaveChangesAsync();
        }

        if (!existingBatches.Contains("REC-VIETQR-202612-04"))
        {
            var b4 = new ReconcileBatch
            {
                OrgId = orgId, BatchCode = "REC-VIETQR-202612-04", BankCode = "MB", AccountNo = "888866669999",
                StatementDate = DateTime.Today, Note = "Đối soát VietQR TMĐT & Giải ngân COD GHTK tháng 12/2026", SourceType = "API", FileName = "MB_OpenBank_20261208.json",
                TotalRecords = 4, MatchedCount = 3, MismatchedCount = 0, UnmatchedCount = 1,
                TotalAmount = 132_140_000, MatchedAmount = 130_190_000, Status = ReconcileStatus.Discrepant,
                CreatedAt = now.AddHours(-3), CompletedAt = now.AddHours(-2)
            };
            db.ReconcileBatches.Add(b4);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                Detail(b4.Id, orgId, "VQR-261201-01", "TXN-DS-202601", 2_890_000, "102200334455", "888866669999", "VietQR TikTok ORD-TT-261201 TXN-DS-202601", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-DS-202601")?.Id, 2_890_000, "Khớp chuẩn VietQR và mã đơn.", now.AddHours(-2)),
                Detail(b4.Id, orgId, "BIDV-B2B-03", "TXN-DS-202603", 92_500_000, "215100088990", "888866669999", "CK B2B TechCorp TXN-DS-202603", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-DS-202603")?.Id, 92_500_000, "Khớp chuẩn giao dịch B2B.", now.AddHours(-2)),
                Detail(b4.Id, orgId, "GHTK-STL-09", "TXN-DS-202604", 34_800_000, "190331122001", "888866669999", "GHTK giai ngan COD ky 09 TXN-DS-202604", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-DS-202604")?.Id, 34_800_000, "Khớp bảng kê COD GHTK.", now.AddHours(-2)),
                Detail(b4.Id, orgId, "MB-COD-9901", "TXN-GHN-EXTRA", 1_950_000, "034100778899", "888866669999", "Tien thu ho don ngoai ky", MatchStatus.NotFound, null, null, "Chưa có PaymentIntent tương ứng.", null)
            );
            await db.SaveChangesAsync();
        }

        // 11. Refund Requests (Requested -> Approved -> Refunded)
        if (!await db.RefundRequests.AnyAsync())
        {
            var r1 = payByRef.GetValueOrDefault("TXN-HYD-202609");
            var r2 = payByRef.GetValueOrDefault("TXN-HYD-202614");
            var r3 = payByRef.GetValueOrDefault("TXN-DS-202607");
            var r4 = payByRef.GetValueOrDefault("TXN-HYD-202603");
            var r5 = payByRef.GetValueOrDefault("TXN-DS-202602");

            if (r1 != null && r2 != null && r3 != null && r4 != null && r5 != null)
            {
                db.RefundRequests.AddRange(
                    new RefundRequest { OrgId = orgId, PaymentIntentId = r1.Id, RefundCode = "RF-202612-001", RefundType = "Full", Amount = 12_300_000, ReasonCode = "RF-CUST-CANCEL", ReasonNote = "Khách hàng chuyển sang gói bảo hiểm doanh nghiệp", RefundChannel = "Gateway", Status = RefundStatus.Refunded, GatewayRefundRef = "VNP-RF-9901", MakerUser = "operator@minipay.vn", CheckerUser = "approver@minipay.vn", CreatedAt = now.AddDays(-2), ApprovedAt = now.AddDays(-2).AddMinutes(12), CompletedAt = now.AddDays(-2).AddMinutes(15) },
                    new RefundRequest { OrgId = orgId, PaymentIntentId = r2.Id, RefundCode = "RF-202612-002", RefundType = "Full", Amount = 5_600_000, ReasonCode = "RF-OUT-OF-STOCK", ReasonNote = "Hoàn tiền do đại lý hết phụ kiện cốp điện tại kho", RefundChannel = "Payout247", TargetBankCode = "VPBank", TargetAccountNo = "1239988776", Status = RefundStatus.Refunded, GatewayRefundRef = "NP247-RF-002", MakerUser = "operator@minipay.vn", CheckerUser = "approver@minipay.vn", CreatedAt = now.AddHours(-8), ApprovedAt = now.AddHours(-6), CompletedAt = now.AddHours(-5) },
                    new RefundRequest { OrgId = orgId, PaymentIntentId = r3.Id, RefundCode = "RF-202612-003", RefundType = "Partial", Amount = 825_000, ReasonCode = "RF-CUST-CANCEL", ReasonNote = "Hoàn một phần 50% đơn TikTok #TT261207", RefundChannel = "Payout247", TargetBankCode = "ACB", TargetAccountNo = "8811223344", Status = RefundStatus.Refunded, GatewayRefundRef = "NP247-RF-003", MakerUser = "operator@minipay.vn", CheckerUser = "approver@minipay.vn", CreatedAt = now.AddHours(-12), ApprovedAt = now.AddHours(-11), CompletedAt = now.AddHours(-10) },
                    new RefundRequest { OrgId = orgId, PaymentIntentId = r4.Id, RefundCode = "RF-202612-004", RefundType = "Partial", Amount = 2_500_000, ReasonCode = "RF-DUPLICATE-PAY", ReasonNote = "Hoàn phần phí bảo hiểm điều chỉnh theo phụ lục", RefundChannel = "Payout247", TargetBankCode = "BIDV", TargetAccountNo = "215100098765", Status = RefundStatus.Approved, MakerUser = "operator@minipay.vn", CheckerUser = "approver@minipay.vn", CreatedAt = now.AddHours(-4), ApprovedAt = now.AddHours(-2) },
                    new RefundRequest { OrgId = orgId, PaymentIntentId = r5.Id, RefundCode = "RF-202612-005", RefundType = "Full", Amount = 1_450_000, ReasonCode = "RF-CUST-CANCEL", ReasonNote = "Khách trả hàng Hub USB-C qua Shopee Mall", RefundChannel = "Gateway", Status = RefundStatus.Requested, MakerUser = "operator@minipay.vn", CreatedAt = now.AddHours(-1) }
                );
                await db.SaveChangesAsync();
            }
        }

        // 12. Chargeback / Dispute Cases
        if (!await db.ChargebackCases.AnyAsync())
        {
            var cb1 = payByRef.GetValueOrDefault("TXN-HYD-202607");
            var cb2 = payByRef.GetValueOrDefault("TXN-HYD-202612");
            if (cb1 != null && cb2 != null)
            {
                db.ChargebackCases.AddRange(
                    new ChargebackCase
                    {
                        OrgId = orgId, PaymentIntentId = cb1.Id, CaseCode = "CB-202612-001", NetworkCaseRef = "VNP-DISP-88412",
                        ReasonCode = "CB-10.4", DisputeAmount = 30_000_000, PenaltyFeeAmount = 250_000,
                        Status = ChargebackStatus.EvidenceRequested,
                        EvidenceSummary = "Đã yêu cầu showroom nộp hợp đồng đặt cọc có chữ ký + CCCD chủ thẻ.",
                        SlaDeadlineAt = now.AddDays(3), OpenedAt = now.AddDays(-1)
                    },
                    new ChargebackCase
                    {
                        OrgId = orgId, PaymentIntentId = cb2.Id, CaseCode = "CB-202612-002", NetworkCaseRef = "VCB-DISP-77120",
                        ReasonCode = "CB-13.1", DisputeAmount = 5_000_000, PenaltyFeeAmount = 250_000,
                        Status = ChargebackStatus.Won,
                        EvidenceSummary = "Đã nộp biên bản bàn giao xe & xác nhận giao dịch OTP.",
                        SlaDeadlineAt = now.AddDays(-1), OpenedAt = now.AddDays(-5), SubmittedAt = now.AddDays(-3), ResolvedAt = now.AddDays(-1),
                        ResolutionNote = "Ngân hàng phát hành chấp nhận chứng từ — giải tỏa DisputeHold."
                    }
                );
                await db.SaveChangesAsync();
            }
        }

        // 13. Settlement Batches & Payout Orders
        if (!await db.SettlementBatches.AnyAsync())
        {
            var sb1 = new SettlementBatch
            {
                OrgId = orgId, SettlementCode = "STL-20261206-001",
                PeriodFrom = now.AddDays(-12), PeriodTo = now.AddDays(-4), CutOffAt = now.AddDays(-4),
                TxCount = 4, GrossAmount = 147_350_000, MdrFeeTotal = 812_450, VatTotal = 81_245,
                RefundDeducted = 0, ChargebackDeducted = 0, ReserveHeld = 2_947_000, ReserveReleased = 0, AdjustmentAmount = 0,
                NetPayoutAmount = 143_509_305, Status = SettlementBatchStatus.Settled,
                MakerUser = "accountant@minipay.vn", CheckerUser = "approver@minipay.vn",
                CreatedAt = now.AddDays(-4), ApprovedAt = now.AddDays(-3), SettledAt = now.AddDays(-2)
            };
            var sb2 = new SettlementBatch
            {
                OrgId = orgId, SettlementCode = "STL-20261208-002",
                PeriodFrom = now.AddDays(-4), PeriodTo = now, CutOffAt = now,
                TxCount = 5, GrossAmount = 61_440_000, MdrFeeTotal = 492_100, VatTotal = 49_210,
                RefundDeducted = 825_000, ChargebackDeducted = 0, ReserveHeld = 1_228_800, ReserveReleased = 0, AdjustmentAmount = 0,
                NetPayoutAmount = 58_844_890, Status = SettlementBatchStatus.PendingReview,
                MakerUser = "accountant@minipay.vn", CreatedAt = now.AddHours(-2)
            };
            db.SettlementBatches.AddRange(sb1, sb2);
            await db.SaveChangesAsync();

            var po1 = new PayoutOrder
            {
                OrgId = orgId, SettlementBatchId = sb1.Id, PayoutCode = "PO-20261206-001", PayoutType = "Settlement",
                Amount = 143_509_305, FeeAmount = 3_300, DestBankCode = "VCB", DestBankBin = "970436",
                DestAccountNo = "0011008899776", DestAccountName = "CONG TY CP TM DV CHUAN VN",
                Remark = "MINIPAY QUYET TOAN KY STL-20261206-001", Channel = "NAPAS247", BankTraceNo = "NP247-998811",
                Status = PayoutStatus.Succeeded, RequiresTwoFactor = true, MakerUser = "accountant@minipay.vn",
                CheckerUser = "approver@minipay.vn", CreatedAt = now.AddDays(-3), ApprovedAt = now.AddDays(-3), ExecutedAt = now.AddDays(-2)
            };
            db.PayoutOrders.Add(po1);
            await db.SaveChangesAsync();
            sb1.PayoutOrderId = po1.Id;
            await db.SaveChangesAsync();
        }

        // 14. Double-Entry Ledger Accounts & Initial Entries
        if (!await db.LedgerAccounts.AnyAsync())
        {
            await VietQrService.PostLedgerAsync(db, orgId, LedgerBucket.EscrowAsset, "Credit", 252_640_000, "SettlementSeed", "INIT-01", "Tổng tài sản tài khoản đảm bảo Escrow VCB/TCB");
            await VietQrService.PostLedgerAsync(db, orgId, LedgerBucket.Available, "Credit", 58_844_890, "SettlementSeed", "INIT-02", "Số dư khả dụng chờ quyết toán kỳ STL-20261208-002");
            await VietQrService.PostLedgerAsync(db, orgId, LedgerBucket.PendingUnreconciled, "Credit", 28_350_000, "SettlementSeed", "INIT-03", "Giao dịch đã thu / ủy quyền đang chờ đối soát sao kê");
            await VietQrService.PostLedgerAsync(db, orgId, LedgerBucket.RollingReserve, "Credit", 2_947_000, "SettlementSeed", "INIT-04", "Quỹ ký quỹ dự phòng Rolling Reserve (30 ngày)");
            await VietQrService.PostLedgerAsync(db, orgId, LedgerBucket.DisputeHold, "Credit", 30_000_000, "ChargebackCase", "CB-202612-001", "Phong tỏa tạm thời tranh chấp TXN-HYD-202607");
            await VietQrService.PostLedgerAsync(db, orgId, LedgerBucket.PlatformFeeRevenue, "Credit", 1_435_005, "FeeRevenue", "INIT-05", "Doanh thu phí dịch vụ MDR + VAT của cổng thanh toán");
            await db.SaveChangesAsync();
        }

        // 15. Wave 2-3: Split Payout Rules & Marketplace Disbursements
        if (!await db.SplitPayoutRules.AnyAsync())
        {
            db.SplitPayoutRules.AddRange(
                new SplitPayoutRule { OrgId = orgId, RuleCode = "SPL-DROPSHIP-85", RuleName = "Sàn TMĐT Dropship (85% Merchant / 13.5% NCC / 1.5% Phí)", ChannelFilter = "VIETQR", PlatformFeePct = 1.5m, PrimaryMerchantPct = 85.0m, PartnerCode = "NCC-KHO-HN", PartnerName = "Tổng kho Gia dụng & Công nghệ VN", PartnerBankCode = "TCB", PartnerBankBin = "970407", PartnerAccountNo = "19036677889901", PartnerAccountName = "TONG KHO GIA DUNG CONG NGHE VN", PartnerSharePct = 13.5m, AutoExecuteOnSettlement = true },
                new SplitPayoutRule { OrgId = orgId, RuleCode = "SPL-SHOWROOM-90", RuleName = "Hợp tác Bảo hiểm / Phụ kiện Showroom (90% / 8% / 2%)", ChannelFilter = "VNPAY", PlatformFeePct = 2.0m, PrimaryMerchantPct = 90.0m, PartnerCode = "INS-BAOVIET", PartnerName = "Đối tác Bảo hiểm Ô tô Liên kết", PartnerBankCode = "BIDV", PartnerBankBin = "970418", PartnerAccountNo = "21510004455667", PartnerAccountName = "BAO HIEM LIEN KET AUTO VN", PartnerSharePct = 8.0m, AutoExecuteOnSettlement = true },
                new SplitPayoutRule { OrgId = orgId, RuleCode = "SPL-AFFILIATE-78", RuleName = "Livestream TikTok KOC Affiliate (78% / 20% KOC / 2% Phí)", ChannelFilter = "MOMO", PlatformFeePct = 2.0m, PrimaryMerchantPct = 78.0m, PartnerCode = "KOC-MCN-01", PartnerName = "MCN Partner TikTok Shop Official", PartnerBankCode = "MB", PartnerBankBin = "970422", PartnerAccountNo = "8888123456789", PartnerAccountName = "MCN TIKTOK OFFICIAL VN", PartnerSharePct = 20.0m, AutoExecuteOnSettlement = false }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.SplitDisbursements.AnyAsync())
        {
            db.SplitDisbursements.AddRange(
                new SplitDisbursement { OrgId = orgId, SplitBatchCode = "SPB-20261206-01", RuleCode = "SPL-DROPSHIP-85", SourceRefType = "SettlementBatch", SourceRefCode = "STL-20261206-001", GrossAmount = 92_500_000, PlatformFeeAmount = 1_387_500, PrimaryMerchantAmount = 78_625_000, PartnerShareAmount = 12_487_500, PartnerName = "Tổng kho Gia dụng & Công nghệ VN", Status = "Disbursed", CreatedBy = "accountant@minipay.vn", CreatedAt = now.AddDays(-2), DisbursedAt = now.AddDays(-2).AddMinutes(10) },
                new SplitDisbursement { OrgId = orgId, SplitBatchCode = "SPB-20261207-02", RuleCode = "SPL-SHOWROOM-90", SourceRefType = "PaymentIntent", SourceRefCode = "TXN-HYD-202603", GrossAmount = 16_900_000, PlatformFeeAmount = 338_000, PrimaryMerchantAmount = 15_210_000, PartnerShareAmount = 1_352_000, PartnerName = "Đối tác Bảo hiểm Ô tô Liên kết", Status = "Disbursed", CreatedBy = "accountant@minipay.vn", CreatedAt = now.AddDays(-1), DisbursedAt = now.AddDays(-1).AddMinutes(5) },
                new SplitDisbursement { OrgId = orgId, SplitBatchCode = "SPB-20261208-03", RuleCode = "SPL-AFFILIATE-78", SourceRefType = "PaymentIntent", SourceRefCode = "TXN-DS-202601", GrossAmount = 2_890_000, PlatformFeeAmount = 57_800, PrimaryMerchantAmount = 2_254_200, PartnerShareAmount = 578_000, PartnerName = "MCN Partner TikTok Shop Official", Status = "Calculated", CreatedBy = "operator@minipay.vn", CreatedAt = now.AddHours(-3) }
            );
            await db.SaveChangesAsync();
        }

        // 16. Rolling Reserve Holds
        if (!await db.RollingReserveHolds.AnyAsync())
        {
            db.RollingReserveHolds.AddRange(
                new RollingReserveHold { OrgId = orgId, HoldCode = "RES-202611-001", SettlementBatchCode = "STL-20261105-000", HoldAmount = 1_850_000, ReservePercent = 2.0m, HoldDays = 30, ReleaseDueAt = now.AddDays(-2), Status = "Matured", CreatedAt = now.AddDays(-32) },
                new RollingReserveHold { OrgId = orgId, HoldCode = "RES-202612-001", SettlementBatchCode = "STL-20261206-001", HoldAmount = 2_947_000, ReservePercent = 2.0m, HoldDays = 30, ReleaseDueAt = now.AddDays(26), Status = "Held", CreatedAt = now.AddDays(-4) },
                new RollingReserveHold { OrgId = orgId, HoldCode = "RES-202610-009", SettlementBatchCode = "STL-20261015-001", HoldAmount = 1_420_000, ReservePercent = 2.0m, HoldDays = 30, ReleaseDueAt = now.AddDays(-20), Status = "Released", ReleasedAt = now.AddDays(-19), ReleasedBy = "approver@minipay.vn", JournalBatchId = "JRN-RES-1015", CreatedAt = now.AddDays(-50) }
            );
            await db.SaveChangesAsync();
        }

        // 17. Outbound Webhook Delivery Logs
        if (!await db.OutboundWebhookLogs.AnyAsync())
        {
            db.OutboundWebhookLogs.AddRange(
                new OutboundWebhookLog { OrgId = orgId, EventCode = "WH-20261208-001", EventType = "payment.paid", RefId = "TXN-HYD-202601", TargetUrl = WebhookTarget("PAY_WEBHOOK_URL_SHOWROOM") ?? "", PayloadJson = "{\"event\":\"payment.paid\",\"txnRef\":\"TXN-HYD-202601\",\"amount\":4850000,\"status\":\"Paid\"}", Signature = "sha256=9f4a21c8e70422b18d3e81c92a4f50d9f1b2c3d4e5f60718293a4b5c6d7e8f90", AttemptCount = 1, MaxAttempts = 5, Status = "Delivered", HttpStatusCode = 200, LatencyMs = 42, ResponseBody = "{\"received\":true}", CreatedAt = now.AddHours(-12), LastAttemptAt = now.AddHours(-12) },
                new OutboundWebhookLog { OrgId = orgId, EventCode = "WH-20261208-002", EventType = "payout.succeeded", RefId = "PO-20261206-001", TargetUrl = WebhookTarget("PAY_WEBHOOK_URL_DROPSHIP") ?? "", PayloadJson = "{\"event\":\"payout.succeeded\",\"payoutCode\":\"PO-20261206-001\",\"amount\":143509305}", Signature = "sha256=4b882a7c12d9e0f44123abcd5678ef901234abcd5678ef901234abcd5678ef90", AttemptCount = 3, MaxAttempts = 5, Status = "Retrying", HttpStatusCode = 504, LatencyMs = 5012, ResponseBody = "Gateway Timeout (504)", NextRetryAt = now.AddMinutes(10), CreatedAt = now.AddHours(-2), LastAttemptAt = now.AddMinutes(-5) },
                new OutboundWebhookLog { OrgId = orgId, EventCode = "WH-20261208-003", EventType = "refund.completed", RefId = "RF-202612-002", TargetUrl = "https://merchant.demo.vn/webhooks/minipay", PayloadJson = "{\"event\":\"refund.completed\",\"refundCode\":\"RF-202612-002\",\"amount\":5600000}", Signature = "sha256=7c11e39a00bb44112233445566778899aabbccddeeff00112233445566778899", AttemptCount = 2, MaxAttempts = 5, Status = "Failed", HttpStatusCode = 500, LatencyMs = 310, ResponseBody = "{\"error\":\"downstream db busy\"}", NextRetryAt = now.AddMinutes(2), CreatedAt = now.AddHours(-4), LastAttemptAt = now.AddMinutes(-18) },
                new OutboundWebhookLog { OrgId = orgId, EventCode = "WH-20261208-004", EventType = "chargeback.opened", RefId = "CB-202612-001", TargetUrl = "https://merchant.demo.vn/webhooks/minipay", PayloadJson = "{\"event\":\"chargeback.opened\",\"caseCode\":\"CB-202612-001\",\"disputeAmount\":30000000}", Signature = "sha256=1a2b3c4d5e6f708192a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e7f809", AttemptCount = 1, MaxAttempts = 5, Status = "Delivered", HttpStatusCode = 200, LatencyMs = 65, ResponseBody = "{\"ok\":true}", CreatedAt = now.AddDays(-1), LastAttemptAt = now.AddDays(-1) }
            );
            await db.SaveChangesAsync();
        }

        // 18. Bank Fee Audit Items & Chargeback Evidences
        if (!await db.BankFeeAuditItems.AnyAsync())
        {
            db.BankFeeAuditItems.AddRange(
                new BankFeeAuditItem { OrgId = orgId, AuditCode = "AUD-FEE-001", PaymentTxnRef = "TXN-HYD-202601", BankCode = "VCB", ChannelCode = "VNPAY", TxAmount = 4_850_000, ExpectedFeeVnd = 57_425, ExpectedCogsVnd = 39_600, ActualChargedFeeVnd = 57_425, VarianceVnd = 0, AuditStatus = "Matched", Note = "Phí thu hộ VNPay khớp biểu phí FEE-VNP-STD-2026", AuditedAt = now.AddDays(-1) },
                new BankFeeAuditItem { OrgId = orgId, AuditCode = "AUD-FEE-002", PaymentTxnRef = "TXN-HYD-202602", BankCode = "TCB", ChannelCode = "VIETQR", TxAmount = 48_500_000, ExpectedFeeVnd = 22_000, ExpectedCogsVnd = 12_500, ActualChargedFeeVnd = 48_500, VarianceVnd = 26_500, AuditStatus = "Overcharged", Note = "Cảnh báo: Techcombank tính vượt trần 22,000đ gói FEE-VQR-STD-2026 (+26,500đ)", AuditedAt = now.AddHours(-12) },
                new BankFeeAuditItem { OrgId = orgId, AuditCode = "AUD-FEE-003", PaymentTxnRef = "TXN-DS-202603", BankCode = "BIDV", ChannelCode = "BANK_TRANSFER", TxAmount = 92_500_000, ExpectedFeeVnd = 5_500, ExpectedCogsVnd = 2_200, ActualChargedFeeVnd = 11_000, VarianceVnd = 5_500, AuditStatus = "Overcharged", Note = "Phí chuyển khoản B2B tính gấp đôi mức cố định 5,500đ", AuditedAt = now.AddHours(-6) },
                new BankFeeAuditItem { OrgId = orgId, AuditCode = "AUD-FEE-004", PaymentTxnRef = "TXN-DS-202601", BankCode = "VCB", ChannelCode = "VIETQR", TxAmount = 2_890_000, ExpectedFeeVnd = 16_995, ExpectedCogsVnd = 7_725, ActualChargedFeeVnd = 16_995, VarianceVnd = 0, AuditStatus = "Matched", Note = "Phí VietQR EMVCo khớp 100%", AuditedAt = now.AddHours(-4) }
            );
            await db.SaveChangesAsync();
        }

        if (!await db.ChargebackEvidences.AnyAsync())
        {
            var cbList = await db.ChargebackCases.OrderBy(c => c.Id).ToListAsync();
            if (cbList.Count > 0)
            {
                db.ChargebackEvidences.AddRange(
                    new ChargebackEvidence { OrgId = orgId, ChargebackCaseId = cbList[0].Id, EvidenceCode = "EVD-202612-001", DocumentType = "Contract", FileName = "HopDongDatCoc_Palisade_ORD2007.pdf", Summary = "Hợp đồng đặt cọc xe Palisade có chữ ký tươi khách hàng & dấu Showroom", UploadedBy = "risk@minipay.vn", UploadedAt = now.AddHours(-18) },
                    new ChargebackEvidence { OrgId = orgId, ChargebackCaseId = cbList[0].Id, EvidenceCode = "EVD-202612-002", DocumentType = "InvoiceTT78", FileName = "HoaDonTT78_1C26TAA_0207.xml", Summary = "Hóa đơn điện tử TT78 2.1.0 đã cấp mã CQT khớp số tiền 30,000,000đ", UploadedBy = "accountant@minipay.vn", UploadedAt = now.AddHours(-12) }
                );
                if (cbList.Count > 1)
                {
                    db.ChargebackEvidences.Add(
                        new ChargebackEvidence { OrgId = orgId, ChargebackCaseId = cbList[1].Id, EvidenceCode = "EVD-202612-003", DocumentType = "DeliveryPOD", FileName = "BienBanBanGiao_Elantra_ORD2012.pdf", Summary = "Biên bản bàn giao kèm xác thực OTP thành công", UploadedBy = "risk@minipay.vn", UploadedAt = now.AddDays(-3) }
                    );
                }
                await db.SaveChangesAsync();
            }
        }

        // 15. Automated Dunning Rules (4 stages) & 5 initial execution logs
        var existingDunningRules = (await db.DunningRules.Where(r => r.OrgId == orgId).Select(r => r.RuleCode).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var seedRules = new[]
        {
            new DunningRule
            {
                OrgId = orgId, RuleCode = "DUN-STAGE-1", StageNo = 1,
                StageLabel = "STAGE1 T+1..3 Nhắc tự động + PayLink",
                MinOverdueDays = 1, MaxOverdueDays = 3, Channel = "Email", LateFeePct = 0m,
                AutoPaymentLink = true, EscalateAction = "Gửi email nhắc thanh toán tự động kèm VietQR/PayLink", IsEnabled = true
            },
            new DunningRule
            {
                OrgId = orgId, RuleCode = "DUN-STAGE-2", StageNo = 2,
                StageLabel = "STAGE2 T+4..7 ZNS/Email nhắc hạn",
                MinOverdueDays = 4, MaxOverdueDays = 7, Channel = "Zalo", LateFeePct = 0.50m,
                AutoPaymentLink = true, EscalateAction = "Gửi Zalo ZNS + Email nhắc nợ quá hạn đợt 2 kèm PayLink", IsEnabled = true
            },
            new DunningRule
            {
                OrgId = orgId, RuleCode = "DUN-STAGE-3", StageNo = 3,
                StageLabel = "STAGE3 T+8..14 Áp phí trễ & cảnh báo tạm ngưng",
                MinOverdueDays = 8, MaxOverdueDays = 14, Channel = "Sms", LateFeePct = 1.50m,
                AutoPaymentLink = true, EscalateAction = "Áp phí phạt trễ hạn 1.5% & gửi SMS cảnh báo tạm ngưng giải ngân", IsEnabled = true
            },
            new DunningRule
            {
                OrgId = orgId, RuleCode = "DUN-STAGE-4", StageNo = 4,
                StageLabel = "STAGE4 T+15+ Chuyển pháp chế / phong tỏa đối soát",
                MinOverdueDays = 15, MaxOverdueDays = null, Channel = "Webhook", LateFeePct = 3.00m,
                AutoPaymentLink = false, EscalateAction = "Chuyển hồ sơ pháp chế & kích hoạt webhook phong tỏa đối soát", IsEnabled = true
            }
        };

        var addedRules = false;
        foreach (var r in seedRules)
        {
            if (!existingDunningRules.Contains(r.RuleCode))
            {
                db.DunningRules.Add(r);
                addedRules = true;
            }
        }
        if (addedRules) await db.SaveChangesAsync();

        if (!await db.DunningExecutionLogs.AnyAsync(l => l.OrgId == orgId))
        {
            var utcNow = DateTime.UtcNow;
            db.DunningExecutionLogs.AddRange(
                new DunningExecutionLog
                {
                    OrgId = orgId, RuleCode = "DUN-STAGE-1", StageNo = 1,
                    InvoiceRef = "INV-2026-0701", MerchantName = "Công ty TNHH An Phát Logistics",
                    PrincipalAmount = 4_200_000, LateFeeAmount = 0, DaysOverdue = 2, Channel = "Email",
                    PaymentLinkUrl = "/payments?vietqr=INV-2026-0701&amount=4200000&stage=1",
                    Status = "Settled", Note = "Khách hàng đã thanh toán qua PayLink sau nhắc đợt 1",
                    ExecutedAtUtc = utcNow.AddDays(-9)
                },
                new DunningExecutionLog
                {
                    OrgId = orgId, RuleCode = "DUN-STAGE-2", StageNo = 2,
                    InvoiceRef = "INV-2026-0708", MerchantName = "Showroom Ô tô Thủ Đô",
                    PrincipalAmount = 15_600_000, LateFeeAmount = 78_000, DaysOverdue = 5, Channel = "Zalo",
                    PaymentLinkUrl = "/payments?vietqr=INV-2026-0708&amount=15678000&stage=2",
                    Status = "Settled", Note = "Đã tất toán đủ gốc + phí trễ hạn 0.5% qua VietQR",
                    ExecutedAtUtc = utcNow.AddDays(-6)
                },
                new DunningExecutionLog
                {
                    OrgId = orgId, RuleCode = "DUN-STAGE-4", StageNo = 4,
                    InvoiceRef = "INV-2026-0692", MerchantName = "Công ty CP Thương mại Nam Việt",
                    PrincipalAmount = 42_000_000, LateFeeAmount = 1_260_000, DaysOverdue = 19, Channel = "Webhook",
                    PaymentLinkUrl = "",
                    Status = "Escalated", Note = "Đã chuyển hồ sơ pháp chế & phong tỏa ví đối soát",
                    ExecutedAtUtc = utcNow.AddDays(-3)
                },
                new DunningExecutionLog
                {
                    OrgId = orgId, RuleCode = "DUN-STAGE-1", StageNo = 1,
                    InvoiceRef = "TXN-REC-202502", MerchantName = "MiniPay Standard Merchant",
                    PrincipalAmount = 3_200_000, LateFeeAmount = 0, DaysOverdue = 2, Channel = "Email",
                    PaymentLinkUrl = "/payments?vietqr=TXN-REC-202502&amount=3200000&stage=1",
                    Status = "Sent", Note = "Đã gửi nhắc đợt 1 khi quá hạn T+2; hiện đang ở T+10",
                    ExecutedAtUtc = utcNow.AddDays(-7)
                },
                new DunningExecutionLog
                {
                    OrgId = orgId, RuleCode = "DUN-STAGE-1", StageNo = 1,
                    InvoiceRef = "TXN-HYD-202606", MerchantName = "MiniPay Standard Merchant",
                    PrincipalAmount = 6_400_000, LateFeeAmount = 0, DaysOverdue = 1, Channel = "Email",
                    PaymentLinkUrl = "/payments?vietqr=TXN-HYD-202606&amount=6400000&stage=1",
                    Status = "Sent", Note = "Đã gửi nhắc đợt 1 kèm PayLink; hiện chuyển sang T+4",
                    ExecutedAtUtc = utcNow.AddDays(-2)
                }
            );
            await db.SaveChangesAsync();
        }

        // 16. Recurring Billing & Subscriptions (4 Plans, 6 Schedules, 6 Invoices, 4 Run Histories)
        var existingPlanCodes = (await db.SubscriptionPlans.Where(p => p.OrgId == orgId).Select(p => p.PlanCode).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var seedPlans = new[]
        {
            new SubscriptionPlan
            {
                OrgId = orgId, PlanCode = "PLAN-PRO-M", PlanName = "Gói Cổng Thanh toán Pro (Tháng)",
                Description = "Thu phí hạ tầng thanh toán VietQR + Đối soát tự động T+1 cho doanh nghiệp",
                IntervalUnit = "Monthly", IntervalCount = 1, AmountVnd = 2_500_000, TrialDays = 14, AutoRenew = true, IsActive = true
            },
            new SubscriptionPlan
            {
                OrgId = orgId, PlanCode = "PLAN-ENT-Q", PlanName = "Gói Escrow Enterprise (Quý)",
                Description = "Quản lý tài khoản Escrow TT40, Split Payout đa bên và Webhook SLA 99.95%",
                IntervalUnit = "Quarterly", IntervalCount = 1, AmountVnd = 12_000_000, TrialDays = 0, AutoRenew = true, IsActive = true
            },
            new SubscriptionPlan
            {
                OrgId = orgId, PlanCode = "PLAN-POS-Y", PlanName = "Gói Kết nối POS & Bảo trì Năm",
                Description = "Thuê bao duy trì kết nối máy POS/QR động không giới hạn giao dịch trong năm",
                IntervalUnit = "Yearly", IntervalCount = 1, AmountVnd = 36_000_000, TrialDays = 30, AutoRenew = true, IsActive = true
            },
            new SubscriptionPlan
            {
                OrgId = orgId, PlanCode = "PLAN-COD-W", PlanName = "Gói Đối soát COD Tuần",
                Description = "Gói đối soát tự động đơn COD đa sàn vận chuyển theo chu kỳ hàng tuần",
                IntervalUnit = "Weekly", IntervalCount = 1, AmountVnd = 850_000, TrialDays = 7, AutoRenew = true, IsActive = true
            }
        };
        var addedPlans = false;
        foreach (var sp in seedPlans)
        {
            if (!existingPlanCodes.Contains(sp.PlanCode))
            {
                db.SubscriptionPlans.Add(sp);
                addedPlans = true;
            }
        }
        if (addedPlans) await db.SaveChangesAsync();

        var planByCode = (await db.SubscriptionPlans.Where(p => p.OrgId == orgId).ToListAsync())
            .GroupBy(p => p.PlanCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        if (!await db.BillingSchedules.AnyAsync(s => s.OrgId == orgId))
        {
            var utcNow = DateTime.UtcNow;
            var proPlan = planByCode.GetValueOrDefault("PLAN-PRO-M");
            var entPlan = planByCode.GetValueOrDefault("PLAN-ENT-Q");
            var posPlan = planByCode.GetValueOrDefault("PLAN-POS-Y");
            var codPlan = planByCode.GetValueOrDefault("PLAN-COD-W");

            var schedules = new List<BillingSchedule>
            {
                new()
                {
                    OrgId = orgId, ScheduleCode = "SUB-2026-001", SubscriptionPlanId = proPlan?.Id,
                    PlanCode = "PLAN-PRO-M", PlanName = "Gói Cổng Thanh toán Pro (Tháng)",
                    CustomerName = "Showroom Ô tô Thủ Đô", CustomerEmail = "ketoan@autothudo.vn", CustomerTaxCode = "0109223344",
                    AmountVnd = 2_500_000, IntervalUnit = "Monthly", IntervalCount = 1, DayOfMonth = 1,
                    Status = "Active", AutoRenew = true, AutoIssuePaymentLink = true,
                    NextRunAtUtc = utcNow.AddHours(-3), LastRunAtUtc = utcNow.AddMonths(-1), TotalRunsCount = 4, TotalBilledVnd = 10_000_000
                },
                new()
                {
                    OrgId = orgId, ScheduleCode = "SUB-2026-002", SubscriptionPlanId = entPlan?.Id,
                    PlanCode = "PLAN-ENT-Q", PlanName = "Gói Escrow Enterprise (Quý)",
                    CustomerName = "DropshipOps VN Fulfillment", CustomerEmail = "finance@dropshipops.vn", CustomerTaxCode = "0315678901",
                    AmountVnd = 12_000_000, IntervalUnit = "Quarterly", IntervalCount = 1, DayOfMonth = 5,
                    Status = "Active", AutoRenew = true, AutoIssuePaymentLink = true,
                    NextRunAtUtc = utcNow.AddDays(5), LastRunAtUtc = utcNow.AddMonths(-3), TotalRunsCount = 2, TotalBilledVnd = 24_000_000
                },
                new()
                {
                    OrgId = orgId, ScheduleCode = "SUB-2026-003", SubscriptionPlanId = posPlan?.Id,
                    PlanCode = "PLAN-POS-Y", PlanName = "Gói Kết nối POS & Bảo trì Năm",
                    CustomerName = "Hệ thống Siêu thị Sài Gòn Mart", CustomerEmail = "ap@saigon-mart.vn", CustomerTaxCode = "0301122334",
                    AmountVnd = 36_000_000, IntervalUnit = "Yearly", IntervalCount = 1, DayOfMonth = 15,
                    Status = "Active", AutoRenew = true, AutoIssuePaymentLink = true,
                    NextRunAtUtc = utcNow.AddDays(12), LastRunAtUtc = utcNow.AddYears(-1), TotalRunsCount = 1, TotalBilledVnd = 36_000_000
                },
                new()
                {
                    OrgId = orgId, ScheduleCode = "SUB-2026-004", SubscriptionPlanId = codPlan?.Id,
                    PlanCode = "PLAN-COD-W", PlanName = "Gói Đối soát COD Tuần",
                    CustomerName = "Công ty TNHH Phúc Khang Retail", CustomerEmail = "ops@phuckhang.vn", CustomerTaxCode = "0314455667",
                    AmountVnd = 850_000, IntervalUnit = "Weekly", IntervalCount = 1, DayOfMonth = 1,
                    Status = "Active", AutoRenew = true, AutoIssuePaymentLink = true,
                    NextRunAtUtc = utcNow.AddHours(-1), LastRunAtUtc = utcNow.AddDays(-7), TotalRunsCount = 6, TotalBilledVnd = 5_100_000
                },
                new()
                {
                    OrgId = orgId, ScheduleCode = "SUB-2026-005", SubscriptionPlanId = proPlan?.Id,
                    PlanCode = "PLAN-PRO-M", PlanName = "Gói Cổng Thanh toán Pro (Tháng)",
                    CustomerName = "Công ty CP Dịch vụ Số Nam Việt", CustomerEmail = "billing@namvietdigital.vn", CustomerTaxCode = "0108899001",
                    AmountVnd = 2_500_000, IntervalUnit = "Monthly", IntervalCount = 1, DayOfMonth = 10,
                    Status = "Paused", AutoRenew = false, AutoIssuePaymentLink = true,
                    PauseReason = "Khách hàng tạm ngưng nâng cấp hệ thống ERP đến hết tháng", PausedAtUtc = utcNow.AddDays(-4),
                    NextRunAtUtc = utcNow.AddDays(18), LastRunAtUtc = utcNow.AddMonths(-1), TotalRunsCount = 3, TotalBilledVnd = 7_500_000
                },
                new()
                {
                    OrgId = orgId, ScheduleCode = "SUB-2026-006", SubscriptionPlanId = entPlan?.Id,
                    PlanCode = "PLAN-ENT-Q", PlanName = "Gói Escrow Enterprise (Quý)",
                    CustomerName = "Hoàng Hà Retail Group", CustomerEmail = "treasury@hoangha-retail.vn", CustomerTaxCode = "0107766554",
                    AmountVnd = 15_000_000, IntervalUnit = "Quarterly", IntervalCount = 1, DayOfMonth = 20,
                    Status = "Active", AutoRenew = true, AutoIssuePaymentLink = true,
                    NextRunAtUtc = utcNow.AddDays(22), LastRunAtUtc = utcNow.AddMonths(-3), TotalRunsCount = 2, TotalBilledVnd = 30_000_000
                }
            };

            db.BillingSchedules.AddRange(schedules);
            await db.SaveChangesAsync();

            db.RecurringInvoices.AddRange(
                new RecurringInvoice
                {
                    OrgId = orgId, BillingScheduleId = schedules[0].Id, ScheduleCode = "SUB-2026-001",
                    InvoiceCode = "RINV-202611-001", CustomerName = schedules[0].CustomerName,
                    PeriodLabel = "Kỳ 11/2026", AmountVnd = 2_500_000, VatAmountVnd = 250_000, TotalAmountVnd = 2_750_000,
                    PaymentTxnRef = "TXN-SUB-202611-001", PaymentLinkUrl = "/payments?vietqr=TXN-SUB-202611-001&amount=2750000",
                    Status = "Paid", IssuedAtUtc = utcNow.AddDays(-32), DueAtUtc = utcNow.AddDays(-25), PaidAtUtc = utcNow.AddDays(-30)
                },
                new RecurringInvoice
                {
                    OrgId = orgId, BillingScheduleId = schedules[1].Id, ScheduleCode = "SUB-2026-002",
                    InvoiceCode = "RINV-2026Q3-002", CustomerName = schedules[1].CustomerName,
                    PeriodLabel = "Quý 3/2026", AmountVnd = 12_000_000, VatAmountVnd = 1_200_000, TotalAmountVnd = 13_200_000,
                    PaymentTxnRef = "TXN-SUB-2026Q3-002", PaymentLinkUrl = "/payments?vietqr=TXN-SUB-2026Q3-002&amount=13200000",
                    Status = "Paid", IssuedAtUtc = utcNow.AddDays(-85), DueAtUtc = utcNow.AddDays(-78), PaidAtUtc = utcNow.AddDays(-82)
                },
                new RecurringInvoice
                {
                    OrgId = orgId, BillingScheduleId = schedules[2].Id, ScheduleCode = "SUB-2026-003",
                    InvoiceCode = "RINV-2026Y-003", CustomerName = schedules[2].CustomerName,
                    PeriodLabel = "Năm 2026", AmountVnd = 36_000_000, VatAmountVnd = 3_600_000, TotalAmountVnd = 39_600_000,
                    PaymentTxnRef = "TXN-SUB-2026Y-003", PaymentLinkUrl = "/payments?vietqr=TXN-SUB-2026Y-003&amount=39600000",
                    Status = "Paid", IssuedAtUtc = utcNow.AddDays(-120), DueAtUtc = utcNow.AddDays(-110), PaidAtUtc = utcNow.AddDays(-115)
                },
                new RecurringInvoice
                {
                    OrgId = orgId, BillingScheduleId = schedules[3].Id, ScheduleCode = "SUB-2026-004",
                    InvoiceCode = "RINV-2026W49-004", CustomerName = schedules[3].CustomerName,
                    PeriodLabel = "Tuần 49/2026", AmountVnd = 850_000, VatAmountVnd = 85_000, TotalAmountVnd = 935_000,
                    PaymentTxnRef = "TXN-SUB-2026W49-004", PaymentLinkUrl = "/payments?vietqr=TXN-SUB-2026W49-004&amount=935000",
                    Status = "Issued", IssuedAtUtc = utcNow.AddDays(-7), DueAtUtc = utcNow.AddDays(2)
                },
                new RecurringInvoice
                {
                    OrgId = orgId, BillingScheduleId = schedules[4].Id, ScheduleCode = "SUB-2026-005",
                    InvoiceCode = "RINV-202611-005", CustomerName = schedules[4].CustomerName,
                    PeriodLabel = "Kỳ 11/2026", AmountVnd = 2_500_000, VatAmountVnd = 250_000, TotalAmountVnd = 2_750_000,
                    PaymentTxnRef = "TXN-SUB-202611-005", PaymentLinkUrl = "/payments?vietqr=TXN-SUB-202611-005&amount=2750000",
                    Status = "Overdue", IssuedAtUtc = utcNow.AddDays(-28), DueAtUtc = utcNow.AddDays(-21)
                },
                new RecurringInvoice
                {
                    OrgId = orgId, BillingScheduleId = schedules[5].Id, ScheduleCode = "SUB-2026-006",
                    InvoiceCode = "RINV-2026Q3-006", CustomerName = schedules[5].CustomerName,
                    PeriodLabel = "Quý 3/2026", AmountVnd = 15_000_000, VatAmountVnd = 1_500_000, TotalAmountVnd = 16_500_000,
                    PaymentTxnRef = "TXN-SUB-2026Q3-006", PaymentLinkUrl = "/payments?vietqr=TXN-SUB-2026Q3-006&amount=16500000",
                    Status = "Paid", IssuedAtUtc = utcNow.AddDays(-60), DueAtUtc = utcNow.AddDays(-53), PaidAtUtc = utcNow.AddDays(-56)
                }
            );

            db.RecurringRunHistories.AddRange(
                new RecurringRunHistory
                {
                    OrgId = orgId, BillingScheduleId = schedules[0].Id, RunBatchCode = "RUN-20261115-01",
                    TriggerMode = "AutoWorker", EvaluatedCount = 4, GeneratedCount = 2, TotalBilledVnd = 5_500_000,
                    Status = "Success", SummaryNote = "AutoRenewalWorker phát hành 2 hóa đơn chu kỳ tháng", ExecutedBy = "AutoRenewalWorker", ExecutedAtUtc = utcNow.AddDays(-32)
                },
                new RecurringRunHistory
                {
                    OrgId = orgId, BillingScheduleId = schedules[3].Id, RunBatchCode = "RUN-20261210-02",
                    TriggerMode = "AutoWorker", EvaluatedCount = 1, GeneratedCount = 1, TotalBilledVnd = 935_000,
                    Status = "Success", SummaryNote = "Phát hành hóa đơn gói đối soát COD tuần 49", ExecutedBy = "AutoRenewalWorker", ExecutedAtUtc = utcNow.AddDays(-7)
                }
            );

            await db.SaveChangesAsync();
        }
    }

    private static ReconcileDetail Detail(long batchId, Guid org, string bankTxnNo, string txnRef, long amount, string sender, string receiver, string remark, MatchStatus status, long? payId, long? sysAmount, string reason, DateTime? matchedAt)
        => new()
        {
            BatchId = batchId,
            OrgId = org,
            BankTxnNo = bankTxnNo,
            TxnRef = txnRef,
            TxnTime = matchedAt ?? DateTime.Now.AddHours(-6),
            Amount = amount,
            SenderAccount = sender,
            ReceiverAccount = receiver,
            Remark = remark,
            MatchStatus = status,
            PaymentIntentId = payId,
            SystemAmount = sysAmount,
            DiscrepancyReason = reason,
            MatchedAt = matchedAt
        };

    private static async Task MigrateAutoAsync(AppDbContext db)
    {
        if (db.Database.IsNpgsql())
        {
            var sql = new[]
            {
                // Orgs extra cols
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"MerchantCode\" text NOT NULL DEFAULT ''",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"LegalName\" text NOT NULL DEFAULT ''",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"TradeName\" text NOT NULL DEFAULT ''",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"TaxCode\" text NOT NULL DEFAULT ''",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"BusinessLicenseNo\" text NOT NULL DEFAULT ''",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"MccCode\" text NOT NULL DEFAULT '5999'",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"RepresentativeName\" text NOT NULL DEFAULT ''",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"RepresentativeIdNo\" text NOT NULL DEFAULT ''",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"KybStatus\" integer NOT NULL DEFAULT 1",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"RiskTier\" integer NOT NULL DEFAULT 0",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"SettlementScheduleId\" bigint NULL",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"RollingReservePercent\" numeric NOT NULL DEFAULT 0",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"ReserveHoldDays\" integer NOT NULL DEFAULT 30",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"DailyPayInLimit\" bigint NOT NULL DEFAULT 2000000000",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"DailyPayoutLimit\" bigint NOT NULL DEFAULT 1000000000",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"WebhookUrl\" text NULL",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"IsActive\" boolean NOT NULL DEFAULT TRUE",
                "ALTER TABLE \"Orgs\" ADD COLUMN IF NOT EXISTS \"UpdatedAt\" timestamp NULL",

                // Payments extra cols
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"RefundedAt\" timestamp NULL",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"RefundReason\" text NULL",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"IdempotencyKey\" text NULL",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"ExpiresAt\" timestamp NULL",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"AuthorizedAt\" timestamp NULL",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"SettledAt\" timestamp NULL",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"ReceivedAmount\" bigint NOT NULL DEFAULT 0",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"RefundedAmount\" bigint NOT NULL DEFAULT 0",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"PlatformFeeAmount\" bigint NOT NULL DEFAULT 0",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"VatOnFeeAmount\" bigint NOT NULL DEFAULT 0",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"NetAmount\" bigint NOT NULL DEFAULT 0",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"VietQrPayload\" text NULL",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"IsReconciled\" boolean NOT NULL DEFAULT FALSE",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"ReconciledBatchId\" bigint NULL",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"SettlementBatchId\" bigint NULL",

                // ReconcileBatches & Details extra cols
                "ALTER TABLE \"ReconcileBatches\" ADD COLUMN IF NOT EXISTS \"SourceType\" text NOT NULL DEFAULT 'JSON'",
                "ALTER TABLE \"ReconcileBatches\" ADD COLUMN IF NOT EXISTS \"FileName\" text NULL",
                "ALTER TABLE \"ReconcileBatches\" ADD COLUMN IF NOT EXISTS \"ApprovedBy\" text NULL",
                "ALTER TABLE \"ReconcileBatches\" ADD COLUMN IF NOT EXISTS \"ApprovedAt\" timestamp NULL",

                "ALTER TABLE \"ReconcileDetails\" ADD COLUMN IF NOT EXISTS \"Direction\" text NOT NULL DEFAULT 'Credit'",
                "ALTER TABLE \"ReconcileDetails\" ADD COLUMN IF NOT EXISTS \"ResolutionAction\" text NULL",
                "ALTER TABLE \"ReconcileDetails\" ADD COLUMN IF NOT EXISTS \"ResolvedBy\" text NULL",
                "ALTER TABLE \"ReconcileDetails\" ADD COLUMN IF NOT EXISTS \"ResolvedAt\" timestamp NULL",

                // New tables
                """
                CREATE TABLE IF NOT EXISTS "BankAccounts" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NULL,
                    "AccountCode" text NOT NULL,
                    "OwnerType" text NOT NULL,
                    "BankCode" text NOT NULL,
                    "BankBin" text NOT NULL,
                    "AccountNumber" text NOT NULL,
                    "AccountHolderName" text NOT NULL,
                    "BranchName" text NOT NULL,
                    "Purpose" text NOT NULL,
                    "VietQrTemplate" text NOT NULL,
                    "VerificationStatus" text NOT NULL,
                    "IsDefault" boolean NOT NULL,
                    "IsActive" boolean NOT NULL,
                    "CreatedAt" timestamp NOT NULL,
                    "UpdatedAt" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "PaymentChannelConfigs" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NULL,
                    "ConfigCode" text NOT NULL,
                    "ChannelCode" text NOT NULL,
                    "DisplayName" text NOT NULL,
                    "MethodType" text NOT NULL,
                    "Environment" text NOT NULL,
                    "PartnerOrTmnCode" text NOT NULL,
                    "AccessKey" text NOT NULL,
                    "SecretKeyMasked" text NOT NULL,
                    "EndpointUrl" text NOT NULL,
                    "ReturnUrl" text NOT NULL,
                    "IpnUrl" text NOT NULL,
                    "PaymentTimeoutMinutes" integer NOT NULL,
                    "MaxSingleTxAmount" bigint NOT NULL,
                    "RoutingPriority" integer NOT NULL,
                    "IsMaintenance" boolean NOT NULL,
                    "IsActive" boolean NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "FeeSchedules" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NULL,
                    "FeeCode" text NOT NULL,
                    "FeeName" text NOT NULL,
                    "ChannelCode" text NOT NULL,
                    "TxType" text NOT NULL,
                    "CalcMode" text NOT NULL,
                    "MdrPercent" numeric NOT NULL,
                    "FixedFeeVnd" bigint NOT NULL,
                    "MinFeeVnd" bigint NOT NULL,
                    "MaxFeeVnd" bigint NULL,
                    "CostRatePercent" numeric NOT NULL,
                    "CostFixedVnd" bigint NOT NULL,
                    "VatPercent" numeric NOT NULL,
                    "FeeBearer" text NOT NULL,
                    "RefundFeePolicy" text NOT NULL,
                    "EffectiveFrom" timestamp NOT NULL,
                    "EffectiveTo" timestamp NULL,
                    "IsActive" boolean NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "SettlementSchedules" (
                    "Id" bigserial PRIMARY KEY,
                    "ScheduleCode" text NOT NULL,
                    "ScheduleName" text NOT NULL,
                    "Frequency" text NOT NULL,
                    "SettlementLagDays" integer NOT NULL,
                    "CutOffTime" text NOT NULL,
                    "PayoutExecutionTime" text NOT NULL,
                    "SkipWeekends" boolean NOT NULL,
                    "SkipVnHolidays" boolean NOT NULL,
                    "MinPayoutThresholdVnd" bigint NOT NULL,
                    "AutoGenerateSettlement" boolean NOT NULL,
                    "AutoTriggerPayout" boolean NOT NULL,
                    "IsActive" boolean NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "BankCatalogAndParsers" (
                    "Id" bigserial PRIMARY KEY,
                    "BankCode" text NOT NULL,
                    "NapasBin" text NOT NULL,
                    "ShortName" text NOT NULL,
                    "FullNameVi" text NOT NULL,
                    "SupportVietQr247" boolean NOT NULL,
                    "SupportPayout247" boolean NOT NULL,
                    "Max247SingleLimit" bigint NOT NULL,
                    "StatementFileFormat" text NOT NULL,
                    "HeaderRowIndex" integer NOT NULL,
                    "ColBankTxnNo" text NOT NULL,
                    "ColTxnTime" text NOT NULL,
                    "ColCreditAmount" text NOT NULL,
                    "ColDebitAmount" text NOT NULL,
                    "ColRemark" text NOT NULL,
                    "ColCounterpartyAcc" text NOT NULL,
                    "TxnRefExtractRegex" text NOT NULL,
                    "IsActive" boolean NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "ReasonCodes" (
                    "Id" bigserial PRIMARY KEY,
                    "Code" text NOT NULL,
                    "Category" text NOT NULL,
                    "NetworkScheme" text NOT NULL,
                    "TitleVi" text NOT NULL,
                    "DescriptionVi" text NOT NULL,
                    "SlaResponseDays" integer NOT NULL,
                    "RequireEvidenceAttachment" boolean NOT NULL,
                    "RequireCheckerApproval" boolean NOT NULL,
                    "DefaultPenaltyFeeVnd" bigint NOT NULL,
                    "IsActive" boolean NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "RiskRules" (
                    "Id" bigserial PRIMARY KEY,
                    "RuleCode" text NOT NULL,
                    "RuleName" text NOT NULL,
                    "RuleType" text NOT NULL,
                    "TargetFlow" text NOT NULL,
                    "ChannelFilter" text NULL,
                    "ThresholdValue" bigint NOT NULL,
                    "WindowMinutes" integer NOT NULL,
                    "Action" text NOT NULL,
                    "Severity" text NOT NULL,
                    "HitCount" bigint NOT NULL,
                    "IsActive" boolean NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "RefundRequests" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "PaymentIntentId" bigint NOT NULL,
                    "RefundCode" text NOT NULL,
                    "RefundType" text NOT NULL,
                    "Amount" bigint NOT NULL,
                    "ReasonCode" text NOT NULL,
                    "ReasonNote" text NOT NULL,
                    "RefundChannel" text NOT NULL,
                    "TargetBankCode" text NULL,
                    "TargetAccountNo" text NULL,
                    "Status" integer NOT NULL,
                    "GatewayRefundRef" text NULL,
                    "FeeReturnedAmount" bigint NOT NULL,
                    "MakerUser" text NOT NULL,
                    "CheckerUser" text NULL,
                    "CreatedAt" timestamp NOT NULL,
                    "ApprovedAt" timestamp NULL,
                    "CompletedAt" timestamp NULL,
                    "FailureReason" text NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "ChargebackCases" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "PaymentIntentId" bigint NOT NULL,
                    "CaseCode" text NOT NULL,
                    "NetworkCaseRef" text NOT NULL,
                    "ReasonCode" text NOT NULL,
                    "DisputeAmount" bigint NOT NULL,
                    "PenaltyFeeAmount" bigint NOT NULL,
                    "Status" integer NOT NULL,
                    "EvidenceSummary" text NULL,
                    "EvidenceFilesJson" text NULL,
                    "SlaDeadlineAt" timestamp NOT NULL,
                    "OpenedAt" timestamp NOT NULL,
                    "SubmittedAt" timestamp NULL,
                    "ResolvedAt" timestamp NULL,
                    "ResolutionNote" text NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "LedgerAccounts" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NULL,
                    "AccountNo" text NOT NULL,
                    "BucketType" integer NOT NULL,
                    "Currency" text NOT NULL,
                    "Balance" bigint NOT NULL,
                    "UpdatedAt" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "LedgerEntries" (
                    "Id" bigserial PRIMARY KEY,
                    "JournalBatchId" text NOT NULL,
                    "OrgId" uuid NULL,
                    "LedgerAccountId" bigint NOT NULL,
                    "Direction" text NOT NULL,
                    "Amount" bigint NOT NULL,
                    "BalanceBefore" bigint NOT NULL,
                    "BalanceAfter" bigint NOT NULL,
                    "RefType" text NOT NULL,
                    "RefId" text NOT NULL,
                    "Description" text NOT NULL,
                    "CreatedBy" text NOT NULL,
                    "CreatedAt" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "SettlementBatches" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "SettlementCode" text NOT NULL,
                    "PeriodFrom" timestamp NOT NULL,
                    "PeriodTo" timestamp NOT NULL,
                    "CutOffAt" timestamp NOT NULL,
                    "TxCount" integer NOT NULL,
                    "GrossAmount" bigint NOT NULL,
                    "MdrFeeTotal" bigint NOT NULL,
                    "VatTotal" bigint NOT NULL,
                    "RefundDeducted" bigint NOT NULL,
                    "ChargebackDeducted" bigint NOT NULL,
                    "ReserveHeld" bigint NOT NULL,
                    "ReserveReleased" bigint NOT NULL,
                    "AdjustmentAmount" bigint NOT NULL,
                    "NetPayoutAmount" bigint NOT NULL,
                    "Status" integer NOT NULL,
                    "PayoutOrderId" bigint NULL,
                    "EInvoiceRef" text NULL,
                    "MakerUser" text NOT NULL,
                    "CheckerUser" text NULL,
                    "CreatedAt" timestamp NOT NULL,
                    "ApprovedAt" timestamp NULL,
                    "SettledAt" timestamp NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "PayoutOrders" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "SettlementBatchId" bigint NULL,
                    "RefundRequestId" bigint NULL,
                    "PayoutCode" text NOT NULL,
                    "PayoutType" text NOT NULL,
                    "Amount" bigint NOT NULL,
                    "FeeAmount" bigint NOT NULL,
                    "DestBankCode" text NOT NULL,
                    "DestBankBin" text NOT NULL,
                    "DestAccountNo" text NOT NULL,
                    "DestAccountName" text NOT NULL,
                    "Remark" text NOT NULL,
                    "Channel" text NOT NULL,
                    "BankTraceNo" text NULL,
                    "Status" integer NOT NULL,
                    "RequiresTwoFactor" boolean NOT NULL,
                    "MakerUser" text NOT NULL,
                    "CheckerUser" text NULL,
                    "CreatedAt" timestamp NOT NULL,
                    "ApprovedAt" timestamp NULL,
                    "ExecutedAt" timestamp NULL,
                    "FailureReason" text NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "AuditLogs" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NULL,
                    "UserEmail" text NOT NULL,
                    "Role" text NOT NULL,
                    "Action" text NOT NULL,
                    "EntityName" text NOT NULL,
                    "EntityId" text NOT NULL,
                    "Detail" text NOT NULL,
                    "CreatedAt" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "SplitPayoutRules" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "RuleCode" text NOT NULL,
                    "RuleName" text NOT NULL,
                    "ChannelFilter" text NOT NULL,
                    "PlatformFeePct" numeric NOT NULL,
                    "PrimaryMerchantPct" numeric NOT NULL,
                    "PartnerCode" text NOT NULL,
                    "PartnerName" text NOT NULL,
                    "PartnerBankCode" text NOT NULL,
                    "PartnerBankBin" text NOT NULL,
                    "PartnerAccountNo" text NOT NULL,
                    "PartnerAccountName" text NOT NULL,
                    "PartnerSharePct" numeric NOT NULL,
                    "AutoExecuteOnSettlement" boolean NOT NULL,
                    "IsActive" boolean NOT NULL,
                    "CreatedAt" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "SplitDisbursements" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "SplitBatchCode" text NOT NULL,
                    "RuleCode" text NOT NULL,
                    "SourceRefType" text NOT NULL,
                    "SourceRefCode" text NOT NULL,
                    "GrossAmount" bigint NOT NULL,
                    "PlatformFeeAmount" bigint NOT NULL,
                    "PrimaryMerchantAmount" bigint NOT NULL,
                    "PartnerShareAmount" bigint NOT NULL,
                    "PartnerName" text NOT NULL,
                    "PrimaryPayoutOrderId" bigint NULL,
                    "PartnerPayoutOrderId" bigint NULL,
                    "Status" text NOT NULL,
                    "CreatedBy" text NOT NULL,
                    "CreatedAt" timestamp NOT NULL,
                    "DisbursedAt" timestamp NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "RollingReserveHolds" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "HoldCode" text NOT NULL,
                    "SettlementBatchCode" text NOT NULL,
                    "HoldAmount" bigint NOT NULL,
                    "ReservePercent" numeric NOT NULL,
                    "HoldDays" integer NOT NULL,
                    "ReleaseDueAt" timestamp NOT NULL,
                    "Status" text NOT NULL,
                    "ReleasedAt" timestamp NULL,
                    "ReleasedBy" text NULL,
                    "JournalBatchId" text NULL,
                    "CreatedAt" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "OutboundWebhookLogs" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "EventCode" text NOT NULL,
                    "EventType" text NOT NULL,
                    "RefId" text NOT NULL,
                    "TargetUrl" text NOT NULL,
                    "PayloadJson" text NOT NULL,
                    "Signature" text NOT NULL,
                    "AttemptCount" integer NOT NULL,
                    "MaxAttempts" integer NOT NULL,
                    "Status" text NOT NULL,
                    "HttpStatusCode" integer NOT NULL,
                    "LatencyMs" integer NOT NULL,
                    "ResponseBody" text NOT NULL,
                    "NextRetryAt" timestamp NULL,
                    "CreatedAt" timestamp NOT NULL,
                    "LastAttemptAt" timestamp NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "BankFeeAuditItems" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "AuditCode" text NOT NULL,
                    "PaymentTxnRef" text NOT NULL,
                    "BankCode" text NOT NULL,
                    "ChannelCode" text NOT NULL,
                    "TxAmount" bigint NOT NULL,
                    "ExpectedFeeVnd" bigint NOT NULL,
                    "ExpectedCogsVnd" bigint NOT NULL,
                    "ActualChargedFeeVnd" bigint NOT NULL,
                    "VarianceVnd" bigint NOT NULL,
                    "AuditStatus" text NOT NULL,
                    "Note" text NOT NULL,
                    "AuditedAt" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "ChargebackEvidences" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "ChargebackCaseId" bigint NOT NULL,
                    "EvidenceCode" text NOT NULL,
                    "DocumentType" text NOT NULL,
                    "FileName" text NOT NULL,
                    "Summary" text NOT NULL,
                    "UploadedBy" text NOT NULL,
                    "UploadedAt" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "DunningRules" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "RuleCode" text NOT NULL,
                    "StageNo" integer NOT NULL,
                    "StageLabel" text NOT NULL,
                    "MinOverdueDays" integer NOT NULL,
                    "MaxOverdueDays" integer NULL,
                    "Channel" text NOT NULL,
                    "LateFeePct" numeric NOT NULL,
                    "AutoPaymentLink" boolean NOT NULL,
                    "EscalateAction" text NOT NULL,
                    "IsEnabled" boolean NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "DunningExecutionLogs" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "RuleCode" text NOT NULL,
                    "StageNo" integer NOT NULL,
                    "InvoiceRef" text NOT NULL,
                    "MerchantName" text NOT NULL,
                    "PrincipalAmount" bigint NOT NULL,
                    "LateFeeAmount" bigint NOT NULL,
                    "DaysOverdue" integer NOT NULL,
                    "Channel" text NOT NULL,
                    "PaymentLinkUrl" text NOT NULL,
                    "Status" text NOT NULL,
                    "Note" text NOT NULL,
                    "ExecutedAtUtc" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "DunningInvoicePauses" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "PaymentIntentId" bigint NULL,
                    "InvoiceRef" text NOT NULL,
                    "IsPaused" boolean NOT NULL,
                    "PauseReason" text NOT NULL,
                    "PausedBy" text NOT NULL,
                    "PausedAtUtc" timestamp NOT NULL,
                    "ResumedAtUtc" timestamp NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "SubscriptionPlans" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "PlanCode" text NOT NULL,
                    "PlanName" text NOT NULL,
                    "Description" text NOT NULL,
                    "IntervalUnit" text NOT NULL,
                    "IntervalCount" integer NOT NULL,
                    "AmountVnd" bigint NOT NULL,
                    "TrialDays" integer NOT NULL,
                    "AutoRenew" boolean NOT NULL,
                    "IsActive" boolean NOT NULL,
                    "CreatedAtUtc" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "BillingSchedules" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "ScheduleCode" text NOT NULL,
                    "SubscriptionPlanId" bigint NULL,
                    "PlanCode" text NOT NULL,
                    "PlanName" text NOT NULL,
                    "CustomerName" text NOT NULL,
                    "CustomerEmail" text NOT NULL,
                    "CustomerTaxCode" text NOT NULL,
                    "AmountVnd" bigint NOT NULL,
                    "IntervalUnit" text NOT NULL,
                    "IntervalCount" integer NOT NULL,
                    "DayOfMonth" integer NOT NULL,
                    "Status" text NOT NULL,
                    "AutoRenew" boolean NOT NULL,
                    "AutoIssuePaymentLink" boolean NOT NULL,
                    "NextRunAtUtc" timestamp NOT NULL,
                    "LastRunAtUtc" timestamp NULL,
                    "TotalRunsCount" integer NOT NULL,
                    "TotalBilledVnd" bigint NOT NULL,
                    "PauseReason" text NOT NULL,
                    "PausedAtUtc" timestamp NULL,
                    "CreatedAtUtc" timestamp NOT NULL,
                    "UpdatedAtUtc" timestamp NOT NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "RecurringInvoices" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "BillingScheduleId" bigint NOT NULL,
                    "ScheduleCode" text NOT NULL,
                    "InvoiceCode" text NOT NULL,
                    "CustomerName" text NOT NULL,
                    "PeriodLabel" text NOT NULL,
                    "AmountVnd" bigint NOT NULL,
                    "VatAmountVnd" bigint NOT NULL,
                    "TotalAmountVnd" bigint NOT NULL,
                    "PaymentIntentId" bigint NULL,
                    "PaymentTxnRef" text NOT NULL,
                    "PaymentLinkUrl" text NOT NULL,
                    "Status" text NOT NULL,
                    "IssuedAtUtc" timestamp NOT NULL,
                    "DueAtUtc" timestamp NOT NULL,
                    "PaidAtUtc" timestamp NULL
                )
                """,
                """
                CREATE TABLE IF NOT EXISTS "RecurringRunHistories" (
                    "Id" bigserial PRIMARY KEY,
                    "OrgId" uuid NOT NULL,
                    "BillingScheduleId" bigint NULL,
                    "RunBatchCode" text NOT NULL,
                    "TriggerMode" text NOT NULL,
                    "EvaluatedCount" integer NOT NULL,
                    "GeneratedCount" integer NOT NULL,
                    "TotalBilledVnd" bigint NOT NULL,
                    "Status" text NOT NULL,
                    "SummaryNote" text NOT NULL,
                    "ExecutedBy" text NOT NULL,
                    "ExecutedAtUtc" timestamp NOT NULL
                )
                """
            };
            var conn = db.Database.GetDbConnection();
            var weOpened = conn.State != System.Data.ConnectionState.Open;
            if (weOpened) await conn.OpenAsync();
            try
            {
                foreach (var s in sql)
                {
                    try
                    {
                        await using var cmd = conn.CreateCommand();
                        cmd.CommandText = s;
                        await cmd.ExecuteNonQueryAsync();
                    }
                    catch (Exception ex) { Serilog.Log.Warning("MigrateAutoAsync Postgres: {Msg}", ex.Message); }
                }
            }
            finally
            {
                if (weOpened && conn.State == System.Data.ConnectionState.Open)
                    await conn.CloseAsync();
            }
        }
        else if (db.Database.IsSqlite())
        {
            // EnsureCreated creates all tables on fresh SQLite; for pre-existing SQLite files add missing columns & tables
            await EnsureSqliteColumnsAsync(db, "Payments", new Dictionary<string, string>
            {
                ["RefundedAt"] = "TEXT NULL",
                ["RefundReason"] = "TEXT NULL",
                ["IdempotencyKey"] = "TEXT NULL",
                ["ExpiresAt"] = "TEXT NULL",
                ["AuthorizedAt"] = "TEXT NULL",
                ["SettledAt"] = "TEXT NULL",
                ["ReceivedAmount"] = "INTEGER NOT NULL DEFAULT 0",
                ["RefundedAmount"] = "INTEGER NOT NULL DEFAULT 0",
                ["PlatformFeeAmount"] = "INTEGER NOT NULL DEFAULT 0",
                ["VatOnFeeAmount"] = "INTEGER NOT NULL DEFAULT 0",
                ["NetAmount"] = "INTEGER NOT NULL DEFAULT 0",
                ["VietQrPayload"] = "TEXT NULL",
                ["IsReconciled"] = "INTEGER NOT NULL DEFAULT 0",
                ["ReconciledBatchId"] = "INTEGER NULL",
                ["SettlementBatchId"] = "INTEGER NULL"
            });
            await EnsureSqliteWave23TablesAsync(db);
        }
    }

    private static async Task EnsureSqliteWave23TablesAsync(AppDbContext db)
    {
        var conn = db.Database.GetDbConnection();
        var weOpened = conn.State != System.Data.ConnectionState.Open;
        if (weOpened) await conn.OpenAsync();
        try
        {
            string[] ddl =
            [
                """CREATE TABLE IF NOT EXISTS "SplitPayoutRules" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "RuleCode" TEXT NOT NULL, "RuleName" TEXT NOT NULL, "ChannelFilter" TEXT NOT NULL, "PlatformFeePct" TEXT NOT NULL, "PrimaryMerchantPct" TEXT NOT NULL, "PartnerCode" TEXT NOT NULL, "PartnerName" TEXT NOT NULL, "PartnerBankCode" TEXT NOT NULL, "PartnerBankBin" TEXT NOT NULL, "PartnerAccountNo" TEXT NOT NULL, "PartnerAccountName" TEXT NOT NULL, "PartnerSharePct" TEXT NOT NULL, "AutoExecuteOnSettlement" INTEGER NOT NULL, "IsActive" INTEGER NOT NULL, "CreatedAt" TEXT NOT NULL);""",
                """CREATE TABLE IF NOT EXISTS "SplitDisbursements" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "SplitBatchCode" TEXT NOT NULL, "RuleCode" TEXT NOT NULL, "SourceRefType" TEXT NOT NULL, "SourceRefCode" TEXT NOT NULL, "GrossAmount" INTEGER NOT NULL, "PlatformFeeAmount" INTEGER NOT NULL, "PrimaryMerchantAmount" INTEGER NOT NULL, "PartnerShareAmount" INTEGER NOT NULL, "PartnerName" TEXT NOT NULL, "PrimaryPayoutOrderId" INTEGER NULL, "PartnerPayoutOrderId" INTEGER NULL, "Status" TEXT NOT NULL, "CreatedBy" TEXT NOT NULL, "CreatedAt" TEXT NOT NULL, "DisbursedAt" TEXT NULL);""",
                """CREATE TABLE IF NOT EXISTS "RollingReserveHolds" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "HoldCode" TEXT NOT NULL, "SettlementBatchCode" TEXT NOT NULL, "HoldAmount" INTEGER NOT NULL, "ReservePercent" TEXT NOT NULL, "HoldDays" INTEGER NOT NULL, "ReleaseDueAt" TEXT NOT NULL, "Status" TEXT NOT NULL, "ReleasedAt" TEXT NULL, "ReleasedBy" TEXT NULL, "JournalBatchId" TEXT NULL, "CreatedAt" TEXT NOT NULL);""",
                """CREATE TABLE IF NOT EXISTS "OutboundWebhookLogs" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "EventCode" TEXT NOT NULL, "EventType" TEXT NOT NULL, "RefId" TEXT NOT NULL, "TargetUrl" TEXT NOT NULL, "PayloadJson" TEXT NOT NULL, "Signature" TEXT NOT NULL, "AttemptCount" INTEGER NOT NULL, "MaxAttempts" INTEGER NOT NULL, "Status" TEXT NOT NULL, "HttpStatusCode" INTEGER NOT NULL, "LatencyMs" INTEGER NOT NULL, "ResponseBody" TEXT NOT NULL, "NextRetryAt" TEXT NULL, "CreatedAt" TEXT NOT NULL, "LastAttemptAt" TEXT NULL);""",
                """CREATE TABLE IF NOT EXISTS "BankFeeAuditItems" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "AuditCode" TEXT NOT NULL, "PaymentTxnRef" TEXT NOT NULL, "BankCode" TEXT NOT NULL, "ChannelCode" TEXT NOT NULL, "TxAmount" INTEGER NOT NULL, "ExpectedFeeVnd" INTEGER NOT NULL, "ExpectedCogsVnd" INTEGER NOT NULL, "ActualChargedFeeVnd" INTEGER NOT NULL, "VarianceVnd" INTEGER NOT NULL, "AuditStatus" TEXT NOT NULL, "Note" TEXT NOT NULL, "AuditedAt" TEXT NOT NULL);""",
                """CREATE TABLE IF NOT EXISTS "ChargebackEvidences" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "ChargebackCaseId" INTEGER NOT NULL, "EvidenceCode" TEXT NOT NULL, "DocumentType" TEXT NOT NULL, "FileName" TEXT NOT NULL, "Summary" TEXT NOT NULL, "UploadedBy" TEXT NOT NULL, "UploadedAt" TEXT NOT NULL);""",
                """CREATE TABLE IF NOT EXISTS "DunningRules" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "RuleCode" TEXT NOT NULL, "StageNo" INTEGER NOT NULL, "StageLabel" TEXT NOT NULL, "MinOverdueDays" INTEGER NOT NULL, "MaxOverdueDays" INTEGER NULL, "Channel" TEXT NOT NULL, "LateFeePct" TEXT NOT NULL, "AutoPaymentLink" INTEGER NOT NULL, "EscalateAction" TEXT NOT NULL, "IsEnabled" INTEGER NOT NULL);""",
                """CREATE TABLE IF NOT EXISTS "DunningExecutionLogs" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "RuleCode" TEXT NOT NULL, "StageNo" INTEGER NOT NULL, "InvoiceRef" TEXT NOT NULL, "MerchantName" TEXT NOT NULL, "PrincipalAmount" INTEGER NOT NULL, "LateFeeAmount" INTEGER NOT NULL, "DaysOverdue" INTEGER NOT NULL, "Channel" TEXT NOT NULL, "PaymentLinkUrl" TEXT NOT NULL, "Status" TEXT NOT NULL, "Note" TEXT NOT NULL, "ExecutedAtUtc" TEXT NOT NULL);""",
                """CREATE TABLE IF NOT EXISTS "DunningInvoicePauses" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "PaymentIntentId" INTEGER NULL, "InvoiceRef" TEXT NOT NULL, "IsPaused" INTEGER NOT NULL, "PauseReason" TEXT NOT NULL, "PausedBy" TEXT NOT NULL, "PausedAtUtc" TEXT NOT NULL, "ResumedAtUtc" TEXT NULL);""",
                """CREATE TABLE IF NOT EXISTS "SubscriptionPlans" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "PlanCode" TEXT NOT NULL, "PlanName" TEXT NOT NULL, "Description" TEXT NOT NULL, "IntervalUnit" TEXT NOT NULL, "IntervalCount" INTEGER NOT NULL, "AmountVnd" INTEGER NOT NULL, "TrialDays" INTEGER NOT NULL, "AutoRenew" INTEGER NOT NULL, "IsActive" INTEGER NOT NULL, "CreatedAtUtc" TEXT NOT NULL);""",
                """CREATE TABLE IF NOT EXISTS "BillingSchedules" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "ScheduleCode" TEXT NOT NULL, "SubscriptionPlanId" INTEGER NULL, "PlanCode" TEXT NOT NULL, "PlanName" TEXT NOT NULL, "CustomerName" TEXT NOT NULL, "CustomerEmail" TEXT NOT NULL, "CustomerTaxCode" TEXT NOT NULL, "AmountVnd" INTEGER NOT NULL, "IntervalUnit" TEXT NOT NULL, "IntervalCount" INTEGER NOT NULL, "DayOfMonth" INTEGER NOT NULL, "Status" TEXT NOT NULL, "AutoRenew" INTEGER NOT NULL, "AutoIssuePaymentLink" INTEGER NOT NULL, "NextRunAtUtc" TEXT NOT NULL, "LastRunAtUtc" TEXT NULL, "TotalRunsCount" INTEGER NOT NULL, "TotalBilledVnd" INTEGER NOT NULL, "PauseReason" TEXT NOT NULL, "PausedAtUtc" TEXT NULL, "CreatedAtUtc" TEXT NOT NULL, "UpdatedAtUtc" TEXT NOT NULL);""",
                """CREATE TABLE IF NOT EXISTS "RecurringInvoices" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "BillingScheduleId" INTEGER NOT NULL, "ScheduleCode" TEXT NOT NULL, "InvoiceCode" TEXT NOT NULL, "CustomerName" TEXT NOT NULL, "PeriodLabel" TEXT NOT NULL, "AmountVnd" INTEGER NOT NULL, "VatAmountVnd" INTEGER NOT NULL, "TotalAmountVnd" INTEGER NOT NULL, "PaymentIntentId" INTEGER NULL, "PaymentTxnRef" TEXT NOT NULL, "PaymentLinkUrl" TEXT NOT NULL, "Status" TEXT NOT NULL, "IssuedAtUtc" TEXT NOT NULL, "DueAtUtc" TEXT NOT NULL, "PaidAtUtc" TEXT NULL);""",
                """CREATE TABLE IF NOT EXISTS "RecurringRunHistories" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "OrgId" TEXT NOT NULL, "BillingScheduleId" INTEGER NULL, "RunBatchCode" TEXT NOT NULL, "TriggerMode" TEXT NOT NULL, "EvaluatedCount" INTEGER NOT NULL, "GeneratedCount" INTEGER NOT NULL, "TotalBilledVnd" INTEGER NOT NULL, "Status" TEXT NOT NULL, "SummaryNote" TEXT NOT NULL, "ExecutedBy" TEXT NOT NULL, "ExecutedAtUtc" TEXT NOT NULL);"""
            ];
            foreach (var s in ddl)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = s;
                await cmd.ExecuteNonQueryAsync();
            }
        }
        finally
        {
            if (weOpened && conn.State == System.Data.ConnectionState.Open)
                await conn.CloseAsync();
        }
    }

    private static async Task EnsureSqliteColumnsAsync(AppDbContext db, string table, Dictionary<string, string> needed)
    {
        var conn = db.Database.GetDbConnection();
        var weOpened = conn.State != System.Data.ConnectionState.Open;
        if (weOpened) await conn.OpenAsync();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA table_info('{table}');";
            var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var r = await cmd.ExecuteReaderAsync())
                while (await r.ReadAsync()) cols.Add(r.GetString(1));

            foreach (var kv in needed)
            {
                if (!cols.Contains(kv.Key))
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {kv.Key} {kv.Value};";
                    await alter.ExecuteNonQueryAsync();
                }
            }
        }
        finally
        {
            if (weOpened && conn.State == System.Data.ConnectionState.Open)
                await conn.CloseAsync();
        }
    }
}
