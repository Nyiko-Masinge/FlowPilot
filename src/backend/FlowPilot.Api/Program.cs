using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using FlowPilot.Api.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowPilot.Api.Workflows;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("FlowPilot") ?? "Data Source=flowpilot.db";
builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
builder.Services.AddSingleton<ExecutionQueue>();
builder.Services.AddHostedService<ExecutionWorker>();
builder.Services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.AddSingleton(new PasswordHasher<AppUser>());
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true }));
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
{
    options.Cookie.Name = "flowpilot.session";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromHours(12);
    options.Events.OnRedirectToLogin = context => { context.Response.StatusCode = 401; return Task.CompletedTask; };
    options.Events.OnRedirectToAccessDenied = context => { context.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF-TOKEN");
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1_048_576);
builder.Services.AddOpenApi();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy.WithOrigins("http://localhost:5173", "http://127.0.0.1:5173").AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await SchemaMigrator.ApplyAsync(db);
}
if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.UseCors();
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
    await next();
});
if (!app.Environment.IsDevelopment()) { app.UseHsts(); app.UseHttpsRedirection(); }
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", service = "FlowPilot API" }));
app.MapGet("/api/auth/csrf", (IAntiforgery antiforgery, HttpContext context) =>
{
    var tokens = antiforgery.GetAndStoreTokens(context);
    return Results.Ok(new { token = tokens.RequestToken });
});
app.MapPost("/api/auth/register", async (RegisterRequest request, AppDbContext db, IPasswordHasher<AppUser> hasher, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    var email = request.Email.Trim();
    if (email.Length > 254 || request.Password.Length is < 12 or > 256 || request.DisplayName.Length > 120 || request.OrganisationName.Length > 120 || !Regex.IsMatch(email, @"^[^\s@]+@[^\s@]+\.[^\s@]+$") || string.IsNullOrWhiteSpace(request.DisplayName) || string.IsNullOrWhiteSpace(request.OrganisationName))
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["input"] = ["Provide a valid email, a password of at least 12 characters, your name and an organisation name."] });
    var normalized = email.ToUpperInvariant();
    if (await db.Users.AnyAsync(x => x.NormalizedEmail == normalized)) return Results.Conflict(new { error = "An account with this email already exists." });
    var user = new AppUser { Email = email, NormalizedEmail = normalized, DisplayName = request.DisplayName.Trim() };
    user.PasswordHash = hasher.HashPassword(user, request.Password);
    var org = new Organisation { Name = request.OrganisationName.Trim(), Slug = Slug(request.OrganisationName) };
    if (await db.Organisations.AnyAsync(x => x.Slug == org.Slug)) org.Slug += "-" + Guid.NewGuid().ToString("N")[..6];
    db.Users.Add(user); db.Organisations.Add(org);
    db.OrganisationMembers.Add(new OrganisationMember { UserId = user.Id, OrganisationId = org.Id, Role = "Owner" });
    await db.SaveChangesAsync();
    await SignIn(context, user);
    return Results.Created("/api/organisations/" + org.Id, new { user = new { user.Id, user.Email, user.DisplayName }, organisation = new { org.Id, org.Name, org.Slug, role = "Owner" } });
}).AllowAnonymous().RequireRateLimiting("auth");
app.MapPost("/api/auth/login", async (LoginRequest request, AppDbContext db, IPasswordHasher<AppUser> hasher, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (request.Email.Length > 254 || request.Password.Length > 256) return Results.Unauthorized();
    var user = await db.Users.SingleOrDefaultAsync(x => x.NormalizedEmail == request.Email.Trim().ToUpperInvariant());
    var dummy = new AppUser { Email = "invalid@example.invalid", NormalizedEmail = "INVALID@EXAMPLE.INVALID", DisplayName = "Invalid" };
    var storedHash = user?.PasswordHash ?? hasher.HashPassword(dummy, "FlowPilot-invalid-login-dummy-password");
    var verify = hasher.VerifyHashedPassword(user ?? dummy, storedHash, request.Password);
    if (user is null || verify == PasswordVerificationResult.Failed) return Results.Unauthorized();
    if (verify == PasswordVerificationResult.SuccessRehashNeeded) { user.PasswordHash = hasher.HashPassword(user, request.Password); await db.SaveChangesAsync(); }
    await SignIn(context, user);
    return Results.Ok(new { user = new { user.Id, user.Email, user.DisplayName } });
}).AllowAnonymous().RequireRateLimiting("auth");
app.MapPost("/api/auth/logout", async (HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.NoContent();
}).RequireAuthorization();
app.MapGet("/api/auth/me", (ClaimsPrincipal user) => Results.Ok(new { id = user.FindFirstValue(ClaimTypes.NameIdentifier), email = user.FindFirstValue(ClaimTypes.Email), displayName = user.Identity?.Name })).RequireAuthorization();
app.MapGet("/api/organisations", async (ClaimsPrincipal principal, AppDbContext db) =>
{
    var userId = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
    var organisations = await db.OrganisationMembers.Where(x => x.UserId == userId).Select(x => new { x.Organisation.Id, x.Organisation.Name, x.Organisation.Slug, x.Role }).ToListAsync();
    return Results.Ok(organisations);
}).RequireAuthorization();
app.MapGet("/api/organisations/{organisationId:guid}/members", async (Guid organisationId, ClaimsPrincipal principal, AppDbContext db) =>
{
    var requesterId = UserId(principal);
    var member = await db.OrganisationMembers.Where(x => x.OrganisationId == organisationId && x.UserId == requesterId).Select(x => new { x.Role }).SingleOrDefaultAsync();
    if (member is null) return Results.NotFound();
    var members = await db.OrganisationMembers.Where(x => x.OrganisationId == organisationId).OrderBy(x => x.JoinedAt).Select(x => new { x.UserId, x.User.Email, x.User.DisplayName, x.Role, x.JoinedAt }).ToListAsync();
    return Results.Ok(members);
}).RequireAuthorization();
app.MapPost("/api/organisations/{organisationId:guid}/members", async (Guid organisationId, AddMemberRequest request, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    var requesterId = UserId(principal);
    var actor = await db.OrganisationMembers.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.UserId == requesterId);
    if (actor is null) return Results.NotFound();
    if (actor.Role is not ("Owner" or "Administrator")) return Results.Forbid();
    var email = request.Email.Trim().ToUpperInvariant();
    var user = await db.Users.SingleOrDefaultAsync(x => x.NormalizedEmail == email);
    if (user is null) return Results.NotFound(new { error = "No FlowPilot account exists for that email yet." });
    if (await db.OrganisationMembers.AnyAsync(x => x.OrganisationId == organisationId && x.UserId == user.Id)) return Results.Conflict(new { error = "This user is already a member." });
    var role = NormalizeRole(request.Role);
    if (role is null || role == "Owner") return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["Choose Administrator, WorkflowAdministrator, AutomationDeveloper, TeamMember or ReadOnlyViewer."] });
    var membership = new OrganisationMember { OrganisationId = organisationId, UserId = user.Id, Role = role };
    db.OrganisationMembers.Add(membership); await db.SaveChangesAsync();
    return Results.Created($"/api/organisations/{organisationId}/members/{user.Id}", new { user.Id, user.Email, user.DisplayName, membership.Role, membership.JoinedAt });
}).RequireAuthorization();
app.MapPatch("/api/organisations/{organisationId:guid}/members/{memberUserId:guid}", async (Guid organisationId, Guid memberUserId, UpdateMemberRoleRequest request, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    var requesterId = UserId(principal);
    var actor = await db.OrganisationMembers.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.UserId == requesterId);
    if (actor is null) return Results.NotFound();
    if (actor.Role is not ("Owner" or "Administrator")) return Results.Forbid();
    var target = await db.OrganisationMembers.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.UserId == memberUserId);
    if (target is null) return Results.NotFound();
    var role = NormalizeRole(request.Role);
    if (role is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["Role is not supported."] });
    if (target.Role == "Owner" && role != "Owner" && !await db.OrganisationMembers.AnyAsync(x => x.OrganisationId == organisationId && x.Role == "Owner" && x.UserId != memberUserId)) return Results.Conflict(new { error = "An organisation must retain at least one owner." });
    if (actor.Role != "Owner" && (target.Role == "Owner" || role is "Owner" or "Administrator")) return Results.Forbid();
    target.Role = role; await db.SaveChangesAsync();
    return Results.Ok(new { target.UserId, target.Role });
}).RequireAuthorization();
app.MapDelete("/api/organisations/{organisationId:guid}/members/{memberUserId:guid}", async (Guid organisationId, Guid memberUserId, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    var requesterId = UserId(principal);
    var actor = await db.OrganisationMembers.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.UserId == requesterId);
    if (actor is null) return Results.NotFound();
    if (actor.Role is not ("Owner" or "Administrator")) return Results.Forbid();
    var target = await db.OrganisationMembers.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.UserId == memberUserId);
    if (target is null) return Results.NotFound();
    if (target.Role == "Owner" && !await db.OrganisationMembers.AnyAsync(x => x.OrganisationId == organisationId && x.Role == "Owner" && x.UserId != memberUserId)) return Results.Conflict(new { error = "Transfer ownership before removing the only owner." });
    if (actor.Role != "Owner" && target.Role == "Owner") return Results.Forbid();
    db.OrganisationMembers.Remove(target); await db.SaveChangesAsync(); return Results.NoContent();
}).RequireAuthorization();
app.MapGet("/api/dashboard", async (ClaimsPrincipal principal, AppDbContext db) =>
{
    var userId = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
    var hasOrganisation = await db.OrganisationMembers.AnyAsync(x => x.UserId == userId);
    return hasOrganisation ? Results.Ok(new DashboardSummary(0, 0, 0, 0, 0, Array.Empty<RecentActivity>())) : Results.Forbid();
}).RequireAuthorization();

