using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;
using PdfSharpCore;
using PdfSharpCore.Drawing;
using PdfSharpCore.Fonts;
using PdfSharpCore.Pdf;

namespace MiniPay.Services;

/// <summary>
/// FontResolver hỗ trợ Unicode tiếng Việt chuẩn trên Linux Docker (DejaVu Sans) và Windows (Arial/Segoe UI).
/// Thuần managed C# với PdfSharpCore (0 MB native SkiaSharp).
/// </summary>
public sealed class MiniPayFontResolver : IFontResolver
{
    public string DefaultFontName => "MiniPaySans";

    private static readonly Lazy<(byte[] Regular, byte[] Bold)> Fonts = new(LoadFontBytes);

    private static (byte[] Regular, byte[] Bold) LoadFontBytes()
    {
        string[] regularCandidates =
        [
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/dejavu/DejaVuSans.ttf",
            @"C:\Windows\Fonts\arial.ttf",
            @"C:\Windows\Fonts\segoeui.ttf",
            @"C:\Windows\Fonts\tahoma.ttf"
        ];
        string[] boldCandidates =
        [
            "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
            "/usr/share/fonts/dejavu/DejaVuSans-Bold.ttf",
            @"C:\Windows\Fonts\arialbd.ttf",
            @"C:\Windows\Fonts\segoeuib.ttf",
            @"C:\Windows\Fonts\tahomabd.ttf"
        ];

        var regPath = regularCandidates.FirstOrDefault(File.Exists);
        var boldPath = boldCandidates.FirstOrDefault(File.Exists) ?? regPath;

        if (regPath is null)
            throw new FileNotFoundException("Không tìm thấy font Unicode (DejaVuSans/Arial) cho PdfSharpCore.");

        var reg = File.ReadAllBytes(regPath);
        var bold = boldPath is not null ? File.ReadAllBytes(boldPath) : reg;
        return (reg, bold);
    }

    public byte[] GetFont(string faceName) =>
        faceName.EndsWith("#b", StringComparison.OrdinalIgnoreCase) ? Fonts.Value.Bold : Fonts.Value.Regular;

    public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic)
        => new(isBold ? "MiniPaySans#b" : "MiniPaySans#r");
}

public sealed class ExportService
{
    private const string FontFamily = "MiniPaySans";
    private static int _fontInit;

    static ExportService()
    {
        EnsureFontResolver();
    }

    public static void EnsureFontResolver()
    {
        if (Interlocked.Exchange(ref _fontInit, 1) == 0)
        {
            try
            {
                GlobalFontSettings.FontResolver = new MiniPayFontResolver();
            }
            catch (InvalidOperationException ex)
            {
                // FontResolver đã được đăng ký trước đó trên AppDomain
                Console.Error.WriteLine($"[MiniPay] FontResolver already initialized ({ex.GetType().Name})");
            }
        }
    }

    public async Task<byte[]> BuildPaymentsExcelAsync(AppDbContext db, Guid orgId, string? status = null, string? provider = null)
    {
        var orgName = await db.Orgs.Where(o => o.Id == orgId).Select(o => o.Name).FirstOrDefaultAsync()
            ?? "Doanh nghiệp";

        var payQuery = db.Payments.Where(p => p.OrgId == orgId);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<PayStatus>(status, true, out var st))
            payQuery = payQuery.Where(p => p.Status == st);
        if (!string.IsNullOrWhiteSpace(provider))
            payQuery = payQuery.Where(p => p.Provider == provider);

        var payments = await payQuery.OrderByDescending(p => p.CreatedAt).AsNoTracking().ToListAsync();
        var batches = await db.ReconcileBatches
            .Include(b => b.Details)
            .Where(b => b.OrgId == orgId)
            .OrderByDescending(b => b.CreatedAt)
            .ToListAsync();

        using var wb = new XLWorkbook();

        // Sheet 1: Giao dịch thanh toán
        var wsPay = wb.Worksheets.Add("GiaoDich");
        string[] payHeaders =
        {
            "STT", "Mã giao dịch", "Mã đơn hàng", "Kênh thanh toán", "Ngân hàng",
            "Số tiền (VND)", "Phí MDR + VAT", "Thực nhận (Net)", "Trạng thái", "Mã tham chiếu NH",
            "Nội dung thanh toán", "Thời gian tạo", "Thời gian thanh toán", "Ghi chú hoàn tiền"
        };
        double[] payWidths = { 6, 22, 18, 16, 12, 18, 16, 18, 18, 20, 42, 19, 19, 30 };
        WriteHeaderRow(wsPay, payHeaders, payWidths);

