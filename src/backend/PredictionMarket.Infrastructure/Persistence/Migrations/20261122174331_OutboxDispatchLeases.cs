using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PredictionMarket.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OutboxDispatchLeases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "DispatchLeaseId",
                table: "outbox_messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextDispatchAt",
                table: "outbox_messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_outbox_messages_DispatchLeaseId",
                table: "outbox_messages",
                column: "DispatchLeaseId",
                filter: "\"DispatchLeaseId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                LOCK TABLE outbox_messages IN ACCESS EXCLUSIVE MODE;
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM outbox_messages WHERE "ProcessedAt" IS NULL AND "DispatchLeaseId" IS NOT NULL AND "NextDispatchAt" > now()) THEN
                        RAISE EXCEPTION 'An outbox publisher holds an active lease; drain publishers before downgrading';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropIndex(
                name: "IX_outbox_messages_DispatchLeaseId",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "DispatchLeaseId",
                table: "outbox_messages");

            migrationBuilder.DropColumn(
                name: "NextDispatchAt",
                table: "outbox_messages");
        }
    }
}
