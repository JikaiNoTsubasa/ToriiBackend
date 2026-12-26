using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Torii.Api.Models;
using Torii.Api.Services.Auditing;
using Torii.Api.Services.Tenancy;

namespace Torii.Api.Data;

/// <summary>
/// Torii EF Core context. Add the business data model DbSets here.
/// Every <see cref="ITenantOwned"/> entity is filtered on the request's tenant
/// (<see cref="ITenantContext"/>; no tenant resolved = no row) and checked on save
/// (see <see cref="GuardTenantWrites"/>).
/// </summary>
public class ToriiDbContext(DbContextOptions<ToriiDbContext> options, ITenantContext tenant, IAuditContext audit)
    : DbContext(options)
{
    /// <summary>Tenant of the query filters (read by EF on every query, not cached in the model).</summary>
    private long? CurrentTenantId => tenant.TenantId;

    /// <summary>Platform managers switched the tenant filters off (<see cref="ITenantContext.Bypass"/>).</summary>
    private bool TenantFiltersBypassed => tenant.IsBypassed;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<TenantFeature> TenantFeatures => Set<TenantFeature>();
    public DbSet<TenantMember> TenantMembers => Set<TenantMember>();
    public DbSet<TenantMemberRole> TenantMemberRoles => Set<TenantMemberRole>();
    public DbSet<TenantCounter> TenantCounters => Set<TenantCounter>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<Ticket> Tickets => Set<Ticket>();
    public DbSet<TenantTicket> TenantTickets => Set<TenantTicket>();
    public DbSet<TicketChannel> TicketChannels => Set<TicketChannel>();
    public DbSet<ChannelParticipant> ChannelParticipants => Set<ChannelParticipant>();
    public DbSet<Party> Parties => Set<Party>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<TicketEdge> TicketEdges => Set<TicketEdge>();
    public DbSet<TicketMessage> TicketMessages => Set<TicketMessage>();
    public DbSet<StoredFile> StoredFiles => Set<StoredFile>();
    public DbSet<ChannelFile> ChannelFiles => Set<ChannelFile>();
    public DbSet<TicketActivity> TicketActivities => Set<TicketActivity>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<ProjectCategory> ProjectCategories => Set<ProjectCategory>();
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<TaskCategory> TaskCategories => Set<TaskCategory>();
    public DbSet<ProjectTask> ProjectTasks => Set<ProjectTask>();
    public DbSet<TaskFolder> TaskFolders => Set<TaskFolder>();
    public DbSet<ProjectTaskResponsible> ProjectTaskResponsibles => Set<ProjectTaskResponsible>();
    public DbSet<TimeEntry> TimeEntries => Set<TimeEntry>();
    public DbSet<TaskComment> TaskComments => Set<TaskComment>();
    public DbSet<TaskFile> TaskFiles => Set<TaskFile>();
    public DbSet<TaskActivity> TaskActivities => Set<TaskActivity>();
    public DbSet<InboundMailbox> InboundMailboxes => Set<InboundMailbox>();
    public DbSet<InboundEmail> InboundEmails => Set<InboundEmail>();

    /// <summary>
    /// SQL function <c>next_tenant_value(tenant_id bigint, counter text, year int) RETURNS bigint</c>
    /// incrementing a <see cref="TenantCounter"/>, created by the AddTenancy migration and used by
    /// the code triggers of TenantTickets, Projects and ProjectTasks.
    /// </summary>
    public const string TenantValueFunction = "next_tenant_value";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Tenant>(entity =>
        {
            entity.Property(t => t.Name).HasMaxLength(128);
            // Unique among live tenants (the manager also ignores the case).
            entity.HasIndex(t => t.Name).IsUnique().HasFilter("\"IsDeleted\" = false");
            // Stored lowercase; unique forever (deleted tenants keep it: it appears in URLs).
            entity.Property(t => t.Slug).HasMaxLength(32);
            entity.HasIndex(t => t.Slug).IsUnique();
        });

        modelBuilder.Entity<TenantFeature>(entity =>
        {
            entity.HasKey(f => new { f.TenantId, f.Feature });
            entity.HasOne(f => f.Tenant)
                  .WithMany(t => t.Features)
                  .HasForeignKey(f => f.TenantId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TenantMember>(entity =>
        {
            // One live membership per (tenant, user).
            entity.HasIndex(m => new { m.TenantId, m.UserId })
                  .IsUnique()
                  .HasFilter("\"IsDeleted\" = false");
            // "Tenants of the user" (/api/me).
            entity.HasIndex(m => m.UserId);
            entity.HasOne(m => m.Tenant)
                  .WithMany(t => t.Members)
                  .HasForeignKey(m => m.TenantId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(m => m.User)
                  .WithMany(u => u.TenantMemberships)
                  .HasForeignKey(m => m.UserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TenantMemberRole>(entity =>
        {
            entity.HasKey(r => new { r.TenantMemberId, r.Role });
            entity.HasOne(r => r.TenantMember)
                  .WithMany(m => m.Roles)
                  .HasForeignKey(r => r.TenantMemberId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            // Append-only, no foreign keys (R46): see the TR_AuditLogs_AppendOnly trigger.
            entity.Property(a => a.ActorName).HasMaxLength(128);
            entity.Property(a => a.ActorEmail).HasMaxLength(256);
            entity.Property(a => a.TenantSlug).HasMaxLength(32);
            entity.Property(a => a.EntityType).HasMaxLength(64);
            entity.Property(a => a.EntityId).HasMaxLength(64);
            entity.Property(a => a.EntityLabel).HasMaxLength(256);
            entity.Property(a => a.Changes).HasColumnType("jsonb");
            entity.Property(a => a.HttpMethod).HasMaxLength(16);
            entity.Property(a => a.Path).HasMaxLength(512);
            entity.Property(a => a.IpAddress).HasMaxLength(64);
            entity.Property(a => a.UserAgent).HasMaxLength(512);
            entity.Property(a => a.TraceId).HasMaxLength(128);
            entity.HasIndex(a => a.OccurredAt);
            entity.HasIndex(a => new { a.TenantId, a.OccurredAt });
            entity.HasIndex(a => new { a.ActorId, a.OccurredAt });
            entity.HasIndex(a => new { a.EntityType, a.EntityId });
        });

        modelBuilder.Entity<TenantCounter>(entity =>
        {
            entity.HasKey(c => new { c.TenantId, c.Name, c.Year });
            entity.Property(c => c.Name).HasMaxLength(16);
            entity.HasOne<Tenant>()
                  .WithMany()
                  .HasForeignKey(c => c.TenantId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasIndex(u => u.Email).IsUnique();
            entity.Property(u => u.Email).HasMaxLength(256);
            entity.Property(u => u.DisplayName).HasMaxLength(128);
            entity.Property(u => u.Position).HasMaxLength(128);
            entity.Property(u => u.AccountType).HasDefaultValue(AccountType.APPLICATION);
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.HasIndex(t => t.Token).IsUnique();
            entity.HasOne(t => t.User)
                  .WithMany(u => u.RefreshTokens)
                  .HasForeignKey(t => t.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Ticket>(entity =>
        {
            // Platform-wide reference, generated by the app (TicketReferences).
            entity.Property(t => t.Reference).HasMaxLength(TicketReferences.Length);
            entity.HasIndex(t => t.Reference).IsUnique();
            entity.HasMany(t => t.Channels)
                .WithOne(t => t.Ticket)
                .HasForeignKey(t => t.TicketId)
                .OnDelete(DeleteBehavior.Cascade);
            // Restrict: users are soft-deleted, so the creator stays referenced.
            entity.HasOne(t => t.CreatedBy)
                  .WithMany()
                  .HasForeignKey(t => t.CreatedById)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TenantTicket>(entity =>
        {
            entity.HasKey(tt => new { tt.TenantId, tt.TicketId });
            // Set by the BEFORE INSERT trigger of the table (next_tenant_value), read back by EF.
            entity.Property(tt => tt.Number)
                  .HasMaxLength(16)
                  .ValueGeneratedOnAdd();
            entity.HasIndex(tt => new { tt.TenantId, tt.Number }).IsUnique();
            entity.HasIndex(tt => tt.TicketId);
            entity.HasOne(tt => tt.Tenant)
                  .WithMany()
                  .HasForeignKey(tt => tt.TenantId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(tt => tt.Ticket)
                  .WithMany(t => t.TenantTickets)
                  .HasForeignKey(tt => tt.TicketId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Party>(entity =>
        {
            entity.ToTable("Parties");
            entity.HasDiscriminator(p => p.Kind)
                  .HasValue<Team>(PartyKind.TEAM)
                  .HasValue<Customer>(PartyKind.CUSTOMER);
            entity.Property(p => p.Name).HasMaxLength(128);
            // Unique per tenant and kind among live parties (the manager also ignores the case).
            entity.HasIndex(p => new { p.TenantId, p.Kind, p.Name })
                  .IsUnique()
                  .HasFilter("\"IsDeleted\" = false");
            entity.HasOne(p => p.Tenant)
                  .WithMany()
                  .HasForeignKey(p => p.TenantId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(p => p.Members)
                  .WithMany(u => u.Parties)
                  .UsingEntity<Dictionary<string, object>>(
                      "PartyMembers",
                      j => j.HasOne<User>().WithMany().HasForeignKey("UserId").OnDelete(DeleteBehavior.Cascade),
                      j => j.HasOne<Party>().WithMany().HasForeignKey("PartyId").OnDelete(DeleteBehavior.Cascade),
                      j =>
                      {
                          j.HasKey("PartyId", "UserId");
                          j.HasIndex("UserId"); // visibility query: "parties of the user"
                      });
        });

        modelBuilder.Entity<ChannelParticipant>(entity =>
        {
            entity.HasKey(p => new { p.TicketChannelId, p.PartyId });
            entity.HasIndex(p => p.PartyId);

            entity.HasOne(p => p.TicketChannel)
                  .WithMany(ch => ch.Participants)
                  .HasForeignKey(p => p.TicketChannelId)
                  .OnDelete(DeleteBehavior.Cascade);

            // Restrict: a party still taking part in a ticket cannot be hard-deleted.
            entity.HasOne(p => p.Party)
                  .WithMany(c => c.ChannelParticipations)
                  .HasForeignKey(p => p.PartyId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TicketEdge>(entity =>
        {
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_TicketEdges_DifferentParties", "\"SourcePartyId\" <> \"TargetPartyId\""));

            // One live edge per direction; soft-deleted edges do not block re-creation.
            entity.HasIndex(e => new { e.SourcePartyId, e.TargetPartyId })
                  .IsUnique()
                  .HasFilter("\"IsDeleted\" = false");
            entity.HasIndex(e => e.TargetPartyId);

            entity.HasOne(e => e.SourceParty)
                  .WithMany()
                  .HasForeignKey(e => e.SourcePartyId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.TargetParty)
                  .WithMany()
                  .HasForeignKey(e => e.TargetPartyId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TicketMessage>(entity =>
        {
            entity.HasIndex(m => new { m.TicketChannelId, m.CreatedAt });

            entity.HasOne(m => m.TicketChannel)
                  .WithMany(ch => ch.Messages)
                  .HasForeignKey(m => m.TicketChannelId)
                  .OnDelete(DeleteBehavior.Cascade);

            // Restrict: a user who authored messages cannot be hard-deleted.
            entity.HasOne(m => m.Author)
                  .WithMany()
                  .HasForeignKey(m => m.AuthorId)
                  .OnDelete(DeleteBehavior.Restrict);

            // Forward: the copy survives the hard deletion of the original's channel (link cleared).
            entity.HasOne(m => m.ForwardedFrom)
                  .WithMany()
                  .HasForeignKey(m => m.ForwardedFromId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<StoredFile>(entity =>
        {
            entity.HasOne<Tenant>()
                  .WithMany()
                  .HasForeignKey(f => f.TenantId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(f => f.StorageKey).IsUnique();
            entity.Property(f => f.StorageKey).HasMaxLength(256);
            entity.Property(f => f.FileName).HasMaxLength(255);
            entity.Property(f => f.ContentType).HasMaxLength(255);
        });

        modelBuilder.Entity<ChannelFile>(entity =>
        {
            // A file is linked once per channel (soft-deleted links do not block re-adding it).
            entity.HasIndex(cf => new { cf.TicketChannelId, cf.StoredFileId })
                  .IsUnique()
                  .HasFilter("\"IsDeleted\" = false");
            entity.HasIndex(cf => cf.StoredFileId);

            entity.HasOne(cf => cf.TicketChannel)
                  .WithMany(ch => ch.Files)
                  .HasForeignKey(cf => cf.TicketChannelId)
                  .OnDelete(DeleteBehavior.Cascade);
            // Restrict: the stored file outlives its links (it may be linked to other channels).
            entity.HasOne(cf => cf.StoredFile)
                  .WithMany(f => f.ChannelLinks)
                  .HasForeignKey(cf => cf.StoredFileId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TicketActivity>(entity =>
        {
            entity.HasIndex(a => new { a.TicketChannelId, a.CreatedAt });

            entity.HasOne(a => a.TicketChannel)
                  .WithMany(ch => ch.Activities)
                  .HasForeignKey(a => a.TicketChannelId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(a => a.Actor)
                  .WithMany()
                  .HasForeignKey(a => a.ActorId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.ChannelFile)
                  .WithMany()
                  .HasForeignKey(a => a.ChannelFileId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Notification>(entity =>
        {
            // Unread list / count of a user in a tenant, newest first.
            entity.HasIndex(n => new { n.UserId, n.TenantId, n.ReadAt, n.CreatedAt });
            entity.HasOne(n => n.Tenant)
                  .WithMany()
                  .HasForeignKey(n => n.TenantId)
                  .OnDelete(DeleteBehavior.Restrict);
            // Coalescing lookup when a message is posted.
            entity.HasIndex(n => new { n.TicketChannelId, n.ReadAt });

            entity.HasOne(n => n.User)
                  .WithMany()
                  .HasForeignKey(n => n.UserId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(n => n.Ticket)
                  .WithMany()
                  .HasForeignKey(n => n.TicketId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(n => n.TicketChannel)
                  .WithMany()
                  .HasForeignKey(n => n.TicketChannelId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(n => n.LastMessage)
                  .WithMany()
                  .HasForeignKey(n => n.LastMessageId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(n => n.Actor)
                  .WithMany()
                  .HasForeignKey(n => n.ActorId)
                  .OnDelete(DeleteBehavior.Restrict);
            // Coalescing lookup when a task is commented.
            entity.HasIndex(n => new { n.ProjectTaskId, n.ReadAt });
            entity.HasOne(n => n.ProjectTask)
                  .WithMany()
                  .HasForeignKey(n => n.ProjectTaskId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(n => n.LastTaskComment)
                  .WithMany()
                  .HasForeignKey(n => n.LastTaskCommentId)
                  .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ProjectCategory>(entity =>
        {
            entity.Property(c => c.Name).HasMaxLength(128);
            // Unique per tenant; soft-deleted categories do not block re-using their name.
            entity.HasIndex(c => new { c.TenantId, c.Name }).IsUnique().HasFilter("\"IsDeleted\" = false");
        });

        modelBuilder.Entity<Project>(entity =>
        {
            // Set by the BEFORE INSERT trigger of the table (per-tenant counter), read back by EF.
            entity.Property(p => p.Code)
                  .HasMaxLength(16)
                  .ValueGeneratedOnAdd();
            entity.HasIndex(p => new { p.TenantId, p.Code }).IsUnique();
            entity.Property(p => p.Name).HasMaxLength(200);
            // Filter "projects of a customer".
            entity.HasIndex(p => p.CustomerId);
            entity.HasIndex(p => p.CategoryId);

            // Restrict: categories, customers and users are soft-deleted, so they stay referenced.
            entity.HasOne(p => p.Category)
                  .WithMany(c => c.Projects)
                  .HasForeignKey(p => p.CategoryId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(p => p.Customer)
                  .WithMany()
                  .HasForeignKey(p => p.CustomerId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(p => p.CreatedBy)
                  .WithMany()
                  .HasForeignKey(p => p.CreatedById)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaskCategory>(entity =>
        {
            entity.Property(c => c.Name).HasMaxLength(64);
            // Unique per project among live categories (the manager also ignores the case).
            entity.HasIndex(c => new { c.ProjectId, c.Name })
                  .IsUnique()
                  .HasFilter("\"IsDeleted\" = false");
            entity.HasOne(c => c.Project)
                  .WithMany(p => p.TaskCategories)
                  .HasForeignKey(c => c.ProjectId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaskFolder>(entity =>
        {
            entity.Property(f => f.Name).HasMaxLength(100);
            entity.HasIndex(f => new { f.ProjectId, f.ParentId, f.Position });
            entity.HasOne(f => f.Project)
                  .WithMany(p => p.TaskFolders)
                  .HasForeignKey(f => f.ProjectId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(f => f.Parent)
                  .WithMany(f => f.Children)
                  .HasForeignKey(f => f.ParentId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProjectTask>(entity =>
        {
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_ProjectTasks_EstimatedMinutes", "\"EstimatedMinutes\" IS NULL OR \"EstimatedMinutes\" > 0"));

            // Set by the BEFORE INSERT trigger of the table (per-tenant counter), read back by EF.
            entity.Property(t => t.Code)
                  .HasMaxLength(16)
                  .ValueGeneratedOnAdd();
            entity.HasIndex(t => new { t.TenantId, t.Code }).IsUnique();
            entity.Property(t => t.Title).HasMaxLength(200);
            // Tree loading: the tasks of a project, by parent and rank.
            entity.HasIndex(t => new { t.ProjectId, t.ParentId, t.Position });
            entity.HasIndex(t => t.ParentId);
            entity.HasIndex(t => t.CategoryId);

            // Restrict everywhere: tasks, projects, categories and users are soft-deleted.
            entity.HasOne(t => t.Project)
                  .WithMany(p => p.Tasks)
                  .HasForeignKey(t => t.ProjectId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(t => t.Parent)
                  .WithMany(t => t.Children)
                  .HasForeignKey(t => t.ParentId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(t => t.Category)
                  .WithMany(c => c.Tasks)
                  .HasForeignKey(t => t.CategoryId)
                  .OnDelete(DeleteBehavior.Restrict);
            // One live task per ticket and tenant (a shared ticket can have a task in each tenant).
            entity.HasIndex(t => new { t.TenantId, t.TicketId })
                  .IsUnique()
                  .HasFilter("\"TicketId\" IS NOT NULL AND \"IsDeleted\" = false");
            entity.HasIndex(t => t.TicketId);
            entity.HasOne(t => t.Ticket)
                  .WithMany()
                  .HasForeignKey(t => t.TicketId)
                  .OnDelete(DeleteBehavior.SetNull);
            entity.HasIndex(t => t.FolderId);
            entity.HasOne(t => t.Folder)
                  .WithMany(f => f.Tasks)
                  .HasForeignKey(t => t.FolderId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(t => t.CreatedBy)
                  .WithMany()
                  .HasForeignKey(t => t.CreatedById)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProjectTaskResponsible>(entity =>
        {
            entity.HasKey(r => new { r.ProjectTaskId, r.UserId });
            entity.HasIndex(r => r.UserId);
            entity.HasOne(r => r.ProjectTask)
                  .WithMany(t => t.Responsibles)
                  .HasForeignKey(r => r.ProjectTaskId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(r => r.User)
                  .WithMany()
                  .HasForeignKey(r => r.UserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TimeEntry>(entity =>
        {
            entity.ToTable(t => t.HasCheckConstraint(
                "CK_TimeEntries_Minutes", "\"Minutes\" BETWEEN 1 AND 1440"));
            entity.Property(e => e.Comment).HasMaxLength(500);
            entity.HasIndex(e => e.ProjectTaskId);
            entity.HasIndex(e => new { e.UserId, e.WorkDate });
            entity.HasOne(e => e.ProjectTask)
                  .WithMany(t => t.TimeEntries)
                  .HasForeignKey(e => e.ProjectTaskId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.User)
                  .WithMany()
                  .HasForeignKey(e => e.UserId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaskComment>(entity =>
        {
            entity.HasIndex(c => new { c.ProjectTaskId, c.CreatedAt });
            entity.HasOne(c => c.ProjectTask)
                  .WithMany(t => t.Comments)
                  .HasForeignKey(c => c.ProjectTaskId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.Author)
                  .WithMany()
                  .HasForeignKey(c => c.AuthorId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaskFile>(entity =>
        {
            entity.HasIndex(f => f.ProjectTaskId);
            entity.HasIndex(f => f.StoredFileId);
            entity.HasOne(f => f.ProjectTask)
                  .WithMany(t => t.Files)
                  .HasForeignKey(f => f.ProjectTaskId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(f => f.StoredFile)
                  .WithMany()
                  .HasForeignKey(f => f.StoredFileId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TaskActivity>(entity =>
        {
            entity.Property(a => a.FileName).HasMaxLength(255);
            entity.HasIndex(a => new { a.ProjectTaskId, a.CreatedAt });
            entity.HasOne<Tenant>()
                  .WithMany()
                  .HasForeignKey(a => a.TenantId)
                  .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(a => a.ProjectTask)
                  .WithMany(t => t.Activities)
                  .HasForeignKey(a => a.ProjectTaskId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(a => a.Actor)
                  .WithMany()
                  .HasForeignKey(a => a.ActorId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.FromCategory)
                  .WithMany()
                  .HasForeignKey(a => a.FromCategoryId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.ToCategory)
                  .WithMany()
                  .HasForeignKey(a => a.ToCategoryId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.User)
                  .WithMany()
                  .HasForeignKey(a => a.UserId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.FromParent)
                  .WithMany()
                  .HasForeignKey(a => a.FromParentId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.ToParent)
                  .WithMany()
                  .HasForeignKey(a => a.ToParentId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.TaskFile)
                  .WithMany()
                  .HasForeignKey(a => a.TaskFileId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<InboundMailbox>(entity =>
        {
            entity.Property(m => m.Name).HasMaxLength(100);
            entity.Property(m => m.Host).HasMaxLength(255);
            entity.Property(m => m.Username).HasMaxLength(256);
            entity.Property(m => m.ProtectedSecret).HasMaxLength(4000);
            entity.Property(m => m.MicrosoftTenantId).HasMaxLength(64);
            entity.Property(m => m.ClientId).HasMaxLength(64);
            entity.Property(m => m.Folder).HasMaxLength(255);
            entity.Property(m => m.ProcessedFolder).HasMaxLength(255);
            entity.Property(m => m.LastError).HasMaxLength(1000);

            // Restrict: parties are soft-deleted, so they stay referenced.
            entity.HasOne(m => m.TargetParty)
                  .WithMany()
                  .HasForeignKey(m => m.TargetPartyId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(m => m.DefaultSourceParty)
                  .WithMany()
                  .HasForeignKey(m => m.DefaultSourcePartyId)
                  .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InboundEmail>(entity =>
        {
            entity.Property(e => e.MessageId).HasMaxLength(512);
            entity.Property(e => e.FromAddress).HasMaxLength(256);
            entity.Property(e => e.FromName).HasMaxLength(256);
            entity.Property(e => e.Subject).HasMaxLength(1000);
            entity.Property(e => e.Details).HasMaxLength(2000);
            entity.Property(e => e.RawStorageKey).HasMaxLength(256);
            entity.HasOne<Tenant>()
                  .WithMany()
                  .HasForeignKey(e => e.TenantId)
                  .OnDelete(DeleteBehavior.Restrict);

            // Deduplication: an email is processed once per mailbox.
            entity.HasIndex(e => new { e.MailboxId, e.MessageId }).IsUnique();
            // Admin log, newest first.
            entity.HasIndex(e => new { e.MailboxId, e.ReceivedAt });
            // Reply threading (In-Reply-To / References → ticket).
            entity.HasIndex(e => e.MessageId);

            entity.HasOne(e => e.Mailbox)
                  .WithMany(m => m.Emails)
                  .HasForeignKey(e => e.MailboxId)
                  .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.Author)
                  .WithMany()
                  .HasForeignKey(e => e.AuthorId)
                  .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Ticket)
                  .WithMany()
                  .HasForeignKey(e => e.TicketId)
                  .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(e => e.TicketMessage)
                  .WithMany()
                  .HasForeignKey(e => e.TicketMessageId)
                  .OnDelete(DeleteBehavior.SetNull);
        });

        ApplyTenantFilters(modelBuilder);

        // Always last: covers the enums of every entity declared above.
        modelBuilder.UseUpperCaseEnumStrings();
    }

    /// <summary>
    /// Saves with the tenant write guard and the audit log (R43, R48): the changes are collected
    /// before the save, and their <see cref="AuditLog"/> entries written right after it, in the
    /// same transaction (an ambient one, or one opened here): no change without its entries.
    /// </summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardTenantWrites();
        var pending = AuditChangeCollector.Collect(ChangeTracker);
        if (pending.Count == 0)
            return base.SaveChanges(acceptAllChangesOnSuccess);

        using var transaction = Database.CurrentTransaction is null ? Database.BeginTransaction() : null;
        var result = base.SaveChanges(acceptAllChangesOnSuccess);
        AuditLogs.AddRange(pending.Select(p => AuditChangeCollector.ToEntry(p, audit, tenant)));
        base.SaveChanges(acceptAllChangesOnSuccess);
        transaction?.Commit();
        return result;
    }

    /// <inheritdoc cref="SaveChanges(bool)"/>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardTenantWrites();
        var pending = AuditChangeCollector.Collect(ChangeTracker);
        if (pending.Count == 0)
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        await using var transaction = Database.CurrentTransaction is null
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;
        var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        AuditLogs.AddRange(pending.Select(p => AuditChangeCollector.ToEntry(p, audit, tenant)));
        await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);
        return result;
    }

    /// <summary>
    /// Filters every <see cref="ITenantOwned"/> entity (root types only: a TPH hierarchy is
    /// filtered through its root) on <see cref="CurrentTenantId"/>, unless bypassed.
    /// </summary>
    private void ApplyTenantFilters(ModelBuilder modelBuilder)
    {
        // e => TenantFiltersBypassed || e.TenantId == CurrentTenantId, built on the concrete type
        // (a property read through the interface would not translate). Referencing this context
        // lets EF read both values per query.
        var self = Expression.Constant(this);
        var bypassed = Expression.Property(self, nameof(TenantFiltersBypassed));
        var current = Expression.Property(self, nameof(CurrentTenantId));

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (entityType.BaseType is not null || !typeof(ITenantOwned).IsAssignableFrom(entityType.ClrType))
                continue;

            var e = Expression.Parameter(entityType.ClrType, "e");
            var sameTenant = Expression.Equal(
                Expression.Convert(Expression.Property(e, nameof(ITenantOwned.TenantId)), typeof(long?)),
                current);
            modelBuilder.Entity(entityType.ClrType)
                        .HasQueryFilter(Expression.Lambda(Expression.OrElse(bypassed, sameTenant), e));

            // Tenants are soft-deleted: their rows always keep them referenced.
            foreach (var fk in entityType.GetForeignKeys().Where(fk => fk.PrincipalEntityType.ClrType == typeof(Tenant)))
                fk.DeleteBehavior = DeleteBehavior.Restrict;
        }
    }

    /// <summary>
    /// Write guard of tenant-owned rows: a new row without tenant gets the context's; a row of
    /// another tenant, or a tenant change, is a bug and throws (platform managers bypass it).
    /// </summary>
    private void GuardTenantWrites()
    {
        if (tenant.IsBypassed)
            return;

        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            var name = entry.Metadata.ClrType.Name;
            switch (entry.State)
            {
                case EntityState.Added when entry.Entity.TenantId == 0:
                    entry.Entity.TenantId = tenant.TenantId
                        ?? throw new InvalidOperationException($"Cannot add a {name} without a tenant context.");
                    break;
                case EntityState.Added when entry.Entity.TenantId != tenant.TenantId:
                    throw TenantMismatch(name, entry.Entity.TenantId);
                case EntityState.Modified or EntityState.Deleted:
                    var original = entry.Property(x => x.TenantId).OriginalValue;
                    if (original != tenant.TenantId || entry.Entity.TenantId != original)
                        throw TenantMismatch(name, original);
                    break;
            }
        }
    }

    private InvalidOperationException TenantMismatch(string entity, long rowTenantId) =>
        new($"A {entity} of tenant {rowTenantId} cannot be written in the context of tenant {tenant.TenantId?.ToString() ?? "(none)"}.");
}
