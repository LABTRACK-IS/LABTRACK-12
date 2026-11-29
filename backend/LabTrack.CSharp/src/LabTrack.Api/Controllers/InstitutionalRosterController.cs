using System.Data;
using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using LabTrack.Api.Contracts;
using LabTrack.Infrastructure.Persistence.DbContext;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

public sealed record RosterUpsertDto(
    string? InstitutionalId,
    string FirstName,
    string LastName,
    string Email,
    string UserCategory,
    string? Department = null
);

public sealed record BulkRosterImportDto(List<RosterUpsertDto> Records);

public sealed record ProvisionAuthorityRequestDto(
    string? InstitutionalId,
    string FirstName,
    string LastName,
    string Email,
    string Role
);

[ApiController]
[Route("api/v1/admin/roster")]
[Authorize(Roles = "ADMIN,ADMINISTRATOR,ADMIN_TECHNICIAN,TECHNICIAN")]
public sealed class InstitutionalRosterController : ControllerBase
{
    private readonly LabTrackDbContext _db;
    private readonly IConfiguration _config;
    private readonly ILogger<InstitutionalRosterController> _logger;

    public InstitutionalRosterController(
        LabTrackDbContext db,
        IConfiguration config,
        ILogger<InstitutionalRosterController> logger)
    {
        _db = db;
        _config = config;
        _logger = logger;
    }

    private string CurrentActor =>
        User?.FindFirstValue(ClaimTypes.Email)
        ?? User?.Identity?.Name
        ?? "authorized-admin";

    private static string NormalizeCategory(string? rawRole)
    {
        var r = (rawRole ?? string.Empty).Trim().ToUpperInvariant();
        if (r.Contains("ADMIN") || r.Contains("TECH")) return "ADMIN";
        if (r.Contains("INSTRUCT") || r.Contains("FACULT") || r.Contains("TEACH")) return "INSTRUCTOR";
        return string.Empty;
    }

