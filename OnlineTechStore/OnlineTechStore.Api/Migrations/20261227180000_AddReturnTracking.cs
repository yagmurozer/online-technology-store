using Microsoft.EntityFrameworkCore.Migrations;

namespace OnlineTechStore.Api.Migrations;

public partial class AddReturnTracking : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>("UpdatedAt", "ReturnRequests",
            type: "datetime2", nullable: true);
        migrationBuilder.AddColumn<string>("RejectionReason", "ReturnRequests",
            type: "nvarchar(max)", nullable: true);
        migrationBuilder.AddColumn<DateTime>("CompletedAt", "ReturnRequests",
            type: "datetime2", nullable: true);

        // The old schema stored neither completion time nor staff rejection text.
        migrationBuilder.Sql("""
            UPDATE [ReturnRequests]
            SET [UpdatedAt] = COALESCE([DecidedAt], [RequestedAt])
            WHERE [UpdatedAt] IS NULL;
            """);
        migrationBuilder.AlterColumn<DateTime>("UpdatedAt", "ReturnRequests",
            type: "datetime2", nullable: false, oldClrType: typeof(DateTime),
            oldType: "datetime2", oldNullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn("UpdatedAt", "ReturnRequests");
        migrationBuilder.DropColumn("RejectionReason", "ReturnRequests");
        migrationBuilder.DropColumn("CompletedAt", "ReturnRequests");
    }
}
