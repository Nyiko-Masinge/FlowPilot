using Microsoft.EntityFrameworkCore;

namespace FlowPilot.Api.Data;

public static class TenantAuthorization
{
    public static Task<bool> IsMemberAsync(AppDbContext db, Guid organisationId, Guid userId) =>
        db.OrganisationMembers.AnyAsync(x => x.OrganisationId == organisationId && x.UserId == userId);

    public static Task<bool> CanManageWorkflowsAsync(AppDbContext db, Guid organisationId, Guid userId) =>
        db.OrganisationMembers.AnyAsync(x => x.OrganisationId == organisationId && x.UserId == userId &&
            (x.Role == "Owner" || x.Role == "Administrator" || x.Role == "WorkflowAdministrator" || x.Role == "AutomationDeveloper"));
}