app.MapGet("/api/organisations/{organisationId:guid}/workflows", async (Guid organisationId, ClaimsPrincipal principal, AppDbContext db) =>
{
    var userId = UserId(principal);
    if (!await IsMember(db, organisationId, userId)) return Results.NotFound();
    var rows = await db.Workflows.Where(x => x.OrganisationId == organisationId).OrderByDescending(x => x.UpdatedAt).Select(x => new { x.Id, x.Name, x.Description, x.Status, x.CurrentVersion, x.CreatedAt, x.UpdatedAt }).ToListAsync();
    return Results.Ok(rows);
}).RequireAuthorization();

app.MapPost("/api/organisations/{organisationId:guid}/workflows", async (Guid organisationId, WorkflowCreateRequest request, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    var userId = UserId(principal);
    if (!await IsWorkflowOperator(db, organisationId, userId)) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120) return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required and must be at most 120 characters."] });
    var workflow = new Workflow { OrganisationId = organisationId, Name = request.Name.Trim(), Description = request.Description?.Trim() ?? "", CreatedBy = userId };
    var emptyDefinition = JsonSerializer.Serialize(new WorkflowDefinition(1, [new WorkflowNode("trigger", "trigger.manual", null)], []));
    db.Workflows.Add(workflow);
    db.WorkflowVersions.Add(new WorkflowVersion { OrganisationId = organisationId, WorkflowId = workflow.Id, Version = 1, CreatedBy = userId, DefinitionJson = emptyDefinition });
    await db.SaveChangesAsync();
    return Results.Created($"/api/organisations/{organisationId}/workflows/{workflow.Id}", new { workflow.Id, workflow.Name, workflow.Description, workflow.Status, workflow.CurrentVersion, definition = WorkflowEngine.Parse(emptyDefinition) });
}).RequireAuthorization();

