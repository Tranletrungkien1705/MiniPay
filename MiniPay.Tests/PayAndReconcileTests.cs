using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using MiniPay.Data;
using MiniPay.Models;
using MiniPay.Services;
using Xunit;

namespace MiniPay.Tests;

public class PayAndReconcileTests
{
    private static async Task<(AppDbContext db, ReconcileService svc, SqliteConnection conn)> NewCtx()
    {
        var conn = new SqliteConnection("DataSource=:memory:");
        conn.Open();
        var opt = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(conn).Options;
        var db = new AppDbContext(opt);
        await Seeder.SeedAsync(db);
        return (db, new ReconcileService(db), conn);
    }

    [Fact]
    public async Task ExecuteReconcile_AutoConfirmsPendingPayment_WhenMatched()
    {
        var (db, svc, conn) = await NewCtx();
        using (conn)
        {
            var org = TenantContext.DefaultOrgId;
            db.Payments.Add(new PaymentIntent
            {
                OrgId = org, TxnRef = "TXN-AUTO-1", OrderId = "ORD-AUTO-1",
                Amount = 2_000_000, Provider = "bank_qr", Status = PayStatus.Pending
            });
            await db.SaveChangesAsync();

            var batch = await svc.ExecuteReconcileAsync(org, "REC-TEST-1", "VCB", "001100", DateTime.Today,
                new List<BankStatementInputDto> { new("BNK-1", "TXN-AUTO-1", 2_000_000, "TT DON ORD-AUTO-1", DateTime.Now, "123", "001100") });

            Assert.Equal(ReconcileStatus.Completed, batch.Status);
            Assert.Equal(1, batch.MatchedCount);
            var pay = await db.Payments.FirstAsync(p => p.TxnRef == "TXN-AUTO-1");
            Assert.Equal(PayStatus.Paid, pay.Status);
        }
    }

    [Fact]
    public async Task ResolveDiscrepancy_MarksBatchCompleted_WhenAllResolved()
    {
        var (db, svc, conn) = await NewCtx();
        using (conn)
        {
            var org = TenantContext.DefaultOrgId;
            var batch = await db.ReconcileBatches.Include(b => b.Details).FirstAsync(b => b.OrgId == org);
            Assert.Equal(ReconcileStatus.Discrepant, batch.Status);

            foreach (var d in batch.Details.Where(x => x.MatchStatus != MatchStatus.Matched).ToList())
            {
                var (ok, _, _) = await svc.ResolveDiscrepancyAsync(batch.Id, d.Id, org, "Xác nhận kế toán", null, "ketoan@minipay.vn");
                Assert.True(ok);
            }

            var updated = await db.ReconcileBatches.FirstAsync(b => b.Id == batch.Id);
            Assert.Equal(ReconcileStatus.Completed, updated.Status);
            Assert.Equal(0, updated.MismatchedCount);
            Assert.Equal(0, updated.UnmatchedCount);
        }
    }

    [Fact]
    public async Task Seeder_IsIdempotent_AndSeeds18PaymentsAndMultiBankBatches()
    {
        var (db, _, conn) = await NewCtx();
        using (conn)
        {
            await Seeder.SeedAsync(db); // gọi lần 2 kiểm tra idempotent
            Assert.True(await db.Payments.CountAsync() >= 18);
            Assert.True(await db.ReconcileBatches.CountAsync() >= 4);
            Assert.True(await db.ReconcileDetails.CountAsync() >= 18);
        }
    }
}
