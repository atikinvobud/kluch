using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

internal sealed class ChatDb(DbContextOptions<ChatDb> options) : DbContext(options)
{
    public DbSet<Chat> Chats => Set<Chat>();
    public DbSet<ChatUser> Members => Set<ChatUser>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<ChatFile> Files => Set<ChatFile>();
    public DbSet<MessageReaction> Reactions => Set<MessageReaction>();
    public DbSet<PinnedMessage> Pins => Set<PinnedMessage>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Chat>().ToTable("Chat");
        b.Entity<ChatUser>().ToTable("ChatUser").HasOne<Chat>().WithMany().HasForeignKey(m => m.ChatId);
        b.Entity<Message>().ToTable("Message").HasOne<Chat>().WithMany().HasForeignKey(m => m.ChatId);
        b.Entity<ChatFile>().ToTable("Application").HasOne<Message>().WithMany().HasForeignKey(f => f.MessageId);
        b.Entity<MessageReaction>().ToTable("MessageReaction");
        b.Entity<PinnedMessage>().ToTable("PinnedMessage");
        Events.Configure(b);
        FileCleanup.Configure(b);
    }
}

internal sealed record Chat
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Guid FacilityId { get; set; }
    public Guid RentalId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
}

internal sealed record ChatUser
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid ChatId { get; set; }
}

internal sealed class Message
{
    public Guid Id { get; set; }
    public Guid? SenderId { get; set; }
    public int StatusId { get; set; } = 1;
    public Guid ChatId { get; set; }
    public string? Text { get; set; }
    public DateTimeOffset SendDate { get; set; }
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public DateTimeOffset? EditedAt { get; set; }
    public Guid? ReplyToMessageId { get; set; }
    public Guid? ClientMessageId { get; set; }
    public Guid? SystemEventId { get; set; }
    public string Kind { get; set; } = "Text";
}

internal sealed record ChatFile
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public string DocumentId { get; set; } = "";
    public string ContentType { get; set; } = "";
    public string OriginalFileName { get; set; } = "";
    public long Size { get; set; }
    public Guid UploaderId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed record MessageReaction(Guid Id, Guid MessageId, Guid UserId, string Emoji, DateTimeOffset CreatedAt);
internal sealed record PinnedMessage(Guid Id, Guid ChatId, Guid MessageId, Guid PinnedBy, DateTimeOffset PinnedAt);

[DbContext(typeof(ChatDb))]
[Migration("20261217000500_Chat")]
internal sealed class ChatMigration : Migration
{
    protected override void Up(MigrationBuilder b)
    {
        b.Sql(Events.Schema);
        b.Sql(FileCleanup.Schema);
        b.Sql("""
            CREATE TABLE "Chat" (
              "Id" uuid PRIMARY KEY, "Name" varchar(160) NOT NULL, "FacilityId" uuid NOT NULL,
              "RentalId" uuid UNIQUE NOT NULL, "CreatedAt" timestamptz NOT NULL, "ClosedAt" timestamptz
            );
            CREATE TABLE "ChatUser" (
              "Id" uuid PRIMARY KEY, "UserId" uuid NOT NULL, "ChatId" uuid NOT NULL REFERENCES "Chat" ("Id"),
              UNIQUE ("ChatId","UserId")
            );
            CREATE INDEX ON "ChatUser" ("UserId","ChatId");
            CREATE TABLE "MessageStatus" ("Id" int PRIMARY KEY, "Name" varchar(24) UNIQUE NOT NULL);
            INSERT INTO "MessageStatus" VALUES (1,'Sent'), (2,'Delivered'), (3,'Read');
            CREATE TABLE "Message" (
              "Id" uuid PRIMARY KEY, "SenderId" uuid, "StatusId" int NOT NULL REFERENCES "MessageStatus" ("Id"),
              "ChatId" uuid NOT NULL REFERENCES "Chat" ("Id"), "Text" varchar(4000), "SendDate" timestamptz NOT NULL,
              "IsDeleted" bool NOT NULL, "DeletedAt" timestamptz, "EditedAt" timestamptz,
              "ReplyToMessageId" uuid REFERENCES "Message" ("Id"), "ClientMessageId" uuid,
              "SystemEventId" uuid, "Kind" varchar(16) NOT NULL, UNIQUE ("ChatId","SenderId","ClientMessageId"),
              UNIQUE ("ChatId","SystemEventId")
            );
            CREATE INDEX ON "Message" ("ChatId","SendDate" DESC,"Id" DESC);
            CREATE TABLE "Application" (
              "Id" uuid PRIMARY KEY, "MessageId" uuid NOT NULL REFERENCES "Message" ("Id"),
              "DocumentId" varchar(24) UNIQUE NOT NULL, "ContentType" varchar(100) NOT NULL,
              "OriginalFileName" varchar(160) NOT NULL, "Size" bigint NOT NULL CHECK ("Size" > 0),
              "UploaderId" uuid NOT NULL, "CreatedAt" timestamptz NOT NULL
            );
            CREATE INDEX ON "Application" ("MessageId");
            CREATE TABLE "MessageReaction" (
              "Id" uuid PRIMARY KEY, "MessageId" uuid NOT NULL REFERENCES "Message" ("Id"), "UserId" uuid NOT NULL,
              "Emoji" varchar(32) NOT NULL, "CreatedAt" timestamptz NOT NULL, UNIQUE ("MessageId","UserId","Emoji")
            );
            CREATE TABLE "PinnedMessage" (
              "Id" uuid PRIMARY KEY, "ChatId" uuid NOT NULL REFERENCES "Chat" ("Id"), "MessageId" uuid NOT NULL REFERENCES "Message" ("Id"),
              "PinnedBy" uuid NOT NULL, "PinnedAt" timestamptz NOT NULL, UNIQUE ("ChatId","MessageId")
            );
            """);
    }

    protected override void Down(MigrationBuilder b) => b.Sql("""
        DROP TABLE "PinnedMessage","MessageReaction","Application","Message","MessageStatus","ChatUser","Chat","Inbox","Outbox","FileCleanup";
        """);
}



