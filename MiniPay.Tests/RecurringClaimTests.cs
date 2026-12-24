using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using MiniPay.Data;
using MiniPay.Services;
using Xunit;

namespace MiniPay.Tests;

/// <summary>Một lịch thu định kỳ chỉ ra một hóa đơn và một khoản thanh toán dù bị gọi từ nhiều nơi cùng lúc.</summary>
public sealed class RecurringClaimTests
{
    static RecurringClaimTests() => AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true); // như Program.cs
    private static readonly Guid Org = TenantContext.DefaultOrgId;
    private static RecurringBillingService Svc(AppDbContext db) => new(db, NullLogger<RecurringBillingService>.Instance);

    private static async Task<long> OneDueSchedule(AppDbContext db)
    {
        await Seeder.SeedAsync(db);
        await db.BillingSchedules.ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRunAtUtc, DateTime.UtcNow.AddDays(20)));
        var id = await db.BillingSchedules.Where(s => s.OrgId == Org && s.Status == "Active" && s.AutoRenew).Select(s => s.Id).FirstAsync();
        await db.BillingSchedules.Where(s => s.Id == id).ExecuteUpdateAsync(u => u.SetProperty(s => s.NextRunAtUtc, DateTime.UtcNow.AddMinutes(-5)));
        db.ChangeTracker.Clear();
        return id;
    }

    [Fact]
    public async Task Stale_read_of_a_schedule_creates_nothing()
    {
        await using var conn = new SqliteConnection("DataSource=:memory:");
        await conn.OpenAsync();
        AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options);
        await using var first = Db();
        var id = await OneDueSchedule(first);
        await using var second = Db();
        await second.BillingSchedules.FirstAsync(s => s.Id == id); // đọc trước khi nơi khác phát hành
        Assert.Null((await Svc(first).RunScheduleNowAsync(Org, id, "a")).error);
        var paid = await first.Payments.OrderByDescending(p => p.Id).FirstAsync();
        Assert.Contains(paid.TxnRef, paid.VietQrPayload); // khách chuyển khoản phải mang đủ mã để đối soát
        var (invoices, payments) = (await first.RecurringInvoices.CountAsync(), await first.Payments.CountAsync());

        var late = await Svc(second).RunScheduleNowAsync(Org, id, "b");
        Assert.Equal("Lịch này vừa được phát hành, hãy tải lại.", late.error);
        Assert.Equal((invoices, payments), (await first.RecurringInvoices.CountAsync(), await first.Payments.CountAsync()));
    }

    /// <summary>Chạy khi có MINIPAY_TEST_PG (chuỗi kết nối tới một cơ sở dữ liệu thử trống).</summary>
    [Fact]
    public async Task Worker_batch_and_single_run_together_create_one_invoice_on_postgres()
    {
        if (Environment.GetEnvironmentVariable("MINIPAY_TEST_PG") is not { Length: > 0 } cs) return;
        AppDbContext Db() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).Options);
        await using var db = Db();
        for (var round = 0; round < 20; round++)
        {
            var id = await OneDueSchedule(db);
            var (invoices, payments) = (await db.RecurringInvoices.CountAsync(), await db.Payments.CountAsync());
            await using var a = Db(); await using var b = Db(); await using var c = Db();
            foreach (var x in new[] { a, b, c }) await x.BillingSchedules.FirstAsync(s => s.Id == id); // cả ba cùng thấy lịch đến hạn
            await Task.WhenAll(Svc(a).ProcessDueSchedulesAllOrgsAsync(), Svc(b).RunDueSchedulesAsync(Org, "Manual", "b"), Svc(c).RunScheduleNowAsync(Org, id, "c"));
            Assert.Equal((invoices + 1, payments + 1), (await db.RecurringInvoices.CountAsync(), await db.Payments.CountAsync()));
        }
    }
}
