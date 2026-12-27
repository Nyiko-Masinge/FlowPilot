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
using FlowPilot.Api.Agents;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);
var keyPath = builder.Configuration["DataProtection:KeysPath"];
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("FlowPilot");
if (!string.IsNullOrWhiteSpace(keyPath)) dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyPath));
var connection = builder.Configuration.GetConnectionString("FlowPilot") ?? "Data Source=flowpilot.db";
builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(connection));
builder.Services.AddSingleton<ExecutionQueue>();
builder.Services.AddHostedService<ExecutionWorker>();
builder.Services.AddHostedService<ScheduleWorker>();
builder.Services.AddHttpClient("openai", client => client.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddScoped<AgentService>();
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
app.MapGet("/api/dashboard", async (Guid? organisationId, ClaimsPrincipal principal, AppDbContext db) =>
{
    var userId = Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
    var selectedOrganisation = organisationId ?? await db.OrganisationMembers.Where(x => x.UserId == userId).Select(x => (Guid?)x.OrganisationId).FirstOrDefaultAsync();
    if (selectedOrganisation is null || !await IsMember(db, selectedOrganisation.Value, userId)) return Results.NotFound();
    var workflows = db.Workflows.Where(x => x.OrganisationId == selectedOrganisation.Value);
    var executions = db.WorkflowExecutions.Where(x => x.OrganisationId == selectedOrganisation.Value);
    var total = await workflows.CountAsync();
    var active = await workflows.CountAsync(x => x.Status == "Active");
    var runCount = await executions.CountAsync(x => x.CreatedAt >= DateTimeOffset.UtcNow.AddDays(-30));
    var successCount = await executions.CountAsync(x => x.CreatedAt >= DateTimeOffset.UtcNow.AddDays(-30) && x.Status == "Completed");
    var recent = await executions.OrderByDescending(x => x.CreatedAt).Take(8).Join(db.Workflows, run => run.WorkflowId, workflow => workflow.Id, (run, workflow) => new RecentActivity(run.Id.ToString(), workflow.Name, run.Status, run.CreatedAt)).ToListAsync();
    return Results.Ok(new DashboardSummary(total, active, runCount, successCount, 0, recent));
}).RequireAuthorization();
app.MapGet("/api/organisations/{organisationId:guid}/settings", async (Guid organisationId, ClaimsPrincipal principal, AppDbContext db) =>
{
    var requesterId = UserId(principal);
    if (!await db.OrganisationMembers.AnyAsync(x => x.OrganisationId == organisationId && x.UserId == requesterId)) return Results.NotFound();
    var org = await db.Organisations.SingleAsync(x => x.Id == organisationId);
    var membership = await db.OrganisationMembers.SingleAsync(x => x.OrganisationId == organisationId && x.UserId == requesterId);
    return Results.Ok(new { org.Name, org.Slug, org.TimeZone, org.Locale, role = membership.Role });
}).RequireAuthorization();
app.MapPut("/api/organisations/{organisationId:guid}/settings", async (Guid organisationId, OrganisationSettingsRequest request, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    var requesterId = UserId(principal);
    var membership = await db.OrganisationMembers.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.UserId == requesterId);
    if (membership is null) return Results.NotFound();
    if (membership.Role is not ("Owner" or "Administrator")) return Results.Forbid();
    var name = request.Name.Trim();
    if (name.Length is < 2 or > 120 || request.Locale.Length > 20 || request.TimeZone.Length > 100) return Results.ValidationProblem(new Dictionary<string, string[]> { ["settings"] = ["Provide a workspace name, locale and time zone within the supported length limits."] });
    try { _ = TimeZoneInfo.FindSystemTimeZoneById(request.TimeZone); } catch (TimeZoneNotFoundException) { return Results.ValidationProblem(new Dictionary<string, string[]> { ["timeZone"] = ["Choose a valid time zone identifier."] }); }
    var org = await db.Organisations.SingleAsync(x => x.Id == organisationId);
    org.Name = name; org.TimeZone = request.TimeZone; org.Locale = request.Locale;
    await db.SaveChangesAsync();
    return Results.Ok(new { org.Name, org.Slug, org.TimeZone, org.Locale, role = membership.Role });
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
app.MapPost("/api/organisations/{organisationId:guid}/workflows/{workflowId:guid}/schedule", async (Guid organisationId, Guid workflowId, ScheduleRequest request, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsWorkflowOperator(db, organisationId, UserId(principal))) return Results.NotFound();
    if (request.IntervalMinutes is < 5 or > 10080) return Results.ValidationProblem(new Dictionary<string, string[]> { ["intervalMinutes"] = ["Schedule interval must be between 5 minutes and 7 days."] });
    var workflow = await db.Workflows.SingleOrDefaultAsync(x => x.Id == workflowId && x.OrganisationId == organisationId && x.Status == "Active");
    if (workflow is null) return Results.Conflict(new { error = "Publish the workflow before scheduling it." });
    var schedule = await db.WorkflowSchedules.SingleOrDefaultAsync(x => x.WorkflowId == workflowId && x.OrganisationId == organisationId);
    if (schedule is null) { schedule = new WorkflowSchedule { WorkflowId = workflowId, OrganisationId = organisationId }; db.WorkflowSchedules.Add(schedule); }
    schedule.IntervalMinutes = request.IntervalMinutes; schedule.NextRunAt = DateTimeOffset.UtcNow.AddMinutes(request.IntervalMinutes); schedule.Enabled = request.Enabled;
    await db.SaveChangesAsync(); return Results.Ok(new { schedule.Id, schedule.IntervalMinutes, schedule.NextRunAt, schedule.Enabled });
}).RequireAuthorization();
app.MapPost("/api/organisations/{organisationId:guid}/workflows/{workflowId:guid}/webhook", async (Guid organisationId, Guid workflowId, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsWorkflowOperator(db, organisationId, UserId(principal))) return Results.NotFound();
    var workflow = await db.Workflows.SingleOrDefaultAsync(x => x.Id == workflowId && x.OrganisationId == organisationId && x.Status == "Active");
    if (workflow is null) return Results.Conflict(new { error = "Publish the workflow before enabling a webhook." });
    var trigger = await db.WebhookTriggers.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.WorkflowId == workflowId);
    if (trigger is null) { trigger = new WebhookTrigger { OrganisationId = organisationId, WorkflowId = workflowId }; db.WebhookTriggers.Add(trigger); await db.SaveChangesAsync(); }
    return Results.Ok(new { trigger.Id, endpoint = $"/api/webhooks/{trigger.Id}", signature = "HMAC-SHA256 of timestamp + '.' + eventId + '.' + raw request body using configured Webhooks:HmacKey; send X-FlowPilot-Timestamp, X-FlowPilot-EventId and X-FlowPilot-Signature" });
}).RequireAuthorization();
app.MapPost("/api/webhooks/{triggerId:guid}", async (Guid triggerId, HttpRequest request, AppDbContext db, ExecutionQueue queue, IConfiguration configuration, CancellationToken token) =>
{
    var key = configuration["Webhooks:HmacKey"] ?? Environment.GetEnvironmentVariable("FLOWPILOT_WEBHOOK_HMAC_KEY");
    if (string.IsNullOrWhiteSpace(key)) return Results.StatusCode(503);
    if (request.ContentLength is > 262144) return Results.StatusCode(413);
    var timestamp = request.Headers["X-FlowPilot-Timestamp"].ToString(); var supplied = request.Headers["X-FlowPilot-Signature"].ToString();
    var eventId = request.Headers["X-FlowPilot-EventId"].ToString();
    if (eventId.Length is < 8 or > 128 || !Regex.IsMatch(eventId, @"^[a-zA-Z0-9._:-]+$")) return Results.BadRequest(new { error = "A valid X-FlowPilot-EventId is required." });
    using var reader = new StreamReader(request.Body); var body = await reader.ReadToEndAsync(token);
    if (body.Length > 262144) return Results.StatusCode(413);
    if (!WebhookSignature.Verify(key, timestamp, eventId, body, supplied, DateTimeOffset.UtcNow)) return Results.Unauthorized();
    var trigger = await db.WebhookTriggers.SingleOrDefaultAsync(x => x.Id == triggerId && x.Enabled, token);
    if (trigger is null) return Results.NotFound();
    try { _ = JsonNode.Parse(body) as JsonObject ?? throw new JsonException("Webhook payload must be a JSON object."); } catch (JsonException) { return Results.BadRequest(new { error = "Webhook payload must be a JSON object." }); }
    if (await db.WebhookDeliveries.AnyAsync(x => x.TriggerId == triggerId && x.EventId == eventId, token)) return Results.Conflict(new { error = "Duplicate webhook event." });
    var workflow = await db.Workflows.SingleOrDefaultAsync(x => x.Id == trigger.WorkflowId && x.OrganisationId == trigger.OrganisationId && x.Status == "Active", token);
    if (workflow is null) return Results.NotFound();
    var version = await db.WorkflowVersions.SingleAsync(x => x.WorkflowId == workflow.Id && x.OrganisationId == trigger.OrganisationId && x.Version == workflow.CurrentVersion, token);
    var execution = new WorkflowExecution { OrganisationId = trigger.OrganisationId, WorkflowId = workflow.Id, WorkflowVersionId = version.Id, InputJson = body };
    db.WebhookDeliveries.Add(new WebhookDelivery { TriggerId = triggerId, EventId = eventId });
    db.WorkflowExecutions.Add(execution); try { await db.SaveChangesAsync(token); } catch (DbUpdateException) { return Results.Conflict(new { error = "Duplicate webhook event." }); }
    await queue.EnqueueAsync(execution.Id, token);
    return Results.Accepted($"/api/organisations/{trigger.OrganisationId}/executions/{execution.Id}", new { execution.Id, execution.Status });
}).AllowAnonymous().RequireRateLimiting("auth");
app.MapPost("/api/organisations/{organisationId:guid}/executions/{executionId:guid}/cancel", async (Guid organisationId, Guid executionId, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    var execution = await db.WorkflowExecutions.SingleOrDefaultAsync(x => x.Id == executionId && x.OrganisationId == organisationId);
    if (execution is null) return Results.NotFound();
    if (execution.Status is "Completed" or "Failed" or "Cancelled") return Results.Conflict(new { error = "This execution is already finished." });
    execution.Status = "Cancelled"; execution.CompletedAt = DateTimeOffset.UtcNow;
    var job = await db.DurableJobs.SingleOrDefaultAsync(x => x.ExecutionId == executionId);
    if (job is not null && job.Status is "Queued" or "Running") { job.Status = "Cancelled"; job.LeaseUntil = null; }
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
app.MapGet("/api/agent-tools", () => Results.Ok(AgentService.ToolRegistry.Select(x => new { name = x.Key, description = x.Value, sideEffect = false })));
app.MapGet("/api/organisations/{organisationId:guid}/agents", async (Guid organisationId, ClaimsPrincipal principal, AppDbContext db) =>
{
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    var agents = await db.AgentDefinitions.Where(x => x.OrganisationId == organisationId).OrderBy(x => x.Name).Select(x => new { x.Id, x.Name, x.Instructions, x.Model, x.ToolAllowlistJson, x.RequiresApprovalForActions, x.IsActive, x.CreatedAt }).ToListAsync();
    return Results.Ok(agents);
}).RequireAuthorization();
app.MapPost("/api/organisations/{organisationId:guid}/agents", async (Guid organisationId, AgentCreateRequest request, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsWorkflowOperator(db, organisationId, UserId(principal))) return Results.NotFound();
    if (request.Name.Trim().Length is < 2 or > 100 || request.Instructions.Length > 2000 || !Regex.IsMatch(request.Model, @"^[a-zA-Z0-9._-]{1,80}$")) return Results.ValidationProblem(new Dictionary<string, string[]> { ["agent"] = ["Check name, instructions and model values."] });
    var tools = request.Tools.Distinct(StringComparer.Ordinal).ToArray();
    if (tools.Any(x => !AgentService.ToolRegistry.ContainsKey(x))) return Results.ValidationProblem(new Dictionary<string, string[]> { ["tools"] = ["One or more tools are not registered."] });
    var agent = new AgentDefinition { OrganisationId = organisationId, Name = request.Name.Trim(), Instructions = request.Instructions.Trim(), Model = request.Model, ToolAllowlistJson = JsonSerializer.Serialize(tools), CreatedBy = UserId(principal), RequiresApprovalForActions = true };
    db.AgentDefinitions.Add(agent); await db.SaveChangesAsync();
    return Results.Created($"/api/organisations/{organisationId}/agents/{agent.Id}", new { agent.Id, agent.Name, agent.Instructions, agent.Model, tools, agent.RequiresApprovalForActions, agent.IsActive });
}).RequireAuthorization();
app.MapPost("/api/organisations/{organisationId:guid}/agents/{agentId:guid}/run", async (Guid organisationId, Guid agentId, AgentRunRequest request, ClaimsPrincipal principal, AppDbContext db, AgentService agentService, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    if (request.Text.Length is 0 or > 12000 || request.Categories.Length is < 2 or > 20 || request.Categories.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 100)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["input"] = ["Text must be 1–12000 characters and include 2–20 categories of at most 100 characters."] });
    var agent = await db.AgentDefinitions.SingleOrDefaultAsync(x => x.Id == agentId && x.OrganisationId == organisationId && x.IsActive);
    if (agent is null) return Results.NotFound();
    var allowedTools = JsonSerializer.Deserialize<string[]>(agent.ToolAllowlistJson) ?? [];
    if (!allowedTools.Contains("text.classify")) return Results.Forbid();
    var run = new AgentRun { OrganisationId = organisationId, AgentDefinitionId = agentId, Status = "Running", InputJson = JsonSerializer.Serialize(new { textLength = request.Text.Length, categories = request.Categories }) };
    db.AgentRuns.Add(run); await db.SaveChangesAsync();
    try
    {
        var result = await agentService.RunAsync(agent.Model, agent.Instructions, request.Text, request.Categories, context.RequestAborted);
        run.Status = "AwaitingApproval"; run.OutputJson = JsonSerializer.Serialize(result.Output); run.ProposedTaskJson = result.Output.ProposedTask is null ? null : JsonSerializer.Serialize(result.Output.ProposedTask); run.InputTokens = result.InputTokens; run.OutputTokens = result.OutputTokens; run.CompletedAt = DateTimeOffset.UtcNow;
        db.AiUsage.Add(new AiUsageRecord { OrganisationId = organisationId, UserId = UserId(principal), Feature = "classify", Model = agent.Model, InputTokens = result.InputTokens, OutputTokens = result.OutputTokens });
        await db.SaveChangesAsync();
        return Results.Ok(new { run.Id, run.Status, result = result.Output, result.InputTokens, result.OutputTokens, run.CreatedAt, run.CompletedAt });
    }
    catch (OperationCanceledException) { run.Status = "Cancelled"; run.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(CancellationToken.None); return Results.StatusCode(499); }
    catch (Exception ex) { run.Status = "Failed"; run.Error = ex.Message; run.CompletedAt = DateTimeOffset.UtcNow; await db.SaveChangesAsync(); return Results.Problem(ex.Message, statusCode: 502, extensions: new Dictionary<string, object?> { ["agentRunId"] = run.Id }); }
}).RequireAuthorization().RequireRateLimiting("auth");
app.MapGet("/api/organisations/{organisationId:guid}/tasks", async (Guid organisationId, ClaimsPrincipal principal, AppDbContext db) =>
{
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    var tasks = await db.Tasks.Where(x => x.OrganisationId == organisationId).OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new { x.Id, x.Title, x.Description, x.Status, x.CreatedAt }).ToListAsync();
    return Results.Ok(tasks);
}).RequireAuthorization();
app.MapPost("/api/organisations/{organisationId:guid}/agent-runs/{runId:guid}/decision", async (Guid organisationId, Guid runId, AgentDecisionRequest request, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    var userId = UserId(principal);
    var member = await db.OrganisationMembers.SingleOrDefaultAsync(x => x.OrganisationId == organisationId && x.UserId == userId);
    if (member is null) return Results.NotFound();
    if (member.Role is "ReadOnlyViewer" or "TeamMember") return Results.Forbid();
    var run = await db.AgentRuns.SingleOrDefaultAsync(x => x.Id == runId && x.OrganisationId == organisationId);
    if (run is null) return Results.NotFound();
    if (run.Status != "AwaitingApproval" || run.Decision is not null) return Results.Conflict(new { error = "This agent proposal has already been decided or has no pending action." });
    if (request.Approve)
    {
        var proposal = run.ProposedTaskJson is null ? null : JsonSerializer.Deserialize<ProposedTask>(run.ProposedTaskJson);
        if (proposal is null) return Results.Conflict(new { error = "The agent did not propose a task." });
        var task = new OrganisationTask { OrganisationId = organisationId, SourceAgentRunId = run.Id, CreatedBy = userId, Title = proposal.Title, Description = proposal.Description };
        db.Tasks.Add(task); run.Decision = "Approved"; run.DecidedBy = userId; run.DecidedAt = DateTimeOffset.UtcNow; run.Status = "Completed"; await db.SaveChangesAsync();
        return Results.Ok(new { run.Id, run.Status, decision = run.Decision, task = new { task.Id, task.Title, task.Status } });
    }
    run.Decision = "Rejected"; run.DecidedBy = userId; run.DecidedAt = DateTimeOffset.UtcNow; run.Status = "Rejected"; await db.SaveChangesAsync();
    return Results.Ok(new { run.Id, run.Status, decision = run.Decision });
}).RequireAuthorization();

