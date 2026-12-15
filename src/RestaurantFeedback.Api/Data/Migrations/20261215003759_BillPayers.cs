using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RestaurantFeedback.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class BillPayers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PaidWith",
                table: "MailInvoices",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BillPayers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    GroupId = table.Column<int>(type: "INTEGER", nullable: false),
                    Unit = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    PayCustomerId = table.Column<string>(type: "TEXT", nullable: true),
                    PayMethodId = table.Column<string>(type: "TEXT", nullable: true),
                    PayKind = table.Column<string>(type: "TEXT", nullable: true),
                    PayFunding = table.Column<string>(type: "TEXT", nullable: true),
                    PayLabel = table.Column<string>(type: "TEXT", nullable: true),
                    PayMandateId = table.Column<string>(type: "TEXT", nullable: true),
                    PaySetAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    PaySetBy = table.Column<string>(type: "TEXT", nullable: true),
                    AutoPay = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillPayers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BillPayers_Groups_GroupId",
                        column: x => x.GroupId,
                        principalTable: "Groups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BillPayers_GroupId_Unit",
                table: "BillPayers",
                columns: new[] { "GroupId", "Unit" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "BillPayers");

            migrationBuilder.DropColumn(
                name: "PaidWith",
                table: "MailInvoices");
        }
    }
}