app.MapGet("/api/organisations/{organisationId:guid}/workflows/{workflowId:guid}", async (Guid organisationId, Guid workflowId, ClaimsPrincipal principal, AppDbContext db) =>
{
    if (!await IsWorkflowOperator(db, organisationId, UserId(principal))) return Results.NotFound();
    var workflow = await db.Workflows.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.Id == workflowId);
    if (workflow is null) return Results.NotFound();
    var version = await db.WorkflowVersions.SingleAsync(x => x.OrganisationId == organisationId && x.WorkflowId == workflowId && x.Version == workflow.CurrentVersion);
    return Results.Ok(new { workflow.Id, workflow.Name, workflow.Description, workflow.Status, workflow.CurrentVersion, definition = WorkflowEngine.Parse(version.DefinitionJson), workflow.UpdatedAt });
}).RequireAuthorization();

app.MapPut("/api/organisations/{organisationId:guid}/workflows/{workflowId:guid}", async (Guid organisationId, Guid workflowId, WorkflowUpdateRequest request, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsWorkflowOperator(db, organisationId, UserId(principal))) return Results.NotFound();
    var workflow = await db.Workflows.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.Id == workflowId);
    if (workflow is null) return Results.NotFound();
    if (workflow.Status == "Active") return Results.Conflict(new { error = "Deactivate the workflow before editing its published definition." });
    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120) return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required and must be at most 120 characters."] });
    ValidationResult validation;
    try { validation = WorkflowEngine.Validate(request.Definition); } catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
    workflow.Name = request.Name.Trim(); workflow.Description = request.Description?.Trim() ?? ""; workflow.UpdatedAt = DateTimeOffset.UtcNow;
    var versionNumber = workflow.CurrentVersion + 1;
    workflow.CurrentVersion = versionNumber;
    var version = new WorkflowVersion { OrganisationId = organisationId, WorkflowId = workflowId, Version = versionNumber, CreatedBy = UserId(principal), DefinitionJson = JsonSerializer.Serialize(request.Definition), ValidationErrorsJson = JsonSerializer.Serialize(validation.Errors) };
    db.WorkflowVersions.Add(version); await db.SaveChangesAsync();
    return Results.Ok(new { workflow.Id, workflow.Name, workflow.Description, workflow.Status, workflow.CurrentVersion, validation.IsValid, validation.Errors, definition = request.Definition });
}).RequireAuthorization();

