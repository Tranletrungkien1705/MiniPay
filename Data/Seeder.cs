using Microsoft.EntityFrameworkCore;
using MiniPay.Models;

namespace MiniPay.Data;

public static class Seeder
{
    public static async Task SeedAsync(AppDbContext db)
    {
        await db.Database.EnsureCreatedAsync();
        await MigrateAutoAsync(db);

        var org = TenantContext.DefaultOrgId;
        if (!await db.Orgs.AnyAsync(o => o.Id == org))
        {
            db.Orgs.Add(new Org { Id = org, Name = "Doanh nghiệp Chuẩn — Thanh toán", ApiKey = "demo-pay" });
            await db.SaveChangesAsync();
        }

        // Seed idempotent 18 giao dịch thanh toán thực tế (kiểm tra theo TxnRef, không dùng AnyAsync() để hoạt động trên DB đã có dữ liệu)
        var now = DateTime.Now;
        var seedPayments = new List<PaymentIntent>
        {
            new() { OrgId = org, TxnRef = "TXN-REC-202501", OrderId = "ORD-REC-101", Amount = 1_500_000, OrderInfo = "Thanh toán hợp đồng dịch vụ HD001", Status = PayStatus.Paid, Provider = "vnpay", BankCode = "VCB", VnpTransactionNo = "VCB-TXN-88123", CreatedAt = now.AddDays(-12), PaidAt = now.AddDays(-12).AddMinutes(8) },
            new() { OrgId = org, TxnRef = "TXN-REC-202502", OrderId = "ORD-REC-102", Amount = 3_200_000, OrderInfo = "Thanh toán bảo hiểm trách nhiệm BH002", Status = PayStatus.Pending, Provider = "momo", BankCode = "MOMO", CreatedAt = now.AddDays(-10) },
            new() { OrgId = org, TxnRef = "TXN-REC-202503", OrderId = "ORD-REC-103", Amount = 750_000, OrderInfo = "Thanh toán phí bảo trì hệ thống BT003", Status = PayStatus.Pending, Provider = "vnpay", BankCode = "VCB", CreatedAt = now.AddDays(-9) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202601", OrderId = "ORD-BD-2001", Amount = 4_850_000, OrderInfo = "Thanh toán bảo dưỡng 40.000km Hyundai Tucson", Status = PayStatus.Paid, Provider = "vnpay", BankCode = "VCB", VnpTransactionNo = "VCB-202612-001", CreatedAt = now.AddDays(-8), PaidAt = now.AddDays(-8).AddMinutes(4) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202602", OrderId = "ORD-COC-2002", Amount = 48_500_000, OrderInfo = "Đặt cọc mua xe SantaFe Calligraphy HTRAC", Status = PayStatus.Paid, Provider = "bank_qr", BankCode = "TCB", VnpTransactionNo = "TCB-202612-002", CreatedAt = now.AddDays(-7), PaidAt = now.AddDays(-7).AddMinutes(12) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202603", OrderId = "ORD-BH-2003", Amount = 16_900_000, OrderInfo = "Thanh toán gói bảo hiểm vật chất 1 năm Creta", Status = PayStatus.Paid, Provider = "bank_qr", BankCode = "BIDV", VnpTransactionNo = "BIDV-202612-003", CreatedAt = now.AddDays(-6), PaidAt = now.AddDays(-6).AddMinutes(6) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202604", OrderId = "ORD-PT-2004", Amount = 2_450_000, OrderInfo = "Thay bộ má phanh gốm trước Hyundai Accent", Status = PayStatus.Paid, Provider = "momo", BankCode = "MB", VnpTransactionNo = "MOMO-202612-004", CreatedAt = now.AddDays(-5), PaidAt = now.AddDays(-5).AddMinutes(2) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202605", OrderId = "ORD-BD-2005", Amount = 1_280_000, OrderInfo = "Bảo dưỡng định kỳ 10.000km Hyundai Stargazer X", Status = PayStatus.Paid, Provider = "bank_qr", BankCode = "VPBank", VnpTransactionNo = "VPB-202612-005", CreatedAt = now.AddDays(-5), PaidAt = now.AddDays(-5).AddMinutes(9) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202606", OrderId = "ORD-PK-2006", Amount = 6_400_000, OrderInfo = "Lắp đặt camera hành trình & dán phim cách nhiệt 3M", Status = PayStatus.Pending, Provider = "bank_qr", BankCode = "ACB", CreatedAt = now.AddDays(-4) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202607", OrderId = "ORD-COC-2007", Amount = 30_000_000, OrderInfo = "Đặt cọc mua xe Hyundai Palisade Exclusive 7 chỗ", Status = PayStatus.Paid, Provider = "vnpay", BankCode = "VCB", VnpTransactionNo = "VCB-202612-007", CreatedAt = now.AddDays(-4), PaidAt = now.AddDays(-4).AddMinutes(5) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202608", OrderId = "ORD-DV-2008", Amount = 450_000, OrderInfo = "Phí kiểm tra cân chỉnh góc đặt bánh xe Hunter", Status = PayStatus.Paid, Provider = "momo", BankCode = "MOMO", VnpTransactionNo = "MOMO-202612-008", CreatedAt = now.AddDays(-3), PaidAt = now.AddDays(-3).AddMinutes(3) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202609", OrderId = "ORD-BH-2009", Amount = 12_300_000, OrderInfo = "Gia hạn bảo hiểm thân vỏ xe Hyundai Custin 1.5T", Status = PayStatus.Refunded, Provider = "vnpay", BankCode = "TCB", VnpTransactionNo = "TCB-202612-009", CreatedAt = now.AddDays(-3), PaidAt = now.AddDays(-3).AddMinutes(7), RefundedAt = now.AddDays(-2), RefundReason = "Khách hàng chuyển sang gói bảo hiểm doanh nghiệp" },
            new() { OrgId = org, TxnRef = "TXN-HYD-202610", OrderId = "ORD-PT-2010", Amount = 3_850_000, OrderInfo = "Thay ắc quy AGM 60Ah & kiểm tra hệ thống sạc", Status = PayStatus.Paid, Provider = "bank_qr", BankCode = "BIDV", VnpTransactionNo = "BIDV-202612-010", CreatedAt = now.AddDays(-2), PaidAt = now.AddDays(-2).AddMinutes(11) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202611", OrderId = "ORD-DV-2011", Amount = 950_000, OrderInfo = "Vệ sinh kim phun buồng đốt & thay lọc gió động cơ", Status = PayStatus.Failed, Provider = "momo", BankCode = "MB", ResponseCode = "24", CreatedAt = now.AddDays(-2) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202612", OrderId = "ORD-COC-2012", Amount = 20_000_000, OrderInfo = "Đặt cọc giữ xe Hyundai Elantra 1.6 Turbo N-Line", Status = PayStatus.Paid, Provider = "bank_qr", BankCode = "VCB", VnpTransactionNo = "VCB-202612-012", CreatedAt = now.AddDays(-1), PaidAt = now.AddDays(-1).AddMinutes(15) },
            new() { OrgId = org, TxnRef = "TXN-HYD-201613", OrderId = "ORD-SC-2013", Amount = 8_750_000, OrderInfo = "Đồng sơn cản trước & đánh bóng toàn xe SantaFe", Status = PayStatus.Pending, Provider = "vnpay", BankCode = "ACB", CreatedAt = now.AddHours(-18) },
            new() { OrgId = org, TxnRef = "TXN-HYD-202614", OrderId = "ORD-PK-2014", Amount = 5_600_000, OrderInfo = "Nâng cấp cốp điện thông minh Hyundai Creta", Status = PayStatus.Refunded, Provider = "bank_qr", BankCode = "VPBank", VnpTransactionNo = "VPB-202612-014", CreatedAt = now.AddHours(-14), PaidAt = now.AddHours(-13), RefundedAt = now.AddHours(-5), RefundReason = "Hoàn tiền do đại lý hết phụ kiện tại kho" },
            new() { OrgId = org, TxnRef = "TXN-HYD-202615", OrderId = "ORD-DV-2015", Amount = 2_150_000, OrderInfo = "Thanh toán gói chăm sóc nội thất da & khử khuẩn", Status = PayStatus.Failed, Provider = "vnpay", BankCode = "BIDV", ResponseCode = "51", CreatedAt = now.AddHours(-6) }
        };

        var existingRefs = (await db.Payments
            .Where(p => p.OrgId == org)
            .Select(p => p.TxnRef)
            .ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var addedPayments = false;
        foreach (var sp in seedPayments)
        {
            if (!existingRefs.Contains(sp.TxnRef))
            {
                db.Payments.Add(sp);
                existingRefs.Add(sp.TxnRef);
                addedPayments = true;
            }
        }
        if (addedPayments) await db.SaveChangesAsync();

        // Tải map TxnRef -> PaymentIntent để liên kết đối soát chính xác
        var payByRef = (await db.Payments.Where(p => p.OrgId == org).ToListAsync())
            .GroupBy(p => p.TxnRef, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var existingBatches = (await db.ReconcileBatches
            .Where(b => b.OrgId == org)
            .Select(b => b.BatchCode)
            .ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Lô đối soát nền tảng (giữ nguyên tên mã để tương thích kiểm thử)
        if (!existingBatches.Contains("REC-VCB-20250514-01")
            && payByRef.TryGetValue("TXN-REC-202501", out var p1)
            && payByRef.TryGetValue("TXN-REC-202502", out var p2))
        {
            var b0 = new ReconcileBatch
            {
                OrgId = org,
                BatchCode = "REC-VCB-20250514-01",
                BankCode = "VCB",
                AccountNo = "0011004123456",
                StatementDate = DateTime.Today.AddDays(-10),
                Note = "Sao kê tài khoản Vietcombank đợt nền tảng",
                TotalRecords = 3,
                MatchedCount = 1,
                MismatchedCount = 1,
                UnmatchedCount = 1,
                TotalAmount = 5_250_000,
                MatchedAmount = 1_500_000,
                Status = ReconcileStatus.Discrepant,
                CreatedAt = now.AddDays(-10),
                CompletedAt = now.AddDays(-10).AddHours(1)
            };
            db.ReconcileBatches.Add(b0);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                new ReconcileDetail
                {
                    BatchId = b0.Id, OrgId = org, BankTxnNo = "VCB-TXN-88123", TxnRef = "TXN-REC-202501",
                    TxnTime = now.AddDays(-12), Amount = 1_500_000, SenderAccount = "190200889988", ReceiverAccount = "0011004123456",
                    Remark = "CT DEN ORD-REC-101 MA GD TXN-REC-202501", MatchStatus = MatchStatus.Matched,
                    PaymentIntentId = p1.Id, SystemAmount = 1_500_000, DiscrepancyReason = "Khớp chuẩn mã giao dịch và số tiền.", MatchedAt = now.AddDays(-10)
                },
                new ReconcileDetail
                {
                    BatchId = b0.Id, OrgId = org, BankTxnNo = "VCB-TXN-88124", TxnRef = "TXN-REC-202502",
                    TxnTime = now.AddDays(-10), Amount = 3_000_000, SenderAccount = "045100033221", ReceiverAccount = "0011004123456",
                    Remark = "CT HD ORD-REC-102 TXN-REC-202502 NOP THIEU", MatchStatus = MatchStatus.AmountMismatch,
                    PaymentIntentId = p2.Id, SystemAmount = 3_200_000, DiscrepancyReason = "Lệch số tiền: Sao kê 3,000,000 đ, Hệ thống 3,200,000 đ (chênh lệch: -200,000 đ)."
                },
                new ReconcileDetail
                {
                    BatchId = b0.Id, OrgId = org, BankTxnNo = "VCB-TXN-88125", TxnRef = "TXN-REC-99999",
                    TxnTime = now.AddDays(-10), Amount = 750_000, SenderAccount = "007100112233", ReceiverAccount = "0011004123456",
                    Remark = "Chuyển tiền mua phụ tùng ngoài hệ thống", MatchStatus = MatchStatus.NotFound,
                    DiscrepancyReason = "Không tìm thấy giao dịch tương ứng trong hệ thống."
                }
            );
            await db.SaveChangesAsync();
            existingBatches.Add("REC-VCB-20250514-01");
        }

        // 3 lô đối soát đa ngân hàng mới (REC-VCB-202612-01, REC-TCB-202612-02, REC-BIDV-202612-03) với 16 dòng ReconcileDetail
        if (!existingBatches.Contains("REC-VCB-202612-01"))
        {
            var b1 = new ReconcileBatch
            {
                OrgId = org, BatchCode = "REC-VCB-202612-01", BankCode = "VCB", AccountNo = "0011004123456",
                StatementDate = DateTime.Today.AddDays(-2), Note = "Sao kê Vietcombank tháng 12/2026 — Đợt 1",
                TotalRecords = 6, MatchedCount = 4, MismatchedCount = 1, UnmatchedCount = 1,
                TotalAmount = 61_650_000, MatchedAmount = 55_600_000,
                Status = ReconcileStatus.Discrepant, CreatedAt = now.AddDays(-2), CompletedAt = now.AddDays(-2).AddMinutes(25)
            };
            db.ReconcileBatches.Add(b1);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                Detail(b1.Id, org, "VCB-202612-001", "TXN-HYD-202601", 4_850_000, "1029384756", "0011004123456", "BD 40000km Tucson TXN-HYD-202601", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202601")?.Id, 4_850_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-2)),
                Detail(b1.Id, org, "VCB-202612-007", "TXN-HYD-202607", 30_000_000, "001100998877", "0011004123456", "Dat coc Palisade TXN-HYD-202607", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202607")?.Id, 30_000_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-2)),
                Detail(b1.Id, org, "VCB-202612-012", "TXN-HYD-202612", 20_000_000, "045100112233", "0011004123456", "Dat coc Elantra N-Line TXN-HYD-202612", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202612")?.Id, 20_000_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-2)),
                Detail(b1.Id, org, "VCB-202612-018", "TXN-REC-202503", 750_000, "007100556677", "0011004123456", "TT phi bao tri TXN-REC-202503", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-REC-202503")?.Id, 750_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-2)),
                Detail(b1.Id, org, "VCB-202612-019", "TXN-HYD-202606", 5_400_000, "002100445566", "0011004123456", "Camera hanh trinh TXN-HYD-202606", MatchStatus.AmountMismatch, payByRef.GetValueOrDefault("TXN-HYD-202606")?.Id, 6_400_000, "Lệch số tiền: Sao kê 5,400,000 đ, Hệ thống 6,400,000 đ (chênh lệch: -1,000,000 đ).", null),
                Detail(b1.Id, org, "VCB-202612-020", "TXN-EXT-77101", 650_000, "034100889911", "0011004123456", "Thu phi dang kiem ho khach le", MatchStatus.NotFound, null, null, "Không tìm thấy giao dịch tương ứng trong hệ thống.", null)
            );
            await db.SaveChangesAsync();
        }

        if (!existingBatches.Contains("REC-TCB-202612-02"))
        {
            var b2 = new ReconcileBatch
            {
                OrgId = org, BatchCode = "REC-TCB-202612-02", BankCode = "TCB", AccountNo = "19033881122019",
                StatementDate = DateTime.Today.AddDays(-1), Note = "Sao kê Techcombank tháng 12/2026 — Đợt 2",
                TotalRecords = 5, MatchedCount = 5, MismatchedCount = 0, UnmatchedCount = 0,
                TotalAmount = 64_980_000, MatchedAmount = 64_980_000,
                Status = ReconcileStatus.Completed, CreatedAt = now.AddDays(-1), CompletedAt = now.AddDays(-1).AddMinutes(15)
            };
            db.ReconcileBatches.Add(b2);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                Detail(b2.Id, org, "TCB-202612-002", "TXN-HYD-202602", 48_500_000, "190221133445", "19033881122019", "Coc xe SantaFe Calligraphy TXN-HYD-202602", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202602")?.Id, 48_500_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1)),
                Detail(b2.Id, org, "TCB-202612-009", "TXN-HYD-202609", 12_300_000, "190887766554", "19033881122019", "Bao hiem than vo Custin TXN-HYD-202609", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202609")?.Id, 12_300_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1)),
                Detail(b2.Id, org, "TCB-202612-014", "TXN-HYD-202604", 2_450_000, "190554433221", "19033881122019", "Thay ma phanh Accent TXN-HYD-202604", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202604")?.Id, 2_450_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1)),
                Detail(b2.Id, org, "TCB-202612-015", "TXN-HYD-202605", 1_280_000, "190998811223", "19033881122019", "Bao duong 10000km Stargazer TXN-HYD-202605", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202605")?.Id, 1_280_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1)),
                Detail(b2.Id, org, "TCB-202612-016", "TXN-HYD-202608", 450_000, "190334455667", "19033881122019", "Can chinh goc dat banh xe TXN-HYD-202608", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202608")?.Id, 450_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddDays(-1))
            );
            await db.SaveChangesAsync();
        }

        if (!existingBatches.Contains("REC-BIDV-202612-03"))
        {
            var b3 = new ReconcileBatch
            {
                OrgId = org, BatchCode = "REC-BIDV-202612-03", BankCode = "BIDV", AccountNo = "21510002345678",
                StatementDate = DateTime.Today, Note = "Sao kê BIDV tháng 12/2026 — Đợt 3",
                TotalRecords = 5, MatchedCount = 3, MismatchedCount = 1, UnmatchedCount = 1,
                TotalAmount = 36_300_000, MatchedAmount = 26_350_000,
                Status = ReconcileStatus.Discrepant, CreatedAt = now.AddHours(-5), CompletedAt = now.AddHours(-4)
            };
            db.ReconcileBatches.Add(b3);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                Detail(b3.Id, org, "BIDV-202612-003", "TXN-HYD-202603", 16_900_000, "215100098765", "21510002345678", "Bao hiem vat chat Creta TXN-HYD-202603", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202603")?.Id, 16_900_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddHours(-4)),
                Detail(b3.Id, org, "BIDV-202612-010", "TXN-HYD-202610", 3_850_000, "215100076543", "21510002345678", "Thay ac quy AGM TXN-HYD-202610", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202610")?.Id, 3_850_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddHours(-4)),
                Detail(b3.Id, org, "BIDV-202612-014", "TXN-HYD-202614", 5_600_000, "215100054321", "21510002345678", "Cop dien Creta TXN-HYD-202614", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-HYD-202614")?.Id, 5_600_000, "Khớp chuẩn mã giao dịch và số tiền.", now.AddHours(-4)),
                Detail(b3.Id, org, "BIDV-202612-021", "TXN-HYD-201613", 8_500_000, "215100011223", "21510002345678", "Dong son SantaFe TXN-HYD-201613", MatchStatus.AmountMismatch, payByRef.GetValueOrDefault("TXN-HYD-201613")?.Id, 8_750_000, "Lệch số tiền: Sao kê 8,500,000 đ, Hệ thống 8,750,000 đ (chênh lệch: -250,000 đ).", null),
                Detail(b3.Id, org, "BIDV-202612-022", "TXN-EXT-88205", 1_450_000, "215100033445", "21510002345678", "Chuyen khoan nham tai khoan xuong dich vu", MatchStatus.NotFound, null, null, "Không tìm thấy giao dịch tương ứng trong hệ thống.", null)
            );
            await db.SaveChangesAsync();
        }

        await SeedRichEnterpriseDataAsync(db);
    }

    /// <summary>Backfill idempotent giao dịch VietQR, VNPay, MoMo, Chuyển khoản B2B &amp; COD Settlement TMĐT gắn mã đơn &amp; hóa đơn thực tế.</summary>
    public static async Task SeedRichEnterpriseDataAsync(AppDbContext db)
    {
        var org = TenantContext.DefaultOrgId;
        var now = DateTime.Now;

        var extraPayments = new List<PaymentIntent>
        {
            new() { OrgId = org, TxnRef = "TXN-DS-202601", OrderId = "ORD-TT-261201", Amount = 2_890_000, OrderInfo = "VietQR đơn TikTok Shop #TT261201 — Đèn màn hình LED Pro (HĐ 1C26TAA-0101)", Status = PayStatus.Paid, Provider = "vietqr", BankCode = "VCB", VnpTransactionNo = "VQR-261201-01", CreatedAt = now.AddDays(-6), PaidAt = now.AddDays(-6).AddMinutes(2) },
            new() { OrgId = org, TxnRef = "TXN-DS-202602", OrderId = "ORD-SP-261202", Amount = 1_450_000, OrderInfo = "VNPay đơn Shopee Mall #SP261202 — Hub USB-C 8-in-1 (HĐ 1C26TAA-0102)", Status = PayStatus.Paid, Provider = "vnpay", BankCode = "TCB", VnpTransactionNo = "VNP-261202-02", CreatedAt = now.AddDays(-5), PaidAt = now.AddDays(-5).AddMinutes(3) },
            new() { OrgId = org, TxnRef = "TXN-DS-202603", OrderId = "ORD-B2B-261203", Amount = 92_500_000, OrderInfo = "Chuyển khoản B2B HĐ TechCorp — 500 Bộ Quà tặng (HĐ 1C26TAA-0103)", Status = PayStatus.Paid, Provider = "bank_transfer", BankCode = "BIDV", VnpTransactionNo = "BIDV-B2B-03", CreatedAt = now.AddDays(-4), PaidAt = now.AddDays(-4).AddMinutes(14) },
            new() { OrgId = org, TxnRef = "TXN-DS-202604", OrderId = "ORD-GHTK-COD-09", Amount = 34_800_000, OrderInfo = "Đối soát giải ngân COD GHTK kỳ 09/12 — 185 đơn TMĐT (BK-GHTK-09)", Status = PayStatus.Paid, Provider = "cod_settlement", BankCode = "MB", VnpTransactionNo = "GHTK-STL-09", CreatedAt = now.AddDays(-3), PaidAt = now.AddDays(-3).AddMinutes(5) },
            new() { OrgId = org, TxnRef = "TXN-DS-202605", OrderId = "ORD-MOMO-261205", Amount = 890_000, OrderInfo = "Ví MoMo đơn livestream #MM261205 — Giá đỡ màn hình (HĐ 1C26TAA-0105)", Status = PayStatus.Pending, Provider = "momo", BankCode = "MOMO", CreatedAt = now.AddDays(-2) },
            new() { OrgId = org, TxnRef = "TXN-DS-202606", OrderId = "ORD-GHN-COD-12", Amount = 19_600_000, OrderInfo = "Chờ đối soát COD Giao Hàng Nhanh đợt 12 (BK-GHN-12)", Status = PayStatus.Pending, Provider = "cod_settlement", BankCode = "VPBank", CreatedAt = now.AddDays(-1) },
            new() { OrgId = org, TxnRef = "TXN-DS-202607", OrderId = "ORD-TT-261207", Amount = 1_650_000, OrderInfo = "Hoàn tiền đơn TikTok #TT261207 — Khách hoàn hàng do đổi size", Status = PayStatus.Refunded, Provider = "vietqr", BankCode = "ACB", VnpTransactionNo = "VQR-261207-07", CreatedAt = now.AddDays(-2), PaidAt = now.AddDays(-2).AddMinutes(4), RefundedAt = now.AddHours(-10), RefundReason = "Khách hoàn COD trước khi xuất kho" },
            new() { OrgId = org, TxnRef = "TXN-DS-202608", OrderId = "ORD-1688-NK08", Amount = 45_000_000, OrderInfo = "Chuyển khoản ủy thác NK lô LOT-CO-2026-01 — lỗi hạn mức ngày", Status = PayStatus.Failed, Provider = "bank_transfer", BankCode = "VCB", ResponseCode = "51", CreatedAt = now.AddHours(-12) }
        };

        var existingRefs = (await db.Payments
            .Where(p => p.OrgId == org)
            .Select(p => p.TxnRef)
            .ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var added = false;
        foreach (var p in extraPayments)
        {
            if (!existingRefs.Contains(p.TxnRef))
            {
                db.Payments.Add(p);
                existingRefs.Add(p.TxnRef);
                added = true;
            }
        }
        if (added) await db.SaveChangesAsync();

        if (!await db.ReconcileBatches.AnyAsync(b => b.OrgId == org && b.BatchCode == "REC-VIETQR-202612-04"))
        {
            var payByRef = (await db.Payments.Where(p => p.OrgId == org).ToListAsync())
                .GroupBy(p => p.TxnRef, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var b4 = new ReconcileBatch
            {
                OrgId = org,
                BatchCode = "REC-VIETQR-202612-04",
                BankCode = "MB",
                AccountNo = "888866669999",
                StatementDate = DateTime.Today,
                Note = "Đối soát VietQR TMĐT & Giải ngân COD GHTK tháng 12/2026",
                TotalRecords = 4,
                MatchedCount = 3,
                MismatchedCount = 0,
                UnmatchedCount = 1,
                TotalAmount = 132_140_000,
                MatchedAmount = 130_190_000,
                Status = ReconcileStatus.Discrepant,
                CreatedAt = now.AddHours(-3),
                CompletedAt = now.AddHours(-2)
            };
            db.ReconcileBatches.Add(b4);
            await db.SaveChangesAsync();

            db.ReconcileDetails.AddRange(
                Detail(b4.Id, org, "VQR-261201-01", "TXN-DS-202601", 2_890_000, "102200334455", "888866669999", "VietQR TikTok ORD-TT-261201 TXN-DS-202601", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-DS-202601")?.Id, 2_890_000, "Khớp chuẩn VietQR và mã đơn.", now.AddHours(-2)),
                Detail(b4.Id, org, "BIDV-B2B-03", "TXN-DS-202603", 92_500_000, "215100088990", "888866669999", "CK B2B TechCorp TXN-DS-202603", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-DS-202603")?.Id, 92_500_000, "Khớp chuẩn giao dịch B2B.", now.AddHours(-2)),
                Detail(b4.Id, org, "GHTK-STL-09", "TXN-DS-202604", 34_800_000, "190331122001", "888866669999", "GHTK giai ngan COD ky 09 TXN-DS-202604", MatchStatus.Matched, payByRef.GetValueOrDefault("TXN-DS-202604")?.Id, 34_800_000, "Khớp bảng kê COD GHTK.", now.AddHours(-2)),
                Detail(b4.Id, org, "MB-COD-9901", "TXN-GHN-EXTRA", 1_950_000, "034100778899", "888866669999", "Tien thu ho don ngoai ky", MatchStatus.NotFound, null, null, "Chưa có PaymentIntent tương ứng.", null)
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

    /// <summary>Bổ sung cột mới idempotent cho DB SQLite/Postgres cũ khi EnsureCreated() không tự ALTER TABLE.</summary>
    private static async Task MigrateAutoAsync(AppDbContext db)
    {
        if (db.Database.IsNpgsql())
        {
            var sql = new[]
            {
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"RefundedAt\" timestamp NULL",
                "ALTER TABLE \"Payments\" ADD COLUMN IF NOT EXISTS \"RefundReason\" text NULL"
            };
            foreach (var s in sql)
                try { await db.Database.ExecuteSqlRawAsync(s); } catch (Exception ex) { Serilog.Log.Warning("MigrateAutoAsync Postgres: {Msg}", ex.Message); }
        }
        else if (db.Database.IsSqlite())
        {
            var conn = db.Database.GetDbConnection();
            if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info('Payments');";
            var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var r = await cmd.ExecuteReaderAsync())
                while (await r.ReadAsync()) cols.Add(r.GetString(1));
            if (!cols.Contains("RefundedAt"))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Payments ADD COLUMN RefundedAt TEXT NULL");
            if (!cols.Contains("RefundReason"))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE Payments ADD COLUMN RefundReason TEXT NULL");
        }
    }
}
