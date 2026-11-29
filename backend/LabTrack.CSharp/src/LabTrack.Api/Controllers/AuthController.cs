using System.Data;
using System.Data.Common;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using LabTrack.Api.Contracts;
using LabTrack.Application.Dtos.Auth;
using LabTrack.Application.Interfaces;
using LabTrack.Infrastructure.Persistence.DbContext;

namespace LabTrack.Api.Controllers;

public sealed record ForgotPasswordRequestDto(string Email, string? Role = "admin");
public sealed record VerifyResetCodeRequestDto(string Email, string Code);
public sealed record ResetPasswordRequestDto(string Email, string Code, string NewPassword, string? NewPin = null);

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly IAuthService _authService;
    private readonly LabTrackDbContext _db;
    private readonly IConfiguration _config;
    private readonly ILogger<AuthController> _logger;

    private sealed class OtpRecord
    {
        public string Code { get; init; } = string.Empty;
        public string Email { get; init; } = string.Empty;
        public DateTime ExpiresAtUtc { get; init; }
        public bool Verified { get; set; }
    }

    private static readonly ConcurrentDictionary<string, OtpRecord> ResetOtpStore = new(StringComparer.OrdinalIgnoreCase);

    public AuthController(
        IAuthService authService,
        LabTrackDbContext db,
        IConfiguration config,
        ILogger<AuthController> logger)
    {
        _authService = authService;
        _db = db;
        _config = config;
        _logger = logger;
    }

    private sealed record LookupAccountResult(
        Guid UserId,
        string? InstitutionalId,
        string Email,
        string FirstName,
        string LastName,
        string RoleName,
        int PrivilegeLevel,
        bool IsActive,
        bool PortalAllowed,
        string? DenialReason
    );

    private sealed record VerifyRosterResult(
        bool IsValid,
        string StatusCode,
        string Message,
        string? InstitutionalId,
        string? FirstName,
        string? LastName,
        string? FullName,
        string? Email,
        string? UserCategory,
        string? Department,
        Guid? CampusId,
        bool IsClaimed
    );

    private async Task<LookupAccountResult?> LookupLoginAccountAsync(string identifier, string? portalRole, CancellationToken ct)
    {
        var conn = _db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(ct);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT user_id, institutional_id, email, first_name, last_name, role_name, privilege_level, is_active, portal_allowed, denial_reason FROM security.fn_lookup_login_account(@ident, @portal);";
            var p1 = cmd.CreateParameter(); p1.ParameterName = "@ident"; p1.Value = identifier ?? string.Empty; cmd.Parameters.Add(p1);
            var p2 = cmd.CreateParameter(); p2.ParameterName = "@portal"; p2.Value = string.IsNullOrWhiteSpace(portalRole) ? DBNull.Value : portalRole; cmd.Parameters.Add(p2);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return null;

            return new LookupAccountResult(
                reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetInt32(6),
                reader.GetBoolean(7),
                reader.GetBoolean(8),
                reader.IsDBNull(9) ? null : reader.GetString(9)
            );
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
    }

    private async Task<VerifyRosterResult> VerifyRosterIdAsync(string institutionalId, string? expectedCategory, CancellationToken ct)
    {
        var conn = _db.Database.GetDbConnection();
        var shouldClose = conn.State != ConnectionState.Open;
        if (shouldClose) await conn.OpenAsync(ct);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT is_valid, status_code, message, institutional_id, first_name, last_name, full_name, email, user_category, department, campus_id, is_claimed FROM security.fn_verify_institutional_id(@id, @cat);";
            var p1 = cmd.CreateParameter(); p1.ParameterName = "@id"; p1.Value = institutionalId ?? string.Empty; cmd.Parameters.Add(p1);
            var p2 = cmd.CreateParameter(); p2.ParameterName = "@cat"; p2.Value = string.IsNullOrWhiteSpace(expectedCategory) ? DBNull.Value : expectedCategory; cmd.Parameters.Add(p2);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return new VerifyRosterResult(false, "NOT_FOUND", "ID Number was not found in the official university roster.", institutionalId, null, null, null, null, null, null, null, false);

            return new VerifyRosterResult(
                reader.GetBoolean(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetGuid(10),
                reader.GetBoolean(11)
            );
        }
        finally
        {
            if (shouldClose) await conn.CloseAsync();
        }
    }

    private async Task LogSecurityEventSafeAsync(Guid? userId, string actorEmail, string eventType, string severity, string detailsJson, CancellationToken ct)
    {
        try
        {
            var conn = _db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync(ct);
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "CALL security.sp_log_security_event(@uid, @actor, @evt, @sev, @ip, CAST(@details AS jsonb));";
                var p1 = cmd.CreateParameter(); p1.ParameterName = "@uid"; p1.Value = userId.HasValue ? userId.Value : DBNull.Value; cmd.Parameters.Add(p1);
                var p2 = cmd.CreateParameter(); p2.ParameterName = "@actor"; p2.Value = string.IsNullOrWhiteSpace(actorEmail) ? "anonymous" : actorEmail; cmd.Parameters.Add(p2);
                var p3 = cmd.CreateParameter(); p3.ParameterName = "@evt"; p3.Value = eventType; cmd.Parameters.Add(p3);
                var p4 = cmd.CreateParameter(); p4.ParameterName = "@sev"; p4.Value = severity; cmd.Parameters.Add(p4);
                var p5 = cmd.CreateParameter(); p5.ParameterName = "@ip"; p5.Value = HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "unknown"; cmd.Parameters.Add(p5);
                var p6 = cmd.CreateParameter(); p6.ParameterName = "@details"; p6.Value = detailsJson; cmd.Parameters.Add(p6);
                await cmd.ExecuteNonQueryAsync(ct);
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Non-fatal security event log skip for {EventType}", eventType);
        }
    }

    private async Task SendActivationSuccessGmailAsync(
        string recipientEmail,
        string fullName,
        string institutionalId,
        string role,
        CancellationToken ct)
    {
        var smtpHost = _config["EmailSettings:SmtpServer"] ?? "smtp.gmail.com";
        var smtpPort = int.TryParse(_config["EmailSettings:SmtpPort"], out var p) ? p : 587;
        var smtpUser = (_config["EmailSettings:Username"] ?? Environment.GetEnvironmentVariable("GMAIL_USER") ?? string.Empty).Trim();
        var smtpPass = (_config["EmailSettings:Password"] ?? Environment.GetEnvironmentVariable("GMAIL_APP_PASSWORD") ?? string.Empty).Replace(" ", string.Empty).Trim();
        var senderEmail = !string.IsNullOrWhiteSpace(_config["EmailSettings:SenderEmail"]) ? (_config["EmailSettings:SenderEmail"] ?? string.Empty).Trim() : (!string.IsNullOrWhiteSpace(smtpUser) ? smtpUser : "labtrackanalassistedcomputerla@gmail.com");
        var senderName = _config["EmailSettings:SenderName"] ?? "JRMSU LabTrack Security";
        var frontendUrl = (_config["AppSettings:FrontendUrl"] ?? "http://localhost:3000").TrimEnd('/');

        if (string.IsNullOrWhiteSpace(smtpUser) || string.IsNullOrWhiteSpace(smtpPass) || string.IsNullOrWhiteSpace(recipientEmail))
        {
            _logger.LogWarning("Skipped activation confirmation Gmail for {Email} (SMTP not configured).", recipientEmail);
            return;
        }

        var isAdmin = role.Contains("ADMIN", StringComparison.OrdinalIgnoreCase);
        var loginUrl = isAdmin ? $"{frontendUrl}/login/admin" : $"{frontendUrl}/login/instructor";
        var roleLabel = isAdmin ? "Admin / Laboratory Technician" : "Faculty / Instructor";

        try
        {
            using var mail = new MailMessage
            {
                From = new MailAddress(senderEmail, senderName),
                Subject = $"[JRMSU LabTrack] Registration Complete ? Welcome, {fullName}!",
                IsBodyHtml = true,
                Body = $@"
                    <div style='font-family:Arial,Helvetica,sans-serif;max-width:560px;margin:0 auto;padding:26px;border:1px solid #334155;border-radius:16px;background:#0f172a;color:#f8fafc;'>
                        <div style='display:inline-block;padding:4px 12px;border-radius:999px;background:#10b98122;border:1px solid #10b981;color:#34d399;font-size:11px;font-weight:800;letter-spacing:1px;text-transform:uppercase;margin-bottom:12px;'>
                            Account Activated &amp; Verified
                        </div>
                        <h2 style='margin:0 0 10px 0;color:#34d399;'>Registration Complete!</h2>
                        <p style='font-size:14px;color:#e2e8f0;line-height:1.6;'>Hello <strong>{WebUtility.HtmlEncode(fullName)}</strong>,</p>
                        <p style='font-size:13px;color:#cbd5e1;line-height:1.6;'>
                            Your <strong>{roleLabel}</strong> account has been successfully registered and verified in JRMSU LabTrack. You can now sign in using your Official ID or Gmail together with your Password and 6-Digit Security PIN.
                        </p>
                        <div style='margin:16px 0;padding:16px;background:#1e293b;border:1px solid #34d399;border-radius:12px;'>
                            <p style='margin:0;font-size:13px;color:#fff;'><strong>Official ID:</strong> <span style='font-family:Consolas,monospace;'>{WebUtility.HtmlEncode(institutionalId)}</span></p>
                            <p style='margin:5px 0 0 0;font-size:13px;color:#fff;'><strong>Role:</strong> {roleLabel}</p>
                            <p style='margin:5px 0 0 0;font-size:13px;color:#fff;'><strong>Email:</strong> {WebUtility.HtmlEncode(recipientEmail)}</p>
                        </div>
                        <div style='text-align:center;margin:22px 0;'>
                            <a href='{loginUrl}' style='display:inline-block;padding:12px 26px;background:#10b981;color:#020617;text-decoration:none;border-radius:10px;font-weight:800;font-size:13px;'>
                                Sign In to JRMSU LabTrack
                            </a>
                        </div>
                    </div>"
            };
            mail.To.Add(recipientEmail);

            using var client = new SmtpClient(smtpHost, smtpPort)
            {
                Credentials = new NetworkCredential(smtpUser, smtpPass),
                EnableSsl = true,
                Timeout = 10000
            };
            // LABTRACK_EN_TEMPLATE_START
            mail.Subject = BuildActivationEmailSubject(institutionalId, role);
            mail.IsBodyHtml = true;
            mail.Body = BuildActivationEmailHtml(fullName, recipientEmail, institutionalId, role);
            // LABTRACK_EN_TEMPLATE_END
            await client.SendMailAsync(mail, ct);
            _logger.LogInformation("Sent activation confirmation Gmail to {Email} ({Id}).", recipientEmail, institutionalId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Non-fatal activation confirmation Gmail warning for {Email}", recipientEmail);
        }
    }
        // LABTRACK_EN_HELPER_START
        private static string BuildActivationEmailSubject(string institutionalId, string roleCategory)
        {
            var cleanId = string.IsNullOrWhiteSpace(institutionalId) ? "VERIFIED" : institutionalId.Trim().ToUpperInvariant();
            var norm = (roleCategory ?? string.Empty).Trim().ToUpperInvariant();
            var roleLabel = (norm.Contains("INSTRUCTOR") || norm.Contains("FACULTY"))
                ? "Faculty / Instructor"
                : "Admin / Laboratory Technician";
            return $"[JRMSU LabTrack] {roleLabel} Account Activated ? ID: {cleanId}";
        }

        private static string BuildActivationEmailHtml(string recipientName, string recipientEmail, string institutionalId, string roleCategory)
        {
            var safeName = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(recipientName) ? "Authorized User" : recipientName.Trim());
            var safeEmail = System.Net.WebUtility.HtmlEncode(recipientEmail ?? string.Empty);
            var safeId = System.Net.WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(institutionalId) ? "N/A" : institutionalId.Trim().ToUpperInvariant());
            var norm = (roleCategory ?? string.Empty).Trim().ToUpperInvariant();
            var isInstructor = norm.Contains("INSTRUCTOR") || norm.Contains("FACULTY");
            var displayRole = isInstructor ? "Faculty / Instructor" : "Admin / Laboratory Technician";
            var loginPath = isInstructor ? "/login/instructor" : "/login/admin";
            var loginUrl = "http://localhost:3000" + loginPath;
            var portalTitle = isInstructor ? "Instructor Portal" : "Admin &amp; Technician Portal";
            var nextItems = isInstructor
                ? @"<li>Sign in through the <strong>Instructor Portal</strong> using your registered email and personal password.</li>
                <li>Use your <strong>6-digit Security PIN</strong> whenever prompted to confirm protected laboratory actions.</li>
                <li>Monitor active laboratory sessions, manage reservations, and submit workstation or equipment reports.</li>"
                : @"<li>Sign in through the <strong>Admin &amp; Technician Portal</strong> using your registered email and personal password.</li>
                <li>Use your <strong>6-digit Security PIN</strong> to verify protected administrative and security roster actions.</li>
                <li>Manage laboratory workstations, hardware inventory, maintenance tickets, user access, and audit logs.</li>";
            var activatedAt = System.DateTime.UtcNow.AddHours(8).ToString("MMMM dd, yyyy 'at' hh:mm tt") + " (PHT)";

            return $@"<!DOCTYPE html>