    private async Task<string> GenerateNextIdAsync(string category, CancellationToken ct)
    {
        var year = DateTime.UtcNow.Year;
        var prefix = category == "ADMIN" ? $"ADM-{year}-" : $"FAC-{year}-";
        var existingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var conn = _db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(ct);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT UPPER(institutional_id) FROM security.institutional_roster WHERE UPPER(institutional_id) LIKE @pfx
                UNION
                SELECT UPPER(""InstitutionalId"") FROM labtrack_schema.""Users"" WHERE ""InstitutionalId"" IS NOT NULL AND UPPER(""InstitutionalId"") LIKE @pfx;";
            var p = cmd.CreateParameter();
            p.ParameterName = "@pfx";
            p.Value = prefix + "%";
            cmd.Parameters.Add(p);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                if (!reader.IsDBNull(0)) existingIds.Add(reader.GetString(0));
            }
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }

        var seq = 101;
        while (existingIds.Contains($"{prefix}{seq:D3}"))
        {
            seq++;
        }
        return $"{prefix}{seq:D3}";
    }

    private async Task<(bool Sent, string StatusMessage)> SendApprovalGmailAsync(
        string recipientEmail,
        string fullName,
        string institutionalId,
        string category,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(recipientEmail) || !recipientEmail.Contains('@'))
            return (false, "No valid recipient email provided.");

        var smtpHost = _config["EmailSettings:SmtpServer"] ?? "smtp.gmail.com";
        var smtpPort = int.TryParse(_config["EmailSettings:SmtpPort"], out var port) ? port : 587;
        var smtpUser = _config["EmailSettings:Username"] ?? Environment.GetEnvironmentVariable("GMAIL_USER") ?? string.Empty;
        var smtpPass = _config["EmailSettings:Password"] ?? Environment.GetEnvironmentVariable("GMAIL_APP_PASSWORD") ?? string.Empty;
        var senderEmail = !string.IsNullOrWhiteSpace(_config["EmailSettings:SenderEmail"]) ? (_config["EmailSettings:SenderEmail"] ?? string.Empty).Trim() : (!string.IsNullOrWhiteSpace(smtpUser) ? smtpUser : "labtrackanalassistedcomputerla@gmail.com");
        var senderName = _config["EmailSettings:SenderName"] ?? "JRMSU LabTrack Security";
        var frontendUrl = (_config["AppSettings:FrontendUrl"] ?? "http://localhost:3000").TrimEnd('/');

        if (string.IsNullOrWhiteSpace(smtpUser) || string.IsNullOrWhiteSpace(smtpPass))
        {
            _logger.LogWarning("Gmail SMTP not configured; skipped approval email for {Email}", recipientEmail);
            return (false, "Saved in PostgreSQL, but Gmail SMTP Username/App Password is not set in appsettings.json.");
        }

        var isAdmin = category == "ADMIN";
        var roleLabel = isAdmin ? "Admin / Laboratory Technician" : "Faculty / Instructor";
        var registerUrl = isAdmin ? $"{frontendUrl}/register/admin" : $"{frontendUrl}/register/instructor";

        var htmlBody = $@"
            <div style='font-family:Arial,sans-serif;max-width:560px;margin:0 auto;padding:26px;border:1px solid #334155;border-radius:16px;background:#0f172a;color:#f8fafc;'>
                <div style='display:inline-block;padding:4px 12px;border-radius:999px;background:#10b98122;border:1px solid #10b981;color:#34d399;font-size:11px;font-weight:700;letter-spacing:1px;text-transform:uppercase;margin-bottom:12px;'>
                    Approved &amp; Verified Authority
                </div>
                <h2 style='margin:0 0 10px 0;color:#38bdf8;'>JRMSU LabTrack Account Authorization</h2>
                <p style='font-size:14px;color:#cbd5e1;line-height:1.6;'>Hello <strong>{WebUtility.HtmlEncode(fullName)}</strong>,</p>
                <p style='font-size:13px;color:#cbd5e1;line-height:1.6;'>
                    Your access to <strong>JRMSU LabTrack</strong> has been approved and verified by the System Administrator. You can now activate your account and create your own Password and 6-Digit Security PIN.
                </p>
                <div style='margin:18px 0;padding:16px 20px;background:#1e293b;border:1px solid #38bdf8;border-radius:12px;'>
                    <p style='margin:0 0 6px 0;font-size:11px;color:#94a3b8;text-transform:uppercase;letter-spacing:1px;'>Official Institutional ID</p>
                    <p style='margin:0 0 12px 0;font-size:24px;font-weight:900;color:#ffffff;font-family:monospace;letter-spacing:2px;'>{WebUtility.HtmlEncode(institutionalId)}</p>
                    <p style='margin:0;font-size:12px;color:#cbd5e1;'><strong>Authorized Role:</strong> {roleLabel}</p>
                    <p style='margin:4px 0 0 0;font-size:12px;color:#cbd5e1;'><strong>Registered Email:</strong> {WebUtility.HtmlEncode(recipientEmail)}</p>
                </div>
                <div style='text-align:center;margin:22px 0;'>
                    <a href='{registerUrl}' style='display:inline-block;padding:12px 24px;background:#2563eb;color:#ffffff;text-decoration:none;border-radius:10px;font-weight:700;font-size:13px;'>
                        Activate Your Account Now
                    </a>
                </div>
                <p style='font-size:12px;color:#94a3b8;line-height:1.5;'>
                    <strong>Steps to activate:</strong><br/>
                    1. Open <a href='{registerUrl}' style='color:#38bdf8;'>{registerUrl}</a><br/>
                    2. Enter your Official ID (<strong>{WebUtility.HtmlEncode(institutionalId)}</strong>) and click <strong>Verify ID</strong>.<br/>
                    3. Set your Password and 6-Digit Security PIN, then sign in anytime.
                </p>
            </div>";

        try
        {
            using var mail = new MailMessage
            {
                From = new MailAddress(senderEmail, senderName),
                Subject = $"[JRMSU LabTrack] Approved: Your {roleLabel} ID ({institutionalId}) is Ready to Activate",
                Body = htmlBody,
                IsBodyHtml = true
            };
            mail.To.Add(recipientEmail);

            using var client = new SmtpClient(smtpHost, smtpPort)
            {
                Credentials = new NetworkCredential(smtpUser, smtpPass),
                EnableSsl = true,
                Timeout = 10000
            };

            // LABTRACK_EN_TEMPLATE_START
            mail.Subject = BuildApprovalEmailSubject(institutionalId, category);
            mail.IsBodyHtml = true;
            mail.Body = BuildApprovalEmailHtml(fullName, recipientEmail, institutionalId, category);
            // LABTRACK_EN_TEMPLATE_END
            await client.SendMailAsync(mail, ct);
            _logger.LogInformation("Sent Gmail approval notification to {Email} for ID {InstitutionalId}", recipientEmail, institutionalId);
            return (true, $"Real Gmail notification sent to {recipientEmail}.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed sending Gmail approval notification to {Email}", recipientEmail);
            return (false, $"Saved in PostgreSQL, but Gmail send failed: {ex.Message}");
        }
    }
        // LABTRACK_EN_HELPER_START
        private static string BuildApprovalEmailSubject(string institutionalId, string roleCategory)
        {
            var cleanId = string.IsNullOrWhiteSpace(institutionalId) ? "PENDING" : institutionalId.Trim().ToUpperInvariant();
            var norm = (roleCategory ?? string.Empty).Trim().ToUpperInvariant();
            var roleLabel = (norm.Contains("INSTRUCTOR") || norm.Contains("FACULTY"))
                ? "Faculty / Instructor"
                : "Admin / Laboratory Technician";
            return $"[JRMSU LabTrack] {roleLabel} Access Approved ? ID: {cleanId}";
        }

        private static string BuildApprovalEmailHtml(string recipientName, string recipientEmail, string institutionalId, string roleCategory)
        {
            var safeName = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(recipientName) ? "Authorized Personnel" : recipientName.Trim());
            var safeEmail = System.Net.WebUtility.HtmlEncode(recipientEmail ?? string.Empty);
            var safeId = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(institutionalId) ? "N/A" : institutionalId.Trim().ToUpperInvariant());
            var norm = (roleCategory ?? string.Empty).Trim().ToUpperInvariant();
            var isInstructor = norm.Contains("INSTRUCTOR") || norm.Contains("FACULTY");
            var displayRole = isInstructor ? "Faculty / Instructor" : "Admin / Laboratory Technician";
            var portalPath = isInstructor ? "/register/instructor" : "/register/admin";
            var portalUrl = "http://localhost:3000" + portalPath;
            var portalTitle = isInstructor ? "Instructor Registration Portal" : "Admin &amp; Technician Registration Portal";
            var accessScope = isInstructor
                ? "Computer laboratory class monitoring, workstation session oversight, laboratory reservations, and incident reporting."
                : "Laboratory workstation monitoring, hardware asset &amp; maintenance tracking, user access provisioning, and institutional security audit oversight.";
            var issuedAt = System.DateTime.UtcNow.AddHours(8).ToString("MMMM dd, yyyy 'at' hh:mm tt") + " (PHT)";

            return $@"<!DOCTYPE html>