        var row = 2;
        for (var i = 0; i < payments.Count; i++)
        {
            var p = payments[i];
            var fee = p.PlatformFeeAmount + p.VatOnFeeAmount;
            var net = p.NetAmount > 0 ? p.NetAmount : Math.Max(0, p.Amount - fee);
            wsPay.Cell(row, 1).Value = i + 1;
            wsPay.Cell(row, 2).Value = p.TxnRef;
            wsPay.Cell(row, 3).Value = p.OrderId;
            wsPay.Cell(row, 4).Value = FormatProvider(p.Provider);
            wsPay.Cell(row, 5).Value = p.BankCode ?? "-";
            wsPay.Cell(row, 6).Value = p.Amount;
            wsPay.Cell(row, 6).Style.NumberFormat.Format = "#,##0";
            wsPay.Cell(row, 7).Value = fee;
            wsPay.Cell(row, 7).Style.NumberFormat.Format = "#,##0";
            wsPay.Cell(row, 8).Value = net;
            wsPay.Cell(row, 8).Style.NumberFormat.Format = "#,##0";
            wsPay.Cell(row, 9).Value = FormatPayStatus(p.Status);
            wsPay.Cell(row, 10).Value = p.VnpTransactionNo ?? "-";
            wsPay.Cell(row, 11).Value = p.OrderInfo;
            wsPay.Cell(row, 12).Value = p.CreatedAt.ToString("yyyy-MM-dd HH:mm");
            wsPay.Cell(row, 13).Value = p.PaidAt?.ToString("yyyy-MM-dd HH:mm") ?? "-";
            wsPay.Cell(row, 14).Value = p.RefundReason ?? "";
            StyleDataRow(wsPay, row, payHeaders.Length, i % 2 == 1);
            row++;
        }

        wsPay.Cell(row, 1).Value = "";
        wsPay.Cell(row, 2).Value = $"Tổng ({orgName})";
        wsPay.Cell(row, 5).Value = $"{payments.Count} GD";
        wsPay.Cell(row, 6).Value = payments.Sum(x => x.Amount);
        wsPay.Cell(row, 6).Style.NumberFormat.Format = "#,##0";
        wsPay.Cell(row, 7).Value = payments.Sum(x => x.PlatformFeeAmount + x.VatOnFeeAmount);
        wsPay.Cell(row, 7).Style.NumberFormat.Format = "#,##0";
        wsPay.Cell(row, 8).Value = payments.Sum(x => x.NetAmount > 0 ? x.NetAmount : Math.Max(0, x.Amount - x.PlatformFeeAmount - x.VatOnFeeAmount));
        wsPay.Cell(row, 8).Style.NumberFormat.Format = "#,##0";
        StyleTotalRow(wsPay, row, payHeaders.Length);

        // Sheet 2: Đợt đối soát sao kê
        var wsBatch = wb.Worksheets.Add("DotDoiSoat");
        string[] batchHeaders =
        {
            "STT", "Mã đợt đối soát", "Ngân hàng", "Số tài khoản", "Ngày sao kê",
            "Tổng dòng", "Khớp chuẩn", "Lệch tiền", "Chưa tìm thấy",
            "Tổng tiền sao kê (VND)", "Tiền đã khớp (VND)", "Trạng thái", "Ghi chú"
        };
        double[] batchWidths = { 6, 22, 12, 18, 14, 12, 12, 12, 14, 22, 22, 18, 36 };
        WriteHeaderRow(wsBatch, batchHeaders, batchWidths);

        row = 2;
        for (var i = 0; i < batches.Count; i++)
        {
            var b = batches[i];
            wsBatch.Cell(row, 1).Value = i + 1;
            wsBatch.Cell(row, 2).Value = b.BatchCode;
            wsBatch.Cell(row, 3).Value = b.BankCode;
            wsBatch.Cell(row, 4).Value = b.AccountNo ?? "-";
            wsBatch.Cell(row, 5).Value = b.StatementDate.ToString("yyyy-MM-dd");
            wsBatch.Cell(row, 6).Value = b.TotalRecords;
            wsBatch.Cell(row, 7).Value = b.MatchedCount;
            wsBatch.Cell(row, 8).Value = b.MismatchedCount;
            wsBatch.Cell(row, 9).Value = b.UnmatchedCount;
            wsBatch.Cell(row, 10).Value = b.TotalAmount;
            wsBatch.Cell(row, 10).Style.NumberFormat.Format = "#,##0";
            wsBatch.Cell(row, 11).Value = b.MatchedAmount;
            wsBatch.Cell(row, 11).Style.NumberFormat.Format = "#,##0";
            wsBatch.Cell(row, 12).Value = FormatBatchStatus(b.Status);
            wsBatch.Cell(row, 13).Value = b.Note ?? "";
            StyleDataRow(wsBatch, row, batchHeaders.Length, i % 2 == 1);
            row++;
        }