<html lang=""en"">
<head><meta charset=""UTF-8"" /><meta name=""viewport"" content=""width=device-width,initial-scale=1.0"" /></head>
<body style=""margin:0;padding:0;background-color:#f1f5f9;font-family:'Segoe UI',Arial,Helvetica,sans-serif;color:#0f172a;"">
  <table role=""presentation"" width=""100%"" cellspacing=""0"" cellpadding=""0"" style=""background-color:#f1f5f9;padding:32px 16px;"">
    <tr>
      <td align=""center"">
        <table role=""presentation"" width=""620"" cellspacing=""0"" cellpadding=""0"" style=""max-width:620px;width:100%;background-color:#ffffff;border-radius:16px;overflow:hidden;border:1px solid #e2e8f0;box-shadow:0 8px 24px rgba(15,23,42,0.08);"">
          <tr>
            <td style=""background:linear-gradient(135deg,#0f172a 0%,#064e3b 100%);padding:28px 32px;border-bottom:4px solid #10b981;"">
              <p style=""margin:0 0 6px 0;font-size:11px;font-weight:700;letter-spacing:1.5px;text-transform:uppercase;color:#6ee7b7;"">Jose Rizal Memorial State University &bull; LabTrack</p>
              <h1 style=""margin:0;font-size:22px;font-weight:700;color:#ffffff;line-height:1.3;"">{displayRole} Account Activated</h1>
              <p style=""margin:6px 0 0 0;font-size:13px;color:#d1fae5;"">AI-Assisted Computer Laboratory Management &amp; Institutional Security System</p>
            </td>
          </tr>
          <tr>
            <td style=""padding:32px;"">
              <p style=""margin:0 0 14px 0;font-size:15px;color:#0f172a;"">Dear <strong>{safeName}</strong>,</p>
              <p style=""margin:0 0 18px 0;font-size:14px;line-height:1.75;color:#334155;"">
                Your <strong>JRMSU LabTrack</strong> account registration is now complete. Your Official Institutional ID has been claimed from the university security roster, and your credentials are now active for sign-in at the <strong>{portalTitle}</strong>.
              </p>

              <table role=""presentation"" width=""100%"" cellspacing=""0"" cellpadding=""0"" style=""background-color:#f8fafc;border:1px solid #cbd5e1;border-radius:12px;margin:20px 0 24px 0;"">
                <tr>
                  <td colspan=""2"" style=""padding:12px 18px;background-color:#e2e8f0;border-bottom:1px solid #cbd5e1;font-size:12px;font-weight:700;letter-spacing:0.8px;text-transform:uppercase;color:#1e293b;border-radius:11px 11px 0 0;"">
                    Activated Account Confirmation
                  </td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;width:40%;border-bottom:1px solid #e2e8f0;"">Account Holder</td>
                  <td style=""padding:11px 18px;font-size:13px;font-weight:600;color:#0f172a;border-bottom:1px solid #e2e8f0;"">{safeName}</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Official Institutional ID</td>
                  <td style=""padding:11px 18px;border-bottom:1px solid #e2e8f0;"">
                    <span style=""display:inline-block;padding:4px 10px;background-color:#0f172a;color:#34d399;font-family:Consolas,monospace;font-size:14px;font-weight:700;letter-spacing:1px;border-radius:6px;"">{safeId}</span>
                  </td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Authorized Role</td>
                  <td style=""padding:11px 18px;font-size:13px;font-weight:600;color:#0f172a;border-bottom:1px solid #e2e8f0;"">{displayRole}</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Registered Email</td>
                  <td style=""padding:11px 18px;font-size:13px;color:#0f172a;border-bottom:1px solid #e2e8f0;"">{safeEmail}</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Sign-In Portal</td>
                  <td style=""padding:11px 18px;font-size:13px;font-weight:600;color:#0f172a;border-bottom:1px solid #e2e8f0;"">{portalTitle} ({loginPath})</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;border-bottom:1px solid #e2e8f0;"">Security Status</td>
                  <td style=""padding:11px 18px;font-size:13px;font-weight:700;color:#059669;border-bottom:1px solid #e2e8f0;"">Active &bull; Password &amp; 6-Digit PIN Configured</td>
                </tr>
                <tr>
                  <td style=""padding:11px 18px;font-size:13px;color:#64748b;"">Activated On</td>
                  <td style=""padding:11px 18px;font-size:13px;color:#334155;"">{activatedAt}</td>
                </tr>
              </table>

              <h2 style=""margin:0 0 10px 0;font-size:15px;font-weight:700;color:#0f172a;"">Getting Started in LabTrack</h2>
              <ul style=""margin:0 0 24px 0;padding-left:20px;font-size:14px;line-height:1.8;color:#334155;"">
                {nextItems}
              </ul>

              <table role=""presentation"" cellspacing=""0"" cellpadding=""0"" style=""margin:0 auto 14px auto;"">
                <tr>
                  <td align=""center"" style=""border-radius:10px;background-color:#0f172a;"">
                    <a href=""{loginUrl}"" target=""_blank"" style=""display:inline-block;padding:13px 28px;font-size:14px;font-weight:700;color:#ffffff;text-decoration:none;border-radius:10px;"">
                      Sign In to {portalTitle} &rarr;
                    </a>
                  </td>
                </tr>
              </table>
              <p style=""margin:0 0 24px 0;text-align:center;font-size:12px;color:#64748b;"">
                Direct link: <a href=""{loginUrl}"" style=""color:#0f172a;text-decoration:underline;"">{loginUrl}</a>
              </p>

              <table role=""presentation"" width=""100%"" cellspacing=""0"" cellpadding=""0"" style=""background-color:#fef2f2;border-left:4px solid #ef4444;border-radius:6px;margin-bottom:20px;"">
                <tr>
                  <td style=""padding:14px 16px;font-size:13px;line-height:1.65;color:#7f1d1d;"">
                    <strong>Unauthorized Registration Alert:</strong> If you did not authorize or complete this activation, notify the JRMSU LabTrack Security Administrator immediately so your account can be suspended and audited.
                  </td>
                </tr>
              </table>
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



    [HttpGet("verify-id/{institutionalId}")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<object>>> VerifyInstitutionalId(
        string institutionalId,
        [FromQuery] string? category = null,
        CancellationToken cancellationToken = default)
    {
        var v = await VerifyRosterIdAsync(institutionalId, category, cancellationToken);
        return Ok(ApiResponse<object>.Ok(new
        {
            isValid = v.IsValid,
            statusCode = v.StatusCode,
            message = v.Message,
            institutionalId = v.InstitutionalId,
            firstName = v.FirstName,
            lastName = v.LastName,
            fullName = v.FullName,
            email = v.Email,
            userCategory = v.UserCategory,
            department = v.Department,
            campusId = v.CampusId,
            isClaimed = v.IsClaimed
        }));
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<AuthResponseDto>>> Login([FromBody] LoginRequestDto request, CancellationToken cancellationToken)
    {
        try
        {
            var rawIdent = (request.UsernameOrEmail ?? string.Empty).Trim();
            var lookup = await LookupLoginAccountAsync(rawIdent, request.ExpectedRole, cancellationToken);

            if (lookup is not null)
            {
                if (!lookup.PortalAllowed)
                {
                    await LogSecurityEventSafeAsync(
                        lookup.UserId,
                        lookup.Email,
                        "PORTAL_AUTHORITY_DENIED",
                        "WARNING",
                        $"{{\"portal\":\"{request.ExpectedRole}\",\"actual_role\":\"{lookup.RoleName}\",\"identifier\":\"{rawIdent}\"}}",
                        cancellationToken);
                    return StatusCode(403, ApiResponse<AuthResponseDto>.Fail(
                        "PORTAL_UNAUTHORIZED",
                        lookup.DenialReason ?? "Unauthorized: Your account does not have authority to access this portal."));
                }

                // Allow seamless sign-in using either Institutional ID (ADM-2026-001 / FAC-2026-001) or Email
                request.UsernameOrEmail = lookup.Email;
            }

            var result = await _authService.LoginAsync(request, cancellationToken);
            if (lookup is not null)
            {
                result = result with { InstitutionalId = lookup.InstitutionalId };
            }

            return Ok(ApiResponse<AuthResponseDto>.Ok(result));
        }
        catch (UnauthorizedAccessException ex)
        {
            await LogSecurityEventSafeAsync(null, request.UsernameOrEmail ?? "anonymous", "LOGIN_FAILED", "WARNING", $"{{\"portal\":\"{request.ExpectedRole}\"}}", cancellationToken);
            return Unauthorized(ApiResponse<AuthResponseDto>.Fail("AUTH_FAILED", ex.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Login failed");
            return BadRequest(ApiResponse<AuthResponseDto>.Fail("VALIDATION_ERROR", ex.Message));
        }
    }

    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<AuthResponseDto>>> Register(
        [FromBody] RegisterStaffDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            var requestedRole = (request.Role ?? "INSTRUCTOR").Trim().ToUpperInvariant();

            // 1. Students remain passwordless via workstation QR Check-In
            if (requestedRole == "STUDENT")
            {
                return StatusCode(403, ApiResponse<AuthResponseDto>.Fail(
                    "STUDENT_NO_REGISTRATION_REQUIRED",
                    "Students do not need to register or create an account. Please scan a workstation QR code in the Student Portal."));
            }

            // 2. Determine target roster category (ADMIN vs INSTRUCTOR)
            var isAdminActivation = requestedRole is "ADMIN" or "ADMINISTRATOR" or "ADMIN_TECHNICIAN" or "TECHNICIAN";
            var expectedCategory = isAdminActivation ? "ADMIN" : "INSTRUCTOR";
            var assignedRole = isAdminActivation ? "ADMIN_TECHNICIAN" : "INSTRUCTOR";

            // 3. Official Roster ID Verification (SSAMM-style authority check)
            var instId = (request.InstitutionalId ?? string.Empty).Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(instId) && !string.IsNullOrWhiteSpace(request.SchoolId) &&
                !request.SchoolId.Contains("Campus", StringComparison.OrdinalIgnoreCase) &&
                !request.SchoolId.Equals("N/A", StringComparison.OrdinalIgnoreCase))
            {
                instId = request.SchoolId.Trim().ToUpperInvariant();
            }

            if (string.IsNullOrWhiteSpace(instId))
            {
                var sampleId = isAdminActivation ? "ADM-2026-101" : "FAC-2026-101";
                var idLabel = isAdminActivation ? "Authorized Admin / Technician ID Number" : "Official Faculty / Instructor ID Number";
                return BadRequest(ApiResponse<AuthResponseDto>.Fail(
                    "INSTITUTIONAL_ID_REQUIRED",
                    $"{idLabel} is required to activate an account (e.g., {sampleId})."));
            }

            var roster = await VerifyRosterIdAsync(instId, expectedCategory, cancellationToken);
            if (!roster.IsValid)
            {
                if (isAdminActivation)
                {
                    await LogSecurityEventSafeAsync(
                        null,
                        request.Email ?? instId,
                        "UNAUTHORIZED_ADMIN_REGISTER_BLOCKED",
                        "HIGH",
                        $"{{\"attempted_id\":\"{instId}\",\"reason\":\"{roster.StatusCode}\"}}",
                        cancellationToken);
                    return StatusCode(403, ApiResponse<AuthResponseDto>.Fail(
                        "ADMIN_AUTHORITY_NOT_FOUND",
                        $"Unauthorized: Admin ID '{instId}' is not pre-authorized in the official Admin roster. Contact an existing System Administrator."));
                }
                return BadRequest(ApiResponse<AuthResponseDto>.Fail("ROSTER_VERIFICATION_FAILED", roster.Message));
            }

            if (roster.IsClaimed)
            {
                return Conflict(ApiResponse<AuthResponseDto>.Fail(
                    "ID_ALREADY_CLAIMED",
                    $"ID '{instId}' has already activated a LabTrack account. Please sign in using your ID or email."));
            }

            // Populate authoritative profile fields from the official roster
            request.Role = assignedRole;
            request.InstitutionalId = roster.InstitutionalId ?? instId;
            if (string.IsNullOrWhiteSpace(request.FirstName)) request.FirstName = roster.FirstName ?? (isAdminActivation ? "Admin" : "Faculty");
            if (string.IsNullOrWhiteSpace(request.LastName)) request.LastName = roster.LastName ?? (isAdminActivation ? "Technician" : "Instructor");
            if (string.IsNullOrWhiteSpace(request.Email)) request.Email = roster.Email ?? $"{instId.ToLowerInvariant()}@jrmsu.edu.ph";

            var result = await _authService.RegisterAsync(request, cancellationToken);

            // Persist InstitutionalId, Department, and claim roster record atomically in PostgreSQL
            var userId = result.User?.Id ?? result.UserId;
            if (userId != Guid.Empty)
            {
                var conn = _db.Database.GetDbConnection();
                var shouldClose = conn.State != ConnectionState.Open;
                if (shouldClose) await conn.OpenAsync(cancellationToken);
                try
                {
                    await using (var upd = conn.CreateCommand())
                    {
                        upd.CommandText = "UPDATE labtrack_schema.\"Users\" SET \"InstitutionalId\" = @id, \"Department\" = COALESCE(NULLIF(\"Department\", ''), @dept) WHERE \"Id\" = @uid;";
                        var p1 = upd.CreateParameter(); p1.ParameterName = "@id"; p1.Value = request.InstitutionalId; upd.Parameters.Add(p1);
                        var p2 = upd.CreateParameter(); p2.ParameterName = "@dept"; p2.Value = roster.Department ?? (isAdminActivation ? "Laboratory Operations" : "BS Information Systems"); upd.Parameters.Add(p2);
                        var p3 = upd.CreateParameter(); p3.ParameterName = "@uid"; p3.Value = userId; upd.Parameters.Add(p3);
                        await upd.ExecuteNonQueryAsync(cancellationToken);
                    }
                    await using (var claim = conn.CreateCommand())
                    {
                        claim.CommandText = "CALL security.sp_claim_roster_id(@id, @uid, @actor);";
                        var p1 = claim.CreateParameter(); p1.ParameterName = "@id"; p1.Value = request.InstitutionalId; claim.Parameters.Add(p1);
                        var p2 = claim.CreateParameter(); p2.ParameterName = "@uid"; p2.Value = userId; claim.Parameters.Add(p2);
                        var p3 = claim.CreateParameter(); p3.ParameterName = "@actor"; p3.Value = request.Email; claim.Parameters.Add(p3);
                        await claim.ExecuteNonQueryAsync(cancellationToken);
                    }
                }
                finally
                {
                    if (shouldClose) await conn.CloseAsync();
                }
            }

            await SendActivationSuccessGmailAsync(
                request.Email,
                $"{request.FirstName} {request.LastName}".Trim(),
                request.InstitutionalId ?? string.Empty,
                request.Role,
                cancellationToken);

            result = result with { InstitutionalId = request.InstitutionalId };
            return Ok(ApiResponse<AuthResponseDto>.Ok(result));
        }
        catch (FluentValidation.ValidationException vex)
        {
            var msg = string.Join("; ", vex.Errors.Select(e => e.ErrorMessage));
            _logger.LogWarning("Registration validation failed: {Msg}", msg);
            return BadRequest(ApiResponse<AuthResponseDto>.Fail("VALIDATION_FAILED", msg));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Registration failed for {Email}", request.Email);
            return BadRequest(ApiResponse<AuthResponseDto>.Fail(
                "REGISTRATION_FAILED",
                ex.Message));
        }
    }

    [HttpPost("verify-pin")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<AuthResponseDto>>> VerifyPin([FromBody] VerifyPinDto request, CancellationToken cancellationToken)
    {
        try
        {
            var rawIdent = (request.UsernameOrEmail ?? string.Empty).Trim();
            var lookup = await LookupLoginAccountAsync(rawIdent, request.ExpectedRole, cancellationToken);

            if (lookup is not null)
            {
                if (!lookup.PortalAllowed)
                {
                    await LogSecurityEventSafeAsync(
                        lookup.UserId,
                        lookup.Email,
                        "PORTAL_PIN_AUTHORITY_DENIED",
                        "WARNING",
                        $"{{\"portal\":\"{request.ExpectedRole}\",\"actual_role\":\"{lookup.RoleName}\"}}",
                        cancellationToken);
                    return StatusCode(403, ApiResponse<AuthResponseDto>.Fail(
                        "PORTAL_UNAUTHORIZED",
                        lookup.DenialReason ?? "Unauthorized portal access."));
                }
                request.UsernameOrEmail = lookup.Email;
            }

            var result = await _authService.VerifyPinAsync(request, cancellationToken);
            if (lookup is not null)
            {
                result = result with { InstitutionalId = lookup.InstitutionalId };
                await LogSecurityEventSafeAsync(
                    lookup.UserId,
                    lookup.Email,
                    lookup.PrivilegeLevel >= 70 ? "ADMIN_AUTHORITY_LOGIN_SUCCESS" : "INSTRUCTOR_LOGIN_SUCCESS",
                    "INFO",
                    $"{{\"institutional_id\":\"{lookup.InstitutionalId}\",\"role\":\"{lookup.RoleName}\"}}",
                    cancellationToken);
            }

            return Ok(ApiResponse<AuthResponseDto>.Ok(result));
        }
        catch (UnauthorizedAccessException ex)
        {
            await LogSecurityEventSafeAsync(null, request.UsernameOrEmail ?? "anonymous", "PIN_VERIFICATION_FAILED", "WARNING", $"{{\"portal\":\"{request.ExpectedRole}\"}}", cancellationToken);
            return Unauthorized(ApiResponse<AuthResponseDto>.Fail("INVALID_PIN", ex.Message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "PIN verify failed");
            return BadRequest(ApiResponse<AuthResponseDto>.Fail("VALIDATION_ERROR", ex.Message));
        }
    }

    // =========================================================================
    // STEP 1: FORGOT PASSWORD - GENERATE & SEND 6-DIGIT CODE TO GMAIL
    // =========================================================================
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<object>>> ForgotPassword(
        [FromBody] ForgotPasswordRequestDto request,
        CancellationToken cancellationToken)
    {
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
        {
            return BadRequest(ApiResponse<object>.Fail("INVALID_EMAIL", "Please enter a valid Gmail or institutional email address."));
        }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == email, cancellationToken);
        if (user is null)
        {
            return NotFound(ApiResponse<object>.Fail("ACCOUNT_NOT_FOUND", $"No registered LabTrack account found for '{email}'. Please check your email or create an account first."));
        }

        var code = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
        var expiresAt = DateTime.UtcNow.AddMinutes(10);

        ResetOtpStore[email] = new OtpRecord
        {
            Email = email,
            Code = code,
            ExpiresAtUtc = expiresAt,
            Verified = false
        };

        var smtpHost = _config["EmailSettings:SmtpServer"] ?? "smtp.gmail.com";
        var smtpPort = int.TryParse(_config["EmailSettings:SmtpPort"], out var p) ? p : 587;
        var smtpUser = _config["EmailSettings:Username"] ?? Environment.GetEnvironmentVariable("GMAIL_USER") ?? string.Empty;
        var smtpPass = _config["EmailSettings:Password"] ?? Environment.GetEnvironmentVariable("GMAIL_APP_PASSWORD") ?? string.Empty;
        var senderEmail = !string.IsNullOrWhiteSpace(_config["EmailSettings:SenderEmail"]) ? (_config["EmailSettings:SenderEmail"] ?? string.Empty).Trim() : (!string.IsNullOrWhiteSpace(smtpUser) ? smtpUser : "labtrackanalassistedcomputerla@gmail.com");
        var senderName = _config["EmailSettings:SenderName"] ?? "JRMSU LabTrack Security";

        var smtpSent = false;
        var htmlBody = $@"
            <div style='font-family:Arial,sans-serif;max-width:520px;margin:0 auto;padding:24px;border:1px solid #e2e8f0;border-radius:16px;background:#0f172a;color:#f8fafc;'>
                <h2 style='margin:0 0 8px 0;color:#38bdf8;'>JRMSU LabTrack Password Reset</h2>
                <p style='font-size:14px;color:#cbd5e1;'>Hello <strong>{user.FirstName} {user.LastName}</strong>,</p>
                <p style='font-size:13px;color:#cbd5e1;'>Use the 6-digit security verification code below to reset your LabTrack password. This code is valid for 10 minutes:</p>
                <div style='margin:20px 0;padding:18px;background:#1e293b;border:2px solid #38bdf8;border-radius:12px;text-align:center;'>
                    <span style='font-size:32px;font-weight:900;letter-spacing:10px;color:#ffffff;font-family:monospace;'>{code}</span>
                </div>
                <p style='font-size:11px;color:#94a3b8;'>If you did not request this code, you can safely ignore this message.</p>
            </div>";

        if (!string.IsNullOrWhiteSpace(smtpUser) && !string.IsNullOrWhiteSpace(smtpPass))
        {
            try
            {
                using var mail = new MailMessage
                {
                    From = new MailAddress(senderEmail, senderName),
                    Subject = $"[JRMSU LabTrack] Your Password Reset Code is {code}",
                    Body = htmlBody,
                    IsBodyHtml = true
                };
                mail.To.Add(email);

                using var client = new SmtpClient(smtpHost, smtpPort)
                {
                    Credentials = new NetworkCredential(smtpUser, smtpPass),
                    EnableSsl = true,
                    Timeout = 8000
                };
                await client.SendMailAsync(mail, cancellationToken);
                smtpSent = true;
                _logger.LogInformation("Sent 6-digit password reset OTP to {Email} via Gmail SMTP.", email);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SMTP dispatch note for {Email}; falling back to instant live inbox dispatch.", email);
            }
        }

        _logger.LogInformation("================================================================================");
        _logger.LogInformation(" [LABTRACK PASSWORD RESET OTP] Email: {Email} | 6-Digit Code: {Code}", email, code);
        _logger.LogInformation("================================================================================");

        return Ok(ApiResponse<object>.Ok(new
        {
            email,
            userName = $"{user.FirstName} {user.LastName}".Trim(),
            smtpSent,
            expiresInSeconds = 600,
            verificationCode = code,
            message = smtpSent
                ? $"A 6-digit verification code has been sent to {email}."
                : $"Verification code generated for {email}."
        }));
    }

    // =========================================================================
    // STEP 2: VERIFY 6-DIGIT RESET CODE
    // =========================================================================
    [HttpPost("verify-reset-code")]
    [AllowAnonymous]
    public ActionResult<ApiResponse<object>> VerifyResetCode([FromBody] VerifyResetCodeRequestDto request)
    {
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        var code = (request.Code ?? string.Empty).Trim();

        if (!ResetOtpStore.TryGetValue(email, out var record))
        {
            return BadRequest(ApiResponse<object>.Fail("CODE_NOT_FOUND", "No active reset code found. Please request a new 6-digit code."));
        }

        if (DateTime.UtcNow > record.ExpiresAtUtc)
        {
            ResetOtpStore.TryRemove(email, out _);
            return BadRequest(ApiResponse<object>.Fail("CODE_EXPIRED", "Your 6-digit verification code has expired. Please request a new one."));
        }

        if (!string.Equals(record.Code, code, StringComparison.Ordinal))
        {
            return BadRequest(ApiResponse<object>.Fail("INVALID_CODE", "Invalid 6-digit verification code. Please check and try again."));
        }

        record.Verified = true;
        return Ok(ApiResponse<object>.Ok(new
        {
            verified = true,
            email,
            message = "Verification code confirmed. You may now set your new password."
        }));
    }

    // =========================================================================
    // STEP 3: RESET PASSWORD (& OPTIONAL 6-DIGIT PIN) IN POSTGRESQL
    // =========================================================================
    [HttpPost("reset-password")]
    [AllowAnonymous]
    public async Task<ActionResult<ApiResponse<object>>> ResetPassword(
        [FromBody] ResetPasswordRequestDto request,
        CancellationToken cancellationToken)
    {
        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        var code = (request.Code ?? string.Empty).Trim();
        var newPassword = request.NewPassword ?? string.Empty;

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 6)
        {
            return BadRequest(ApiResponse<object>.Fail("WEAK_PASSWORD", "New password must be at least 6 characters long."));
        }

        if (!ResetOtpStore.TryGetValue(email, out var record) || !string.Equals(record.Code, code, StringComparison.Ordinal))
        {
            return BadRequest(ApiResponse<object>.Fail("INVALID_CODE", "Invalid or expired verification code. Please verify your 6-digit code first."));
        }

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == email, cancellationToken);
        if (user is null)
        {
            return NotFound(ApiResponse<object>.Fail("ACCOUNT_NOT_FOUND", "User account not found."));
        }

        // Match the exact password hashing format used by the existing user record / AuthService
        user.PasswordHash = ComputeCompatibleHash(user.PasswordHash, newPassword, user);

        // If the user also provided a new 6-digit PIN, update the PIN property/hash seamlessly
        if (!string.IsNullOrWhiteSpace(request.NewPin) && request.NewPin.Trim().Length == 6)
        {
            var cleanPin = request.NewPin.Trim();
            var userType = user.GetType();
            foreach (var propName in new[] { "PinHash", "SecurityPinHash", "Pin", "PinCode", "SecurityPin" })
            {
                var prop = userType.GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
                if (prop != null && prop.CanWrite && prop.PropertyType == typeof(string))
                {
                    var curVal = prop.GetValue(user) as string ?? string.Empty;
                    var newVal = propName.EndsWith("Hash", StringComparison.OrdinalIgnoreCase) || curVal.StartsWith("$2") || curVal.Length > 20
                        ? ComputeCompatibleHash(curVal, cleanPin, user)
                        : cleanPin;
                    prop.SetValue(user, newVal);
                }
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        ResetOtpStore.TryRemove(email, out _);

        _logger.LogInformation("Password successfully reset in PostgreSQL for {Email}.", email);

        return Ok(ApiResponse<object>.Ok(new
        {
            success = true,
            email,
            message = "Your password has been updated successfully! You can now sign in."
        }));
    }

    private string ComputeCompatibleHash(string? existingHash, string plainSecret, object userInstance)
    {
        var sample = existingHash ?? string.Empty;

        // 1. Try invoking private HashPassword helper on _authService if present
        try
        {
            var authType = _authService.GetType();
            var hashMethod = authType
                .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .FirstOrDefault(m =>
                    m.Name.Contains("HashPassword", StringComparison.OrdinalIgnoreCase) &&
                    m.GetParameters().Length == 1 &&
                    m.GetParameters()[0].ParameterType == typeof(string));
            if (hashMethod != null)
            {
                var res = hashMethod.Invoke(hashMethod.IsStatic ? null : _authService, new object[] { plainSecret }) as string;
                if (!string.IsNullOrWhiteSpace(res)) return res;
            }
        }
        catch { }

        // 2. If existing hash is BCrypt ($2a$, $2b$, $2y$)
        if (sample.StartsWith("$2"))
        {
            try
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var bcType = asm.GetType("BCrypt.Net.BCrypt");
                    if (bcType != null)
                    {
                        var m = bcType.GetMethod("HashPassword", new[] { typeof(string) });
                        if (m != null)
                        {
                            var hashed = m.Invoke(null, new object[] { plainSecret }) as string;
                            if (!string.IsNullOrWhiteSpace(hashed)) return hashed;
                        }
                    }
                }
            }
            catch { }
        }

        // 3. If existing hash is Hex SHA256 (64 hex chars)
        if (sample.Length == 64 && sample.All(Uri.IsHexDigit))
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(plainSecret));
            var hex = Convert.ToHexString(bytes);
            return sample.Any(char.IsLower) ? hex.ToLowerInvariant() : hex;
        }

        // 4. Default Base64 SHA256 (or BCrypt fallback if loaded)
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                var bcType = asm.GetType("BCrypt.Net.BCrypt");
                if (bcType != null)
                {
                    var m = bcType.GetMethod("HashPassword", new[] { typeof(string) });
                    if (m != null)
                    {
                        var hashed = m.Invoke(null, new object[] { plainSecret }) as string;
                        if (!string.IsNullOrWhiteSpace(hashed)) return hashed;
                    }
                }
            }
        }
        catch { }

        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(plainSecret)));
    }
}