using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal sealed class FacilityDb(DbContextOptions<FacilityDb> options) : DbContext(options)
{
    public DbSet<Facility> Facilities => Set<Facility>();
    public DbSet<FacilityType> Types => Set<FacilityType>();
    public DbSet<Rental> Rentals => Set<Rental>();
    public DbSet<Invitation> Invitations => Set<Invitation>();
    public DbSet<RentCharge> Charges => Set<RentCharge>();
    public DbSet<RentalProposal> Proposals => Set<RentalProposal>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        Events.Configure(b);
        b.Entity<Facility>().ToTable("Facility").HasOne<FacilityType>().WithMany().HasForeignKey(x => x.TypeId);
        b.Entity<Facility>().HasOne(x => x.Address).WithOne().HasForeignKey<Address>(x => x.Id);
        b.Entity<FacilityType>().ToTable("Type");
        b.Entity<Address>().ToTable("Address");
        b.Entity<Rental>().ToTable("Rental").Property(x => x.Status).HasConversion<string>();
        b.Entity<Rental>().HasOne(x => x.Facility).WithMany().HasForeignKey(x => x.FacilityId);
        b.Entity<Invitation>().ToTable("Invitation").HasOne(x => x.Rental).WithMany().HasForeignKey(x => x.RentalId);
        b.Entity<RentCharge>().ToTable("RentCharge").Property(x => x.Status).HasConversion<string>();
        b.Entity<RentCharge>().HasOne(x => x.Rental).WithMany().HasForeignKey(x => x.RentalId);
        b.Entity<RentalProposal>().ToTable("RentalProposal");
        b.Entity<Application>().ToTable("Application");
        FileCleanup.Configure(b);
        RequestApi.Configure(b);
    }
}

internal sealed record FacilityType(int Id, string Name);

internal sealed class Facility
{
    public Guid Id { get; set; }
    public int TypeId { get; set; }
    public Guid OwnerId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? ContactPhone { get; set; }
    public decimal Price { get; set; }
    public Address Address { get; set; } = null!;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ArchivedAt { get; set; }
    public int Version { get; set; } = 1;
}

internal sealed class Address
{
    public Guid Id { get; set; }
    public string Town { get; set; } = "";
    public string Street { get; set; } = "";
    public string HouseNumber { get; set; } = "";
    public string? Building { get; set; }
    public string? Apartment { get; set; }
    public string? Floor { get; set; }
    public string? Entrance { get; set; }
}

internal enum RentalStatus { Draft, Invited, Scheduled, Active, Completed, Cancelled }

