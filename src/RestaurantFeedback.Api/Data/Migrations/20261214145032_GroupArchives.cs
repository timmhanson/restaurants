using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RestaurantFeedback.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class GroupArchives : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MailInvoices_GroupId_Month_Unit",
                table: "MailInvoices");

            migrationBuilder.AddColumn<int>(
                name: "ArchiveId",
                table: "MailInvoices",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "ArchiveId",
                table: "Comments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "GroupArchives",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    At = table.Column<DateTime>(type: "TEXT", nullable: false),
                    By = table.Column<string>(type: "TEXT", nullable: false),
                    ByUserId = table.Column<int>(type: "INTEGER", nullable: true),
                    Comments = table.Column<bool>(type: "INTEGER", nullable: false),
                    Billing = table.Column<bool>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    CommentCount = table.Column<int>(type: "INTEGER", nullable: false),
                    InvoiceCount = table.Column<int>(type: "INTEGER", nullable: false),
                    SetAsideCents = table.Column<int>(type: "INTEGER", nullable: false),
                    FreeMailCards = table.Column<int>(type: "INTEGER", nullable: false),
                    FreeAssistantUses = table.Column<int>(type: "INTEGER", nullable: false),
                    CreditCents = table.Column<int>(type: "INTEGER", nullable: false),
                    FreeCardCreditCents = table.Column<int>(type: "INTEGER", nullable: false),
                    Key = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    RecalledAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    RecalledBy = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GroupArchives", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GroupArchives_Groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_MailInvoices_GroupId_Month_Unit_ArchiveId",
                table: "MailInvoices",
                columns: new[] { "GroupId", "Month", "Unit", "ArchiveId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Comments_ArchiveId",
                table: "Comments",
                column: "ArchiveId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupArchives_GroupId",
                table: "GroupArchives",
                column: "GroupId");

            migrationBuilder.CreateIndex(
                name: "IX_GroupArchives_Key",
                table: "GroupArchives",
                column: "Key",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GroupArchives");

            migrationBuilder.DropIndex(
                name: "IX_MailInvoices_GroupId_Month_Unit_ArchiveId",
                table: "MailInvoices");

            migrationBuilder.DropIndex(
                name: "IX_Comments_ArchiveId",
                table: "Comments");

            migrationBuilder.DropColumn(
                name: "ArchiveId",
                table: "MailInvoices");

            migrationBuilder.DropColumn(
                name: "ArchiveId",
                table: "Comments");

            migrationBuilder.CreateIndex(
                name: "IX_MailInvoices_GroupId_Month_Unit",
                table: "MailInvoices",
                columns: new[] { "GroupId", "Month", "Unit" },
                unique: true);
        }
    }
}
