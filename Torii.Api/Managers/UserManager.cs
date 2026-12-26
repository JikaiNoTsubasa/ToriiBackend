using Microsoft.EntityFrameworkCore;
using Torii.Api.Data;
using Torii.Api.Dtos;
using Torii.Api.Exceptions;
using Torii.Api.Models;
using Torii.Api.Services.Auditing;

namespace Torii.Api.Managers;

/// <summary>
/// Account administration by super admins (platform level: accounts are global, shared by
/// every tenant). Deletion is a soft delete. Safeguards: a super admin cannot delete, disable
/// or demote their own account, and the last active super admin cannot lose that status.
/// Disabling or deleting a user revokes their refresh tokens (sessions end when the current
/// access token expires). Pending account requests are not users yet: they are reviewed
/// through <see cref="AccountRequestManager"/>. Enabling a declined account approves it.
/// Also provisions accounts by email for the tenants (<see cref="FindOrCreateAsync"/>).
/// </summary>
public class UserManager(ToriiDbContext db, AuditWriter auditLog) : ToriManager(db)
{
    private const int DefaultTake = 100;
    private const int MaxTake = 500;
    private const int MaxEmailLength = 256; // Users.Email column (ToriiDbContext)
    private const int MinPasswordLength = 8; // matches RegisterRequest

    /// <summary>Users of the administration: not deleted, and not a pending account request.</summary>
    private IQueryable<User> NotDeleted => Listed.Where(u => !u.IsDeleted);

    /// <summary>
    /// Every user of the administration, deleted ones included (pending requests excluded).
    /// Platform level: the tenant filters are ignored (memberships of every tenant are counted).
    /// </summary>
    private IQueryable<User> Listed => _dbContext.Users
        .IgnoreQueryFilters()
        .Where(u => u.Status != AccountStatus.PENDING);

    /// <summary>
    /// Lists users by email or display name (case-insensitive), alphabetically.
    /// <paramref name="activeOnly"/> hides disabled users (e.g. when picking members);
    /// <paramref name="includeDeleted"/> adds the deleted accounts (read-only, for audit).
    /// </summary>
    public async Task<IReadOnlyList<AdminUserDto>> ListAsync(
        string? search, bool activeOnly, int? take, bool includeDeleted = false, CancellationToken ct = default)
    {
        var query = (includeDeleted ? Listed : NotDeleted).AsNoTracking();

        if (activeOnly)
            query = query.Where(u => u.IsActive);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{EscapeLike(search.Trim())}%";
            query = query.Where(u => EF.Functions.ILike(u.Email, pattern, "\\")
                                  || EF.Functions.ILike(u.DisplayName, pattern, "\\"));
        }