internal sealed class Rental
{
    public Guid Id { get; set; }
    public Guid FacilityId { get; set; }
    public Facility Facility { get; set; } = null!;
    public Guid OwnerId { get; set; }
    public Guid? RenterId { get; set; }
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public decimal MonthlyPrice { get; set; }
    public int PaymentDay { get; set; }
    public decimal? DepositAmount { get; set; }
    public string? DepositReturnTerms { get; set; }
    public string? UtilitiesTerms { get; set; }
    public string? AdditionalTerms { get; set; }
    public RentalStatus Status { get; set; }
    public int Version { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? SnapshotJson { get; set; }
}

internal sealed class Invitation
{
    public Guid Id { get; set; }
    public Guid RentalId { get; set; }
    public Rental Rental { get; set; } = null!;
    public string TokenHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public Guid? AcceptedBy { get; set; }
}

internal enum ChargeStatus { Pending, AwaitingConfirmation, Paid }

internal sealed class RentCharge
{
    public Guid Id { get; set; }
    public Guid RentalId { get; set; }
    public Rental Rental { get; set; } = null!;
    public DateOnly BillingMonth { get; set; }
    public decimal Amount { get; set; }
    public DateOnly DueDate { get; set; }
    public ChargeStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? MarkedAt { get; set; }
    public Guid? MarkedBy { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public Guid? ConfirmedBy { get; set; }
}

internal sealed class RentalProposal
{
    public Guid Id { get; set; }
    public Guid RentalId { get; set; }
    public string Kind { get; set; } = "";
    public string? ProposedTermsJson { get; set; }
    public int BaseVersion { get; set; }
    public Guid CreatedBy { get; set; }
    public string Status { get; set; } = "Pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public Guid? ResolvedBy { get; set; }
}

[DbContext(typeof(FacilityDb))]
[Migration("20261217000200_Facilities")]
internal sealed class FacilitiesMigration : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql("""
        CREATE TABLE "Type" ("Id" integer PRIMARY KEY, "Name" varchar(40) UNIQUE NOT NULL);
        INSERT INTO "Type" VALUES (1, 'Квартира'), (2, 'Апартаменты'), (3, 'Комната'), (4, 'Дом');
        CREATE TABLE "Facility" (
          "Id" uuid PRIMARY KEY, "TypeId" int NOT NULL REFERENCES "Type" ("Id"), "OwnerId" uuid NOT NULL,
          "Name" varchar(160) NOT NULL, "Description" varchar(4000), "ContactPhone" varchar(32),
          "Price" numeric(18,2) NOT NULL CHECK ("Price" >= 0),
          "CreatedAt" timestamptz NOT NULL, "ArchivedAt" timestamptz, "Version" integer NOT NULL
        );
        CREATE INDEX ON "Facility" ("OwnerId", "CreatedAt", "Id");
        CREATE TABLE "Address" (
          "Id" uuid PRIMARY KEY REFERENCES "Facility" ("Id") ON DELETE CASCADE,
          "Town" varchar(120) NOT NULL, "Street" varchar(120) NOT NULL, "HouseNumber" varchar(24) NOT NULL,
          "Building" varchar(24), "Apartment" varchar(24), "Floor" varchar(24), "Entrance" varchar(24)
        );
        CREATE TABLE "Rental" (
          "Id" uuid PRIMARY KEY, "FacilityId" uuid NOT NULL REFERENCES "Facility" ("Id") ON DELETE CASCADE,
          "OwnerId" uuid NOT NULL, "RenterId" uuid, "StartDate" date NOT NULL, "EndDate" date NOT NULL,
          "MonthlyPrice" numeric(18,2) NOT NULL CHECK ("MonthlyPrice" >= 0),
          "PaymentDay" int NOT NULL CHECK ("PaymentDay" BETWEEN 1 AND 31), "DepositAmount" numeric(18,2) CHECK ("DepositAmount" >= 0),
          "DepositReturnTerms" varchar(4000), "UtilitiesTerms" varchar(4000), "AdditionalTerms" varchar(4000),
          "Status" varchar(24) NOT NULL CHECK ("Status" IN ('Draft','Invited','Scheduled','Active','Completed','Cancelled')),
          "Version" int NOT NULL, "CreatedAt" timestamptz NOT NULL, "EndedAt" timestamptz, "SnapshotJson" text,
          CHECK ("EndDate" >= "StartDate"),
          CHECK ("Status" NOT IN ('Scheduled','Active','Completed') OR "RenterId" IS NOT NULL)
        );
        CREATE UNIQUE INDEX "OneCurrentRental" ON "Rental" ("FacilityId") WHERE "Status" IN ('Invited','Scheduled','Active');
        CREATE INDEX ON "Rental" ("RenterId","Status");
        CREATE INDEX ON "Rental" ("OwnerId","Status");
        CREATE TABLE "Invitation" (
          "Id" uuid PRIMARY KEY, "RentalId" uuid NOT NULL REFERENCES "Rental" ("Id") ON DELETE CASCADE,
          "TokenHash" char(64) UNIQUE NOT NULL, "CreatedAt" timestamptz NOT NULL,
          "ExpiresAt" timestamptz NOT NULL, "UsedAt" timestamptz, "RevokedAt" timestamptz, "AcceptedBy" uuid
        );
        CREATE UNIQUE INDEX "OneLiveInvitation" ON "Invitation" ("RentalId") WHERE "UsedAt" IS NULL AND "RevokedAt" IS NULL;
        CREATE TABLE "RentCharge" (
          "Id" uuid PRIMARY KEY, "RentalId" uuid NOT NULL REFERENCES "Rental" ("Id"),
          "BillingMonth" date NOT NULL, "DueDate" date NOT NULL, "Amount" numeric(18,2) NOT NULL CHECK ("Amount" >= 0),
          "Status" varchar(24) NOT NULL CHECK ("Status" IN ('Pending','AwaitingConfirmation','Paid')),
          "CreatedAt" timestamptz NOT NULL, "MarkedAt" timestamptz, "MarkedBy" uuid,
          "ConfirmedAt" timestamptz, "ConfirmedBy" uuid, UNIQUE ("RentalId","BillingMonth")
        );
        CREATE INDEX ON "RentCharge" ("DueDate");
        CREATE TABLE "RentalProposal" (
          "Id" uuid PRIMARY KEY, "RentalId" uuid NOT NULL REFERENCES "Rental" ("Id") ON DELETE CASCADE,
          "Kind" varchar(24) NOT NULL, "ProposedTermsJson" text, "BaseVersion" int NOT NULL, "CreatedBy" uuid NOT NULL,
          "Status" varchar(24) NOT NULL, "CreatedAt" timestamptz NOT NULL, "ResolvedAt" timestamptz, "ResolvedBy" uuid
        );
        CREATE INDEX ON "RentalProposal" ("RentalId", "CreatedAt");
        """);

    protected override void Down(MigrationBuilder b) => b.Sql("""
        DROP TABLE "RentalProposal", "RentCharge", "Invitation", "Rental", "Address", "Facility", "Type";
        """);
}