        // Sheet 3: Chi tiết đối soát
        var wsDtl = wb.Worksheets.Add("ChiTietDoiSoat");
        string[] dtlHeaders =
        {
            "Mã đợt", "Mã GD ngân hàng", "Mã GD hệ thống", "Thời gian GD",
            "Tiền sao kê (VND)", "Tiền hệ thống (VND)", "Kết quả",
            "Tài khoản gửi", "Nội dung chuyển khoản", "Diễn giải"
        };
        double[] dtlWidths = { 22, 20, 20, 18, 18, 18, 16, 18, 36, 40 };
        WriteHeaderRow(wsDtl, dtlHeaders, dtlWidths);

        row = 2;
        var dtlIndex = 0;
        foreach (var b in batches)
        {
            foreach (var d in b.Details.OrderBy(x => x.Id))
            {
                wsDtl.Cell(row, 1).Value = b.BatchCode;
                wsDtl.Cell(row, 2).Value = d.BankTxnNo;
                wsDtl.Cell(row, 3).Value = d.TxnRef ?? "-";
                wsDtl.Cell(row, 4).Value = d.TxnTime.ToString("yyyy-MM-dd HH:mm");
                wsDtl.Cell(row, 5).Value = d.Amount;
                wsDtl.Cell(row, 5).Style.NumberFormat.Format = "#,##0";
                wsDtl.Cell(row, 6).Value = d.SystemAmount ?? 0;
                wsDtl.Cell(row, 6).Style.NumberFormat.Format = "#,##0";
                wsDtl.Cell(row, 7).Value = FormatMatchStatus(d.MatchStatus);
                wsDtl.Cell(row, 8).Value = d.SenderAccount ?? "-";
                wsDtl.Cell(row, 9).Value = d.Remark;
                wsDtl.Cell(row, 10).Value = d.DiscrepancyReason ?? "";
                StyleDataRow(wsDtl, row, dtlHeaders.Length, dtlIndex % 2 == 1);
                row++;
                dtlIndex++;
            }
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public async Task<byte[]> BuildPaymentsPdfAsync(AppDbContext db, Guid orgId, string? status = null, string? provider = null)
    {
        var orgName = await db.Orgs.Where(o => o.Id == orgId).Select(o => o.Name).FirstOrDefaultAsync()
            ?? "Doanh nghiệp";

        var payQuery = db.Payments.Where(p => p.OrgId == orgId);
        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<PayStatus>(status, true, out var st))
            payQuery = payQuery.Where(p => p.Status == st);
        if (!string.IsNullOrWhiteSpace(provider))
            payQuery = payQuery.Where(p => p.Provider == provider);

        var payments = await payQuery.OrderByDescending(p => p.CreatedAt).AsNoTracking().ToListAsync();
        var batches = await db.ReconcileBatches.Where(b => b.OrgId == orgId).OrderByDescending(b => b.CreatedAt).ToListAsync();

        var netSettled = payments.Where(p => p.Status is PayStatus.Paid or PayStatus.SettledToBank).Sum(p => p.Amount);
        var pendingAmount = payments.Where(p => p.Status is PayStatus.Pending or PayStatus.Initiated or PayStatus.Authorized).Sum(p => p.Amount);
        var refundedAmount = payments.Where(p => p.Status is PayStatus.Refunded or PayStatus.PartiallyRefunded).Sum(p => p.RefundedAmount > 0 ? p.RefundedAmount : p.Amount);
        var totalRecRecords = batches.Sum(b => b.TotalRecords);
        var matchedRecords = batches.Sum(b => b.MatchedCount);
        var matchRate = totalRecRecords > 0 ? Math.Round((double)matchedRecords * 100.0 / totalRecRecords, 1) : 0;

        string[] headers = ["STT", "Mã GD", "Mã đơn", "Kênh", "NH", "Nội dung thanh toán", "Số tiền (VND)", "Trạng thái", "Thời gian"];
        double[] colWeights = [0.5, 1.8, 1.5, 1.1, 0.8, 3.0, 1.5, 1.4, 1.4];
        bool[] rightAlign = [false, false, false, false, false, false, true, false, false];

        var rows = payments.Select((p, idx) => new[]
        {
            (idx + 1).ToString(),
            p.TxnRef,
            p.OrderId,
            FormatProvider(p.Provider),
            p.BankCode ?? "-",
            Truncate(p.OrderInfo, 44),
            $"{p.Amount:N0}",
            FormatPayStatus(p.Status),
            p.CreatedAt.ToString("dd/MM/yy HH:mm")
        }).ToList();

        var kpis = new (string Label, string Value, string Color)[]
        {
            ("ĐÃ THU RÒNG (NET)", $"{netSettled:N0} đ", "#0F766E"),
            ("CHỜ THANH TOÁN", $"{pendingAmount:N0} đ", "#B45309"),
            ("ĐÃ HOÀN TIỀN", $"{refundedAmount:N0} đ", "#B91C1C"),
            ("TỶ LỆ KHỚP SAO KÊ", $"{matchRate:0.0}% ({matchedRecords}/{totalRecRecords})", "#0369A1")
        };

        return BuildTablePdf(
            "BÁO CÁO GIAO DỊCH THANH TOÁN & ĐỐI SOÁT NGÂN HÀNG",
            $"Đơn vị: {orgName}  |  Kênh: VietQR · VNPay · MoMo · Chuyển khoản  |  {payments.Count} GD · {batches.Count} đợt đối soát",
            kpis,
            headers,
            colWeights,
            rightAlign,
            rows,
            landscape: true);
    }

