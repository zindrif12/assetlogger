using AssetLogger.Api.Services;
using AssetLogger.Contracts;

namespace AssetLogger.Api.Endpoints;

// =====================================================================
// SCHEDULES — maintenance schedules per asset (design note 0001, section 2). Reads: any signed-in role. Writes: Admin and OpsManager.
// =====================================================================
public static class ScheduleEndpoints
{
    public static void Map(WebApplication app)
    {
        var g = app.MapGroup("/api/v1/schedules").WithTags("Schedules");

        g.MapGet("", async (ScheduleService svc, Guid? assetId, Guid? categoryId, Guid? siteId, bool? includeInactive, CancellationToken ct)
            => Results.Ok(await svc.ListAsync(assetId, categoryId, siteId, includeInactive ?? false, ct))).RequireAuthorization("read");

        g.MapGet("/options", async (ScheduleService svc, Guid? assetId, Guid? categoryId, CancellationToken ct)
            => Results.Ok(await svc.OptionsAsync(assetId, categoryId, ct))).RequireAuthorization("read");

        g.MapPost("", async (ScheduleRequestDto dto, ScheduleService svc, HttpContext http, CancellationToken ct) =>
        {
            var created = await svc.CreateAsync(dto, http.User.TenantId(), http.User.UserId(), ct);
            return Results.Created($"/api/v1/schedules/{created.Id}", created);
        }).RequireAuthorization("manage");

        g.MapPut("/{id:guid}", async (Guid id, ScheduleRequestDto dto, ScheduleService svc, HttpContext http, CancellationToken ct)
            => Results.Ok(await svc.UpdateAsync(id, dto, http.User.UserId(), ct))).RequireAuthorization("manage");

        g.MapPost("/{id:guid}/deactivate", async (Guid id, ScheduleService svc, HttpContext http, CancellationToken ct) =>
        { await svc.DeactivateAsync(id, http.User.UserId(), ct); return Results.NoContent(); }).RequireAuthorization("manage");

        g.MapPost("/bulk", async (BulkScheduleRequestDto dto, ScheduleService svc, HttpContext http, CancellationToken ct)
            => Results.Ok(await svc.BulkAsync(dto, http.User.TenantId(), http.User.UserId(), ct))).RequireAuthorization("manage");
    }
}
