using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

[DbContext(typeof(SubscriptionDb))]
[Migration("20261217001000_DomainEvents")]
internal sealed class DomainEventsMigration : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql(Events.Schema);
    protected override void Down(MigrationBuilder b) => b.Sql("""DROP TABLE "Outbox", "Inbox";""");
}
