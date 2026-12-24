using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Azure.Communication.Email;
using GoodSort.Api.Data;
using GoodSort.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

namespace GoodSort.Api.Services;

public class AuthService
{
    private static readonly SemaphoreSlim OtpFallbackGate = new(1, 1);

    private readonly GoodSortDbContext _db;
    private readonly IConfiguration _config;
    private readonly ILogger<AuthService> _logger;
    private readonly IHostEnvironment _env;

    public AuthService(GoodSortDbContext db, IConfiguration config, ILogger<AuthService> logger, IHostEnvironment env)
    {
        _db = db;
        _config = config;
        _logger = logger;
        _env = env;
    }

    /// <summary>
    /// How long a code stays valid. Deliberately generous: the sending domain
    /// is not yet fully warmed, so codes often land in spam and the member is
    /// hunting for them. The code is HMAC-stored, single-use, attempt-locked
    /// and rate-limited to 5/hour, so a longer window costs little.
    /// </summary>
    public const int OtpValidMinutes = 15;

    /// <summary>
    /// Normalises and validates an email address for OTP delivery and lookup.
    /// Rejects null/blank input, whitespace or CR/LF characters, display-name
    /// injection ("Bob &lt;bob@example.com&gt;"), addresses over 254 chars, and
    /// hostnames without a dot.
    /// </summary>
    public static string? NormalizeValidEmail(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        if (trimmed.Length > 254) return null;
        foreach (var ch in trimmed)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch)) return null;
        }
        if (!System.Net.Mail.MailAddress.TryCreate(trimmed, out var parsed)) return null;
        if (!string.Equals(parsed.Address, trimmed, StringComparison.OrdinalIgnoreCase)) return null;
        if (string.IsNullOrEmpty(parsed.User) || string.IsNullOrEmpty(parsed.Host)) return null;
        if (!parsed.Host.Contains('.') || parsed.Host.StartsWith('.') || parsed.Host.EndsWith('.')) return null;
        return trimmed.ToLowerInvariant();
    }

    public async Task<(bool Success, string? Error, string? DevCode)> SendOtp(string email)
    {
        // Rate limit: max 5 OTPs per email per hour
        var oneHourAgo = DateTime.UtcNow.AddHours(-1);
        var recentCount = await _db.OtpCodes.CountAsync(o => o.Email == email && o.CreatedAt > oneHourAgo);
        if (recentCount >= 5)
            return (false, "Too many requests. Try again in an hour.", null);

        // 6-digit code, cryptographically random — Random.Shared is not secure
        // enough for an auth credential. RandomNumberGenerator gives us a
        // uniform distribution over [100000, 1000000).
        var code = System.Security.Cryptography.RandomNumberGenerator
            .GetInt32(100000, 1000000).ToString();

        // Store only the HMAC of the code. JWT_SECRET keys the HMAC so a
        // DB-only leak can't be brute-forced against the 10^6 OTP space.
        var jwtSecret = _config["JWT_SECRET"]
            ?? throw new InvalidOperationException("JWT_SECRET must be configured");
        _db.OtpCodes.Add(new OtpCode
        {
            Email = email,
            CodeHash = OtpHash.Compute(code, jwtSecret),
            ExpiresAt = DateTime.UtcNow.AddMinutes(OtpValidMinutes),
        });
        await _db.SaveChangesAsync();

        // Send email
        var connectionString = _config["ACS_CONNECTION_STRING"];
        if (string.IsNullOrEmpty(connectionString))
        {
            if (!_env.IsDevelopment())
            {
                _logger.LogError("ACS_CONNECTION_STRING is not set — refusing OTP");
                return (false, "Email is not configured. Try again shortly.", null);
            }
            _logger.LogWarning("ACS_CONNECTION_STRING not set — OTP issued in Development only");
            return (true, null, code);
        }

        try
        {
            var client = new EmailClient(connectionString);
            var sender = _config["ACS_EMAIL_SENDER"] ?? "DoNotReply@thegoodsort.org";

            var content = new EmailContent($"{code} is your The Good Sort code")
            {
                // A plain-text alternative alongside the HTML part: HTML-only mail
                // is a well-known spam heuristic, and this sender is not warmed.
                PlainText =
                    $"Your The Good Sort code is {code}." + Environment.NewLine + Environment.NewLine
                    + $"Enter it to start scanning. The code expires in {OtpValidMinutes} minutes." + Environment.NewLine + Environment.NewLine
                    + "If you did not request this, you can ignore this email.",
                Html = $@"
                    <div style='font-family: Inter, system-ui, sans-serif; max-width: 400px; margin: 0 auto; padding: 40px 20px;'>
                        <div style='text-align: center; margin-bottom: 30px;'>
                            <div style='width: 48px; height: 48px; background: #16a34a; border-radius: 12px; display: inline-flex; align-items: center; justify-content: center;'>
                                <span style='color: white; font-size: 24px; font-weight: 800;'>G</span>
                            </div>
                        </div>
                        <h1 style='text-align: center; font-size: 20px; font-weight: 800; color: #0f172a; margin-bottom: 8px;'>Your code</h1>
                        <p style='text-align: center; color: #64748b; font-size: 14px; margin-bottom: 24px;'>Enter this to start scanning. We tell you when we collect.</p>
                        <div style='text-align: center; background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 12px; padding: 20px; margin-bottom: 24px;'>
                            <span style='font-size: 32px; font-weight: 800; letter-spacing: 8px; color: #0f172a;'>{code}</span>
                        </div>
                        <p style='text-align: center; color: #94a3b8; font-size: 12px;'>This code expires in {OtpValidMinutes} minutes</p>
                    </div>",
            };

            var message = new EmailMessage(sender, email, content);
            await client.SendAsync(Azure.WaitUntil.Started, message);
            _logger.LogInformation("OTP email sent to {Email}", email);
            return (true, null, null);
        }
        catch (Azure.RequestFailedException ex) when (IsSenderMisconfigured(ex))
        {
            // Configuration fault, not a blip: EVERY signup is failing right
            // now and retrying cannot help. Logged at Critical so the alert
            // rule fires and this is never again discovered by a user giving
            // up silently. See the 2026-08-30 outage: thegoodsort.org was
            // dropped from the ACS linkedDomains array by a tailor-app deploy.
            _logger.LogCritical(ex,
                "OTP EMAIL IS DOWN FOR EVERYONE — sender {Sender} rejected with {ErrorCode}. "
                + "No signup can complete until this is fixed.",
                _config["ACS_EMAIL_SENDER"] ?? "(default)", ex.ErrorCode);
            return (false, "We can't send codes right now — this is our fault, not yours. Please try again later.", null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send OTP email to {Email}", email);
            return (false, "Failed to send email. Try again.", null);
        }
    }

    /// <summary>
    /// True when ACS rejected the send for a configuration reason rather than a
    /// transient one — the sender domain is not linked to the Communication
    /// Service, or the sender address is not provisioned. These fail for every
    /// recipient until someone changes infrastructure, so they must not be
    /// reported to the user as "try again".
    /// </summary>
    private static bool IsSenderMisconfigured(Azure.RequestFailedException ex) =>
        ex.ErrorCode is "DomainNotLinked" or "SenderNotFound" or "SenderDomainNotVerified"
            or "InvalidSenderAddress" or "Unauthorized";

    public async Task<(string? Token, Profile? Profile, string? Error)> VerifyOtp(string email, string code, Guid? referrerId = null)
    {
        var now = DateTime.UtcNow;
        var otp = await _db.OtpCodes
            .AsNoTracking()
            .Where(o => o.Email == email && !o.Used && o.ExpiresAt > now)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync();

        if (otp == null)
        {
            var hadPriorCode = await _db.OtpCodes.AnyAsync(o => o.Email == email);
            return (
                null,
                null,
                hadPriorCode
                    ? "That code has expired or was already used — tap Resend code for a fresh one."
                    : "No active code found for that email — tap Resend code."
            );
        }

        var jwtSecret = _config["JWT_SECRET"]
            ?? throw new InvalidOperationException("JWT_SECRET must be configured");
        var codeValid = OtpHash.Verify(code, otp.CodeHash, jwtSecret);

        if (!codeValid)
        {
            var lockedOut = await RecordWrongOtpAttemptAsync(otp.Id, now);
            return (
                null,
                null,
                lockedOut
                    ? "Too many incorrect attempts — tap Resend code for a fresh 6-digit code."
                    : "Incorrect 6-digit code — check your latest email and try again."
            );
        }

        // Atomically verify Attempts < 5 and mark Used = true in a single
        // statement so concurrent valid verify requests redeem the OTP exactly
        // once and cannot bypass the 5-attempt ceiling.
        var (consumed, attemptLockedOut) = await TryConsumeValidOtpAsync(otp.Id, now);
        if (!consumed)
        {
            return (
                null,
                null,
                attemptLockedOut
                    ? "Too many incorrect attempts — tap Resend code for a fresh 6-digit code."
                    : "That code has expired or was already used — tap Resend code for a fresh one."
            );
        }

        // Reject Guid.Empty and mutual A<->B referral cycles so two accounts cannot refer each other.
        Guid? validReferrerId = referrerId is Guid candidateRid && candidateRid != Guid.Empty
            ? candidateRid
            : null;
        Profile? referrerProfile = validReferrerId is Guid checkRid
            ? await _db.Profiles.AsNoTracking().FirstOrDefaultAsync(p => p.Id == checkRid)
            : null;

        // Find or create profile (hello@thegoodsort.org and admin@thegoodsort.org share one mailbox)
        var alternateAlias = GetTgsAlternateAlias(email);
        var profile = await _db.Profiles.FirstOrDefaultAsync(p => p.Email == email || p.Phone == email);
        if (profile == null && alternateAlias != null)
        {
            profile = await _db.Profiles.FirstOrDefaultAsync(p => p.Email == alternateAlias || p.Phone == alternateAlias);
        }
        if (profile == null)
        {
            var prefix = email.Split('@')[0].Replace('.', ' ').Replace('_', ' ').Replace('-', ' ');
            var displayName = string.Equals(email, "hello@thegoodsort.org", StringComparison.OrdinalIgnoreCase)
                ? "The Good Sort"
                : System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(prefix);

            var newProfileId = Guid.NewGuid();
            profile = new Profile
            {
                Id = newProfileId,
                Name = displayName,
                Email = email,
                Phone = email, // Backward compat
                Role = "sorter",
                ReferrerId = validReferrerId != newProfileId ? validReferrerId : null,
            };
            _db.Profiles.Add(profile);
            await _db.SaveChangesAsync();
        }
        else if (validReferrerId is Guid rid
                 && rid != profile.Id
                 && referrerProfile?.ReferrerId != profile.Id
                 && profile.HouseholdId is null
                 && (profile.ReferrerId is null || profile.ReferrerId == Guid.Empty))
        {
            // Neighbour invite after a first OTP (no household yet) still counts,
            // provided the referrer was not already referred by this profile (no A<->B cycle).
            profile.ReferrerId = rid;
            await _db.SaveChangesAsync();
        }

        if (ShouldPromoteSeedAdmin(
                profile.IsAdmin,
                await _db.Profiles.AnyAsync(p => p.IsAdmin),
                profile.Email,
                _config["ADMIN_SEED_EMAIL"]))
        {
            profile.IsAdmin = true;
            await _db.SaveChangesAsync();
            _logger.LogWarning("Seed admin: promoted {Email} ({Id}) because no admin existed", profile.Email, profile.Id);
        }

        var token = GenerateJwt(profile);
        return (token, profile, null);
    }

    private async Task<bool> RecordWrongOtpAttemptAsync(Guid otpId, DateTime now)
    {
        try
        {
            // Single atomic UPDATE: pre-update Attempts >= 5 flips Used = true
            // on the 6th attempt (matching >5 lockout semantics) while serialising
            // concurrent guesses on the SQL row lock.
            await _db.OtpCodes
                .Where(o => o.Id == otpId && !o.Used && o.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.Attempts, o => o.Attempts + 1)
                    .SetProperty(o => o.Used, o => o.Attempts >= 5));

            var snapshot = await _db.OtpCodes.AsNoTracking()
                .Where(o => o.Id == otpId)
                .Select(o => new { o.Attempts, o.Used })
                .FirstOrDefaultAsync();
            return snapshot is not null && (snapshot.Attempts > 5 || (snapshot.Used && snapshot.Attempts >= 5));
        }
        catch (InvalidOperationException)
        {
            await OtpFallbackGate.WaitAsync();
            try
            {
                var row = await _db.OtpCodes.FirstOrDefaultAsync(o => o.Id == otpId);
                if (row is null || row.Used || row.ExpiresAt <= now)
                    return row is not null && row.Attempts >= 5;

                row.Attempts++;
                if (row.Attempts > 5)
                {
                    row.Used = true;
                    await _db.SaveChangesAsync();
                    return true;
                }

                await _db.SaveChangesAsync();
                return false;
            }
            finally
            {
                OtpFallbackGate.Release();
            }
        }
    }

    private async Task<(bool Consumed, bool LockedOut)> TryConsumeValidOtpAsync(Guid otpId, DateTime now)
    {
        try
        {
            var consumed = await _db.OtpCodes
                .Where(o => o.Id == otpId && !o.Used && o.ExpiresAt > now && o.Attempts < 5)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.Attempts, o => o.Attempts + 1)
                    .SetProperty(o => o.Used, true));
            if (consumed > 0) return (true, false);

            // If 5 prior attempts already failed, the 6th attempt locks the OTP
            // as Used = true and increments Attempts past 5.
            var locked = await _db.OtpCodes
                .Where(o => o.Id == otpId && !o.Used && o.Attempts >= 5)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(o => o.Attempts, o => o.Attempts + 1)
                    .SetProperty(o => o.Used, true));
            if (locked > 0) return (false, true);

            var snapshot = await _db.OtpCodes.AsNoTracking()
                .Where(o => o.Id == otpId)
                .Select(o => new { o.Attempts })
                .FirstOrDefaultAsync();
            return (false, snapshot is not null && snapshot.Attempts > 5);
        }
        catch (InvalidOperationException)
        {
            await OtpFallbackGate.WaitAsync();
            try
            {
                var row = await _db.OtpCodes.FirstOrDefaultAsync(o => o.Id == otpId);
                if (row is null || row.Used || row.ExpiresAt <= now)
                    return (false, row is not null && row.Attempts > 5);

                row.Attempts++;
                if (row.Attempts > 5)
                {
                    row.Used = true;
                    await _db.SaveChangesAsync();
                    return (false, true);
                }

                row.Used = true;
                await _db.SaveChangesAsync();
                return (true, false);
            }
            finally
            {
                OtpFallbackGate.Release();
            }
        }
    }

    /// <summary>
    /// hello@thegoodsort.org is the primary TGS Exchange mailbox and admin@thegoodsort.org
    /// is its alias in the same tenant (tg#609). Resolving both to one profile prevents
    /// signing in with the alias from creating a duplicate non-admin sorter row.
    /// </summary>
    public static string? GetTgsAlternateAlias(string? email)
    {
        var normalized = NormalizeValidEmail(email);
        if (string.Equals(normalized, "hello@thegoodsort.org", StringComparison.OrdinalIgnoreCase))
            return "admin@thegoodsort.org";
        if (string.Equals(normalized, "admin@thegoodsort.org", StringComparison.OrdinalIgnoreCase))
            return "hello@thegoodsort.org";
        return null;
    }

    public static bool AreEquivalentEmails(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
        var left = a.Trim();
        var right = b.Trim();
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase)) return true;
        var alt = GetTgsAlternateAlias(left);
        return alt != null && string.Equals(alt, right, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// First matching seed email becomes admin when the table has none.
    /// Set ADMIN_SEED_EMAIL on the Container App after ship; leave unset otherwise.
    /// </summary>
    public static bool ShouldPromoteSeedAdmin(bool profileIsAdmin, bool anyAdminExists, string? profileEmail, string? seedEmail)
    {
        if (profileIsAdmin || anyAdminExists) return false;
        return AreEquivalentEmails(profileEmail, seedEmail);
    }

    public string GenerateJwt(Profile profile)
    {
        var key = _config["JWT_SECRET"] ?? throw new InvalidOperationException("JWT_SECRET must be configured");
        var securityKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));
        var credentials = new SigningCredentials(securityKey, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, profile.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new("email", profile.Email ?? profile.Phone ?? ""),
            new("name", profile.Name),
            new("role", profile.Role),
        };
        // Admin is its own claim — admin endpoints check this, not the user-facing Role.
        if (profile.IsAdmin) claims.Add(new Claim("role", "admin"));

        var token = new JwtSecurityToken(
            issuer: "goodsort-api",
            audience: "goodsort-app",
            claims: claims,
            expires: DateTime.UtcNow.AddDays(30),
            signingCredentials: credentials
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