app.MapPost("/api/organisations/{organisationId:guid}/workflows/{workflowId:guid}/publish", async (Guid organisationId, Guid workflowId, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsWorkflowOperator(db, organisationId, UserId(principal))) return Results.NotFound();
    var workflow = await db.Workflows.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.Id == workflowId);
    if (workflow is null) return Results.NotFound();
    var version = await db.WorkflowVersions.SingleAsync(x => x.OrganisationId == organisationId && x.WorkflowId == workflowId && x.Version == workflow.CurrentVersion);
    var validation = WorkflowEngine.Validate(WorkflowEngine.Parse(version.DefinitionJson));
    if (!validation.IsValid) return Results.ValidationProblem(new Dictionary<string, string[]> { ["definition"] = validation.Errors.ToArray() });
    workflow.Status = "Active"; workflow.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync();
    return Results.Ok(new { workflow.Id, workflow.Status, workflow.CurrentVersion });
}).RequireAuthorization();

app.MapPost("/api/organisations/{organisationId:guid}/workflows/{workflowId:guid}/deactivate", async (Guid organisationId, Guid workflowId, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsWorkflowOperator(db, organisationId, UserId(principal))) return Results.NotFound();
    var workflow = await db.Workflows.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.Id == workflowId);
    if (workflow is null) return Results.NotFound();
    workflow.Status = "Inactive"; workflow.UpdatedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync();
    return Results.Ok(new { workflow.Id, workflow.Status });
}).RequireAuthorization();

app.MapPost("/api/organisations/{organisationId:guid}/workflows/{workflowId:guid}/execute", async (Guid organisationId, Guid workflowId, WorkflowRunRequest? request, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    var workflow = await db.Workflows.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.Id == workflowId);
    if (workflow is null) return Results.NotFound();
    if (workflow.Status != "Active") return Results.Conflict(new { error = "Only active workflows can be executed." });
    var version = await db.WorkflowVersions.SingleAsync(x => x.OrganisationId == organisationId && x.WorkflowId == workflowId && x.Version == workflow.CurrentVersion);
    var definition = WorkflowEngine.Parse(version.DefinitionJson);
    var execution = new WorkflowExecution { OrganisationId = organisationId, WorkflowId = workflowId, WorkflowVersionId = version.Id, Status = "Queued", InputJson = request?.Input?.ToJsonString() ?? "{}" };
    db.WorkflowExecutions.Add(execution); await db.SaveChangesAsync();
    await context.RequestServices.GetRequiredService<ExecutionQueue>().EnqueueAsync(execution.Id, context.RequestAborted);
    return Results.Accepted($"/api/organisations/{organisationId}/executions/{execution.Id}", new { execution.Id, execution.Status, workflowVersion = version.Version, execution.CreatedAt });
}).RequireAuthorization();
app.MapPost("/api/organisations/{organisationId:guid}/executions/{executionId:guid}/cancel", async (Guid organisationId, Guid executionId, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    var execution = await db.WorkflowExecutions.SingleOrDefaultAsync(x => x.Id == executionId && x.OrganisationId == organisationId);
    if (execution is null) return Results.NotFound();
    if (execution.Status is "Completed" or "Failed" or "Cancelled") return Results.Conflict(new { error = "This execution is already finished." });
    execution.Status = "Cancelled"; execution.CompletedAt = DateTimeOffset.UtcNow;
    var job = await db.DurableJobs.SingleOrDefaultAsync(x => x.ExecutionId == executionId);
    if (job is not null && job.Status == "Queued") job.Status = "Cancelled";
    await db.SaveChangesAsync();
    return Results.Ok(new { execution.Id, execution.Status });
}).RequireAuthorization();