    public async Task<byte[]?> BuildReceiptPdfAsync(AppDbContext db, Guid orgId, long paymentId)
    {
        var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == paymentId && x.OrgId == orgId);
        if (p is null) return null;

        var orgName = await db.Orgs.Where(o => o.Id == orgId).Select(o => o.Name).FirstOrDefaultAsync()
            ?? "Doanh nghiệp";

        EnsureFontResolver();
        using var doc = new PdfDocument();
        doc.Info.Title = $"Bien lai {p.TxnRef}";
        var page = doc.AddPage();
        page.Size = PageSize.A4;
        page.Orientation = PageOrientation.Portrait;

        using var gfx = XGraphics.FromPdfPage(page);
        var fTitle = new XFont(FontFamily, 14, XFontStyle.Bold);
        var fSub = new XFont(FontFamily, 9.5, XFontStyle.Regular);
        var fBold = new XFont(FontFamily, 9.5, XFontStyle.Bold);
        var fBig = new XFont(FontFamily, 18, XFontStyle.Bold);
        var fSmall = new XFont(FontFamily, 8.5, XFontStyle.Regular);

        var tealBrush = new XSolidBrush(XColor.FromArgb(15, 118, 110));
        var darkBrush = new XSolidBrush(XColor.FromArgb(15, 23, 42));
        var mutedBrush = new XSolidBrush(XColor.FromArgb(71, 85, 105));
        var borderPen = new XPen(XColor.FromArgb(203, 213, 225), 0.8);
        var softTealBrush = new XSolidBrush(XColor.FromArgb(240, 253, 250));

        double x = 36, y = 36, w = page.Width - 72;
        var receiptNo = $"BL-{p.Id:D6}";

        // Header Box
        gfx.DrawRectangle(borderPen, x, y, w, 92);
        gfx.DrawString(orgName.ToUpperInvariant(), fBold, tealBrush, new XRect(x + 14, y + 12, w * 0.6, 16), XStringFormats.TopLeft);
        gfx.DrawString("Hệ thống Thanh toán Điện tử MiniPay", fSmall, mutedBrush, new XRect(x + 14, y + 28, w * 0.6, 14), XStringFormats.TopLeft);
        gfx.DrawString($"Số biên lai: {receiptNo}", fBold, darkBrush, new XRect(x + w * 0.6, y + 12, w * 0.4 - 14, 16), XStringFormats.TopRight);
        gfx.DrawString($"Ngày lập: {DateTime.Now:dd/MM/yyyy HH:mm}", fSmall, mutedBrush, new XRect(x + w * 0.6, y + 28, w * 0.4 - 14, 14), XStringFormats.TopRight);
        gfx.DrawLine(borderPen, x + 14, y + 48, x + w - 14, y + 48);
        gfx.DrawString("BIÊN LAI THU TIỀN / XÁC NHẬN THANH TOÁN", fTitle, tealBrush, new XRect(x, y + 54, w, 20), XStringFormats.TopCenter);
        gfx.DrawString($"Trạng thái: {FormatPayStatus(p.Status).ToUpperInvariant()}", fSmall, tealBrush, new XRect(x, y + 73, w, 14), XStringFormats.TopCenter);
        y += 108;

        // Amount Box
        gfx.DrawRectangle(borderPen, softTealBrush, x, y, w, 68);
        gfx.DrawString("SỐ TIỀN GIAO DỊCH", fSmall, tealBrush, new XRect(x + 14, y + 8, w - 28, 14), XStringFormats.TopLeft);
        gfx.DrawString($"{p.Amount:N0} VND", fBig, tealBrush, new XRect(x + 14, y + 23, w - 28, 24), XStringFormats.TopLeft);
        gfx.DrawString($"Bằng chữ: {NumberToVietnameseWords(p.Amount)} đồng.", fSmall, mutedBrush, new XRect(x + 14, y + 49, w - 28, 14), XStringFormats.TopLeft);
        y += 84;

