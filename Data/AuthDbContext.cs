using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PunchServerMVC.Models;

namespace PunchServerMVC.Data
{
    public class AuthDbContext : IdentityDbContext<ApplicationUser, ApplicationRole, string>
    {
        public DbSet<ManagerDepartmentAccess> ManagerDepartmentAccesses => Set<ManagerDepartmentAccess>();
        public DbSet<ManagerSubDepartmentAccess> ManagerSubDepartmentAccesses => Set<ManagerSubDepartmentAccess>();
        public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
        public DbSet<UserSession> UserSessions => Set<UserSession>();
        public DbSet<NotificationViewState> NotificationViewStates => Set<NotificationViewState>();

        public AuthDbContext(DbContextOptions<AuthDbContext> options)
            : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            builder.Entity<ApplicationUser>()
                .HasIndex(u => u.EmployeeId)
                .IsUnique();

            builder.Entity<ManagerDepartmentAccess>()
                .HasIndex(a => new { a.UserId, a.DepartmentId })
                .IsUnique();

            builder.Entity<ManagerSubDepartmentAccess>()
                .HasIndex(a => new { a.UserId, a.SubDepartmentId })
                .IsUnique();

            builder.Entity<AuditLog>()
                .HasIndex(a => a.TimestampUtc);

            builder.Entity<AuditLog>()
                .HasIndex(a => a.Action);

            builder.Entity<UserSession>()
                .HasIndex(s => s.UserId);

            builder.Entity<UserSession>()
                .HasIndex(s => s.LastSeenUtc);

            builder.Entity<NotificationViewState>()
                .HasIndex(n => new { n.UserId, n.Scope })
                .IsUnique();
        }
    }
}
