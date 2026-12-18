using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal sealed class UserDb(DbContextOptions<UserDb> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        Events.Configure(b);
        Notifications.Configure(b);
        b.Entity<Role>().ToTable("Role");
        b.Entity<User>().ToTable("User").HasIndex(x => x.NormalizedEmail).IsUnique();
        b.Entity<User>().HasOne<Role>().WithMany().HasForeignKey(x => x.RoleId);
        b.Entity<User>().HasOne(x => x.Info).WithOne().HasForeignKey<UserInfo>(x => x.Id);
        b.Entity<UserInfo>().ToTable("UserInfo");
        b.Entity<RefreshToken>().ToTable("RefreshToken").HasIndex(x => x.HashToken).IsUnique();
        b.Entity<RefreshToken>().HasOne<User>().WithOne().HasForeignKey<RefreshToken>(x => x.Id);
    }
}

internal sealed record Role(int Id, string Name);

internal sealed class User
{
    public Guid Id { get; set; }
    public int RoleId { get; set; }
    public string? Login { get; set; }
    public string Email { get; set; } = "";
    public string NormalizedEmail { get; set; } = "";
    public string HashPassword { get; set; } = "";
    public string Version { get; set; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public UserInfo Info { get; set; } = null!;
    public string RoleName => RoleId == 1 ? "Landlord" : "Tenant";
}

internal sealed class UserInfo
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string Surname { get; set; } = "";
    public string? Patronymic { get; set; }
    public string? PhoneNumber { get; set; }
    public string? Avatar { get; set; }
}

internal sealed class RefreshToken
{
    public Guid Id { get; set; }
    public string HashToken { get; set; } = "";
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

[DbContext(typeof(UserDb))]
[Migration("20261217000100_Users")]
internal sealed class UsersMigration : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql("""
        CREATE TABLE "Role" ("Id" integer PRIMARY KEY, "Name" varchar(24) UNIQUE NOT NULL);
        INSERT INTO "Role" VALUES (1, 'Landlord'), (2, 'Tenant');
        CREATE TABLE "User" (
          "Id" uuid PRIMARY KEY, "RoleId" integer NOT NULL REFERENCES "Role" ("Id"),
          "Email" varchar(254) NOT NULL, "NormalizedEmail" varchar(254) UNIQUE NOT NULL,
          "HashPassword" text NOT NULL, "Login" varchar(80), "Version" varchar(32) NOT NULL,
          "CreatedAt" timestamptz NOT NULL, "DeletedAt" timestamptz
        );
        CREATE TABLE "UserInfo" (
          "Id" uuid PRIMARY KEY REFERENCES "User" ("Id"), "Name" varchar(80) NOT NULL,
          "Surname" varchar(80) NOT NULL, "Patronymic" varchar(80), "PhoneNumber" varchar(32), "Avatar" varchar(32)
        );
        CREATE TABLE "RefreshToken" (
          "Id" uuid PRIMARY KEY REFERENCES "User" ("Id"), "HashToken" char(64) UNIQUE NOT NULL,
          "ExpiresAt" timestamptz NOT NULL, "RevokedAt" timestamptz
        );
        """);

    protected override void Down(MigrationBuilder b) => b.Sql("""
        DROP TABLE "RefreshToken", "UserInfo", "User", "Role";
        """);
}