app.MapGet("/api/organisations/{organisationId:guid}/executions", async (Guid organisationId, ClaimsPrincipal principal, AppDbContext db) =>
{
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    var rows = await db.WorkflowExecutions.Where(x => x.OrganisationId == organisationId).OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new { x.Id, x.WorkflowId, x.WorkflowVersionId, x.Status, x.Error, x.CreatedAt, x.CompletedAt }).ToListAsync();
    return Results.Ok(rows);
}).RequireAuthorization();
app.MapGet("/api/organisations/{organisationId:guid}/executions/{executionId:guid}", async (Guid organisationId, Guid executionId, ClaimsPrincipal principal, AppDbContext db) =>
{
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    var run = await db.WorkflowExecutions.SingleOrDefaultAsync(x => x.Id == executionId && x.OrganisationId == organisationId);
    if (run is null) return Results.NotFound();
    var steps = await db.ExecutionSteps.Where(x => x.ExecutionId == run.Id && x.OrganisationId == organisationId).OrderBy(x => x.Attempt).ThenBy(x => x.StartedAt).Select(x => new { x.NodeId, x.Attempt, x.Status, x.OutputJson, x.Error, x.StartedAt, x.CompletedAt }).ToListAsync();
    return Results.Ok(new { run.Id, run.Status, run.Error, run.Attempt, run.CreatedAt, run.CompletedAt, result = run.ResultJson, steps });
}).RequireAuthorization();

app.Run();

static string Slug(string value) => Regex.Replace(value.Trim().ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-') is { Length: > 0 } slug ? slug : "workspace";
static Guid UserId(ClaimsPrincipal principal) => Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
static Task<bool> IsMember(AppDbContext db, Guid organisationId, Guid userId) => TenantAuthorization.IsMemberAsync(db, organisationId, userId);
static Task<bool> IsWorkflowOperator(AppDbContext db, Guid organisationId, Guid userId) => TenantAuthorization.CanManageWorkflowsAsync(db, organisationId, userId);
static string? NormalizeRole(string role) => role.Trim().ToLowerInvariant() switch { "administrator" or "admin" => "Administrator", "workflowadministrator" or "workflow administrator" => "WorkflowAdministrator", "automationdeveloper" or "automation developer" => "AutomationDeveloper", "teammember" or "team member" => "TeamMember", "readonlyviewer" or "read-only viewer" or "viewer" => "ReadOnlyViewer", "owner" => "Owner", _ => null };
static Task SignIn(HttpContext context, AppUser user) => context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity([
    new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(ClaimTypes.Email, user.Email), new Claim(ClaimTypes.Name, user.DisplayName)
], CookieAuthenticationDefaults.AuthenticationScheme)));

public sealed record RegisterRequest(string Email, string Password, string DisplayName, string OrganisationName);
public sealed record LoginRequest(string Email, string Password);
public sealed record WorkflowCreateRequest(string Name, string? Description);
public sealed record WorkflowUpdateRequest(string Name, string? Description, WorkflowDefinition Definition);
public sealed record WorkflowRunRequest(JsonObject? Input);
public sealed record AddMemberRequest(string Email, string Role);
public sealed record UpdateMemberRoleRequest(string Role);
public sealed record DashboardSummary(int TotalWorkflows, int ActiveWorkflows, int TotalExecutions, int SuccessfulExecutions, int PendingApprovals, IReadOnlyList<RecentActivity> RecentActivity);
public sealed record RecentActivity(string Id, string WorkflowName, string Status, DateTimeOffset OccurredAt);
