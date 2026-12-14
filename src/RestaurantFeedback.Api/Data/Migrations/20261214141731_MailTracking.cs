using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RestaurantFeedback.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class MailTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "TrackOn",
                table: "Comments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrackPlace",
                table: "Comments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrackStatus",
                table: "Comments",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "TrackOn",
                table: "CardSends",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrackPlace",
                table: "CardSends",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrackStatus",
                table: "CardSends",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TrackOn",
                table: "Comments");

            migrationBuilder.DropColumn(
                name: "TrackPlace",
                table: "Comments");

            migrationBuilder.DropColumn(
                name: "TrackStatus",
                table: "Comments");

            migrationBuilder.DropColumn(
                name: "TrackOn",
                table: "CardSends");

            migrationBuilder.DropColumn(
                name: "TrackPlace",
                table: "CardSends");

            migrationBuilder.DropColumn(
                name: "TrackStatus",
                table: "CardSends");
        }
    }
}
