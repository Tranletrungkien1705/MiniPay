using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MiniPay.Services;

public sealed class ExportService
{
    private static readonly string PdfFont = OperatingSystem.IsLinux() ? "DejaVu Sans" : "Arial";

    static ExportService()
    {
        QuestPDF.Settings.License = LicenseType.Community;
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

        var payments = await payQuery.OrderByDescending(p => p.CreatedAt).ToListAsync();
        var batches = await db.ReconcileBatches
            .Include(b => b.Details)
            .Where(b => b.OrgId == orgId)
            .OrderByDescending(b => b.CreatedAt)
            .ToListAsync();

        using var wb = new XLWorkbook();

        // Sheet 1: Giao dịch thanh toán (VietQR / VNPay / MoMo / Chuyển khoản / COD)
        var wsPay = wb.Worksheets.Add("GiaoDich");
        string[] payHeaders =
        {
            "STT", "Mã giao dịch", "Mã đơn hàng", "Kênh thanh toán", "Ngân hàng",
            "Số tiền (VND)", "Trạng thái", "Mã tham chiếu NH", "Nội dung thanh toán",
            "Thời gian tạo", "Thời gian thanh toán", "Ghi chú hoàn tiền"
        };
        double[] payWidths = { 6, 22, 18, 16, 12, 18, 18, 20, 42, 19, 19, 30 };
        WriteHeaderRow(wsPay, payHeaders, payWidths);

        var row = 2;
        for (var i = 0; i < payments.Count; i++)
        {
            var p = payments[i];
            wsPay.Cell(row, 1).Value = i + 1;
            wsPay.Cell(row, 2).Value = p.TxnRef;
            wsPay.Cell(row, 3).Value = p.OrderId;
            wsPay.Cell(row, 4).Value = FormatProvider(p.Provider);
            wsPay.Cell(row, 5).Value = p.BankCode ?? "-";
            wsPay.Cell(row, 6).Value = p.Amount;
            wsPay.Cell(row, 6).Style.NumberFormat.Format = "#,##0";
            wsPay.Cell(row, 7).Value = FormatPayStatus(p.Status);
            wsPay.Cell(row, 8).Value = p.VnpTransactionNo ?? "-";
            wsPay.Cell(row, 9).Value = p.OrderInfo;
            wsPay.Cell(row, 10).Value = p.CreatedAt.ToString("yyyy-MM-dd HH:mm");
            wsPay.Cell(row, 11).Value = p.PaidAt?.ToString("yyyy-MM-dd HH:mm") ?? "-";
            wsPay.Cell(row, 12).Value = p.RefundReason ?? "";
            StyleDataRow(wsPay, row, payHeaders.Length, i % 2 == 1);
            row++;
        }

        // Dòng tổng cộng
        wsPay.Cell(row, 1).Value = "";
        wsPay.Cell(row, 2).Value = $"Tổng ({orgName})";
        wsPay.Cell(row, 5).Value = $"{payments.Count} GD";
        wsPay.Cell(row, 6).Value = payments.Sum(x => x.Amount);
        wsPay.Cell(row, 6).Style.NumberFormat.Format = "#,##0";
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

        var payments = await payQuery.OrderByDescending(p => p.CreatedAt).ToListAsync();
        var batches = await db.ReconcileBatches.Where(b => b.OrgId == orgId).OrderByDescending(b => b.CreatedAt).ToListAsync();

        var netSettled = payments.Where(p => p.Status == PayStatus.Paid).Sum(p => p.Amount);
        var pendingAmount = payments.Where(p => p.Status == PayStatus.Pending).Sum(p => p.Amount);
        var refundedAmount = payments.Where(p => p.Status == PayStatus.Refunded).Sum(p => p.Amount);
        var totalRecRecords = batches.Sum(b => b.TotalRecords);
        var matchedRecords = batches.Sum(b => b.MatchedCount);
        var matchRate = totalRecRecords > 0 ? Math.Round((double)matchedRecords * 100.0 / totalRecRecords, 1) : 0;
        var generatedAt = DateTime.Now;

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(24);
                page.DefaultTextStyle(x => x.FontFamily(PdfFont).FontSize(9).FontColor("#0f172a"));

                page.Header().Column(col =>
                {
                    col.Item().Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text("BÁO CÁO GIAO DỊCH THANH TOÁN & ĐỐI SOÁT NGÂN HÀNG")
                                .FontSize(14).Bold().FontColor("#0F766E");
                            c.Item().Text($"Đơn vị: {orgName}  |  Kênh: VietQR · VNPay · MoMo · Chuyển khoản")
                                .FontSize(9).FontColor("#475569");
                        });
                        r.ConstantItem(180).AlignRight().Column(c =>
                        {
                            c.Item().Text($"Ngày xuất: {generatedAt:dd/MM/yyyy HH:mm}").FontSize(8.5f).FontColor("#475569");
                            c.Item().Text($"Tổng bản ghi: {payments.Count} GD · {batches.Count} đợt đối soát").FontSize(8.5f).FontColor("#475569");
                        });
                    });
                    col.Item().PaddingTop(6).LineHorizontal(1.5f).LineColor("#0F766E");
                });

                page.Content().PaddingTop(10).Column(col =>
                {
                    // KPI Row
                    col.Item().Row(r =>
                    {
                        KpiBox(r.RelativeItem(), "ĐÃ THU RÒNG (NET)", $"{netSettled:N0} đ", "#0F766E");
                        r.ConstantItem(8);
                        KpiBox(r.RelativeItem(), "CHỜ THANH TOÁN", $"{pendingAmount:N0} đ", "#B45309");
                        r.ConstantItem(8);
                        KpiBox(r.RelativeItem(), "ĐÃ HOÀN TIỀN", $"{refundedAmount:N0} đ", "#B91C1C");
                        r.ConstantItem(8);
                        KpiBox(r.RelativeItem(), "TỶ LỆ KHỚP SAO KÊ", $"{matchRate:0.0}% ({matchedRecords}/{totalRecRecords})", "#0369A1");
                    });

                    col.Item().PaddingTop(12).PaddingBottom(4)
                        .Text($"1. Danh sách Giao dịch Thanh toán ({payments.Count} giao dịch)").FontSize(10.5f).Bold().FontColor("#0F766E");

                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.ConstantColumn(28);
                            c.ConstantColumn(105);
                            c.ConstantColumn(92);
                            c.ConstantColumn(68);
                            c.ConstantColumn(52);
                            c.RelativeColumn(2.2f);
                            c.ConstantColumn(86);
                            c.ConstantColumn(84);
                            c.ConstantColumn(86);
                        });

                        table.Header(h =>
                        {
                            string[] cols = { "STT", "Mã giao dịch", "Mã đơn hàng", "Kênh", "NH", "Nội dung thanh toán", "Số tiền (VND)", "Trạng thái", "Thời gian" };
                            for (var i = 0; i < cols.Length; i++)
                            {
                                var cell = h.Cell().Background("#0F766E").PaddingVertical(5).PaddingHorizontal(4);
                                var txt = cell.Text(cols[i]).FontSize(8).Bold().FontColor("#FFFFFF");
                                if (i == 6) txt.AlignRight();
                            }
                        });

                        for (var i = 0; i < payments.Count; i++)
                        {
                            var p = payments[i];
                            var bg = i % 2 == 1 ? "#F8FAFC" : "#FFFFFF";
                            CellText(table, (i + 1).ToString(), bg);
                            CellText(table, p.TxnRef, bg, bold: true);
                            CellText(table, p.OrderId, bg);
                            CellText(table, FormatProvider(p.Provider), bg);
                            CellText(table, p.BankCode ?? "-", bg);
                            CellText(table, p.OrderInfo, bg);
                            CellText(table, $"{p.Amount:N0}", bg, alignRight: true, bold: true);
                            CellText(table, FormatPayStatus(p.Status), bg);
                            CellText(table, p.CreatedAt.ToString("dd/MM/yy HH:mm"), bg);
                        }
                    });

                    if (batches.Count > 0)
                    {
                        col.Item().PaddingTop(14).PaddingBottom(4)
                            .Text($"2. Tổng hợp Các đợt Đối soát Ngân hàng ({batches.Count} đợt)").FontSize(10.5f).Bold().FontColor("#0F766E");

                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(c =>
                            {
                                c.ConstantColumn(28);
                                c.ConstantColumn(125);
                                c.ConstantColumn(52);
                                c.ConstantColumn(74);
                                c.ConstantColumn(50);
                                c.ConstantColumn(48);
                                c.ConstantColumn(48);
                                c.ConstantColumn(90);
                                c.ConstantColumn(90);
                                c.RelativeColumn(1.5f);
                            });

                            table.Header(h =>
                            {
                                string[] cols = { "STT", "Mã đợt đối soát", "NH", "Ngày sao kê", "Tổng", "Khớp", "Lệch", "Tổng sao kê", "Đã khớp", "Trạng thái" };
                                for (var i = 0; i < cols.Length; i++)
                                {
                                    var cell = h.Cell().Background("#0F766E").PaddingVertical(5).PaddingHorizontal(4);
                                    var txt = cell.Text(cols[i]).FontSize(8).Bold().FontColor("#FFFFFF");
                                    if (i is 7 or 8) txt.AlignRight();
                                }
                            });

                            for (var i = 0; i < batches.Count; i++)
                            {
                                var b = batches[i];
                                var bg = i % 2 == 1 ? "#F8FAFC" : "#FFFFFF";
                                CellText(table, (i + 1).ToString(), bg);
                                CellText(table, b.BatchCode, bg, bold: true);
                                CellText(table, b.BankCode, bg);
                                CellText(table, b.StatementDate.ToString("dd/MM/yyyy"), bg);
                                CellText(table, b.TotalRecords.ToString(), bg);
                                CellText(table, b.MatchedCount.ToString(), bg);
                                CellText(table, (b.MismatchedCount + b.UnmatchedCount).ToString(), bg);
                                CellText(table, $"{b.TotalAmount:N0}", bg, alignRight: true);
                                CellText(table, $"{b.MatchedAmount:N0}", bg, alignRight: true, bold: true);
                                CellText(table, FormatBatchStatus(b.Status), bg);
                            }
                        });
                    }
                });

                page.Footer().PaddingTop(6).Row(r =>
                {
                    r.RelativeItem().Text("MiniPay · Chứng từ đối soát thanh toán điện tử").FontSize(8).FontColor("#64748B");
                    r.ConstantItem(140).AlignRight().Text(x =>
                    {
                        x.Span("Trang ").FontSize(8).FontColor("#64748B");
                        x.CurrentPageNumber().FontSize(8).FontColor("#64748B");
                        x.Span(" / ").FontSize(8).FontColor("#64748B");
                        x.TotalPages().FontSize(8).FontColor("#64748B");
                    });
                });
            });
        }).GeneratePdf();
    }

    public async Task<byte[]?> BuildReceiptPdfAsync(AppDbContext db, Guid orgId, long paymentId)
    {
        var p = await db.Payments.FirstOrDefaultAsync(x => x.Id == paymentId && x.OrgId == orgId);
        if (p is null) return null;

        var orgName = await db.Orgs.Where(o => o.Id == orgId).Select(o => o.Name).FirstOrDefaultAsync()
            ?? "Doanh nghiệp";

        var receiptNo = $"BL-{p.Id:D6}";
        var statusColor = p.Status switch
        {
            PayStatus.Paid => "#047857",
            PayStatus.Pending => "#B45309",
            PayStatus.Refunded => "#0369A1",
            _ => "#B91C1C"
        };

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(x => x.FontFamily(PdfFont).FontSize(10).FontColor("#0f172a"));

                page.Content().Column(col =>
                {
                    // Top banner
                    col.Item().Border(1).BorderColor("#CBD5E1").Padding(16).Column(hdr =>
                    {
                        hdr.Item().Row(r =>
                        {
                            r.RelativeItem().Column(left =>
                            {
                                left.Item().Text(orgName.ToUpperInvariant()).FontSize(11).Bold().FontColor("#0F766E");
                                left.Item().Text("Hệ thống Thanh toán Điện tử MiniPay").FontSize(9).FontColor("#475569");
                            });
                            r.ConstantItem(190).AlignRight().Column(right =>
                            {
                                right.Item().Text($"Số biên lai: {receiptNo}").FontSize(9.5f).Bold();
                                right.Item().Text($"Ngày lập: {DateTime.Now:dd/MM/yyyy HH:mm}").FontSize(8.5f).FontColor("#475569");
                            });
                        });

                        hdr.Item().PaddingVertical(10).LineHorizontal(1).LineColor("#E2E8F0");

                        hdr.Item().AlignCenter().Text("BIÊN LAI THU TIỀN / XÁC NHẬN THANH TOÁN")
                            .FontSize(15).Bold().FontColor("#0F766E");
                        hdr.Item().AlignCenter().PaddingTop(4)
                            .Text($"Trạng thái: {FormatPayStatus(p.Status).ToUpperInvariant()}")
                            .FontSize(10).Bold().FontColor(statusColor);
                    });

                    // Amount highlight box
                    col.Item().PaddingTop(14).Background("#F0FDFA").Border(1).BorderColor("#99F6E4").Padding(14).Row(r =>
                    {
                        r.RelativeItem().Column(c =>
                        {
                            c.Item().Text("SỐ TIỀN GIAO DỊCH").FontSize(8.5f).Bold().FontColor("#0F766E");
                            c.Item().PaddingTop(3).Text($"{p.Amount:N0} VND").FontSize(20).Bold().FontColor("#0F766E");
                            c.Item().PaddingTop(3).Text($"Bằng chữ: {NumberToVietnameseWords(p.Amount)} đồng.")
                                .FontSize(9.5f).Italic().FontColor("#334155");
                        });
                    });

                    // Details table
                    col.Item().PaddingTop(14).Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.ConstantColumn(175);
                            c.RelativeColumn();
                        });

                        ReceiptRow(table, "Mã giao dịch (TxnRef)", p.TxnRef, boldVal: true);
                        ReceiptRow(table, "Mã đơn hàng (OrderId)", p.OrderId, boldVal: true);
                        ReceiptRow(table, "Kênh thanh toán", FormatProvider(p.Provider));
                        ReceiptRow(table, "Ngân hàng / Ví", p.BankCode ?? "-");
                        ReceiptRow(table, "Mã tham chiếu ngân hàng", p.VnpTransactionNo ?? "Chưa phát sinh");
                        ReceiptRow(table, "Mã phản hồi cổng (Response)", p.ResponseCode ?? "-");
                        ReceiptRow(table, "Thời gian khởi tạo", p.CreatedAt.ToString("dd/MM/yyyy HH:mm:ss"));
                        ReceiptRow(table, "Thời gian thanh toán", p.PaidAt?.ToString("dd/MM/yyyy HH:mm:ss") ?? "Chưa xác nhận");
                        ReceiptRow(table, "Nội dung thanh toán", p.OrderInfo);
                        if (p.RefundedAt.HasValue || !string.IsNullOrWhiteSpace(p.RefundReason))
                        {
                            ReceiptRow(table, "Hoàn tiền", $"{p.RefundedAt?.ToString("dd/MM/yyyy HH:mm") ?? ""} — {p.RefundReason ?? ""}");
                        }
                    });

                    // Signature area
                    col.Item().PaddingTop(28).Row(r =>
                    {
                        r.RelativeItem().AlignCenter().Column(c =>
                        {
                            c.Item().Text("NGƯỜI NỘP TIỀN / ĐỐI TÁC").FontSize(9.5f).Bold();
                            c.Item().Text("(Ký, ghi rõ họ tên)").FontSize(8.5f).Italic().FontColor("#64748B");
                            c.Item().PaddingTop(44).Text("........................................").FontSize(9).FontColor("#94A3B8");
                        });
                        r.ConstantItem(24);
                        r.RelativeItem().AlignCenter().Column(c =>
                        {
                            c.Item().Text("ĐẠI DIỆN ĐƠN VỊ THU TIỀN").FontSize(9.5f).Bold();
                            c.Item().Text("(Xác nhận điện tử / Ký tên)").FontSize(8.5f).Italic().FontColor("#64748B");
                            c.Item().PaddingTop(44).Text("........................................").FontSize(9).FontColor("#94A3B8");
                        });
                    });
                });

                page.Footer().AlignCenter()
                    .Text($"Biên lai điện tử {receiptNo} được tạo tự động bởi hệ thống MiniPay.")
                    .FontSize(8.5f).FontColor("#64748B");
            });
        }).GeneratePdf();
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
            ws.Column(c + 1).Width = widths[c];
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

    private static void KpiBox(IContainer container, string label, string value, string color)
    {
        container.Border(1).BorderColor("#E2E8F0").Background("#F8FAFC").Padding(8).Column(c =>
        {
            c.Item().Text(label).FontSize(7.5f).Bold().FontColor("#64748B");
            c.Item().PaddingTop(2).Text(value).FontSize(11).Bold().FontColor(color);
        });
    }

    private static void CellText(TableDescriptor table, string text, string bg, bool alignRight = false, bool bold = false)
    {
        var cell = table.Cell().Background(bg).BorderBottom(0.5f).BorderColor("#E2E8F0")
            .PaddingVertical(4).PaddingHorizontal(4);
        var t = cell.Text(text).FontSize(8);
        if (alignRight) t.AlignRight();
        if (bold) t.Bold();
    }

    private static void ReceiptRow(TableDescriptor table, string key, string value, bool boldVal = false)
    {
        table.Cell().Background("#F8FAFC").Border(0.5f).BorderColor("#CBD5E1").Padding(7)
            .Text(key).FontSize(9).Bold().FontColor("#334155");
        var val = table.Cell().Border(0.5f).BorderColor("#CBD5E1").Padding(7)
            .Text(value).FontSize(9.5f);
        if (boldVal) val.Bold();
    }

    private static string FormatProvider(string? provider) => (provider ?? "").ToLowerInvariant() switch
    {
        "vietqr" or "bank_qr" => "VietQR",
        "vnpay" => "VNPay",
        "momo" => "MoMo",
        "bank_transfer" => "Chuyển khoản B2B",
        "cod_settlement" => "Đối soát COD",
        "internal" => "Nội bộ",
        _ => provider ?? "-"
    };

    private static string FormatPayStatus(PayStatus status) => status switch
    {
        PayStatus.Paid => "Đã thanh toán",
        PayStatus.Pending => "Chờ thanh toán",
        PayStatus.Refunded => "Đã hoàn tiền",
        PayStatus.Failed => "Thất bại",
        _ => status.ToString()
    };

    private static string FormatBatchStatus(ReconcileStatus status) => status switch
    {
        ReconcileStatus.Completed => "Khớp hoàn toàn",
        ReconcileStatus.Discrepant => "Có sai lệch",
        _ => "Chờ xử lý"
    };

    private static string FormatMatchStatus(MatchStatus status) => status switch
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
}