var integrationCatalog = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["gmail"] = "Gmail", ["outlook"] = "Microsoft Outlook", ["google-sheets"] = "Google Sheets",
    ["microsoft-excel"] = "Microsoft Excel / OneDrive", ["slack"] = "Slack", ["generic-rest"] = "Generic REST API"
};
app.MapGet("/api/integration-catalog", () => Results.Ok(integrationCatalog.Select(x => new { provider = x.Key, name = x.Value })));
app.MapGet("/api/organisations/{organisationId:guid}/integrations", async (Guid organisationId, ClaimsPrincipal principal, AppDbContext db) =>
{
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    var connections = await db.IntegrationConnections.Where(x => x.OrganisationId == organisationId).OrderBy(x => x.Provider).ThenBy(x => x.Name).Select(x => new { x.Id, x.Provider, x.Name, x.Status, x.CreatedAt, x.UpdatedAt }).ToListAsync();
    return Results.Ok(connections);
}).RequireAuthorization();
app.MapPost("/api/organisations/{organisationId:guid}/ai/{operation}", async (Guid organisationId, string operation, AiTransformRequest request, ClaimsPrincipal principal, AppDbContext db, AgentService ai, CancellationToken token) =>
{
    var userId = UserId(principal);
    if (!await IsMember(db, organisationId, userId)) return Results.NotFound();
    if (request.Text.Length is < 1 or > 12000 || (request.Fields?.Length ?? 0) > 20 || (request.Fields ?? []).Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 80)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["input"] = ["Text must be 1–12,000 characters and at most 20 short extraction fields are allowed."] });
    if (operation is not ("extract" or "summarize" or "respond" or "workflow")) return Results.NotFound();
    try
    {
        var result = await ai.TransformAsync(operation, request.Text, request.Fields ?? [], token);
        if (operation == "workflow")
        {
            if (result.Data["definition"] is not JsonObject definitionNode) return Results.UnprocessableEntity(new { error = "AI did not return a workflow definition." });
            var definition = WorkflowEngine.Parse(definitionNode.ToJsonString());
            var validation = WorkflowEngine.Validate(definition);
            if (!validation.IsValid) return Results.UnprocessableEntity(new { error = "AI workflow proposal failed validation.", validation.Errors });
        }
        var model = builder.Configuration["OpenAI:DefaultModel"] ?? "gpt-4o-mini";
        db.AiUsage.Add(new AiUsageRecord { OrganisationId = organisationId, UserId = userId, Feature = operation, Model = model, InputTokens = result.InputTokens, OutputTokens = result.OutputTokens });
        await db.SaveChangesAsync(token);
        return Results.Ok(new { result = result.Data, usage = new { result.InputTokens, result.OutputTokens, model } });
    }
    catch (OperationCanceledException) when (token.IsCancellationRequested) { return Results.StatusCode(499); }
    catch (Exception ex) { return Results.Problem(ex.Message, statusCode: 502); }
}).RequireAuthorization().RequireRateLimiting("auth");
app.MapGet("/api/organisations/{organisationId:guid}/ai/usage", async (Guid organisationId, ClaimsPrincipal principal, AppDbContext db) =>
{
    if (!await IsMember(db, organisationId, UserId(principal))) return Results.NotFound();
    var rows = await db.AiUsage.Where(x => x.OrganisationId == organisationId).GroupBy(x => x.Feature).Select(g => new { feature = g.Key, requests = g.Count(), inputTokens = g.Sum(x => x.InputTokens ?? 0), outputTokens = g.Sum(x => x.OutputTokens ?? 0) }).ToListAsync();
    return Results.Ok(rows);
}).RequireAuthorization();
app.MapPost("/api/organisations/{organisationId:guid}/integrations", async (Guid organisationId, IntegrationConnectionRequest request, ClaimsPrincipal principal, AppDbContext db, Microsoft.AspNetCore.DataProtection.IDataProtectionProvider protection, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsWorkflowOperator(db, organisationId, UserId(principal))) return Results.NotFound();
    if (!integrationCatalog.ContainsKey(request.Provider) || request.Name.Trim().Length is < 2 or > 100 || request.Credentials is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["integration"] = ["Choose a supported provider, enter a name and provide credentials."] });
    var rawCredentials = request.Credentials.ToJsonString();
    if (rawCredentials.Length is < 2 or > 16000) return Results.ValidationProblem(new Dictionary<string, string[]> { ["credentials"] = ["Credentials must be at most 16 KB."] });
    var provider = request.Provider.ToLowerInvariant();
    var encryptedCredentials = Convert.ToBase64String(protection.CreateProtector("FlowPilot.IntegrationCredentials.v1").Protect(System.Text.Encoding.UTF8.GetBytes(rawCredentials)));
    var connection = new IntegrationConnection { OrganisationId = organisationId, Provider = provider, Name = request.Name.Trim(), Status = "CredentialsStored", EncryptedCredentials = encryptedCredentials };
    db.IntegrationConnections.Add(connection);
    try { await db.SaveChangesAsync(); } catch (DbUpdateException) { return Results.Conflict(new { error = "A connection with this name already exists for the provider." }); }
    return Results.Created($"/api/organisations/{organisationId}/integrations/{connection.Id}", new { connection.Id, connection.Provider, connection.Name, connection.Status, connection.CreatedAt });
}).RequireAuthorization();
app.MapDelete("/api/organisations/{organisationId:guid}/integrations/{connectionId:guid}", async (Guid organisationId, Guid connectionId, ClaimsPrincipal principal, AppDbContext db, HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest(new { error = "Refresh the page and try again." });
    if (!await IsWorkflowOperator(db, organisationId, UserId(principal))) return Results.NotFound();
    var connection = await db.IntegrationConnections.SingleOrDefaultAsync(x => x.Id == connectionId && x.OrganisationId == organisationId);
    if (connection is null) return Results.NotFound();
    db.IntegrationConnections.Remove(connection); await db.SaveChangesAsync(); return Results.NoContent();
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
public sealed record OrganisationSettingsRequest(string Name, string TimeZone, string Locale);
public sealed record AgentCreateRequest(string Name, string Instructions, string Model, string[] Tools);
public sealed record AgentRunRequest(string Text, string[] Categories);
public sealed record AgentDecisionRequest(bool Approve);
public sealed record ScheduleRequest(int IntervalMinutes, bool Enabled = true);
public sealed record IntegrationConnectionRequest(string Provider, string Name, JsonObject? Credentials);
public sealed record AiTransformRequest(string Text, string[]? Fields = null);
public sealed record DashboardSummary(int TotalWorkflows, int ActiveWorkflows, int TotalExecutions, int SuccessfulExecutions, int PendingApprovals, IReadOnlyList<RecentActivity> RecentActivity);
public sealed record RecentActivity(string Id, string WorkflowName, string Status, DateTimeOffset OccurredAt);