        // Details Table
        var items = new List<(string K, string V)>
        {
            ("Mã giao dịch (TxnRef)", p.TxnRef),
            ("Mã đơn hàng (OrderId)", p.OrderId),
            ("Kênh thanh toán", FormatProvider(p.Provider)),
            ("Ngân hàng / Ví", p.BankCode ?? "-"),
            ("Mã tham chiếu ngân hàng", p.VnpTransactionNo ?? "Chưa phát sinh"),
            ("Phí MDR + VAT", $"{(p.PlatformFeeAmount + p.VatOnFeeAmount):N0} đ"),
            ("Thời gian khởi tạo", p.CreatedAt.ToString("dd/MM/yyyy HH:mm:ss")),
            ("Thời gian thanh toán", p.PaidAt?.ToString("dd/MM/yyyy HH:mm:ss") ?? "Chưa xác nhận"),
            ("Nội dung thanh toán", Truncate(p.OrderInfo, 70))
        };
        if (p.RefundedAt.HasValue || !string.IsNullOrWhiteSpace(p.RefundReason))
            items.Add(("Hoàn tiền", $"{p.RefundedAt?.ToString("dd/MM/yyyy HH:mm") ?? ""} — {p.RefundReason ?? ""}"));

        var rowH = 24.0;
        var labelW = 175.0;
        var zebra = new XSolidBrush(XColor.FromArgb(248, 250, 252));
        foreach (var (k, v) in items)
        {
            gfx.DrawRectangle(borderPen, zebra, x, y, labelW, rowH);
            gfx.DrawRectangle(borderPen, x + labelW, y, w - labelW, rowH);
            gfx.DrawString(k, fBold, mutedBrush, new XRect(x + 8, y + 5, labelW - 14, rowH), XStringFormats.TopLeft);
            gfx.DrawString(v, fSub, darkBrush, new XRect(x + labelW + 8, y + 5, w - labelW - 14, rowH), XStringFormats.TopLeft);
            y += rowH;
        }

        // Signature section
        y += 32;
        gfx.DrawString("NGƯỜI NỘP TIỀN / ĐỐI TÁC", fBold, darkBrush, new XRect(x, y, w / 2, 16), XStringFormats.TopCenter);
        gfx.DrawString("ĐẠI DIỆN ĐƠN VỊ THU TIỀN", fBold, darkBrush, new XRect(x + w / 2, y, w / 2, 16), XStringFormats.TopCenter);
        y += 16;
        gfx.DrawString("(Ký, ghi rõ họ tên)", fSmall, mutedBrush, new XRect(x, y, w / 2, 14), XStringFormats.TopCenter);
        gfx.DrawString("(Xác nhận điện tử / Ký tên)", fSmall, mutedBrush, new XRect(x + w / 2, y, w / 2, 14), XStringFormats.TopCenter);
        y += 46;
        gfx.DrawString("........................................", fSmall, mutedBrush, new XRect(x, y, w / 2, 14), XStringFormats.TopCenter);
        gfx.DrawString("........................................", fSmall, mutedBrush, new XRect(x + w / 2, y, w / 2, 14), XStringFormats.TopCenter);

