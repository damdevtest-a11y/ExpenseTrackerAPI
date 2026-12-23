using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ExpenseTrackerAPI.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClientRequestId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ClientRequestId",
                table: "Expenses",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_WorkspaceId_ClientRequestId",
                table: "Expenses",
                columns: new[] { "WorkspaceId", "ClientRequestId" },
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Expenses_WorkspaceId_ClientRequestId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "ClientRequestId",
                table: "Expenses");
        }
    }
}
