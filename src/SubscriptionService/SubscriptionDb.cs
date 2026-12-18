using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal sealed class SubscriptionDb(DbContextOptions<SubscriptionDb> options) : DbContext(options)
{
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<FreeFacility> FreeFacilities => Set<FreeFacility>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        Events.Configure(b);
        b.Entity<Subscription>().ToTable("Subscription");
        b.Entity<FreeFacility>().ToTable("FreeFacility").HasKey(f => f.UserId);
    }
}

internal sealed class Subscription
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid FacilityId { get; set; }
    public DateTimeOffset PaymentDate { get; set; }
    public DateTimeOffset ExpireDate { get; set; }
    public decimal Price { get; set; }
    public bool IsTest { get; set; } = true;
    public Guid IdempotencyKey { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class FreeFacility
{
    public Guid UserId { get; set; }
    public Guid FacilityId { get; set; }
    public DateTimeOffset SelectedAt { get; set; }
    public int Version { get; set; } = 1;
}

[DbContext(typeof(SubscriptionDb))]
[Migration("20261217000300_Subscriptions")]
internal sealed class SubscriptionsMigration : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql("""
        CREATE TABLE "Subscription" (
          "Id" uuid PRIMARY KEY, "FacilityId" uuid NOT NULL, "UserId" uuid NOT NULL,
          "PaymentDate" timestamptz NOT NULL, "ExpireDate" timestamptz NOT NULL,
          "Price" numeric(18,2) NOT NULL CHECK ("Price" >= 0),
          "IsTest" bool NOT NULL CHECK ("IsTest"), "IdempotencyKey" uuid NOT NULL,
          "CreatedAt" timestamptz NOT NULL, UNIQUE ("UserId","IdempotencyKey","FacilityId")
        );
        CREATE INDEX ON "Subscription" ("UserId","FacilityId","ExpireDate" DESC);
        CREATE TABLE "FreeFacility" (
          "UserId" uuid PRIMARY KEY, "FacilityId" uuid UNIQUE NOT NULL, "SelectedAt" timestamptz NOT NULL, "Version" int NOT NULL
        );
        """);

    protected override void Down(MigrationBuilder b) => b.Sql("""DROP TABLE "Subscription", "FreeFacility";""");
}