        return await query
            .OrderBy(u => u.DisplayName)
            .Take(Math.Clamp(take ?? DefaultTake, 1, MaxTake))
            .Select(u => new AdminUserDto(
                u.Id, u.Email, u.DisplayName, u.Position, u.AvatarUrl, u.IsSuperAdmin, u.IsActive, u.Status, u.AccountType,
                u.TenantMemberships.Count(m => !m.IsDeleted && !m.Tenant.IsDeleted),
                u.Parties.Count(p => !p.IsDeleted && p.Kind == PartyKind.CUSTOMER), u.CreatedAt, u.UpdatedAt, u.IsDeleted, u.DeletedAt))
            .ToListAsync(ct);
    }

    public async Task<AdminUserDto> GetAsync(long id, CancellationToken ct = default)
        => await NotDeleted
               .AsNoTracking()
               .Where(u => u.Id == id)
               .Select(u => new AdminUserDto(
                   u.Id, u.Email, u.DisplayName, u.Position, u.AvatarUrl, u.IsSuperAdmin, u.IsActive, u.Status, u.AccountType,
                   u.TenantMemberships.Count(m => !m.IsDeleted && !m.Tenant.IsDeleted),
                   u.Parties.Count(p => !p.IsDeleted && p.Kind == PartyKind.CUSTOMER), u.CreatedAt, u.UpdatedAt, u.IsDeleted, u.DeletedAt))
               .FirstOrDefaultAsync(ct)
           ?? throw NotFoundException.For("User", id);

    /// <summary>
    /// Account of <paramref name="email"/> for a tenant (R13): the existing account (any status:
    /// a pending or disabled account is linked as is), or a new ACTIVE application account with
    /// <paramref name="displayName"/> and <paramref name="password"/> (both required then, 400
    /// otherwise). A new account is saved at once: call it inside the caller's transaction so a
    /// failing membership does not leave the account behind.
    /// </summary>
    public async Task<User> FindOrCreateAsync(
        string email, string? displayName, string? password, long actorId, CancellationToken ct = default)
    {
        var normalized = NormalizeEmail(email);
        var existing = await _dbContext.Users
            .FirstOrDefaultAsync(u => u.Email == normalized && !u.IsDeleted, ct);
        if (existing is not null)
            return existing;

        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(displayName))
            errors["displayName"] = ["Display name is required to create an account."];
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            errors["password"] = [$"An initial password of at least {MinPasswordLength} characters is required to create an account."];
        if (errors.Count > 0)
            throw new ValidationException(errors);

        var user = new User
        {
            Email = normalized,
            DisplayName = NormalizeName(displayName!),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            CreatedById = actorId,
            UpdatedAt = null,
        };
        _dbContext.Users.Add(user);
        await _dbContext.SaveChangesAsync(ct);
        return user;
    }

    public async Task<AdminUserDto> CreateAsync(AdminUserCreateRequest request, long actorId, CancellationToken ct = default)
    {
        var email = NormalizeEmail(request.Email);
        await EnsureEmailAvailableAsync(email, excludedUserId: null, ct);

        var user = new User
        {
            Email = email,
            DisplayName = NormalizeName(request.DisplayName),
            Position = User.NormalizePosition(request.Position),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password),
            IsSuperAdmin = request.IsSuperAdmin,
            CreatedById = actorId,
            UpdatedAt = null,
        };
        _dbContext.Users.Add(user);
        await _dbContext.SaveChangesAsync(ct);

        return await GetAsync(user.Id, ct);
    }

    public async Task<AdminUserDto> UpdateAsync(long id, AdminUserUpdateRequest request, long actorId, CancellationToken ct = default)
    {
        var user = await FindTrackedAsync(id, ct);

        var losesAdmin = user is { IsSuperAdmin: true, IsActive: true }
                         && (!request.IsSuperAdmin || !request.IsActive);
        if (losesAdmin)
            await EnsureCanLoseAdminAsync(user, actorId, ct);

        var email = NormalizeEmail(request.Email);
        if (email != user.Email)
            await EnsureEmailAvailableAsync(email, excludedUserId: id, ct);

        user.Email = email;
        user.DisplayName = NormalizeName(request.DisplayName);
        user.Position = User.NormalizePosition(request.Position);
        user.IsSuperAdmin = request.IsSuperAdmin;
        if (!string.IsNullOrEmpty(request.NewPassword))
            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword);

        var disabling = user.IsActive && !request.IsActive;
        user.IsActive = request.IsActive;
        if (request.IsActive)
            user.Status = AccountStatus.ACTIVE; // enabling a declined account approves it
        if (disabling)
            await RevokeSessionsAsync(user.Id, ct);

        user.UpdatedAt = DateTime.UtcNow;
        user.UpdatedById = actorId;
        await _dbContext.SaveChangesAsync(ct);

        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(long id, long actorId, CancellationToken ct = default)
    {
        var user = await FindTrackedAsync(id, ct);
        if (user is { IsSuperAdmin: true, IsActive: true })
            await EnsureCanLoseAdminAsync(user, actorId, ct);
        else if (user.Id == actorId)
            throw new ConflictException("You cannot delete your own account.");

        var now = DateTime.UtcNow;
        user.Email = DeletedEmail(user.Id, now, user.Email);
        user.IsDeleted = true;
        user.IsActive = false;
        user.DeletedAt = now;
        user.DeletedById = actorId;
        await RevokeSessionsAsync(user.Id, ct);
        await _dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Email given to a deleted account, freeing the original address for a new account:
    /// <c>deleted-{id}-{unix seconds}-{original email}</c> (the original is kept for audit),
    /// truncated to the column length. The id prefix keeps it unique, and nobody can sign
    /// in with it. Same format as the <c>ReleaseDeletedUserEmails</c> migration.
    /// </summary>
    private static string DeletedEmail(long id, DateTime deletedAt, string email)
    {
        var released = $"deleted-{id}-{new DateTimeOffset(deletedAt).ToUnixTimeSeconds()}-{email}";
        return released.Length <= MaxEmailLength ? released : released[..MaxEmailLength];
    }

    /// <summary>The actor keeps their own super admin rights, and at least one active super admin remains.</summary>
    private async Task EnsureCanLoseAdminAsync(User user, long actorId, CancellationToken ct)
    {
        if (user.Id == actorId)
            throw new ConflictException("You cannot delete, disable or demote your own super admin account.");

        var otherAdmins = await NotDeleted.AnyAsync(u =>
            u.Id != user.Id && u.IsActive && u.IsSuperAdmin, ct);
        if (!otherAdmins)
            throw new ConflictException("At least one active super admin must remain.");
    }

    private async Task EnsureEmailAvailableAsync(string email, long? excludedUserId, CancellationToken ct)
    {
        // Deleted accounts have a released "deleted-…" email (see DeletedEmail), so they never block.
        if (await _dbContext.Users.AnyAsync(u => u.Email == email && u.Id != excludedUserId, ct))
            throw new ConflictException("An account already exists with this email.");
    }

    private async Task RevokeSessionsAsync(long userId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await _dbContext.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
        await auditLog.WriteAsync(AuditAction.SESSIONS_REVOKED, nameof(User), userId.ToString(), ct: ct);
    }

    private async Task<User> FindTrackedAsync(long id, CancellationToken ct)
        => await NotDeleted.FirstOrDefaultAsync(u => u.Id == id, ct)
           ?? throw NotFoundException.For("User", id);

    private static string NormalizeEmail(string email) => email.Trim().ToLowerInvariant();

    private static string NormalizeName(string name)
    {
        var trimmed = name.Trim();
        return trimmed.Length > 0
            ? trimmed
            : throw new ValidationException(
                new Dictionary<string, string[]> { ["displayName"] = ["Display name is required."] });
    }

    /// <summary>Escapes LIKE wildcards typed by the user.</summary>
    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