        gfx.DrawString($"Biên lai điện tử {receiptNo} được tạo tự động bởi hệ thống MiniPay.", fSmall, mutedBrush,
            new XRect(x, page.Height - 40, w, 16), XStringFormats.TopCenter);

        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    public byte[] BuildGenericTableExcel(string sheetName, string[] headers, IEnumerable<object?[]> rows, double[]? widths = null)
    {
        using var wb = new XLWorkbook();
        var cleanName = new string(sheetName.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (string.IsNullOrWhiteSpace(cleanName)) cleanName = "DuLieu";
        if (cleanName.Length > 30) cleanName = cleanName[..30];

        var ws = wb.Worksheets.Add(cleanName);
        var w = widths ?? headers.Select(h => Math.Max(14.0, Math.Min(38.0, h.Length * 1.4 + 4))).ToArray();
        WriteHeaderRow(ws, headers, w);

        var r = 2;
        var idx = 0;
        foreach (var rowData in rows)
        {
            for (var c = 0; c < headers.Length; c++)
            {
                var val = c < rowData.Length ? rowData[c] : null;
                var cell = ws.Cell(r, c + 1);
                switch (val)
                {
                    case long lv:
                        cell.Value = lv;
                        cell.Style.NumberFormat.Format = "#,##0";
                        break;
                    case int iv:
                        cell.Value = iv;
                        cell.Style.NumberFormat.Format = "#,##0";
                        break;
                    case decimal dv:
                        cell.Value = dv;
                        cell.Style.NumberFormat.Format = "#,##0.##";
                        break;
                    case double dbv:
                        cell.Value = dbv;
                        cell.Style.NumberFormat.Format = "#,##0.##";
                        break;
                    default:
                        cell.Value = val?.ToString() ?? "";
                        break;
                }
            }
            StyleDataRow(ws, r, headers.Length, idx % 2 == 1);
            r++;
            idx++;
        }

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    public byte[] BuildTablePdf(
        string title,
        string subtitle,
        (string Label, string Value, string Color)[] kpis,
        string[] headers,
        double[] colWeights,
        bool[] rightAlign,
        List<string[]> rows,
        bool landscape = true)
    {
        EnsureFontResolver();
        using var doc = new PdfDocument();
        doc.Info.Title = title;

        var fTitle = new XFont(FontFamily, 13, XFontStyle.Bold);
        var fSub = new XFont(FontFamily, 8.5, XFontStyle.Regular);
        var fKpiLbl = new XFont(FontFamily, 7.2, XFontStyle.Bold);
        var fKpiVal = new XFont(FontFamily, 10.5, XFontStyle.Bold);
        var fHdr = new XFont(FontFamily, 8, XFontStyle.Bold);
        var fCell = new XFont(FontFamily, 7.8, XFontStyle.Regular);
        var fFoot = new XFont(FontFamily, 8, XFontStyle.Regular);

        var tealBrush = new XSolidBrush(XColor.FromArgb(15, 118, 110));
        var tealPen = new XPen(XColor.FromArgb(15, 118, 110), 1.4);
        var whiteBrush = XBrushes.White;
        var darkBrush = new XSolidBrush(XColor.FromArgb(15, 23, 42));
        var mutedBrush = new XSolidBrush(XColor.FromArgb(71, 85, 105));
        var borderPen = new XPen(XColor.FromArgb(226, 232, 240), 0.6);
        var zebraBrush = new XSolidBrush(XColor.FromArgb(248, 250, 252));

        var totalWeight = colWeights.Sum();
        var pageNum = 0;
        var rowIndex = 0;

        do
        {
            pageNum++;
            var page = doc.AddPage();
            page.Size = headers.Length > 28 ? PageSize.A2 : headers.Length > 14 ? PageSize.A3 : PageSize.A4;
            page.Orientation = landscape ? PageOrientation.Landscape : PageOrientation.Portrait;

            using var gfx = XGraphics.FromPdfPage(page);
            double margin = 24;
            double contentW = page.Width - margin * 2;
            double y = margin;

            // Header
            gfx.DrawString(title, fTitle, tealBrush, new XRect(margin, y, contentW * 0.72, 18), XStringFormats.TopLeft);
            gfx.DrawString($"Ngày xuất: {DateTime.Now:dd/MM/yyyy HH:mm}", fSub, mutedBrush, new XRect(margin + contentW * 0.72, y + 2, contentW * 0.28, 14), XStringFormats.TopRight);
            y += 19;
            gfx.DrawString(subtitle, fSub, mutedBrush, new XRect(margin, y, contentW, 14), XStringFormats.TopLeft);
            y += 17;
            gfx.DrawLine(tealPen, margin, y, margin + contentW, y);
            y += 10;

            // KPI Boxes on first page
            if (pageNum == 1 && kpis.Length > 0)
            {
                var gap = 8.0;
                var boxW = (contentW - gap * (kpis.Length - 1)) / kpis.Length;
                for (var k = 0; k < kpis.Length; k++)
                {
                    var bx = margin + k * (boxW + gap);
                    gfx.DrawRectangle(borderPen, zebraBrush, bx, y, boxW, 38);
                    gfx.DrawString(kpis[k].Label, fKpiLbl, mutedBrush, new XRect(bx + 8, y + 6, boxW - 16, 12), XStringFormats.TopLeft);
                    gfx.DrawString(kpis[k].Value, fKpiVal, ParseHexBrush(kpis[k].Color), new XRect(bx + 8, y + 19, boxW - 16, 16), XStringFormats.TopLeft);
                }
                y += 48;
            }

            // Table Header
            var minW = Math.Min(30, contentW / headers.Length); // cột nào cũng đủ chỗ cho lề ô, không âm
            var colWidths = colWeights.Select(w => minW + (contentW - minW * headers.Length) * (w / totalWeight)).ToArray();
            var hdrH = 21.0;
            double cx = margin;
            for (var c = 0; c < headers.Length; c++)
            {
                gfx.DrawRectangle(tealBrush, cx, y, colWidths[c], hdrH);
                var fmt = rightAlign[c] ? XStringFormats.CenterRight : XStringFormats.CenterLeft;
                gfx.DrawString(headers[c], fHdr, whiteBrush, new XRect(cx + 4, y, colWidths[c] - 8, hdrH), fmt);
                cx += colWidths[c];
            }
            y += hdrH;

            // Table Rows
            var maxBottom = page.Height - 38;
            var rowH = 18.0;
            while (rowIndex < rows.Count && y + rowH <= maxBottom)
            {
                var rowData = rows[rowIndex];
                cx = margin;
                var isEven = rowIndex % 2 == 1;
                for (var c = 0; c < headers.Length; c++)
                {
                    if (isEven) gfx.DrawRectangle(zebraBrush, cx, y, colWidths[c], rowH);
                    gfx.DrawLine(borderPen, cx, y + rowH, cx + colWidths[c], y + rowH);
                    var val = c < rowData.Length ? rowData[c] : "";
                    var maxChars = Math.Max(6, (int)(colWidths[c] / 4.6));
                    var txt = Truncate(val, maxChars);
                    var fmt = rightAlign[c] ? XStringFormats.CenterRight : XStringFormats.CenterLeft;
                    gfx.DrawString(txt, fCell, darkBrush, new XRect(cx + 4, y, colWidths[c] - 8, rowH), fmt);
                    cx += colWidths[c];
                }
                y += rowH;
                rowIndex++;
            }

            // Footer
            gfx.DrawString("MiniPay · Hệ thống Cổng Thanh toán & Đối soát Ngân hàng", fFoot, mutedBrush,
                new XRect(margin, page.Height - 28, contentW * 0.7, 14), XStringFormats.TopLeft);
            gfx.DrawString($"Trang {pageNum}", fFoot, mutedBrush,
                new XRect(margin + contentW * 0.7, page.Height - 28, contentW * 0.3, 14), XStringFormats.TopRight);
        } while (rowIndex < rows.Count);

        using var ms = new MemoryStream();
        doc.Save(ms, false);
        return ms.ToArray();
    }

    private static XBrush ParseHexBrush(string hex)
    {
        var h = hex.TrimStart('#');
        if (h.Length == 6 &&
            byte.TryParse(h[..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(h[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(h[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
            return new XSolidBrush(XColor.FromArgb(r, g, b));
        return new XSolidBrush(XColor.FromArgb(15, 118, 110));
    }

    private static string Truncate(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    private static void WriteHeaderRow(IXLWorksheet ws, string[] headers, double[] widths)
    {
        for (var c = 0; c < headers.Length; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = headers[c];
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F766E");
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Font.Bold = true;
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#0D9488");
            ws.Column(c + 1).Width = c < widths.Length ? widths[c] : 18;
        }
        ws.Row(1).Height = 24;
        ws.SheetView.FreezeRows(1);
    }

    private static void StyleDataRow(IXLWorksheet ws, int row, int colCount, bool striped)
    {
        for (var c = 1; c <= colCount; c++)
        {
            var cell = ws.Cell(row, c);
            if (striped) cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
            cell.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
            cell.Style.Border.BottomBorderColor = XLColor.FromHtml("#E2E8F0");
            cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        }
    }

    private static void StyleTotalRow(IXLWorksheet ws, int row, int colCount)
    {
        for (var c = 1; c <= colCount; c++)
        {
            var cell = ws.Cell(row, c);
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#CCFBF1");
            cell.Style.Font.Bold = true;
            cell.Style.Border.TopBorder = XLBorderStyleValues.Medium;
            cell.Style.Border.TopBorderColor = XLColor.FromHtml("#0F766E");
        }
    }

    public static string FormatProvider(string? provider) => (provider ?? "").ToLowerInvariant() switch
    {
        "vietqr" or "bank_qr" => "VietQR",
        "vnpay" => "VNPay",
        "momo" => "MoMo",
        "bank_transfer" => "Chuyển khoản B2B",
        "cod_settlement" => "Đối soát COD",
        "internal" => "Nội bộ",
        _ => provider ?? "-"
    };

    public static string FormatPayStatus(PayStatus status) => status switch
    {
        PayStatus.Initiated => "Khởi tạo",
        PayStatus.Pending => "Chờ thanh toán",
        PayStatus.Authorized => "Đã ủy quyền",
        PayStatus.Paid => "Đã thanh toán",
        PayStatus.SettledToBank => "Đã quyết toán NH",
        PayStatus.PartiallyRefunded => "Hoàn một phần",
        PayStatus.Refunded => "Đã hoàn tiền",
        PayStatus.Disputed => "Đang tranh chấp",
        PayStatus.ChargebackLost => "Thua Chargeback",
        PayStatus.Expired => "Hết hạn",
        PayStatus.Cancelled => "Đã hủy",
        PayStatus.PartialPaid => "Thanh toán thiếu",
        PayStatus.Failed => "Thất bại",
        _ => status.ToString()
    };

    public static string FormatBatchStatus(ReconcileStatus status) => status switch
    {
        ReconcileStatus.Completed => "Khớp hoàn toàn",
        ReconcileStatus.Discrepant => "Có sai lệch",
        _ => "Chờ xử lý"
    };

    public static string FormatMatchStatus(MatchStatus status) => status switch
    {
        MatchStatus.Matched => "Khớp chuẩn",
        MatchStatus.AmountMismatch => "Lệch số tiền",
        MatchStatus.NotFound => "Chưa thấy",
        _ => "Chờ đối soát"
    };

    private static string NumberToVietnameseWords(long number)
    {
        if (number == 0) return "Không";
        if (number < 0) return "Âm " + NumberToVietnameseWords(-number);

        string[] units = { "", "nghìn", "triệu", "tỷ", "nghìn tỷ" };
        string[] digits = { "không", "một", "hai", "ba", "bốn", "năm", "sáu", "bảy", "tám", "chín" };

        var groups = new List<int>();
        var n = number;
        while (n > 0)
        {
            groups.Add((int)(n % 1000));
            n /= 1000;
        }

        var parts = new List<string>();
        for (var i = groups.Count - 1; i >= 0; i--)
        {
            var g = groups[i];
            if (g == 0) continue;
            var readZeroHundreds = i < groups.Count - 1;
            var text = ReadThreeDigits(g, readZeroHundreds, digits);
            var unit = i < units.Length ? units[i] : "";
            parts.Add(string.IsNullOrEmpty(unit) ? text : $"{text} {unit}");
        }

        var joined = string.Join(" ", parts).Trim();
        return string.IsNullOrEmpty(joined)
            ? "Không"
            : char.ToUpperInvariant(joined[0]) + joined[1..];
    }

    private static string ReadThreeDigits(int n, bool readZeroHundreds, string[] digits)
    {
        var h = n / 100;
        var t = (n % 100) / 10;
        var u = n % 10;
        var sb = new List<string>();

        if (h > 0 || readZeroHundreds)
        {
            sb.Add($"{digits[h]} trăm");
            if (t == 0 && u > 0) sb.Add("linh");
        }

        if (t > 1)
        {
            sb.Add($"{digits[t]} mươi");
            if (u == 1) sb.Add("mốt");
            else if (u == 5) sb.Add("lăm");
            else if (u > 0) sb.Add(digits[u]);
        }
        else if (t == 1)
        {
            sb.Add("mười");
            if (u == 5) sb.Add("lăm");
            else if (u > 0) sb.Add(digits[u]);
        }
        else if (u > 0)
        {
            sb.Add(digits[u]);
        }

        return string.Join(" ", sb);
    }

    public byte[] BuildCustomTableExcel(string title, string[] columns, List<List<string>> rows)
    {
        var headers = columns.Length > 0 ? columns : ["Dữ liệu"];
        var objRows = rows.Select(r => headers.Select((_, i) => (object?)(i < r.Count ? r[i] : "")).ToArray());
        return BuildGenericTableExcel(string.IsNullOrWhiteSpace(title) ? "BaoCao" : title, headers, objRows);
    }

    public byte[] BuildCustomTablePdf(string title, string[] columns, List<List<string>> rows)
    {
        var headers = columns.Length > 0 ? columns : ["Dữ liệu"];
        var weights = headers.Select(h =>
        {
            var lower = h.ToLowerInvariant();
            if (lower.Contains("tiền") || lower.Contains("phí") || lower.Contains("gmv") || lower.Contains("số dư") || lower.Contains("vnd")) return 1.3;
            if (lower.Contains("nội dung") || lower.Contains("diễn giải") || lower.Contains("tên") || lower.Contains("mô tả")) return 1.8;
            return 1.0;
        }).ToArray();
        var rightAlign = headers.Select(h =>
        {
            var lower = h.ToLowerInvariant();
            return lower.Contains("tiền") || lower.Contains("phí") || lower.Contains("số lượng") || lower.Contains("số gd") || lower.Contains("số dư") || lower.Contains("tỷ lệ") || lower.Contains("vnd") || lower.Contains("net") || lower.Contains("gross");
        }).ToArray();
        var stringRows = rows.Select(r => headers.Select((_, i) => i < r.Count ? (r[i] ?? "") : "").ToArray()).ToList();
        return BuildTablePdf(
            string.IsNullOrWhiteSpace(title) ? "Báo cáo MiniPay" : title,
            $"MiniPay · Tổng {rows.Count} dòng dữ liệu",
            [],
            headers,
            weights,
            rightAlign,
            stringRows,
            landscape: headers.Length >= 6);
    }
}

public sealed record CustomTableExportRequest(string? Title, string? FileName, List<string>? Columns, List<List<System.Text.Json.JsonElement>>? Rows);