<html lang=""en"">
<head><meta charset=""UTF-8"" /><meta name=""viewport"" content=""width=device-width,initial-scale=1.0"" /></head>
<body style=""margin:0;padding:0;background-color:#f1f5f9;font-family:'Segoe UI',Arial,Helvetica,sans-serif;color:#0f172a;"">
  <table role=""presentation"" width=""100%"" cellspacing=""0"" cellpadding=""0"" style=""background-color:#f1f5f9;padding:32px 16px;"">
    <tr>
      <td align=""center"">
        <table role=""presentation"" width=""620"" cellspacing=""0"" cellpadding=""0"" style=""max-width:620px;width:100%;background-color:#ffffff;border-radius:16px;overflow:hidden;border:1px solid #e2e8f0;box-shadow:0 8px 24px rgba(15,23,42,0.08);"">
          <tr>
            <td style=""background:linear-gradient(135deg,#0f172a 0%,#1e293b 100%);padding:28px 32px;border-bottom:4px solid #10b981;"">
              <p style=""margin:0 0 6px 0;font-size:11px;font-weight:700;letter-spacing:1.5px;text-transform:uppercase;color:#34d399;"">Jose Rizal Memorial State University &bull; LabTrack</p>
              <h1 style=""margin:0;font-size:22px;font-weight:700;color:#ffffff;line-height:1.3;"">{displayRole} Access Approved</h1>
              <p style=""margin:6px 0 0 0;font-size:13px;color:#cbd5e1;"">AI-Assisted Computer Laboratory Management &amp; Institutional Security System</p>
            </td>
          </tr>
          <tr>
            <td style=""padding:32px;"">
              <p style=""margin:0 0 14px 0;font-size:15px;color:#0f172a;"">Dear <strong>{safeName}</strong>,</p>
              <p style=""margin:0 0 18px 0;font-size:14px;line-height:1.75;color:#334155;"">
                Your institutional account provisioning request for the <strong>JRMSU LabTrack System</strong> has been officially reviewed and approved through the <strong>LabTrack Admin Portal (User Accounts &amp; Access Permissions)</strong>. Your Official Institutional ID has been verified and registered in the university's authorized security roster, and you may now activate your account.
              </p>

              <table role=""presentation"" width=""100%"" cellspacing=""0"" cellpadding=""0"" style=""background-color:#f8fafc;border:1px solid #cbd5e1;border-radius:12px;margin:20px 0 24px 0;"">
                <tr>
                  <td colspan=""2"" style=""padding:12px 18px;background-color:#e2e8f0;border-bottom:1px solid #cbd5e1;font-size:12px;font-weight:700;letter-spacing:0.8px;text-transform:uppercase;color:#1e293b;border-radius:11px 11px 0 0;"">
                    Official Approval &amp; Provisioning Summary
                  </td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;width:40%;border-bottom:1px solid #e2e8f0;"">Authorized Personnel</td>
                  <td style=""padding:11px 18px;font-size:13px;font-weight:600;color:#0f172a;border-bottom:1px solid #e2e8f0;"">{safeName}</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Official Institutional ID</td>
                  <td style=""padding:11px 18px;border-bottom:1px solid #e2e8f0;"">
                    <span style=""display:inline-block;padding:4px 10px;background-color:#0f172a;color:#34d399;font-family:Consolas,monospace;font-size:14px;font-weight:700;letter-spacing:1px;border-radius:6px;"">{safeId}</span>
                  </td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Approved Role</td>
                  <td style=""padding:11px 18px;font-size:13px;font-weight:600;color:#0f172a;border-bottom:1px solid #e2e8f0;"">{displayRole}</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Registered Email</td>
                  <td style=""padding:11px 18px;font-size:13px;color:#0f172a;border-bottom:1px solid #e2e8f0;"">{safeEmail}</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Approved By / Source</td>
                  <td style=""padding:11px 18px;font-size:13px;color:#334155;border-bottom:1px solid #e2e8f0;"">JRMSU LabTrack System Administration (Security Roster)</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Assigned Portal</td>
                  <td style=""padding:11px 18px;font-size:13px;font-weight:600;color:#0f172a;border-bottom:1px solid #e2e8f0;"">{portalTitle} ({portalPath})</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Roster Status</td>
                  <td style=""padding:11px 18px;font-size:13px;font-weight:700;color:#059669;border-bottom:1px solid #e2e8f0;"">Verified &amp; Ready for Account Registration</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;"">Date &amp; Time Approved</td>
                  <td style=""padding:11px 18px;font-size:13px;color:#334155;"">{issuedAt}</td>
                </tr>
              </table>

              <p style=""margin:0 0 18px 0;font-size:13px;line-height:1.7;color:#475569;background-color:#f8fafc;padding:12px 16px;border-radius:8px;border:1px solid #e2e8f0;"">
                <strong>Authorized Scope:</strong> {accessScope}
              </p>

              <h2 style=""margin:0 0 10px 0;font-size:15px;font-weight:700;color:#0f172a;"">How to Complete Your Account Registration</h2>
              <ol style=""margin:0 0 24px 0;padding-left:20px;font-size:14px;line-height:1.8;color:#334155;"">
                <li>Open your assigned <strong>{portalTitle}</strong> using the button below.</li>
                <li>Enter your Official Institutional ID (<strong>{safeId}</strong>) to verify your record against the JRMSU Security Roster.</li>
                <li>Review your verified account details, create a strong personal password, and set your confidential <strong>6-digit Security PIN</strong>.</li>
                <li>Submit the registration form to activate your account and sign in to your LabTrack workspace.</li>
              </ol>

              <table role=""presentation"" cellspacing=""0"" cellpadding=""0"" style=""margin:0 auto 14px auto;"">
                <tr>
                  <td align=""center"" style=""border-radius:10px;background-color:#059669;"">
                    <a href=""{portalUrl}"" target=""_blank"" style=""display:inline-block;padding:13px 28px;font-size:14px;font-weight:700;color:#ffffff;text-decoration:none;border-radius:10px;"">
                      Open {portalTitle} &rarr;
                    </a>
                  </td>
                </tr>
              </table>
              <p style=""margin:0 0 24px 0;text-align:center;font-size:12px;color:#64748b;"">
                Direct link: <a href=""{portalUrl}"" style=""color:#059669;text-decoration:underline;"">{portalUrl}</a>
              </p>

              <table role=""presentation"" width=""100%"" cellspacing=""0"" cellpadding=""0"" style=""background-color:#fffbeb;border-left:4px solid #f59e0b;border-radius:6px;margin-bottom:20px;"">
                <tr>
                  <td style=""padding:14px 16px;font-size:13px;line-height:1.65;color:#78350f;"">
                    <strong>Security &amp; Confidentiality Notice:</strong> Keep your Official Institutional ID, password, and 6-digit Security PIN strictly confidential. All sign-ins, verifications, and laboratory actions are logged under JRMSU LabTrack Security Audit Policies.
                  </td>
                </tr>
              </table>

              <p style=""margin:0;font-size:13px;line-height:1.65;color:#64748b;"">
                If you did not request this access or encounter any issues verifying your ID, please contact the JRMSU LabTrack System Administrator immediately.
              </p>
            </td>
          </tr>
          <tr>
            <td style=""background-color:#f8fafc;padding:20px 32px;border-top:1px solid #e2e8f0;text-align:center;"">
              <p style=""margin:0 0 4px 0;font-size:12px;font-weight:600;color:#475569;"">JRMSU LabTrack ? AI-Assisted Computer Laboratory Management System</p>
              <p style=""margin:0;font-size:11px;color:#94a3b8;"">Jose Rizal Memorial State University &bull; Automated Institutional Security Notification (Do Not Reply)</p>
            </td>
          </tr>
        </table>
      </td>
    </tr>
  </table>
</body>
</html>";
        }
        // LABTRACK_EN_HELPER_END



    private async Task LogAuditSafeAsync(string eventType, string severity, string detailsJson, CancellationToken ct)
    {
        try
        {
            var conn = _db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync(ct);
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "CALL security.sp_log_security_event(NULL, @actor, @evt, @sev, @ip, CAST(@details AS jsonb));";
                var p1 = cmd.CreateParameter(); p1.ParameterName = "@actor"; p1.Value = CurrentActor; cmd.Parameters.Add(p1);
                var p2 = cmd.CreateParameter(); p2.ParameterName = "@evt"; p2.Value = eventType; cmd.Parameters.Add(p2);
                var p3 = cmd.CreateParameter(); p3.ParameterName = "@sev"; p3.Value = severity; cmd.Parameters.Add(p3);
                var p4 = cmd.CreateParameter(); p4.ParameterName = "@ip"; p4.Value = HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "unknown"; cmd.Parameters.Add(p4);
                var p5 = cmd.CreateParameter(); p5.ParameterName = "@details"; p5.Value = detailsJson; cmd.Parameters.Add(p5);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Non-fatal audit log warning for {EventType}", eventType);
        }
    }

    [HttpGet]
    public async Task<ActionResult<ApiResponse<object>>> GetRoster(
        [FromQuery] string? category = null,
        [FromQuery] string? search = null,
        CancellationToken cancellationToken = default)
    {
        var items = new List<object>();
        var catFilter = string.IsNullOrWhiteSpace(category) || category.Equals("ALL", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : NormalizeCategory(category);
        var searchFilter = string.IsNullOrWhiteSpace(search) ? string.Empty : search.Trim();

        var conn = _db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(cancellationToken);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT institutional_id, first_name, last_name, email, user_category, department,
                       is_active, is_claimed, claimed_user_id, created_at_utc, updated_at_utc
                FROM security.institutional_roster
                WHERE UPPER(user_category) IN ('ADMIN', 'INSTRUCTOR')
                  AND (@cat = '' OR UPPER(user_category) = @cat)
                  AND (@q = '' OR institutional_id ILIKE '%' || @q || '%'
                       OR first_name ILIKE '%' || @q || '%'
                       OR last_name ILIKE '%' || @q || '%'
                       OR email ILIKE '%' || @q || '%')
                ORDER BY user_category, is_claimed, institutional_id;";

            var p1 = cmd.CreateParameter(); p1.ParameterName = "@cat"; p1.Value = catFilter; cmd.Parameters.Add(p1);
            var p2 = cmd.CreateParameter(); p2.ParameterName = "@q"; p2.Value = searchFilter; cmd.Parameters.Add(p2);

            await using var r = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await r.ReadAsync(cancellationToken))
            {
                items.Add(new
                {
                    institutionalId = r.GetString(0),
                    firstName = r.GetString(1),
                    lastName = r.GetString(2),
                    fullName = $"{r.GetString(1)} {r.GetString(2)}".Trim(),
                    email = r.GetString(3),
                    userCategory = r.GetString(4),
                    department = r.GetString(5),
                    isActive = r.GetBoolean(6),
                    isClaimed = r.GetBoolean(7),
                    claimedUserId = r.IsDBNull(8) ? (Guid?)null : r.GetGuid(8),
                    createdAtUtc = r.GetDateTime(9),
                    updatedAtUtc = r.GetDateTime(10)
                });
            }
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }

        return Ok(ApiResponse<object>.Ok(new { total = items.Count, items }));
    }

    [HttpPost]
    public async Task<ActionResult<ApiResponse<object>>> UpsertRosterEntry(
        [FromBody] RosterUpsertDto dto,
        CancellationToken cancellationToken)
    {
        var cat = NormalizeCategory(dto.UserCategory);
        if (string.IsNullOrEmpty(cat))
            return BadRequest(ApiResponse<object>.Fail("INVALID_CATEGORY", "Authority role must be Admin / Technician or Instructor."));

        if (string.IsNullOrWhiteSpace(dto.FirstName) || string.IsNullOrWhiteSpace(dto.LastName))
            return BadRequest(ApiResponse<object>.Fail("INVALID_ROSTER_ENTRY", "First Name and Last Name are required."));

        var email = (dto.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
            return BadRequest(ApiResponse<object>.Fail("INVALID_EMAIL", "A valid Gmail address is required so the approval notification can be delivered."));

        var id = string.IsNullOrWhiteSpace(dto.InstitutionalId)
            ? await GenerateNextIdAsync(cat, cancellationToken)
            : dto.InstitutionalId.Trim().ToUpperInvariant();

        var dept = string.IsNullOrWhiteSpace(dto.Department)
            ? (cat == "ADMIN" ? "Laboratory Operations" : "College of Computing Studies")
            : dto.Department.Trim();

        var conn = _db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(cancellationToken);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO security.institutional_roster (institutional_id, first_name, last_name, email, user_category, department, is_active, is_claimed)
                VALUES (@id, @fn, @ln, @em, @cat, @dept, TRUE, FALSE)
                ON CONFLICT (institutional_id) DO UPDATE SET
                    first_name = EXCLUDED.first_name,
                    last_name = EXCLUDED.last_name,
                    email = EXCLUDED.email,
                    user_category = EXCLUDED.user_category,
                    department = EXCLUDED.department,
                    is_active = TRUE,
                    updated_at_utc = NOW();";
            var p1 = cmd.CreateParameter(); p1.ParameterName = "@id"; p1.Value = id; cmd.Parameters.Add(p1);
            var p2 = cmd.CreateParameter(); p2.ParameterName = "@fn"; p2.Value = dto.FirstName.Trim(); cmd.Parameters.Add(p2);
            var p3 = cmd.CreateParameter(); p3.ParameterName = "@ln"; p3.Value = dto.LastName.Trim(); cmd.Parameters.Add(p3);
            var p4 = cmd.CreateParameter(); p4.ParameterName = "@em"; p4.Value = email; cmd.Parameters.Add(p4);
            var p5 = cmd.CreateParameter(); p5.ParameterName = "@cat"; p5.Value = cat; cmd.Parameters.Add(p5);
            var p6 = cmd.CreateParameter(); p6.ParameterName = "@dept"; p6.Value = dept; cmd.Parameters.Add(p6);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }

        var fullName = $"{dto.FirstName.Trim()} {dto.LastName.Trim()}".Trim();
        var (emailSent, emailMessage) = await SendApprovalGmailAsync(email, fullName, id, cat, cancellationToken);

        await LogAuditSafeAsync(
            "ADMIN_ACCOUNT_PROVISIONED",
            "INFO",
            $"{{\"institutional_id\":\"{id}\",\"category\":\"{cat}\",\"email\":\"{email}\",\"gmail_sent\":{emailSent.ToString().ToLowerInvariant()}}}",
            cancellationToken);

        return Ok(ApiResponse<object>.Ok(new
        {
            institutionalId = id,
            fullName,
            email,
            userCategory = cat,
            status = "VERIFIED_APPROVED",
            emailSent,
            emailMessage
        }));
    }

    [HttpPost("provision-admin")]
    public async Task<ActionResult<ApiResponse<object>>> ProvisionAuthorizedAccount(
        [FromBody] ProvisionAuthorityRequestDto request,
        CancellationToken cancellationToken)
    {
        var cat = NormalizeCategory(request.Role);
        if (string.IsNullOrEmpty(cat))
            return BadRequest(ApiResponse<object>.Fail("INVALID_ROLE", "Authority Role must be Admin / Technician or Instructor."));

        if (string.IsNullOrWhiteSpace(request.FirstName) || string.IsNullOrWhiteSpace(request.LastName))
            return BadRequest(ApiResponse<object>.Fail("INVALID_NAME", "First Name and Last Name are required."));

        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
            return BadRequest(ApiResponse<object>.Fail("INVALID_EMAIL", "A valid Gmail address is required."));

        var id = string.IsNullOrWhiteSpace(request.InstitutionalId)
            ? await GenerateNextIdAsync(cat, cancellationToken)
            : request.InstitutionalId.Trim().ToUpperInvariant();

        var dept = cat == "ADMIN" ? "Laboratory Operations" : "College of Computing Studies";

        var conn = _db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(cancellationToken);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO security.institutional_roster (institutional_id, first_name, last_name, email, user_category, department, is_active, is_claimed)
                VALUES (@id, @fn, @ln, @em, @cat, @dept, TRUE, FALSE)
                ON CONFLICT (institutional_id) DO UPDATE SET
                    first_name = EXCLUDED.first_name,
                    last_name = EXCLUDED.last_name,
                    email = EXCLUDED.email,
                    user_category = EXCLUDED.user_category,
                    department = EXCLUDED.department,
                    is_active = TRUE,
                    updated_at_utc = NOW();";
            var p1 = cmd.CreateParameter(); p1.ParameterName = "@id"; p1.Value = id; cmd.Parameters.Add(p1);
            var p2 = cmd.CreateParameter(); p2.ParameterName = "@fn"; p2.Value = request.FirstName.Trim(); cmd.Parameters.Add(p2);
            var p3 = cmd.CreateParameter(); p3.ParameterName = "@ln"; p3.Value = request.LastName.Trim(); cmd.Parameters.Add(p3);
            var p4 = cmd.CreateParameter(); p4.ParameterName = "@em"; p4.Value = email; cmd.Parameters.Add(p4);
            var p5 = cmd.CreateParameter(); p5.ParameterName = "@cat"; p5.Value = cat; cmd.Parameters.Add(p5);
            var p6 = cmd.CreateParameter(); p6.ParameterName = "@dept"; p6.Value = dept; cmd.Parameters.Add(p6);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }

        var fullName = $"{request.FirstName.Trim()} {request.LastName.Trim()}".Trim();
        var (emailSent, emailMessage) = await SendApprovalGmailAsync(email, fullName, id, cat, cancellationToken);

        await LogAuditSafeAsync(
            "ADMIN_ACCOUNT_PROVISIONED",
            "HIGH",
            $"{{\"institutional_id\":\"{id}\",\"category\":\"{cat}\",\"email\":\"{email}\",\"provisioned_by\":\"{CurrentActor}\",\"gmail_sent\":{emailSent.ToString().ToLowerInvariant()}}}",
            cancellationToken);

        return Ok(ApiResponse<object>.Ok(new
        {
            institutionalId = id,
            fullName,
            email,
            role = cat == "ADMIN" ? "ADMIN_TECHNICIAN" : "INSTRUCTOR",
            userCategory = cat,
            provisionedBy = CurrentActor,
            emailSent,
            emailMessage
        }));
    }

    [HttpPost("bulk-import")]
    public async Task<ActionResult<ApiResponse<object>>> BulkImportRoster(
        [FromBody] BulkRosterImportDto payload,
        CancellationToken cancellationToken)
    {
        if (payload?.Records is null || payload.Records.Count == 0)
            return BadRequest(ApiResponse<object>.Fail("EMPTY_IMPORT", "Provide at least one ADMIN or INSTRUCTOR record to import."));

        var imported = 0;
        var skipped = 0;
        var emailsSent = 0;
        var savedTargets = new List<(string Email, string FullName, string Id, string Cat)>();

        var conn = _db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(cancellationToken);
        try
        {
            await using var tx = await conn.BeginTransactionAsync(cancellationToken);
            foreach (var dto in payload.Records)
            {
                var cat = NormalizeCategory(dto.UserCategory);
                var id = (dto.InstitutionalId ?? string.Empty).Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(dto.FirstName) || string.IsNullOrEmpty(cat))
                {
                    skipped++;
                    continue;
                }

                var email = string.IsNullOrWhiteSpace(dto.Email) ? $"{id.ToLowerInvariant()}@jrmsu.edu.ph" : dto.Email.Trim().ToLowerInvariant();
                var dept = string.IsNullOrWhiteSpace(dto.Department)
                    ? (cat == "ADMIN" ? "Laboratory Operations" : "College of Computing Studies")
                    : dto.Department.Trim();

                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = @"
                    INSERT INTO security.institutional_roster (institutional_id, first_name, last_name, email, user_category, department, is_active, is_claimed)
                    VALUES (@id, @fn, @ln, @em, @cat, @dept, TRUE, FALSE)
                    ON CONFLICT (institutional_id) DO UPDATE SET
                        first_name = EXCLUDED.first_name,
                        last_name = EXCLUDED.last_name,
                        email = EXCLUDED.email,
                        user_category = EXCLUDED.user_category,
                        department = EXCLUDED.department,
                        is_active = TRUE,
                        updated_at_utc = NOW();";
                var p1 = cmd.CreateParameter(); p1.ParameterName = "@id"; p1.Value = id; cmd.Parameters.Add(p1);
                var p2 = cmd.CreateParameter(); p2.ParameterName = "@fn"; p2.Value = dto.FirstName.Trim(); cmd.Parameters.Add(p2);
                var p3 = cmd.CreateParameter(); p3.ParameterName = "@ln"; p3.Value = (dto.LastName ?? "").Trim(); cmd.Parameters.Add(p3);
                var p4 = cmd.CreateParameter(); p4.ParameterName = "@em"; p4.Value = email; cmd.Parameters.Add(p4);
                var p5 = cmd.CreateParameter(); p5.ParameterName = "@cat"; p5.Value = cat; cmd.Parameters.Add(p5);
                var p6 = cmd.CreateParameter(); p6.ParameterName = "@dept"; p6.Value = dept; cmd.Parameters.Add(p6);
                await cmd.ExecuteNonQueryAsync(cancellationToken);

                imported++;
                if (email.Contains('@'))
                {
                    savedTargets.Add((email, $"{dto.FirstName.Trim()} {(dto.LastName ?? "").Trim()}".Trim(), id, cat));
                }
            }
            await tx.CommitAsync(cancellationToken);
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }

        foreach (var target in savedTargets.Take(15))
        {
            var (sent, _) = await SendApprovalGmailAsync(target.Email, target.FullName, target.Id, target.Cat, cancellationToken);
            if (sent) emailsSent++;
        }

        return Ok(ApiResponse<object>.Ok(new { imported, skipped, emailsSent, actor = CurrentActor }));
    }

    [HttpDelete("{institutionalId}")]
    public async Task<ActionResult<ApiResponse<object>>> DeactivateRosterEntry(
        string institutionalId,
        CancellationToken cancellationToken)
    {
        var id = (institutionalId ?? string.Empty).Trim().ToUpperInvariant();
        var conn = _db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(cancellationToken);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE security.institutional_roster SET is_active = FALSE, updated_at_utc = NOW() WHERE UPPER(institutional_id) = @id;";
            var p1 = cmd.CreateParameter(); p1.ParameterName = "@id"; p1.Value = id; cmd.Parameters.Add(p1);
            var rows = await cmd.ExecuteNonQueryAsync(cancellationToken);
            if (rows == 0)
                return NotFound(ApiResponse<object>.Fail("ROSTER_NOT_FOUND", $"Roster ID '{id}' was not found."));
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
        return Ok(ApiResponse<object>.Ok(new { institutionalId = id, isActive = false }));
    }
}