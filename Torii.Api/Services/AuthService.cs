using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Managers;
using Torii.Api.Models;
using Torii.Api.Services.Auditing;

namespace Torii.Api.Services;

public class AuthService(
    ToriiDbContext db,
    ITokenService tokens,
    NotificationManager notifications,
    AuditWriter auditLog,
    ILogger<AuthService> logger) : IAuthService
{
    public async Task<RegistrationResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var displayName = request.DisplayName.Trim();
        if (displayName.Length == 0)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["displayName"] = ["Display name is required."],
            });

        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            throw new ConflictException("An account already exists with this email.");

        var user = new User
        {
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password),
            DisplayName = displayName,
            Position = User.NormalizePosition(request.Position),
            AccountType = AccountType.APPLICATION,
            Status = AccountStatus.PENDING,
            IsActive = false,
            UpdatedAt = null,
        };

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        await notifications.NotifyAccountRequestAsync(user.Id, ct);

        logger.LogInformation("Account requested ({AccountType}): {Email} (user {UserId}).",
            user.AccountType, email, user.Id);
        return new RegistrationResponse(user.Email, user.Status);
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

        if (user is null || !BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
        {
            // The email typed is kept (R43), never the password.
            await auditLog.WriteAsync(AuditAction.SIGN_IN_FAILED, nameof(User), user?.Id.ToString(), email,
                new { reason = "INVALID_CREDENTIALS" }, new AuditActor(user?.Id, user?.DisplayName, email), ct);
            throw new AuthenticationException("Invalid email or password.");
        }

        // Only revealed once the password is verified: no way to probe who has requested an account.
        if (user.Status != AccountStatus.ACTIVE || !user.IsActive)
        {
            await auditLog.WriteAsync(AuditAction.SIGN_IN_FAILED, nameof(User), user.Id.ToString(), email,
                new { reason = user.Status != AccountStatus.ACTIVE ? user.Status.ToString() : "DISABLED" },
                AuditActor.Of(user), ct);
            if (user.Status != AccountStatus.ACTIVE)
                throw new AccountNotActiveException(user.Status);
            throw new AuthenticationException("Invalid email or password.");
        }

        var response = await IssueTokensAsync(user, ct);
        await auditLog.WriteAsync(AuditAction.SIGNED_IN, nameof(User), user.Id.ToString(), email, actor: AuditActor.Of(user), ct: ct);
        return response;
    }

    public async Task<AuthResponse> RefreshAsync(string refreshToken, CancellationToken ct = default)
    {
        var stored = await db.RefreshTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.Token == refreshToken, ct);

        if (stored is null || !stored.IsActive || stored.User is null || !stored.User.IsActive)
            throw new AuthenticationException("Invalid or expired refresh token.");

        // Rotation: the current token is revoked and a new one is issued.
        stored.RevokedAt = DateTime.UtcNow;
        var response = await IssueTokensAsync(stored.User, ct);
        await auditLog.WriteAsync(AuditAction.TOKEN_REFRESHED, nameof(User), stored.User.Id.ToString(), stored.User.Email,
            actor: AuditActor.Of(stored.User), ct: ct);
        return response;
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken ct = default)
    {
        var stored = await db.RefreshTokens.Include(t => t.User).FirstOrDefaultAsync(t => t.Token == refreshToken, ct);
        if (stored is { RevokedAt: null })
        {
            stored.RevokedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
            await auditLog.WriteAsync(AuditAction.SIGNED_OUT, nameof(User), stored.UserId.ToString(), stored.User?.Email,
                actor: stored.User is null ? null : AuditActor.Of(stored.User), ct: ct);
        }
    }

    public async Task<UserDto?> GetByIdAsync(long id, CancellationToken ct = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id && u.IsActive, ct);
        return user is null
            ? null
            : UserDto.From(user);
    }

    public async Task<AuthResponse> ChangePasswordAsync(long userId, ChangePasswordRequest request, CancellationToken ct = default)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.IsActive && !u.IsDeleted, ct)
                   ?? throw NotFoundException.For("User", userId);

        // 400, not 401: the client would take a 401 for an expired session.
        if (!BCrypt.Net.BCrypt.Verify(request.CurrentPassword, user.PasswordHash))
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["currentPassword"] = ["The current password is incorrect."],
            });
        if (request.CurrentPassword == request.NewPassword)
            throw new ValidationException(new Dictionary<string, string[]>
            {
                ["newPassword"] = ["The new password must differ from the current one."],
            });

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);
        user.UpdatedAt = DateTime.UtcNow;
        user.UpdatedById = user.Id;
        await RevokeAllSessionsAsync(userId, ct);
        await db.SaveChangesAsync(ct);

        return await IssueTokensAsync(user, ct);
    }

    public async Task RevokeAllSessionsAsync(long userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        await auditLog.WriteAsync(AuditAction.SESSIONS_REVOKED, nameof(User), userId.ToString(), ct: ct);
    }

    private async Task<AuthResponse> IssueTokensAsync(User user, CancellationToken ct)
    {
        var (accessToken, accessExpiry) = tokens.CreateAccessToken(user);

        var refresh = new RefreshToken
        {
            UserId = user.Id,
            Token = tokens.CreateRefreshTokenValue(),
            ExpiresAt = tokens.GetRefreshTokenExpiry(),
        };
        db.RefreshTokens.Add(refresh);
        await db.SaveChangesAsync(ct);

        return new AuthResponse(
            accessToken,
            refresh.Token,
            accessExpiry,
            UserDto.From(user));
    }
}
