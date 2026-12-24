using MiniPay.Services;
using Xunit;

namespace MiniPay.Tests;

public sealed class WideTablePdfTests
{
    [Theory]
    [InlineData(24)]
    [InlineData(50)]
    [InlineData(100)]
    public void Bang_nhieu_cot_van_xuat_duoc_pdf(int columns)
    {
        var headers = Enumerable.Range(1, columns).Select(i => i == 1 ? "1" : new string('a', 60)).ToArray();
        var bytes = new ExportService().BuildCustomTablePdf("Bảng rộng", headers, [headers.ToList()]);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
    }
}
