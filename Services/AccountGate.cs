using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace MiniPay.Services;

/// <summary>Lớp chặn thứ hai sau MiniSSO: tài khoản chưa được gán tổ chức, vai máy hoặc vai lạ không dùng được API nội bộ.</summary>
public static class AccountGate
{
    public const string Message = "Tài khoản chưa được gán tổ chức, nhờ quản trị cấp quyền.";

    // Vai của MiniSSO và tên tiếng Việt, rồi vai riêng của app này. Thêm vai mới thì thêm ở đây.
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "admin", "superadmin", "systemtenantadmin", "networkadmin", "companyadmin", "manager", "director", "hr", "sales", "accountant", "warehouse", "kho", "dropshipmanager", "dealer", "user",
        "quản trị", "quản trị viên", "quản lý", "giám đốc", "kế toán", "kế toán trưởng", "nhân viên", "kinh doanh", "thủ kho",
        "quanly", "ketoan", "finance", "treasury", "treasurer", "thuquy", "thủ quỹ", "reconciler", "doisoat", "đối soát"
    };
    private static readonly string[] Open = ["/api/auth", "/api/v1/auth", "/api/v1/consent", "/api/whoami", "/api/me"];

    public static bool IsBlocked(ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true
        && (user.Claims.Any(c => c.Type == "tenant" && c.Value.Equals("CHUA-GAN", StringComparison.OrdinalIgnoreCase))
            || !user.Claims.Where(c => c.Type is "role" or "roles" or ClaimTypes.Role)
                .SelectMany(c => c.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Any(Known.Contains));

    public static async Task InvokeAsync(HttpContext ctx, RequestDelegate next)
    {
        if (IsBlocked(ctx.User) && !Open.Any(p => ctx.Request.Path.StartsWithSegments(p))
            && (!await IsPublicAsync(ctx)))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new { error = Message });
            return;
        }
        await next(ctx);
    }

    // Đường dẫn mà khách chưa đăng nhập cũng vào được thì không chặn.
    private static async Task<bool> IsPublicAsync(HttpContext ctx)
    {
        if (ctx.GetEndpoint()?.Metadata is not { } meta || meta.GetMetadata<IAllowAnonymous>() is not null) return true;
        return meta.GetMetadata<IAuthorizeData>() is null
            && (!ctx.Request.Path.StartsWithSegments("/api")
                || await ctx.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync() is null);
    }
}
